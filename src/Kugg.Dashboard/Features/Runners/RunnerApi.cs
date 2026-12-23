using System.Text.Json;
using System.Threading.RateLimiting;
using Kugg.Dashboard.Features.Access;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Runners;

/// <summary>What a runner calls: ask for work, pulse, report. A runner is a program, never a page:
/// a request a browser sent is refused.</summary>
internal sealed class RunnerApi(RunnerQueue queue)
{
    internal const string CleanupsHeader = "X-Kugg-Cleanups";
    internal const string IgnoreFilesHeader = "X-Kugg-Ignore-Files";

    // Reserve the declared wire bytes before reading and through delivery, including
    // time spent waiting for storage. Long polls, heartbeats and small reports must
    // remain independent of large uploads. A minimum charge bounds request counts too.
    private const int MiB = 1024 * 1024;
    private readonly ConcurrencyLimiter _uploads = Budget(RunnerLimits.MaxTransferBytes);
    private readonly ConcurrencyLimiter _smallReports = Budget(8 * MiB);
    private readonly ConcurrencyLimiter _controls = Budget(8 * MiB);
    private readonly ConcurrencyLimiter _pulses = Budget(8 * MiB);
    private readonly ConcurrencyLimiter _polls = Budget(8 * MiB);

    private static (int, string, byte[]) Busy(HttpRequest request)
    {
        request.HttpContext.Response.Headers.RetryAfter = "2";
        return Text(429, "Runner requests are busy. Retry the same request.");
    }

    private static ConcurrencyLimiter Budget(int bytes) => new(new ConcurrencyLimiterOptions
    {
        PermitLimit = bytes,
        QueueLimit = 0,
    });

    private RateLimitLease Reserve(string action, int length)
    {
        var budget = action switch
        {
            "pulse" => _pulses,
            "take" or "cleanup" or "ignore-file" => _controls,
            _ => length <= MiB ? _smallReports : _uploads,
        };
        return budget.AttemptAcquire(Math.Max(length, 16 * 1024));
    }

    public Task<(int, string, byte[])> TakeAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync(request, "take", async (q, call, cancellation) =>
        {
            var wait = TimeSpan.FromSeconds(Math.Clamp(call.WaitSeconds ?? RunnerQueue.MaxWaitSeconds, 0, RunnerQueue.MaxWaitSeconds));
            var assignment = await q.TakeAsync(call, wait, cancellation);
            if (call.AcceptCleanups && q.HasCleanupFor(call))
                request.HttpContext.Response.Headers[CleanupsHeader] = "1";
            if (q.IgnoreFiles.HasFor(call)) request.HttpContext.Response.Headers[IgnoreFilesHeader] = "1";
            if (assignment == null) return (204, "application/json", []);
            var result = Json(assignment);
            if (result.Item3.Length <= RunnerLimits.MaxTransferBytes) return result;
            q.RejectAssignment(assignment, "Assignment exceeds the 64 MiB limit including card state and recovery data.");
            return (204, "application/json", []);
        }, token);

    public Task<(int, string, byte[])> CleanupAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync(request, "cleanup", async (q, call, cancellation) =>
        {
            if (call.PollId != null) q.WakeIdlePoll(call);
            if (call.CompletedCleanup is { } id)
            {
                await q.CompleteCleanupAsync(id, call.CheckoutResult, SharedIdentity.VerifiedHome(request.HttpContext, call), call.OldWork);
                return Json(new { Accepted = true });
            }
            return Json(call.AcceptCleanups ? q.TakeCleanups(call) : []);
        }, token);

    public Task<(int, string, byte[])> IgnoreFileAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync(request, "ignore-file", (q, call, _) =>
        {
            if (call.IgnoreFile is not { } reply) return new(Json(q.IgnoreFiles.TakeFor(call)));
            q.IgnoreFiles.Answer(call, reply);
            return new(Json(new { Accepted = true }));
        }, token);

    public Task<(int, string, byte[])> PulseAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync(request, "pulse", async (q, call, cancellation) => call is { Assignment: { } id, LeaseId: { } lease }
            ? Json(await q.PulseAsync(id, lease, call.State, call.Home, cancellation, call.Discarded, call.PublishedHead, call.OtherRepositories)) : Text(400, "Name the assignment and its lease."), token);

    public Task<(int, string, byte[])> RecoveryAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync(request, "recovery", async (q, call, cancellation) =>
        {
            if (call is not { Assignment: { } id, LeaseId: { } lease })
                return Text(400, "Name the assignment and lease.");
            await q.SaveRecoveryAsync(id, lease, call, cancellation);
            return Json(new { Accepted = true });
        }, token);

    public Task<(int, string, byte[])> PrepareAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync(request, "prepare", async (q, call, cancellation) =>
        {
            if (call is not { Assignment: { } id, LeaseId: { } lease, PublishedHead: not null, Results: not null, Error: null })
                return Text(400, "A complete publication report is required.");
            await q.PrepareAsync(id, lease, call, cancellation);
            return Json(new { Accepted = true });
        }, token);
    public Task<(int, string, byte[])> ReportAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync(request, "report", async (q, call, cancellation) =>
        {
            if (call is not { Assignment: { } id, LeaseId: { } lease } || (call.Results == null && call.Error == null))
                return Text(400, "Name the assignment and its lease.");
            try { await q.ReportAsync(id, lease, call, cancellation); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                q.Logger?.ReportInterrupted(id, error.GetType().Name);
                return Text(503, "Report storage unavailable. Retry the same delivery.");
            }
            return Json(new { Accepted = true });
        }, token);

    private async Task<(int, string, byte[])> ReadAsync(HttpRequest request, string action,
        Func<RunnerQueue, RunnerCall, CancellationToken, ValueTask<(int, string, byte[])>> apply, CancellationToken token)
    {
        if (!HttpMethods.IsPost(request.Method) || request.Headers.Origin.Count > 0) return Text(403, "Runner requests come from a runner, not from a page.");
        var max = RunnerLimits.RequestBytes(action);
        var length = BodyLength(request);
        if (length < 2) return Text(400, "Invalid request size.");
        if (length > max) return Text(413, $"Runner request exceeds {max} bytes.");
        using var reservation = Reserve(action, (int)length);
        if (!reservation.IsAcquired) return Busy(request);
        // Kestrel checks its own limit on the first read. Leave all other endpoints alone.
        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = max;
        RunnerCall? call;
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(token, request.HttpContext.RequestAborted);
        try
        {
            reading.CancelAfter(max == RunnerLimits.MaxTransferBytes ? queue.Lease : TimeSpan.FromSeconds(15));
            call = await JsonSerializer.DeserializeAsync<RunnerCall>(request.BodyReader, BoardJson.Options, reading.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !request.HttpContext.RequestAborted.IsCancellationRequested)
        {
            return Text(408, "Runner request body timed out.");
        }
        catch (BadHttpRequestException error) when (error.StatusCode == 413) { return Text(413, "Runner request too large."); }
        catch (JsonException) { return Text(400, "Invalid request."); }
        reading.CancelAfter(Timeout.InfiniteTimeSpan);
        if (call == null) return Text(400, "Invalid request.");
        // Binding a remote worker checks ownership against the queue. Wait for this saved
        // grant only, before binding, without delaying unrelated cards or holding a lock.
        if (call.Assignment is { } id)
        {
            try { await queue.RestoreCompleted(id).WaitAsync(TimeSpan.FromSeconds(10), reading.Token); }
            catch (TimeoutException) { return Text(503, "The server is restoring this assignment. Retry the same request."); }
        }
        if (!SharedIdentity.BindRunner(request.HttpContext, call, out var bound)) return Text(403, "Runner identity does not match this request.");
        // Check before recording presence or reserving work. Existing leases can still report.
        if (action == "take" && bound.ProtocolVersion != RunnerLimits.ProtocolVersion)
            return Text(409, $"Incompatible runner protocol. This server requires version {RunnerLimits.ProtocolVersion}. Update the runner and server together.");
        // A parsed long poll no longer needs a body reader slot. Bound retained
        // capabilities separately, leaving cleanup and short polls available.
        using var waiting = action == "take" && bound.WaitSeconds is null or > 0
            ? _polls.AttemptAcquire(Math.Max((int)length, 1024)) : null;
        if (waiting is { IsAcquired: false }) return Busy(request);
        if (action == "take")
        {
            reservation.Dispose();
            // Presence retains this call after the connection closes.
            call = bound = bound with
            {
                State = null, Files = null, Results = null, Error = null, Recovery = null, CheckoutResult = null,
                RecoveryStatus = null, PublishedHead = null, LocalHead = null, OldWork = null, IgnoreFile = null, Assignment = null, LeaseId = null,
            };
        }
        try { return await apply(queue, bound, reading.Token); }
        catch (LeaseLostException error)
        {
            queue.Logger?.RunnerRefused(action, call.Assignment ?? "", error.Message);
            return Text(409, error.Message);
        }
        catch (Exception error) when (error is InvalidDataException or FormatException) { return Text(400, error.Message); }
    }
}
