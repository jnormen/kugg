using System.Text.Json;
using Kugg.Boards;
using Kugg.Engine;
using Microsoft.AspNetCore.Http;
using static Kugg.Dashboard.DashboardHttp;

namespace Kugg.Dashboard;

/// <summary>What a runner calls: ask for work, pulse, report. A runner is a program, never a page:
/// a request a browser sent is refused.</summary>
internal sealed class RunnerApi(RunnerQueue queue)
{
    /// <summary>The largest report taken: a step's reports, logs and the card, base64.</summary>
    private const long MaxBody = 64 * 1024 * 1024;

    internal const string CleanupsHeader = "X-Kugg-Cleanups";

    public Task<(int, string, byte[])> TakeAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync(request, "take", async (q, call) =>
        {
            using var gone = CancellationTokenSource.CreateLinkedTokenSource(token, request.HttpContext.RequestAborted);
            var wait = TimeSpan.FromSeconds(Math.Clamp(call.WaitSeconds ?? RunnerQueue.MaxWaitSeconds, 0, RunnerQueue.MaxWaitSeconds));
            var assignment = await q.TakeAsync(call, wait, gone.Token);
            if (call.AcceptCleanups && q.HasCleanupFor(call))
                request.HttpContext.Response.Headers[CleanupsHeader] = "1";
            return assignment is { } found ? Json(found) : (204, "application/json", []);
        }, token);

    public Task<(int, string, byte[])> CleanupAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync(request, "cleanup", (q, call) =>
        {
            if (call.CompletedCleanup is { } id)
            {
                q.CompleteCleanup(id, call.CheckoutResult);
                return ValueTask.FromResult(Json(new { Accepted = true }));
            }
            return ValueTask.FromResult(Json(call.AcceptCleanups ? q.TakeCleanups(call) : []));
        }, token);

    public Task<(int, string, byte[])> PulseAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync(request, "pulse", (q, call) => ValueTask.FromResult(call is { Assignment: { } id, LeaseId: { } lease }
            ? Json(q.Pulse(id, lease, call.State, call.Home)) : Text(400, "Name the assignment and its lease.")), token);

    public Task<(int, string, byte[])> RecoveryAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync(request, "recovery", (q, call) =>
        {
            if (call is not { Assignment: { } id, LeaseId: { } lease })
                return ValueTask.FromResult(Text(400, "Name the assignment and lease."));
            q.SaveRecovery(id, lease, call);
            return ValueTask.FromResult(Json(new { Accepted = true }));
        }, token);

    public Task<(int, string, byte[])> PrepareAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync(request, "prepare", (q, call) =>
        {
            if (call is not { Assignment: { } id, LeaseId: { } lease, PublishedHead: not null, Results: not null, Error: null })
                return ValueTask.FromResult(Text(400, "A complete publication report is required."));
            q.Prepare(id, lease, call);
            return ValueTask.FromResult(Json(new { Accepted = true }));
        }, token);
    public Task<(int, string, byte[])> ReportAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync(request, "report", (q, call) =>
        {
            if (call is not { Assignment: { } id, LeaseId: { } lease } || (call.Results == null && call.Error == null))
                return ValueTask.FromResult(Text(400, "Name the assignment and its lease."));
            try { q.Report(id, lease, call); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                q.Logger?.ReportInterrupted(id, error.GetType().Name);
                return ValueTask.FromResult(Text(503, "Report storage unavailable. Retry the same delivery."));
            }
            return ValueTask.FromResult(Json(new { Accepted = true }));
        }, token);

    private async Task<(int, string, byte[])> ReadAsync(HttpRequest request, string action,
        Func<RunnerQueue, RunnerCall, ValueTask<(int, string, byte[])>> apply, CancellationToken token)
    {
        if (!HttpMethods.IsPost(request.Method) || request.Headers.Origin.Count > 0) return Text(403, "Runner requests come from a runner, not from a page.");
        if (BodyLength(request) is < 2 or > MaxBody) return Text(400, "Invalid request size.");
        RunnerCall? call;
        try { call = await JsonSerializer.DeserializeAsync<RunnerCall>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid request."); }
        if (call == null) return Text(400, "Invalid request.");
        try { return await apply(queue, call); }
        catch (LeaseLostException error)
        {
            queue.Logger?.RunnerRefused(action, call.Assignment ?? "", error.Message);
            return Text(409, error.Message);
        }
        catch (Exception error) when (error is InvalidDataException or FormatException) { return Text(400, error.Message); }
    }
}
