using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;

namespace Kugg.Features.Runners;

internal sealed partial class RemoteRunner
{
    internal TimeSpan TransferTimeout { get; init; } = TimeSpan.FromMinutes(2);

    private static string? PermanentRejection(HttpResponseMessage response) => response.StatusCode switch
    {
        HttpStatusCode.RequestEntityTooLarge => "Runner report exceeds the transfer limit. Check the server and proxy request limits.",
        HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => "The server rejected the contents of the runner report.",
        _ => null,
    };

    private async Task FinishReportAsync(StepAssignment assignment, RunnerCall report, PlacedStep? placed,
        Activity? activity, CancellationToken token)
    {
        var completed = placed?.Completed;
        using var response = await HandInAsync(assignment, report, token);
        if (!response.IsSuccessStatusCode)
        {
            Refused(await response.Content.ReadAsStringAsync(token));
            // Record the failure without resending the rejected files or state. Never
            // replace a confirmation of a publication that might already have succeeded.
            if (report.PublishedHead != null || PermanentRejection(response) is not { } problem ||
                report is { Results: null, Files: null, State: null }) return;
            var failure = new RunnerCall(Assignment: assignment.Assignment, LeaseId: assignment.LeaseId, Error: problem);
            using var fallback = await HandInAsync(assignment, failure, token);
            if (!fallback.IsSuccessStatusCode)
            {
                Refused(await fallback.Content.ReadAsStringAsync(token));
                return;
            }
        }
        else
        {
            if (report.Error == null) log.StepReported(assignment.Card, assignment.Step);
            else if (completed != null) Refused(report.Error);
            // An acknowledged error can include the partial files. Keep any result
            // that failed transfer or whose preparation was rejected.
            if (placed != null && (report.Error == null || report.Files != null))
                RemoveDeliveredCopy(placed, completed?.Report ?? report);
        }
        if (completed != null)
            lock (_unreported) _unreported.RemoveAll(step => ReferenceEquals(step, completed));

        void Refused(string reason)
        {
            activity?.SetTag("error.type", "report_refused");
            activity?.SetStatus(ActivityStatusCode.Error);
            log.ReportRefused(assignment.Card, assignment.Step, reason);
        }
    }

    // Both endpoints are idempotent on the same assignment and lease. The budget
    // covers retries, the backoff and the response body of the very last attempt.
    private async Task<HttpResponseMessage> HandInAsync(StepAssignment assignment, RunnerCall report,
        CancellationToken token, string action = "report")
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(assignment.LeaseSeconds), Clock);
        using var lease = CancellationTokenSource.CreateLinkedTokenSource(token, budget.Token);
        var bytes = Encode(action, report);
        try
        {
            while (true)
            {
                if (await TryHandInAsync(action, bytes, lease.Token) is { } response) return response;
                log.HandingInAgain(assignment.Card, assignment.Step);
                await Task.Delay(ReportAgainAfter, Clock, lease.Token);
            }
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested && budget.IsCancellationRequested)
        {
            throw new HttpRequestException("Report delivery exceeded the runner lease.", error);
        }
    }

    private async Task<HttpResponseMessage?> TryHandInAsync(string action, byte[] bytes, CancellationToken token)
    {
        HttpResponseMessage response;
        try { response = await SendAsync(action, bytes, token); }
        catch (HttpRequestException) when (!token.IsCancellationRequested) { return null; }
        if ((int)response.StatusCode < 500 && response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests))
            return response;
        response.Dispose();
        return null;
    }

    private Task<HttpResponseMessage> PostAsync(string action, RunnerCall call, CancellationToken token) =>
        SendAsync(action, Encode(action, call), token,
            action is "take" or "cleanup" or "ignore-file" && call.Repositories != null ? call with { Home = Home } : null);

    private byte[] Encode(string action, RunnerCall call)
    {
        var body = call with { Home = Home };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body, BoardJson.Options);
        // Progress is optional. Renew the lease even for cards with a long history.
        return action == "pulse" && bytes.Length > RunnerLimits.RequestBytes(action)
            ? JsonSerializer.SerializeToUtf8Bytes(body with { State = null }, BoardJson.Options)
            : bytes;
    }

    private async Task<HttpResponseMessage> SendAsync(string action, byte[] bytes, CancellationToken token,
        RunnerCall? advertisement = null)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length > RunnerLimits.RequestBytes(action))
            return new(HttpStatusCode.RequestEntityTooLarge) { Content = new StringContent("Runner request exceeds the transfer limit.") };
        var timeout = action switch
        {
            "take" => TransferTimeout + TimeSpan.FromSeconds(RunnerLimits.MaxWaitSeconds),
            "pulse" or "cleanup" or "ignore-file" => TimeSpan.FromSeconds(15),
            _ => TransferTimeout,
        };
        using var deadline = new CancellationTokenSource(timeout, Clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{server}api/runner/{action}");
        if (advertisement != null) request.Options.Set(RunnerAdvertisement.Poll, advertisement);
        request.Content = action is "report" or "prepare" or "recovery"
            ? new RunnerUpload(bytes, deadline, timeout)
            : new ByteArrayContent(bytes);
        request.Content.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
        // Let a busy server refuse the upload before sending the same large body again.
        if (bytes.Length > 1024 * 1024) request.Headers.ExpectContinue = true;
        try { return await http.SendAsync(request, linked.Token); }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested && (deadline.IsCancellationRequested || error.InnerException is TimeoutException))
        {
            throw new HttpRequestException($"Runner {action} timed out after {timeout}.", error);
        }
    }
}

// A slow upload that is still advancing should not have to start over.
// HandInAsync keeps its absolute lease budget across all writes and retries.
internal sealed class RunnerUpload(byte[] bytes, CancellationTokenSource deadline, TimeSpan idle) : HttpContent
{
    private const int ChunkSize = 64 * 1024;

    protected override bool TryComputeLength(out long length)
    {
        length = bytes.Length;
        return true;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        for (var offset = 0; offset < bytes.Length; offset += ChunkSize)
        {
            var part = bytes.AsMemory(offset, Math.Min(ChunkSize, bytes.Length - offset));
            await stream.WriteAsync(part, cancellationToken);
            deadline.CancelAfter(idle);
        }
    }
}
