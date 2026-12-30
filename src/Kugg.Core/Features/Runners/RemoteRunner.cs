using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Harnesses;
using Kugg.Features.Memory;
using Kugg.Features.Repositories;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Observability;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace Kugg.Features.Runners;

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
    private bool _cleanupPending;

    /// <summary>What runs a step's agents: the agent CLI the card names, installed on this machine. A test gives its own.</summary>
    internal Func<string, IAgentRunner> Agents { get; init; } = tool => new AgentCli(tool, processes);

    /// <summary>The agent CLIs this runner offers. A test names them; otherwise those installed here.</summary>
    internal Func<string, MeasurementSupport?> Measurements { get; init; } = AgentCli.Measurements;
    internal IReadOnlyList<string>? Clis { get; init; }

    /// <summary>Asks the agent CLIs for their models and login. Without it the runner reports neither.</summary>
    internal HarnessProbe? Probe { get; init; }

    // The host can wait for its own agent to exit when revoking a lease.
    internal Func<StepAssignment, Task, CancellationToken>? TrackLocalExecution { get; init; }

    /// <summary>Checkouts this runner works in besides those its workspaces and registry already list.</summary>
    internal IReadOnlyList<string> Checkouts { get; init; } = [];

    /// <summary>The local checkout registry (<c>repos.json</c>) read and watched on each poll. Null disables it.</summary>
    internal string? RegistryPath { get; init; } = RepoRegistry.FilePath;

    /// <summary>Clones a repository this machine lacks. Null for a runner that only works in checkouts it is given.</summary>
    internal RepoClones? Clones { get; init; }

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

    /// <summary>Optional limit on steps leased by this runner. An unset limit allows all eligible work.</summary>
    internal int? MaxConcurrentSteps
    {
        get;
        init => field = value is <= 0 ? throw new ArgumentOutOfRangeException(nameof(MaxConcurrentSteps)) : value;
    }

    // One pool for all cards and harnesses on this runner. A parallel step acquires one place per agent.
    private readonly SemaphoreSlim? _agentSlots;
    internal int? MaxConcurrentAgents
    {
        get;
        init
        {
            field = value;
            _agentSlots = value is int limit ? new SemaphoreSlim(limit, limit) : null;
        }
    }

    /// <summary>Take steps and run them until cancelled. A server that is away is asked again.</summary>
    public Task RunAsync(CancellationToken token) =>
        MaxConcurrentSteps == 1 ? RunSingleLoopAsync(token) : RunConcurrentLoopAsync(token);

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
        using var slots = MaxConcurrentSteps is int limit ? new SemaphoreSlim(limit, limit) : null;
        var active = new List<Task>();
        try
        {
            while (!poll.IsCancellationRequested)
            {
                if (slots != null) await slots.WaitAsync(poll);
                var assignment = await TryTakeForSlotAsync(slots, poll);
                if (assignment == null) continue;
                TrackSlotTask(active, RunSlotAsync(assignment, slots, token));
            }
        }
        catch (OperationCanceledException) when (poll.IsCancellationRequested) { }
        finally
        {
            await AwaitRemainingSlotsAsync(active);
        }
    }

    private async Task<StepAssignment?> TryTakeForSlotAsync(SemaphoreSlim? slots, CancellationToken token)
    {
        StepAssignment? assignment;
        try { assignment = await TakeNextAsync(RunnerLimits.MaxWaitSeconds, token); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            slots?.Release();
            token.ThrowIfCancellationRequested();
            log.ServerAway(server, error.Message);
            await Task.Delay(ServerRetryDelay, Clock, token);
            return null;
        }
        catch (Exception error) when (error is not OutOfMemoryException && !token.IsCancellationRequested)
        {
            // Nobody restarts this loop: a runner that leaves it looks online and takes no work.
            slots?.Release();
            log.PollFailed(error.Message, error);
            await Task.Delay(ServerRetryDelay, Clock, token);
            return null;
        }
        if (assignment == null) slots?.Release();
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
        await Task.WhenAll(remaining);
    }

    private async Task RunSlotAsync(StepAssignment assignment, SemaphoreSlim? slots, CancellationToken token)
    {
        try { await RunAsync(assignment, token); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            if (!token.IsCancellationRequested) log.ServerAway(server, error.Message);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            log.StepFailed(assignment.Card, assignment.Step, error.Message, error);
        }
        finally { slots?.Release(); }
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
        catch (Exception error) when (error is not OutOfMemoryException && !token.IsCancellationRequested)
        {
            log.PollFailed(error.Message, error);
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
        var cleanup = new RunnerCall(AcceptCleanups: true, AcceptPendingCleanup: true, Repositories: [.. repositories.Keys], Team: Team);
        if (_cleanupPending)
        {
            _cleanupPending = false;
            await RunCleanupsAsync(repositories, cleanup, token);
        }
        var reports = Probe?.Reports(clis);
        waitSeconds = HarnessProbe.PollSeconds(waitSeconds, clis, reports);
        using var wake = RegistryWatcher.Start(RegistryPath, waitSeconds, token);
        var owners = Team ? null : await OwnersAsync(repositories.Values, token);
        var call = cleanup with { ProtocolVersion = RunnerLimits.ProtocolVersion,
            CanPublish = true, AcceptDiscard = true, AcceptCleanStart = true, AcceptClone = Clones != null, AcceptOtherRepositories = true, ChecksIgnoreFiles = true, AcceptOptionalOutcomes = true, Clis = clis, WaitSeconds = waitSeconds, Capacity = MaxConcurrentSteps ?? 0,
            Measurements = clis.Distinct().Select(id => (id, support: Measurements(id)))
                .Where(m => m.support != null).ToDictionary(m => m.id, m => m.support!),
            Harnesses = reports,
            SkillScan = !Team && SkillScanner.Command(false) != null,
            SkillOpt = RunnerOptimization.Enabled, PollId = wake.Watching ? Guid.NewGuid() : null,
            Owners = owners, RecoveryKeyId = Team ? null : ReadRecoveryKey()?.Id };
        var take = PostAsync("take", call, token);
        // A checkout change can race the reply to an already persisted grant. Wake only the
        // server's idle wait. Even on old servers which ignore this hint we must read the reply.
        if (call.PollId != null && await Task.WhenAny(take, Task.Delay(Timeout.Infinite, wake.Token)) != take && !token.IsCancellationRequested)
            await WakeIdlePollAsync(call, token);
        using var taken = await take;
        return await HandleTakeResponseAsync(taken, repositories, cleanup, call, token);
    }

    private async Task WakeIdlePollAsync(RunnerCall call, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var response = await PostAsync("cleanup", new(PollId: call.PollId, Team: Team), limit.Token);
            response.EnsureSuccessStatusCode();
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            if (!token.IsCancellationRequested) log.CleanupPollFailed(error);
        }
    }

    private async Task<(StepAssignment? Assignment, bool RanCleanup)> HandleTakeResponseAsync(
        HttpResponseMessage taken, Dictionary<string, string> repositories, RunnerCall cleanup, RunnerCall call, CancellationToken token)
    {
        var hasCleanups = taken.Headers.Contains("X-Kugg-Cleanups");
        if (taken.StatusCode == HttpStatusCode.NoContent)
        {
            var hasIgnoreFiles = taken.Headers.Contains("X-Kugg-Ignore-Files");
            if (hasIgnoreFiles) await AnswerIgnoreFilesAsync(repositories, call, token);
            if (hasCleanups) await RunCleanupsAsync(repositories, cleanup, token);
            return (null, hasCleanups || hasIgnoreFiles);
        }
        if (!taken.IsSuccessStatusCode)
            throw new HttpRequestException($"{(int)taken.StatusCode}: {await taken.Content.ReadAsStringAsync(token)}");
        var assignment = await taken.Content.ReadFromJsonAsync<StepAssignment>(BoardJson.Options, token)
            ?? throw new JsonException("The server sent no assignment.");
        // Even a branch deletion can outlast this grant. Do it before the next
        // poll so the assigned step can start its heartbeat immediately.
        _cleanupPending = hasCleanups;
        return (assignment, false);
    }

    private async Task RunCleanupsAsync(Dictionary<string, string> repositories, RunnerCall call, CancellationToken token)
    {
        try
        {
            using var response = await PostAsync("cleanup", call, token);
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
            string? oldWork = null;
            // A merge on the host is only visible here after a fetch.
            if (cleanup.PendingAssignment == null) await branch.RefreshBaseAsync(checkout, cleanup.Base, token);
            if (cleanup.PendingAssignment is { } assignment)
            {
                await branch.RemoveAbandonedAsync(checkout, assignment, cleanup.Base, token);
            }
            else if (cleanup.RunnerId != null)
            {
                oldWork = await ReleaseHereAsync(git, checkout, cleanup, token);
                if (cleanup.ExpectedHead is { } head)
                    await branch.DeleteRemoteBranchAsync(checkout, cleanup.Branch, cleanup.Base, head, token);
            }
            else
            {
                var tree = await git.FindWorktreeForBranchAsync(checkout, cleanup.Branch, token);
                var local = await git.ReleaseAsync(checkout, tree, cleanup.Branch, cleanup.Base, token);
                var remote = cleanup.ExpectedHead is { } head
                    ? await branch.DeleteRemoteBranchAsync(checkout, cleanup.Branch, cleanup.Base, head, token) : null;
                log.CleanupCompleted(cleanup.CardId, cleanup.Branch, local, remote);
            }
            using var ack = await PostAsync("cleanup", new RunnerCall(CompletedCleanup: cleanup.Id) { OldWork = oldWork }, token);
            ack.EnsureSuccessStatusCode();
        }
        catch (Exception error) when (error is not OutOfMemoryException && !token.IsCancellationRequested)
        {
            log.CleanupFailed(cleanup.CardId, cleanup.Branch, error);
        }
    }

    // Every attempt this computer made. Work that exists only here is left for its owner to decide about.
    private async Task<string?> ReleaseHereAsync(GitCli git, string checkout, BranchCleanup cleanup, CancellationToken token)
    {
        if (!cleanup.Branch.StartsWith("workspace/", StringComparison.Ordinal) || cleanup.Branch == cleanup.Base)
            throw new InvalidDataException("Only a card's own branch can be cleaned up.");
        var listed = await git.RunAsync(checkout, $"for-each-ref --format=%(refname:short) refs/heads/{cleanup.Branch} refs/heads/{RunnerBranch.KeptBranch(cleanup.Branch, "*")}", token);
        if (!listed.Succeeded) throw new IOException(listed.Combined);
        List<string> left = [];
        foreach (var name in listed.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var tree = await git.FindWorktreeForBranchAsync(checkout, name, token);
            if (cleanup.ThrowAway) await git.ThrowAwayAsync(checkout, tree, name, token);
            else if (await git.OnlyHereAsync(checkout, tree, name, cleanup.Base, cleanup.PushedHead, token) is { } work)
            {
                // Everyone on the board can read this. The folder is for this computer's own log.
                left.Add($"{work} on branch {name}");
                if (tree != null) log.OldWorkKept(cleanup.CardId, name, tree);
            }
            else log.CleanupCompleted(cleanup.CardId, name, await git.ReleaseAsync(checkout, tree, name, cleanup.Base, token), null);
        }
        return left.Count == 0 ? null : string.Join(". ", left);
    }

    private async Task RunAsync(StepAssignment assignment, CancellationToken token)
    {
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var localStop = TrackLocalExecution?.Invoke(assignment, exited.Task) ?? default;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, localStop);
        using var activity = KuggTelemetry.StartRunnerStep(assignment);
        log.StepTaken(assignment.Card, assignment.Step, assignment.Attempt);
        RunnerCall report;
        Exception? failure = null;
        PlacedStep? placed = null;
        try
        {
            stop.Token.ThrowIfCancellationRequested();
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
            report = new(Error: error.Message, Files: TryCollectPartialFiles(placed, assignment),
                RequiresPublication: assignment.PreparedHead != null || placed?.MayHaveStaged == true);
        }
        finally { exited.TrySetResult(); }
        report = report with
        {
            Assignment = assignment.Assignment, LeaseId = assignment.LeaseId,
            State = report.State ?? (failure == null ? null : placed?.Store.Board.Find(assignment.Card)),
        };
        try
        {
            await FinishReportAsync(assignment, report, placed, activity, token);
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
        using var writer = placed.Assignment.UsesRepository ? LockWorktree(placed.Job) : null;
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
            // A heartbeat can fault while the cancellation is reaching the HTTP
            // handler. Never replace the result of the step with that late fault.
            try { await pulse; }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                log.PulseFailed(placed.Assignment.Card, error.Message);
            }
            try { File.Delete(authorizationPath); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                log.AuthorizationCleanupFailed(placed.Assignment.Card, error.GetType().Name);
            }
        }
    }

    // The server can revoke a grant before the previous process sees its next pulse.
    // A replacement may use another checkout, never this checkout while it is still busy.
    private static FileStream LockWorktree(Card job)
    {
        var path = StepRunner.Worktree(job);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try { return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException error)
        {
            throw new IOException("Cannot lock the worktree. Check the previous runner before resuming.", error);
        }
    }

    private sealed record PlacedStep(StepAssignment Assignment, BoardRuntime Store, BoardDefinition Definition, Card Job)
    {
        private readonly Dictionary<string, string> _before = Assignment.SharesCardStore ? [] : RunnerFileTransfer.Fingerprints(Store.JobDirectory(Job.Id));
        public bool TransferFailed { get; private set; }
        public bool MayHaveStaged { get; set; }
        public FinishedStep? Completed { get; set; }
        public string? SourceHead { get; set; }
        public bool DraftIsPushed { get; set; }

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
        async Task Authorize(CancellationToken ct)
        {
            using var response = await PostAsync("pulse", new(Assignment: assignment.Assignment, LeaseId: assignment.LeaseId), ct);
            if (response.StatusCode == HttpStatusCode.Conflict || await StopRequestedAsync(response, ct))
                throw new OperationCanceledException("The runner lost authorization for this Git operation.");
        }
        var branch = new RunnerBranch(new GitCli(processes), Authorize);
        var head = assignment.PreparedHead;
        var requiresPublication = assignment.PreparedPublication;
        if (head == null)
        {
            var report = placed.Completed?.Report ?? await ExecuteAsync(placed, branch, Authorize, token);
            // The runner needs a new lease before reusing a complete, unacknowledged result.
            if (!assignment.SharesCardStore)
            {
                placed.Completed = new(assignment, placed.Store, placed.Job, placed.SourceHead, report);
                RememberResult(placed.Completed);
            }
            requiresPublication = report.RequiresPublication;
            head = report.PublishedHead;
            // Pushed already, or kept here on purpose: there is no publication to prepare.
            if (head == null || assignment.KeepsLocalWork && !requiresPublication) return report;
            using var ready = await HandInAsync(assignment, report with { Assignment = assignment.Assignment, LeaseId = assignment.LeaseId }, token, "prepare");
            if (PermanentRejection(ready) is { } error) return new(Error: error);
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

    /// <summary>A pinned harness runs here when this runner has its CLI and the server's owner added it.</summary>
    private RunnerHarnesses HarnessesFor(StepAssignment assignment)
    {
        var clis = Clis ?? AgentCli.Supported;
        return new(Agents,
            tool => clis.Contains(tool, StringComparer.OrdinalIgnoreCase) && (assignment.Harnesses?.Contains(tool) ?? true),
            (tool, token) => Probe?.ModelsAsync(tool, token) ?? Task.FromResult<IReadOnlyList<string>?>(null), _agentSlots);
    }

    private async Task<RunnerCall> ExecuteAsync(PlacedStep placed, RunnerBranch branch, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        var (assignment, store, definition, job) = placed;
        var step = definition.Steps.TryGetValue(assignment.Step, out var found) ? found
            : throw new InvalidDataException($"Version {assignment.Version} has no step '{assignment.Step}'.");
        var cli = assignment.Cli ?? job.Tool ?? throw new InvalidDataException("The assignment has no runner tool.");
        if (!(Clis ?? AgentCli.Supported).Contains(cli, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("The assignment requires an unsupported runner tool.");
        IAgentRunner agent;
        RunnerHarnesses? harnesses = null;
        if (assignment.SkillScan)
        {
            if (Team || assignment.UsesRepository || assignment.Optimization != null || step.Agents.Count != 1 || step.Routes.Count != 1)
                throw new InvalidOperationException("Expected a standalone personal scan.");
            agent = new ScanRunner(cli, step.Routes.Single().Outcome);
        }
        else if (assignment.Optimization is { } optimization)
        {
            if (!RunnerOptimization.Enabled || assignment.UsesRepository || step.Agents.Count != 1 || step.Routes.Count != 1 ||
                RepoAddress.IsCheckoutPath(optimization.Repository) || !Repositories().TryGetValue(optimization.Repository, out var checkout) ||
                !string.Equals(WorkspaceRepo.At(checkout).Identity, optimization.Repository, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("SkillOpt is not enabled for this checkout on the runner.");
            agent = new OptimizationRunner(optimization, checkout, cli, step.Routes.Single().Outcome);
        }
        else (agent, harnesses) = (Agents(cli), HarnessesFor(assignment));
        Func<CancellationToken, Task>? push = null;
        var runner = new CardRunner(store, agent, processes, _ => { }, StepTimeout)
        {
            Harnesses = harnesses,
            ManagesPublication = true,
            AuthorizeAction = Team ? null : authorize,
            BeforeMember = (member, ct) => push != null && member.Pushes ? push(ct) : Task.CompletedTask,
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
        var published = job.PublishedHead;
        var start = await branch.PrepareAsync(store.Root, job, token, allowUnfinishedWork, job.DiscardUnfinishedWork, assignment.Recovery?.BaseHead, step.Publication);
        placed.SourceHead = start;
        if (job.PublishedHead != published)
        {
            placed.DraftIsPushed = true;
            job = await RecordPushAsync(placed, job, job.PublishedHead!, token);
        }
        if (start == null && job.OtherRepositories is { Count: > 0 })
            throw new InvalidOperationException("A job in several repositories needs an origin in each. Connect one, or start a job for this repository only.");
        var others = await PrepareOthersAsync(placed, job, authorize, allowUnfinishedWork, token);
        if (job.DiscardUnfinishedWork)
            job = await ConfirmDiscardAsync(placed, token);
        // With several repositories every push goes this way, also on a board where no step asks for it.
        if (start != null && assignment.KeepsLocalWork && (assignment.PushesLater || others.Count > 0))
        {
            using var turn = new SemaphoreSlim(1, 1);
            push = async ct =>
            {
                await turn.WaitAsync(ct);
                try
                {
                    job = await PushAsync(placed, branch, job, start, ct);
                    await PushOthersAsync(placed, others, job, ct);
                }
                finally { turn.Release(); }
            };
            return await RunKeepingLocalAsync();
        }
        async Task<RunnerCall> RunKeepingLocalAsync()
        {
            List<RepositoryHeads> heads = [];
            var (results, local) = await RunWithRecoveryAsync(placed, job, start, allowUnfinishedWork, async () =>
            {
                var done = await runner.RunTakenStepAsync(assignment.Board, definition, job, step, token);
                // What a sharing member committed belongs to what it shared, and a branch others already have is kept current.
                if (!assignment.PushesLater || step.Agents.Any(member => member.Pushes) || job.PublishedHead != null ||
                    job.OtherRepositories?.Any(other => other.PublishedHead != null) == true) await push!(token);
                heads = await HandOffOthersAsync(others, job, token);
                return (done, await branch.HandoffAsync(store.Root, job, start!, token));
            }, token);
            CardSummary.Update(store, store.Board.Find(job.Id) ?? job, local);
            return new(Results: [.. results.Select(r => new MemberResult(r.Id, r.Outcome, r.Text))],
                State: store.Board.Find(job.Id), Files: placed.ChangedFiles(), PublishedHead: job.PublishedHead, RequiresPublication: false)
                { LocalHead = local == job.PublishedHead ? null : local, OtherRepositories = heads.Count == 0 ? null : heads };
        }
        async Task<(List<MemberReport>, string?)> RunStep()
        {
            var results = await runner.RunTakenStepAsync(assignment.Board, definition, job, step, token);
            placed.MayHaveStaged = start != null;
            var published = start == null ? null : await branch.StageAsync(store.Root, job, start, assignment.Assignment, token);
            return (results, published);
        }
        var (reports, head) = await RunWithRecoveryAsync(placed, job, start, allowUnfinishedWork, RunStep, token);
        CardSummary.Update(store, store.Board.Find(job.Id) ?? job, head);
        return new(Results: [.. reports.Select(r => new MemberResult(r.Id, r.Outcome, r.Text))],
            State: store.Board.Find(job.Id), Files: placed.ChangedFiles(), PublishedHead: head, RequiresPublication: true);
    }

    // The server hears of the push at once: whoever continues the job after a stop starts from it.
    private async Task<Card> PushAsync(PlacedStep placed, RunnerBranch branch, Card job, string start, CancellationToken token)
    {
        var head = await branch.PushAsync(placed.Store.Root, job, start, token, next => AnnouncePushAsync(placed.Assignment, new(null, next), token));
        return head == null || head == job.PublishedHead ? job : await RecordPushAsync(placed, job, head, token);
    }

    // Origin changes before the server can hear of it. The server keeps the commit first, so that whoever
    // continues after a crash or a stop knows the branch's new tip as the job's own.
    private Task AnnouncePushAsync(StepAssignment assignment, PushIntent push, CancellationToken token) =>
        SendPushAsync(assignment, new RunnerCall(Assignment: assignment.Assignment, LeaseId: assignment.LeaseId) { Pushing = push },
            "The runner lost authorization for this Git operation.", token);

    // A server that is away for a moment must not cost the step: these pulses are sent again until the lease ends.
    private async Task SendPushAsync(StepAssignment assignment, RunnerCall call, string stopped, CancellationToken token)
    {
        using var response = await HandInAsync(assignment, call, token, "pulse");
        if (response.StatusCode == HttpStatusCode.Conflict || await StopRequestedAsync(response, token))
            throw new OperationCanceledException(stopped);
    }

    private async Task<Card> RecordPushAsync(PlacedStep placed, Card job, string head, CancellationToken token)
    {
        await SendPushAsync(placed.Assignment, new RunnerCall(Assignment: placed.Assignment.Assignment,
            LeaseId: placed.Assignment.LeaseId, PublishedHead: head), "The card stopped after its branch was pushed.", token);
        // Members that already hold the card read its published commit from it.
        job.PublishedHead = head;
        job.LocalWork = null;
        if (placed.Assignment.SharesCardStore) return job;
        await placed.Store.Board.UpdateJobAsync(job.Id, card => { card.PublishedHead = head; card.LocalWork = null; }, token);
        return job;
    }

    // Do not start new work while the server could still order another reset.
    private async Task<Card> ConfirmDiscardAsync(PlacedStep placed, CancellationToken token)
    {
        var (assignment, store, _, job) = placed;
        var call = new RunnerCall(Assignment: assignment.Assignment, LeaseId: assignment.LeaseId) { Discarded = true };
        using var response = await PostAsync("pulse", call, token);
        if (response.StatusCode == HttpStatusCode.Conflict)
            throw new OperationCanceledException("The lease ended while confirming the reset.");
        response.EnsureSuccessStatusCode();
        var answer = await response.Content.ReadFromJsonAsync<PulseAnswer>(BoardJson.Options, token);
        if (answer is not { Stop: false }) throw new OperationCanceledException("The card stopped while confirming the reset.");
        if (!answer.Discarded) throw new InvalidDataException("Update the server to confirm discarded work before retrying.");
        if (assignment.SharesCardStore)
            return store.Board.Find(job.Id) ?? throw new InvalidDataException("The card disappeared after the reset.");
        return await store.Board.UpdateJobAsync(job.Id, card =>
        {
            card.DiscardUnfinishedWork = false;
            card.Recovery = null;
            card.RecoveryStatus = null;
        }, token);
    }

    /// <summary>Send a pulse until the step ends. A lost lease or the owner's stop cancels the step.</summary>
    private async Task PulseAsync(StepAssignment assignment, BoardRuntime store, CancellationTokenSource stop)
    {
        DateTimeOffset? sent = null;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(PulseEvery, Clock, stop.Token);
                sent = await SendPulseAsync(assignment, store, stop, sent);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private async Task<DateTimeOffset?> SendPulseAsync(StepAssignment assignment, BoardRuntime store, CancellationTokenSource stop, DateTimeOffset? sent)
    {
        try
        {
            var state = assignment.SharesCardStore ? null : (await store.Board.ReadAsync(stop.Token)).Jobs.Find(card => card.Id == assignment.Card);
            using var answer = await PostAsync("pulse", new RunnerCall(Assignment: assignment.Assignment,
                LeaseId: assignment.LeaseId, State: state?.Updated == sent ? null : state), stop.Token);
            var lost = answer.StatusCode == HttpStatusCode.Conflict;
            if (!lost && !await StopRequestedAsync(answer, stop.Token))
            {
                stop.CancelAfter(TimeSpan.FromSeconds(assignment.LeaseSeconds));
                return state?.Updated;
            }
            if (lost) log.LeaseLost(assignment.Card, assignment.Step);
            else log.StoppedByOwner(assignment.Card);
            await stop.CancelAsync();
        }
        catch (Exception error) when (!stop.IsCancellationRequested && error is HttpRequestException or IOException or UnauthorizedAccessException or JsonException or OperationCanceledException)
        {
            log.PulseFailed(assignment.Card, error.Message);
        }
        return sent;
    }

    private static async Task<bool> StopRequestedAsync(HttpResponseMessage response, CancellationToken token)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PulseAnswer>(BoardJson.Options, token) is not { Stop: false };
    }

}
