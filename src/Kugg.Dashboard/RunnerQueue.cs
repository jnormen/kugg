using System.Diagnostics;
using System.Text.Json;
using Kugg.Boards;
using Microsoft.Extensions.Logging;

namespace Kugg.Dashboard;

/// <summary>A lease that is no longer the runner's: it ran out, or the work is finished or withdrawn.</summary>
internal sealed class LeaseLostException(string message) : Exception(message);

/// <summary>The steps that wait for a runner. The navigator puts a step here instead of running it
/// (<see cref="IStepExecutor"/>) and goes on when a runner reports it. A runner takes a whole step,
/// keeps its lease alive with a pulse and reports once; a lease that runs out puts the step back for
/// the next runner, and after <see cref="MaxAttempts"/> lost leases the step fails. Waiting work is
/// remembered on its card (<see cref="Card.Assignment"/>): a restarted server offers it again under the
/// same ID, and the runner that had it keeps its lease.</summary>
/// <param name="stopping">Cancelled when the server stops: a step that still waits then stays on its card.</param>
internal sealed partial class RunnerQueue(CancellationToken stopping = default, TimeProvider? clock = null, string? cleanupDirectory = null) : IStepExecutor
{

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly List<Waiting> _waiting = [];
    private readonly Dictionary<string, ReportReceipt> _reported = [];
    /// <summary>The steps whose card was stopped, and when: the runner that has one hears it in its next pulse.</summary>
    private readonly Dictionary<string, DateTimeOffset> _stopped = [];
    private readonly BranchCleanupStore _cleanups = new(cleanupDirectory ?? Path.Combine(KuggHome.Directory, "pending-cleanups"), clock ?? TimeProvider.System);
    /// <summary>Runners that have polled this server recently, keyed by their home/identity, for diagnostics.</summary>
    private readonly RunnerPresence _presence = new();
    private TaskCompletionSource _offered = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>True when no in-process runner serves this queue (only external runners hold checkouts).</summary>
    public bool ExternalRunnersOnly { get; init; }

    /// <summary>Where the queue says what its counters cannot: which step of which card lost its runner.</summary>
    internal ILogger? Logger { get; set; }

    /// <summary>How long a lease lasts without a pulse.</summary>
    internal TimeSpan Lease { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>How many runners may lose their lease on the same step before the step fails.</summary>
    internal const int MaxAttempts = 3;

    /// <summary>How often a request for work looks for a step whose lease ran out.</summary>
    private static readonly TimeSpan Recheck = TimeSpan.FromMilliseconds(250);

    internal const int MaxWaitSeconds = RunnerLimits.MaxWaitSeconds;

    private sealed class Waiting(StepWork work)
    {
        public StepWork Work => work;
        public string Id { get; init; } = Guid.NewGuid().ToString("N");
        public int Attempt { get; set; }
        public string? LeaseId { get; set; }
        public DateTimeOffset Expires { get; set; }
        public DateTimeOffset? CheckAfter { get; set; }
        /// <summary>Since when the step has been there for a runner to take.</summary>
        public DateTimeOffset Offered { get; set; }
        public RunnerPresence.SeenRunner? Runner { get; set; }
        /// <summary>True while the step counts as with a runner.</summary>
        public bool Leased { get; set; }
        public bool Stopped { get; set; }
        public bool Accepted { get; set; }
        public bool ApplyingFiles { get; set; }
        public string? RunnerId { get; set; }
        public string? RecoveryKeyId { get; set; }
        public string? RunnerName { get; set; }
        public DateTimeOffset? LastContact { get; set; }
        /// <summary>The span the step was put here in: the runner's spans join its trace.</summary>
        public string? TraceParent { get; init; }
        public TaskCompletionSource<List<MemberReport>> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public Task<List<MemberReport>> RunAsync(StepWork work, CancellationToken token) => EnqueueAsync(work, null, token);

    private async Task<List<MemberReport>> EnqueueAsync(StepWork work, RunnerTarget? target, CancellationToken token)
    {
        var now = _clock.GetUtcNow();
        var waiting = CreateWaiting(work, now, Activity.Current?.Id);
        if (target != null && work.Job.Assignment == null)
        {
            waiting.RunnerId = target.Id;
            waiting.RunnerName = target.Name;
        }
        lock (_gate)
        {
            if (work.Job.Assignment?.Id == waiting.Id && RestoreDelivery(waiting) is { } delivery)
                return Results(delivery);
            _waiting.Add(waiting);
            KuggTelemetry.StepsWaiting.Add(1, QueueTags(waiting));
            if (waiting.LeaseId != null) Hold(waiting);
            if (!waiting.ApplyingFiles)
                Remember(waiting, waiting.LeaseId != null ? null : $"Step '{work.Step.Name}' waits for a runner: " + RunnerMatching.WhichRunner(work.Job, work.Definition.Board.UsesRepository));
            Offered();
        }
        // The owner stopped the card, or the server stops: the runner that has the step hears it in its next pulse.
        using var stopped = token.Register(() =>
        {
            lock (_gate) waiting.Stopped = true;
            waiting.Done.TrySetCanceled(token);
        });
        try { return await waiting.Done.Task; }
        finally { Complete(waiting); }
    }

    private Waiting CreateWaiting(StepWork work, DateTimeOffset now, string? traceParent)
    {
        // The step this card waited with when the server stopped: the same work, and the runner that had it keeps its lease.
        if (work.Job.Assignment is { } before && before.Step == work.Step.Id && before.Visit == work.Job.Progress.Visit)
            return new(work) { Id = before.Id, Attempt = before.Attempt, LeaseId = before.LeaseId, Expires = before.Expires ?? now, Offered = now,
                RunnerId = before.RunnerId, RecoveryKeyId = before.RecoveryKeyId, RunnerName = before.RunnerName, LastContact = before.LastContact,
                CheckAfter = before.CheckAfter, TraceParent = traceParent };
        return new(work) { Offered = now, TraceParent = traceParent };
    }

    private void Complete(Waiting waiting)
    {
        lock (_gate)
        {
            if (waiting.Stopped) _stopped[waiting.Id] = _clock.GetUtcNow();
            _waiting.Remove(waiting);
            KuggTelemetry.StepsWaiting.Add(-1, QueueTags(waiting));
            Release(waiting);
            Forget();
            // A server that stops leaves the step on its card, for the server that starts next.
            // Accepted results remain recoverable until the navigator saves its route.
            if (!stopping.IsCancellationRequested && !waiting.Accepted)
            {
                waiting.Work.Store.Board.UpdateJob(waiting.Work.Job.Id, job => job.Assignment = null);
                RemoveDeliveryFiles(waiting);
            }
        }
    }

    public void RequestCleanup(BranchCleanup cleanup)
    {
        lock (_gate)
        {
            if (_cleanups.Add(cleanup)) Offered();
        }
    }

    public bool HasCleanupFor(RunnerCall runner)
    {
        lock (_gate) return _cleanups.HasAnyFor(runner);
    }

    public List<BranchCleanup> TakeCleanups(RunnerCall runner)
    {
        lock (_gate) return _cleanups.TakeFor(runner);
    }

    public void CompleteCleanup(Guid id, CheckoutResult? result = null)
    {
        BranchCleanup? item;
        lock (_gate) item = _cleanups.Complete(id, result);
        if (item?.CardDirectory is not { } folder || result == null) return;
        var board = new BoardStore(folder);
        if (board.Find(item.CardId) is { Ended: not null } job && job.Repo == item.Repository
            && job.Branch == item.Branch && job.StartedBy == item.SyncOwner)
            board.UpdateJob(item.CardId, card => card.Log(result.Value.Message()));
    }

    /// <summary>The next step this runner can run, with a lease on it, or null when none came within
    /// <paramref name="wait"/>.</summary>
    public async Task<StepAssignment?> TakeAsync(RunnerCall runner, TimeSpan wait, CancellationToken token)
    {
        _vault.Prune(_clock.GetUtcNow());
        var seen = NoteRunnerEnter(runner);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(wait < TimeSpan.Zero ? TimeSpan.Zero : wait);
            while (true)
            {
                Task offered;
                lock (_gate)
                {
                    seen.LastSeen = _clock.GetUtcNow();
                    if (Next(runner, seen) is { } assignment) return assignment;
                    if (runner.AcceptCleanups && _cleanups.HasAnyFor(runner))
                        return null;
                    offered = _offered.Task;
                }
                token.ThrowIfCancellationRequested();
                if (limit.IsCancellationRequested) return null;
                // A lease that runs out offers its step again without anything being added: look again in a while.
                await Task.WhenAny(offered, Task.Delay(Recheck, _clock, limit.Token));
            }
        }
        finally { NoteRunnerLeave(seen); }
    }

    private RunnerPresence.SeenRunner NoteRunnerEnter(RunnerCall runner)
    {
        lock (_gate)
        {
            var seen = _presence.Enter(runner, _clock.GetUtcNow());
            // A lease survives a restart. Reattach its live presence for counts and pulses only.
            var id = Target(seen.Key).Id;
            foreach (var item in _waiting)
                if (item.Leased && item.Runner == null && item.RunnerId == id)
                    item.Runner = seen;
            return seen;
        }
    }

    private void NoteRunnerLeave(RunnerPresence.SeenRunner seen)
    {
        lock (_gate) RunnerPresence.Leave(seen, _clock.GetUtcNow());
    }

    /// <summary>Connected/recent runners and currently queued or leased steps, for MCP and diagnostics.</summary>
    internal RunnerQueueSnapshot Snapshot()
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var (runnerInfos, onlineCalls) = _presence.Snapshot(now);
            var queued = _waiting
                .Where(item => !item.Stopped && !item.Done.Task.IsCompleted)
                .Select(item => BuildQueuedStepInfo(item, now, onlineCalls))
                .ToList();
            return new(ExternalRunnersOnly, runnerInfos, queued, _cleanups.Count);
        }
    }

    private static QueuedStepInfo BuildQueuedStepInfo(Waiting waiting, DateTimeOffset now, List<RunnerCall> onlineCalls)
    {
        var job = waiting.Work.Store.Board.Find(waiting.Work.Job.Id) ?? waiting.Work.Job;
        var usesRepo = waiting.Work.Definition.Board.UsesRepository;
        var leased = waiting.Leased && waiting.LeaseId != null && waiting.Expires > now;
        var matching = onlineCalls.Count(call => CanRunAssignment(call, waiting));
        return new(
            waiting.Id, job.Progress.Board, job.Id, waiting.Work.Step.Id, waiting.Work.Step.Name,
            leased, waiting.Attempt, RunnerMatching.WhichRunner(job, usesRepo), waiting.Offered,
            leased ? waiting.Expires : null, matching);
    }

    /// <summary>Keep the lease for another <see cref="Lease"/>, and hear whether the card was stopped.</summary>
    /// <remarks>The dashboard shows the latest accepted <paramref name="state"/> while the step runs.</remarks>
    public PulseAnswer Pulse(string assignment, string leaseId, Card? state = null, string? home = null)
    {
        lock (_gate)
        {
            if (_stopped.ContainsKey(assignment)) return new(true);
            var waiting = Held(assignment, leaseId);
            var now = _clock.GetUtcNow();
            var expires = now + Lease;
            waiting.Work.Store.Board.UpdateJob(waiting.Work.Job.Id, job =>
            {
                var grant = CurrentGrant(waiting, job);
                if (state != null && !Shares(home)) RunnerStepFiles.MergeState(job, state);
                job.Assignment = grant with { Expires = expires, LastContact = now };
            });
            // A rejected pulse must not extend the in-memory lease either.
            waiting.Expires = expires;
            waiting.LastContact = now;
            if (waiting.Runner is { } seen) seen.LastSeen = now;
            return new(false);
        }
    }

    private static StepLease CurrentGrant(Waiting waiting, Card job)
    {
        if (job.Assignment is not { } grant || grant.Id != waiting.Id || grant.LeaseId != waiting.LeaseId ||
            grant.Step != waiting.Work.Step.Id || grant.Visit != waiting.Work.Job.Progress.Visit)
            throw new LeaseLostException("The assignment changed before this update.");
        return grant;
    }

    private static RunnerCall ConfirmedReport(Waiting waiting, RunnerCall report)
    {
        if (report.Error != null) return report;
        var path = RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id);
        if (!File.Exists(path))
        {
            if (report.PublishedHead != null) throw new InvalidDataException("Prepare the publication before confirming it.");
            return report;
        }
        var saved = RunnerStepFiles.ReadPrepared(path);
        if (report.PublishedHead != saved.PublishedHead) throw new InvalidDataException("Confirm the prepared commit.");
        if ((report.Results is { Count: > 0 } || report.Files != null || report.State != null) && ReportDigest(report) != ReportDigest(saved))
            throw new InvalidDataException("The confirmation must not change the prepared report.");
        return saved;
    }

    private static void ValidateReport(Waiting waiting, RunnerCall report)
    {
        if (report.Error != null) return;
        if (RequiresPublishedHead(waiting, report))
            throw new InvalidDataException("A published card requires a commit in its report.");
        if (report.PublishedHead is { } head && !RunnerMatching.IsValidCommitId(head))
            throw new InvalidDataException("Invalid commit ID.");
        var results = report.Results ?? [];
        var step = waiting.Work.Step;
        var missing = step.Agents.Select(member => member.Id).ToHashSet(StringComparer.Ordinal);
        foreach (MemberResult? result in results)
        {
            if (result == null || !missing.Remove(result.Member))
                throw new InvalidDataException("A report must name each assigned member at most once.");
            if (string.IsNullOrWhiteSpace(result.Outcome) || StepRunner.Chosen(step, result.Outcome) != result.Outcome)
                throw new InvalidDataException($"Invalid outcome for member '{result.Member}'.");
            if (string.IsNullOrWhiteSpace(result.Report))
                throw new InvalidDataException($"Missing report for member '{result.Member}'.");
        }
        // A sequential step stops at an implicit ASK. Every other delivery must be complete.
        var paused = step.Execution != "parallel" && !Workflow.DeclaresAsk(step) &&
            results.LastOrDefault()?.Outcome == BoardDefinition.Ask &&
            results.Select(r => r.Member).SequenceEqual(step.Agents.Take(results.Count).Select(m => m.Id));
        if (missing.Count > 0 && !paused)
            throw new InvalidDataException($"The report lacks {string.Join(", ", missing)}.");
    }

    private static bool RequiresPublishedHead(Waiting waiting, RunnerCall report) =>
        waiting.Work.Definition.Board.UsesRepository
        && report.PublishedHead == null
        && waiting.Work.Store.Board.Find(waiting.Work.Job.Id)?.PublishedHead != null;

    public void Prepare(string assignment, string lease, RunnerCall report)
    {
        lock (_gate)
        {
            var waiting = Held(assignment, lease);
            ValidateReport(waiting, report);
            // The runner may publish as soon as we acknowledge preparation.
            var job = waiting.Work.Store.Board.Find(waiting.Work.Job.Id)
                ?? throw new LeaseLostException("The assigned card was removed.");
            CurrentGrant(waiting, job);
            if (!Shares(report.Home))
            {
                if (report.State != null) RunnerStepFiles.ValidateState(job, report.State);
                RunnerStepFiles.ValidateFiles(waiting.Work, report.Files);
            }
            var path = RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id);
            if (File.Exists(path))
            {
                if (ReportDigest(RunnerStepFiles.ReadPrepared(path)) != ReportDigest(report))
                    throw new InvalidDataException("A different report is already prepared.");
                return;
            }
            using (var stream = File.Create(path + ".tmp"))
                JsonSerializer.Serialize(stream, report, BoardJson.Options);
            File.Move(path + ".tmp", path);
        }
    }

    private static readonly string OwnHome = RunnerLimits.HomeOf(KuggHome.Directory);

    private static bool Shares(string? home) => home == OwnHome;

    /// <summary>Write on the card which work waits and who has it.</summary>
    /// <remarks>Record <paramref name="says"/> in the card history when the assignment changes.</remarks>
    private static void Remember(Waiting waiting, string? says) =>
        waiting.Work.Store.Board.UpdateJob(waiting.Work.Job.Id, job =>
        {
            if (job.Assignment?.LeaseId is { } previous && previous != waiting.LeaseId)
                job.StopAttempts();
            job.Progress.NotBefore = null;
            job.Assignment = new(waiting.Id, waiting.Work.Step.Id, waiting.Work.Job.Progress.Visit, waiting.Attempt, waiting.LeaseId)
            {
                CheckAfter = waiting.CheckAfter, Expires = waiting.Expires, RunnerId = waiting.RunnerId, RecoveryKeyId = waiting.RecoveryKeyId,
                RecoverySequence = job.Assignment?.LeaseId == waiting.LeaseId ? job.Assignment?.RecoverySequence ?? 0 : 0,
                RunnerName = waiting.RunnerName, LastContact = waiting.LastContact,
            };
            if (says != null) job.Log(says);
        });

    /// <summary>The step that waits longest among those this runner can run and nobody holds.</summary>
    private StepAssignment? Next(RunnerCall runner, RunnerPresence.SeenRunner seen)
    {
        var now = _clock.GetUtcNow();
        foreach (var waiting in _waiting.ToList())
        {
            if (TryClaim(runner, seen, waiting, now) is { } assignment)
                return assignment;
        }
        return null;
    }

    private StepAssignment? TryClaim(RunnerCall runner, RunnerPresence.SeenRunner seen, Waiting waiting, DateTimeOffset now)
    {
        if (!IsOfferable(waiting, now)) return null;
        if (waiting.ApplyingFiles)
        {
            // A failed disk must not block unrelated cards from being taken.
            try
            {
                if (TryResumeFiles(waiting) is { } pending) FinishDelivery(waiting, pending);
            }
            catch (Exception error) when (error is InvalidDataException or JsonException or LeaseLostException)
            {
                waiting.Done.TrySetException(error);
            }
            return null;
        }
        if (waiting.Leased) Lost(waiting);
        if (!CanRunAssignment(runner, waiting)) return null;
        if (waiting.Attempt >= MaxAttempts)
        {
            Abandon(waiting);
            return null;
        }
        var job = waiting.Work.Store.Board.Find(waiting.Work.Job.Id) ?? waiting.Work.Job;
        var prepared = File.Exists(RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id));
        RecoveryPacket? recovery = null;
        waiting.RecoveryKeyId = RecoveryKeyFor(waiting, runner);
        if (!prepared && job.DiscardUnfinishedWork) ClearRecovery(waiting.Work);
        else if (!prepared && job.Recovery is { } point)
        {
            try
            {
                if (waiting.RecoveryKeyId != point.KeyId || point.Step != waiting.Work.Step.Id || point.Board != job.Progress.Board)
                    throw new InvalidDataException("This recovery point belongs to a different step.");
                recovery = _vault.Read(point, now);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                waiting.Done.TrySetException(ex);
                return null;
            }
        }
        var current = Target(runner);
        waiting.RunnerId = current.Id;
        waiting.RunnerName = current.Name;
        waiting.LastContact = now;
        waiting.Runner = seen;
        return Grant(waiting, now, runner.Home, recovery);
    }

    private static bool IsOfferable(Waiting waiting, DateTimeOffset now) =>
        !waiting.Stopped && !waiting.Done.Task.IsCompleted
        && !(waiting.CheckAfter > now)
        && (waiting.ApplyingFiles || waiting.LeaseId == null || waiting.Expires <= now);

    private static bool CanRunAssignment(RunnerCall runner, Waiting waiting)
    {
        var job = waiting.Work.Store.Board.Find(waiting.Work.Job.Id) ?? waiting.Work.Job;
        var usesRepository = waiting.Work.Definition.Board.UsesRepository;
        if (!RunnerMatching.MayTake(runner, job, usesRepository)) return false;
        if (waiting.Attempt == 0 && waiting.RunnerId is { } id && (!CanTarget(runner, job, usesRepository) || Target(runner).Id != id)) return false;
        if (!CanRecover(job, runner) && !File.Exists(RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id))) return false;
        if (!usesRepository || runner.CanPublish) return true;
        return job.PublishedHead == null && !File.Exists(RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id));
    }

    private void Abandon(Waiting waiting)
    {
        var step = waiting.Work.Step;
        KuggTelemetry.StepsAbandoned.Add(1, QueueTags(waiting));
        Logger?.StepAbandoned(step.Id, waiting.Work.Job.Id, MaxAttempts);
        waiting.Done.TrySetException(new InvalidOperationException(
            $"{MaxAttempts} runners in a row took step '{step.Name}' and stopped answering before they reported it. Check the runner, then resume the card."));
    }

    private StepAssignment Grant(Waiting waiting, DateTimeOffset now, string? runnerHome, RecoveryPacket? recovery)
    {
        waiting.Attempt++;
        waiting.LeaseId = Guid.NewGuid().ToString("N");
        waiting.Expires = now + Lease;
        Hold(waiting);
        KuggTelemetry.StepWait.Record((now - waiting.Offered).TotalSeconds, QueueTags(waiting));
        Remember(waiting, $"A runner took step '{waiting.Work.Step.Name}'" + (waiting.Attempt > 1 ? $" (attempt {waiting.Attempt}: the runner before it stopped answering)" : ""));
        var job = waiting.Work.Store.Board.Find(waiting.Work.Job.Id) ?? waiting.Work.Job;
        if (job.DiscardUnfinishedWork && !Shares(runnerHome))
            waiting.Work.Store.Board.UpdateJob(job.Id, j => j.DiscardUnfinishedWork = false);
        var board = job.Progress.Board;
        var version = job.BoardVersions[board];
        var workspace = WorkspaceRepos.WorkspaceOf(waiting.Work.Store.Home)
            ?? throw new InvalidOperationException($"{waiting.Work.Store.Home} is in no workspace.");
        var preparedPath = RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id);
        var prepared = File.Exists(preparedPath) ? RunnerStepFiles.ReadPrepared(preparedPath) : null;
        return new(waiting.Id, workspace.Id, workspace.Name, board, waiting.Work.HomeBoard, version, job.Id, waiting.Work.Step.Id, job.Progress.Visit,
            [.. waiting.Work.Step.Agents.Select(member => member.Id)], waiting.Attempt, waiting.LeaseId, (int)Lease.TotalSeconds, job.Tool, job.Repo)
        {
            UsesRepository = waiting.Work.Definition.Board.UsesRepository,
            SharesCardStore = Shares(runnerHome),
            RecoveryEnabled = waiting.RecoveryKeyId != null && prepared == null,
            Recovery = recovery,
            PreparedMerge = prepared?.State?.MergeCommit != null,
            PreparedPublication = prepared == null || prepared.RequiresPublication,
            PreparedHead = prepared?.PublishedHead,
            State = job, Files = Shares(runnerHome) ? [] : RunnerStepFiles.Bundle(waiting.Work, version), TraceParent = waiting.TraceParent,
        };
    }

    private Waiting Held(string assignment, string leaseId, bool reporting = false)
    {
        var waiting = _waiting.FirstOrDefault(w => w.Id == assignment);
        if (waiting == null || waiting.Done.Task.IsCompleted)
            throw new LeaseLostException("This step no longer waits for a report: it was reported, or its card was stopped. Stop the work and ask for work again.");
        if (waiting.ApplyingFiles && !reporting)
            throw new LeaseLostException("The server is already applying this report.");
        if (waiting.Stopped || waiting.LeaseId != leaseId || waiting.Expires <= _clock.GetUtcNow())
            throw new LeaseLostException("The lease on this step was lost: no pulse came in time, and the step was offered again. Stop the work and ask for work again.");
        return waiting;
    }

    private static void Hold(Waiting waiting)
    {
        if (waiting.Leased) return;
        waiting.Leased = true;
        KuggTelemetry.StepsLeased.Add(1, QueueTags(waiting));
    }

    private static void Release(Waiting waiting)
    {
        if (!waiting.Leased) return;
        waiting.Leased = false;
        KuggTelemetry.StepsLeased.Add(-1, QueueTags(waiting));
    }

    /// <summary>The runner that had the step sent no pulse in time: the step is there to take again.</summary>
    private void Lost(Waiting waiting)
    {
        Release(waiting);
        waiting.Offered = waiting.Expires;
        KuggTelemetry.LeasesLost.Add(1, QueueTags(waiting));
        Logger?.LeaseLost(waiting.Work.Step.Id, waiting.Work.Job.Id, waiting.Attempt);
    }

    /// <summary>Drop what was kept for the runners of steps that ended long ago: a runner asks about
    /// a step only while it believes it has the lease, and for a while after.</summary>
    private void Forget()
    {
        var now = _clock.GetUtcNow();
        var before = now - Lease - Lease;
        foreach (var id in _reported.Where(entry => entry.Value.Until <= now).Select(entry => entry.Key).ToList()) _reported.Remove(id);
        foreach (var id in _stopped.Where(entry => entry.Value < before).Select(entry => entry.Key).ToList()) _stopped.Remove(id);
    }

    /// <summary>How many ended steps the queue still remembers for their runners.</summary>
    internal int Remembered { get { lock (_gate) return _reported.Count + _stopped.Count; } }

    private void Offered()
    {
        var offered = _offered;
        _offered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        offered.TrySetResult();
    }
}
