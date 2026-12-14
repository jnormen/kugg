using System.Net.Http.Json;
using System.Net;
using System.Text;
using System.Text.Json;
using Kugg.Boards;
using Microsoft.Extensions.Logging;

namespace Kugg.Engine;

/// <summary>A runner: it does the work of cards a server keeps. It asks the server for a step, puts
/// the card, its files and the board's version in this machine's own Kugg folder, runs the step
/// in its checkout of the repository with the agent CLIs installed here, and hands in what the
/// members delivered. It uses no model itself and decides nothing: the server chooses every step.
/// While a step runs it sends a pulse, which keeps its lease, shows the card's progress on the
/// server's page and tells it when the owner stopped the card.</summary>
/// <param name="server">The server's address, with a trailing slash.</param>
/// <param name="log">Where it says what it does: see <see cref="RunnerLog"/>.</param>
internal sealed partial class RemoteRunner(HttpClient http, string server, ProcessRunner processes, ILogger log)
{
    private static readonly TimeSpan ServerRetryDelay = TimeSpan.FromSeconds(3);

    /// <summary>What runs a step's agents: the agent CLI the card names, installed on this machine. A test gives its own.</summary>
    internal Func<string, IAgentRunner> Agents { get; init; } = tool => new AgentCli(tool, processes);

    /// <summary>The agent CLIs this runner offers. A test names them; otherwise those installed here.</summary>
    internal IReadOnlyList<string>? Clis { get; init; }

    /// <summary>Checkouts this runner works in besides those its workspaces and registry already list.</summary>
    internal IReadOnlyList<string> Checkouts { get; init; } = [];

    /// <summary>The local checkout registry (<c>repos.json</c>) read and watched on each poll. Null disables it.</summary>
    internal string? RegistryPath { get; init; } = RepoRegistry.FilePath;

    /// <summary>The Kugg folder this runner works in, as the server tells it from its own.</summary>
    internal string Home { get; init; } = RunnerLimits.HomeOf(KuggHome.Directory);

    /// <summary>True for a team's runner: it takes the cards handed to the team and no person's own.</summary>
    internal bool Team { get; init; }

    internal string? ObserverDirectory { get; init; } = RepeatObservation.DirectorySetting;

    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    internal TimeSpan PulseEvery { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long the runner waits before it hands a report in again to a server that was away.</summary>
    internal TimeSpan ReportAgainAfter { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long one agent step may run.</summary>
    internal TimeSpan StepTimeout { get; init; } = TimeSpan.FromMinutes(Cards.DefaultTimeoutMinutes);

    /// <summary>How many steps this runner may execute at once. Default 1; local in-process runners allow several cards at once.</summary>
    public int MaxConcurrentSteps { get; init; } = 1;

    /// <summary>Take steps and run them until cancelled. A server that is away is asked again.</summary>
    public Task RunAsync(CancellationToken token) =>
        MaxConcurrentSteps <= 1 ? RunSingleLoopAsync(token) : RunConcurrentLoopAsync(token);

    private async Task RunSingleLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
                await PollAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    // A server switch cancels only acquisition. Already leased steps keep their original
    // server, heartbeat and report token until they complete or the server goes away.
    internal async Task RunConcurrentLoopAsync(CancellationToken token, CancellationToken stopTaking = default)
    {
        using var polling = CancellationTokenSource.CreateLinkedTokenSource(token, stopTaking);
        var poll = polling.Token;
        using var slots = new SemaphoreSlim(MaxConcurrentSteps, MaxConcurrentSteps);
        var active = new List<Task>();
        try
        {
            while (!poll.IsCancellationRequested)
            {
                await slots.WaitAsync(poll);
                var assignment = await TryTakeForSlotAsync(slots, poll);
                if (assignment == null || poll.IsCancellationRequested) continue;
                TrackSlotTask(active, RunSlotAsync(assignment, slots, token));
            }
        }
        catch (OperationCanceledException) when (poll.IsCancellationRequested) { }
        finally
        {
            await AwaitRemainingSlotsAsync(active);
        }
    }

    private async Task<StepAssignment?> TryTakeForSlotAsync(SemaphoreSlim slots, CancellationToken token)
    {
        StepAssignment? assignment;
        try { assignment = await TakeNextAsync(RunnerLimits.MaxWaitSeconds, token); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            slots.Release();
            token.ThrowIfCancellationRequested();
            log.ServerAway(server, error.Message);
            await Task.Delay(ServerRetryDelay, Clock, token);
            return null;
        }
        if (assignment == null) slots.Release();
        return assignment;
    }

    private static void TrackSlotTask(List<Task> active, Task running)
    {
        lock (active)
        {
            active.RemoveAll(task => task.IsCompleted);
            active.Add(running);
        }
    }

    private static async Task AwaitRemainingSlotsAsync(List<Task> active)
    {
        Task[] remaining;
        lock (active) remaining = [.. active];
        try { await Task.WhenAll(remaining); }
        catch (Exception)
        {
            // Remaining slot tasks already logged their own errors or stopped on cancellation during shutdown.
        }
    }

    private async Task RunSlotAsync(StepAssignment assignment, SemaphoreSlim slots, CancellationToken token)
    {
        try { await RunAsync(assignment, token); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            if (!token.IsCancellationRequested) log.ServerAway(server, error.Message);
        }
        finally { slots.Release(); }
    }

    private async Task PollAsync(CancellationToken token)
    {
        try { await RunOnceAsync(RunnerLimits.MaxWaitSeconds, token); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            token.ThrowIfCancellationRequested();
            log.ServerAway(server, error.Message);
            await Task.Delay(ServerRetryDelay, Clock, token);
        }
    }

    /// <summary>Ask for one step and run it. False when the server had none within <paramref name="waitSeconds"/>.</summary>
    public async Task<bool> RunOnceAsync(int waitSeconds, CancellationToken token)
    {
        var (assignment, ranCleanup) = await TakeOrCleanupAsync(waitSeconds, token);
        if (assignment == null) return ranCleanup;
        await RunAsync(assignment, token);
        return true;
    }

    private async Task<StepAssignment?> TakeNextAsync(int waitSeconds, CancellationToken token)
    {
        var (assignment, _) = await TakeOrCleanupAsync(waitSeconds, token);
        return assignment;
    }

    private async Task<(StepAssignment? Assignment, bool RanCleanup)> TakeOrCleanupAsync(int waitSeconds, CancellationToken token)
    {
        var clis = Clis ?? [.. AgentCli.Supported.Where(tool => processes.Locate(tool) != null)];
        var repositories = Repositories();
        using var wake = RegistryWatcher.Start(RegistryPath, waitSeconds, token);
        HttpResponseMessage taken;
        try
        {
            var owners = Team ? null : await OwnersAsync(repositories.Values, token);
            taken = await PostAsync("take", CleanupCall(repositories) with { CanPublish = true, Clis = clis, WaitSeconds = waitSeconds,
                Owners = owners, RecoveryKeyId = Team ? null : ReadRecoveryKey()?.Id }, wake.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && wake.Changed)
        {
            // A checkout was registered while idle: poll again immediately with the updated repository list.
            return (null, false);
        }
        using (taken)
            return await HandleTakeResponseAsync(taken, repositories, token);
    }

    private async Task<(StepAssignment? Assignment, bool RanCleanup)> HandleTakeResponseAsync(
        HttpResponseMessage taken, Dictionary<string, string> repositories, CancellationToken token)
    {
        var hasCleanups = taken.Headers.Contains("X-Kugg-Cleanups");
        if (taken.StatusCode == HttpStatusCode.NoContent)
        {
            if (hasCleanups) await RunCleanupsAsync(repositories, token);
            return (null, hasCleanups);
        }
        if (!taken.IsSuccessStatusCode)
            throw new HttpRequestException($"{(int)taken.StatusCode}: {await taken.Content.ReadAsStringAsync(token)}");
        var assignment = JsonSerializer.Deserialize<StepAssignment>(await taken.Content.ReadAsStringAsync(token), BoardJson.Options)
            ?? throw new JsonException("The server sent no assignment.");
        // Start heartbeats immediately. A network pull can take longer than a step lease.
        if (hasCleanups) await RunCleanupsAsync(repositories, token, includeSync: false);
        return (assignment, hasCleanups);
    }

    private RunnerCall CleanupCall(Dictionary<string, string> repositories, bool includeSync = true) =>
        new(AcceptCleanups: true, Repositories: [.. repositories.Keys], Team: Team,
            CheckoutOwners: Team || !includeSync ? null : repositories.Where(pair => _names.GetValueOrDefault(pair.Value) != null)
                .ToDictionary(pair => pair.Key, pair => _names[pair.Value]!));

    private async Task RunCleanupsAsync(Dictionary<string, string> repositories, CancellationToken token, bool includeSync = true)
    {
        try
        {
            using var response = await PostAsync("cleanup", CleanupCall(repositories, includeSync), token);
            response.EnsureSuccessStatusCode();
            var cleanups = JsonSerializer.Deserialize<List<BranchCleanup>>(await response.Content.ReadAsStringAsync(token), BoardJson.Options) ?? [];
            if (cleanups.Count == 0) return;
            var git = new GitCli(processes);
            var branch = new RunnerBranch(git);
            foreach (var cleanup in cleanups)
                await RunSingleCleanupAsync(cleanup, repositories, git, branch, token);
        }
        catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException)
        {
            log.CleanupPollFailed(error);
        }
    }

    private async Task RunSingleCleanupAsync(BranchCleanup cleanup, Dictionary<string, string> repositories,
        GitCli git, RunnerBranch branch, CancellationToken token)
    {
        var target = RepoAddress.Normalize(cleanup.Repository);
        var checkout = repositories.FirstOrDefault(r => string.Equals(RepoAddress.Normalize(r.Key), target, StringComparison.OrdinalIgnoreCase)).Value;
        if (checkout == null) return;
        try
        {
            CheckoutResult? result = null;
            if (cleanup.SyncOwner != null)
            {
                if (Team) return;
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(CheckoutSync.Timeout);
                result = await CheckoutSync.RunAsync(git, checkout, cleanup, limit.Token);
                log.CheckoutSynced(cleanup.CardId, result.Value.Message());
            }
            else
            {
                var tree = await git.FindWorktreeForBranchAsync(checkout, cleanup.Branch, token);
                var local = await git.ReleaseAsync(checkout, tree, cleanup.Branch, cleanup.Base, token);
                var remote = cleanup.ExpectedHead is { } head
                    ? await branch.DeleteRemoteBranchAsync(checkout, cleanup.Branch, cleanup.Base, head, token) : null;
                log.CleanupCompleted(cleanup.CardId, cleanup.Branch, local, remote);
            }
            using var ack = await PostAsync("cleanup", new RunnerCall(CompletedCleanup: cleanup.Id, CheckoutResult: result), token);
            ack.EnsureSuccessStatusCode();
        }
        catch (Exception error) when (error is not OutOfMemoryException && !token.IsCancellationRequested)
        {
            if (cleanup.SyncOwner != null) log.CheckoutSyncFailed(cleanup.CardId);
            else log.CleanupFailed(cleanup.CardId, cleanup.Branch, error);
        }
    }

    private async Task RunAsync(StepAssignment assignment, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var activity = KuggTelemetry.StartRunnerStep(assignment);
        log.StepTaken(assignment.Card, assignment.Step, assignment.Attempt);
        RunnerCall report;
        Exception? failure = null;
        PlacedStep? placed = null;
        try
        {
            placed = await RecoverCompletedAsync(assignment, stop.Token) ?? await PlaceAsync(assignment, stop.Token);
            report = await RunWithPulseAsync(placed, stop);
        }
        // The owner stopped the card, the lease was lost, or this runner stops: there is nothing to hand in.
        catch (OperationCanceledException error)
        {
            KuggTelemetry.RunnerStepFailed(activity, error);
            log.StepStopped(assignment.Card, assignment.Step);
            return;
        }
        catch (HttpRequestException error)
        {
            KuggTelemetry.RunnerStepFailed(activity, error);
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            KuggTelemetry.RunnerStepFailed(activity, error);
            failure = error;
            log.StepFailed(assignment.Card, assignment.Step, error.Message, error);
            report = new(Error: error.Message, Files: TryCollectPartialFiles(placed, assignment));
        }
        report = report with
        {
            Assignment = assignment.Assignment, LeaseId = assignment.LeaseId,
            State = report.State ?? (failure == null ? null : placed?.Store.Board.Find(assignment.Card)),
        };
        try
        {
            using var handed = await HandInAsync(assignment, report, token);
            if (!handed.IsSuccessStatusCode)
            {
                activity?.SetTag("error.type", "report_refused");
                activity?.SetStatus(System.Diagnostics.ActivityStatusCode.Error);
                log.ReportRefused(assignment.Card, assignment.Step, await handed.Content.ReadAsStringAsync(token));
            }
            else
            {
                if (placed?.Completed is { } finished) Interlocked.CompareExchange(ref _unreported, null, finished);
                if (failure == null) log.StepReported(assignment.Card, assignment.Step);
            }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            KuggTelemetry.RunnerStepFailed(activity, error);
            throw;
        }
    }

    private List<RunnerFile>? TryCollectPartialFiles(PlacedStep? placed, StepAssignment assignment)
    {
        if (placed == null || placed.TransferFailed) return null;
        try { return placed.ChangedFiles(); }
        catch (Exception transferError) when (transferError is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            log.StepFailed(assignment.Card, assignment.Step, transferError.Message, transferError);
            return null;
        }
    }

    private async Task<RunnerCall> RunWithPulseAsync(PlacedStep placed, CancellationTokenSource stop)
    {
        var authorizationPath = Path.Combine(placed.Store.JobDirectory(placed.Job.Id), RunnerAuthorization.FileName);
        var authorization = new RunnerAuthorization(server, new(Assignment: placed.Assignment.Assignment,
            LeaseId: placed.Assignment.LeaseId, Home: Home));
        await File.WriteAllTextAsync(authorizationPath, JsonSerializer.Serialize(authorization, BoardJson.Options), stop.Token);
        stop.CancelAfter(TimeSpan.FromSeconds(placed.Assignment.LeaseSeconds));
        var pulse = PulseAsync(placed.Assignment, placed.Store, stop);
        try { return await RunOrRecoverAsync(placed, stop.Token); }
        finally
        {
            await stop.CancelAsync();
            await pulse;
            File.Delete(authorizationPath);
        }
    }

    private sealed record PlacedStep(StepAssignment Assignment, BoardRuntime Store, BoardDefinition Definition, Card Job)
    {
        private readonly Dictionary<string, string> _before = Assignment.SharesCardStore ? [] : RunnerFileTransfer.Fingerprints(Store.JobDirectory(Job.Id));
        public bool TransferFailed { get; private set; }
        public FinishedStep? Completed { get; set; }
        public string? SourceHead { get; set; }

        internal List<RunnerFile> ChangedFiles()
        {
            if (Assignment.SharesCardStore) return [];
            TransferFailed = true;
            var files = RunnerFileTransfer.Changed(Store.JobDirectory(Job.Id), _before);
            TransferFailed = false;
            return files;
        }
    }

    private async Task<RunnerCall> RunOrRecoverAsync(PlacedStep placed, CancellationToken token)
    {
        var assignment = placed.Assignment;
        var branch = new RunnerBranch(new GitCli(processes), async ct =>
        {
            using var response = await PostAsync("pulse", new(Assignment: assignment.Assignment, LeaseId: assignment.LeaseId), ct);
            if (response.StatusCode == HttpStatusCode.Conflict || await StopRequestedAsync(response, ct))
                throw new OperationCanceledException("The runner lost authorization to publish.");
        });
        var head = assignment.PreparedHead;
        var requiresPublication = assignment.PreparedPublication;
        if (head == null)
        {
            var report = placed.Completed?.Report ?? await ExecuteAsync(placed, branch, token);
            // Keep at most one complete, unacknowledged result. The ordinary take loop
            // must secure a new lease before the runner can use it again.
            if (!assignment.SharesCardStore)
            {
                placed.Completed = new(assignment, placed.Store, placed.Job, placed.SourceHead, report);
                Interlocked.Exchange(ref _unreported, placed.Completed);
            }
            requiresPublication = report.RequiresPublication;
            head = report.PublishedHead;
            if (head == null) return report;
            using var ready = await HandInAsync(assignment, report with { Assignment = assignment.Assignment, LeaseId = assignment.LeaseId }, token, "prepare");
            ready.EnsureSuccessStatusCode();
        }
        try
        {
            if (!assignment.PreparedMerge && requiresPublication && placed.Store.Board.Find(placed.Job.Id)?.MergeCommit == null)
                await branch.PublishAsync(placed.Store.Root, placed.Job, assignment.Assignment, head, token);
        }
        catch (IOException error)
        {
            // The server already has the report. Leave it available for takeover after this lease expires.
            throw new HttpRequestException("Git could not confirm the prepared publication.", error);
        }
        return new(Results: [], PublishedHead: head);
    }

    private async Task<RunnerCall> ExecuteAsync(PlacedStep placed, RunnerBranch branch, CancellationToken token)
    {
        var (assignment, store, definition, job) = placed;
        var step = definition.Steps.TryGetValue(assignment.Step, out var found) ? found
            : throw new InvalidDataException($"Version {assignment.Version} has no step '{assignment.Step}'.");
        var runner = new CardRunner(store, Agents(assignment.Cli ?? job.Tool ?? AgentCli.Supported[0]), processes, _ => { }, StepTimeout)
        {
            ObserverDirectory = ObserverDirectory,
            AssignedMemory = assignment.SharesCardStore ? null : BoardMemory.FromAssignment(assignment.Files),
        };
        if (!assignment.UsesRepository)
        {
            var repolessReports = await runner.RunTakenStepAsync(assignment.Board, definition, job, step, token);
            return new(Results: [.. repolessReports.Select(r => new MemberResult(r.Id, r.Outcome, r.Text))],
                State: store.Board.Find(job.Id), Files: placed.ChangedFiles(), PublishedHead: null, RequiresPublication: false);
        }
        var allowUnfinishedWork = step.Agents.Any(member => !StepDelivery.IsReadOnly(member));
        var start = await branch.PrepareAsync(store.Root, job, token, allowUnfinishedWork, job.DiscardUnfinishedWork, assignment.Recovery?.BaseHead);
        placed.SourceHead = start;
        job = start != null && job.DiscardUnfinishedWork ? store.Board.UpdateJob(job.Id, j => j.DiscardUnfinishedWork = false) : job;
        async Task<(List<MemberReport>, string?)> RunStep()
        {
            var results = await runner.RunTakenStepAsync(assignment.Board, definition, job, step, token);
            var published = start == null ? null : await branch.StageAsync(store.Root, job, start, assignment.Assignment, token);
            return (results, published);
        }
        var (reports, head) = await RunWithRecoveryAsync(placed, job, start, allowUnfinishedWork, RunStep, token);
        CardSummary.Update(store, store.Board.Find(job.Id) ?? job, head);
        return new(Results: [.. reports.Select(r => new MemberResult(r.Id, r.Outcome, r.Text))],
            State: store.Board.Find(job.Id), Files: placed.ChangedFiles(), PublishedHead: head, RequiresPublication: true);
    }
    /// <summary>Hand in the report, again and again while the server is away: a server that restarts
    /// offers the same work under the same lease, so finished work is not lost. After the lease's
    /// time the step has been given to another runner, and the report is dropped.</summary>
    private async Task<HttpResponseMessage> HandInAsync(StepAssignment assignment, RunnerCall report, CancellationToken token, string action = "report")
    {
        var started = Clock.GetTimestamp();
        var retryFor = TimeSpan.FromSeconds(assignment.LeaseSeconds);
        while (true)
        {
            var response = await TryHandInAsync(action, report, started, retryFor, token);
            if (response != null) return response;
            log.HandingInAgain(assignment.Card, assignment.Step);
            await Task.Delay(ReportAgainAfter, Clock, token);
        }
    }

    private async Task<HttpResponseMessage?> TryHandInAsync(string action, RunnerCall report,
        long started, TimeSpan retryFor, CancellationToken token)
    {
        try
        {
            var response = await PostAsync(action, report, token);
            if ((int)response.StatusCode < (int)HttpStatusCode.InternalServerError || Clock.GetElapsedTime(started) >= retryFor) return response;
            response.Dispose();
            return null;
        }
        catch (HttpRequestException) when (Clock.GetElapsedTime(started) < retryFor)
        {
            return null; // Both requests can safely be retried on the same assignment and lease.
        }
    }

    /// <summary>Send a pulse until the step ends. A lost lease or the owner's stop cancels the step.</summary>
    private async Task PulseAsync(StepAssignment assignment, BoardRuntime store, CancellationTokenSource stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(PulseEvery, Clock, stop.Token);
                await SendPulseAsync(assignment, store, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private async Task SendPulseAsync(StepAssignment assignment, BoardRuntime store, CancellationTokenSource stop)
    {
        try
        {
            using var answer = await PostAsync("pulse",
                new RunnerCall(Assignment: assignment.Assignment, LeaseId: assignment.LeaseId, State: store.Board.Find(assignment.Card)), stop.Token);
            var lost = answer.StatusCode == HttpStatusCode.Conflict;
            if (!lost && !await StopRequestedAsync(answer, stop.Token))
            {
                stop.CancelAfter(TimeSpan.FromSeconds(assignment.LeaseSeconds));
                return;
            }
            if (lost) log.LeaseLost(assignment.Card, assignment.Step);
            else log.StoppedByOwner(assignment.Card);
            await stop.CancelAsync();
        }
        catch (Exception error) when (!stop.IsCancellationRequested && error is HttpRequestException or IOException or JsonException or TaskCanceledException)
        {
            log.PulseFailed(assignment.Card, error.Message);
        }
    }

    private static async Task<bool> StopRequestedAsync(HttpResponseMessage response, CancellationToken token)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PulseAnswer>(BoardJson.Options, token) is not { Stop: false };
    }

    private Task<HttpResponseMessage> PostAsync(string action, RunnerCall call, CancellationToken token) =>
        http.PostAsync($"{server}api/runner/{action}",
            new StringContent(JsonSerializer.Serialize(call with { Home = Home }, BoardJson.Options), Encoding.UTF8, "application/json"), token);
}
