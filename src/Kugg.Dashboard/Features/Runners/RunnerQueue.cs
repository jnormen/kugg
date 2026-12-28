using System.Diagnostics;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.CardExecution;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Observability;
using Kugg.Infrastructure.Storage;
using Microsoft.Extensions.Logging;
using Kugg.Dashboard.Infrastructure.Hosting;

namespace Kugg.Dashboard.Features.Runners;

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
    private readonly Dictionary<(string? Home, Guid? Id), TaskCompletionSource> _idlePolls = [];

    private readonly Dictionary<string, ReportReceipt> _reported = [];
    /// <summary>The steps whose card was stopped, and when: the runner that has one hears it in its next pulse.</summary>
    private readonly Dictionary<string, DateTimeOffset> _stopped = [];
    private readonly Lock _cleanupGate = new();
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

    /// <summary>The harnesses the owner added in Harnesses.</summary>
    internal Func<IReadOnlyList<string>> AddedHarnesses { get; init; } = () => AgentCli.Supported;

    /// <summary>How many runners may lose their lease on the same step before the step fails.</summary>
    internal const int MaxAttempts = 3;

    /// <summary>How often a request for work looks for a step whose lease ran out.</summary>
    private static readonly TimeSpan Recheck = TimeSpan.FromMilliseconds(250);

    internal const int MaxWaitSeconds = RunnerLimits.MaxWaitSeconds;

    private sealed class Waiting(StepWork work)
    {
        public StepWork Work => work;
        public ExclusiveTarget? Target { get; private set; } =
            work.Step.ExclusiveTarget && work.UsesRepository ? TargetOf(work.Job) : null;
        // Only a committed card can narrow a repository reservation.
        public void ObserveBase(Card saved)
        {
            Target = Target?.Narrow(TargetOf(saved));
        }
        public AgentDispatch? Agent { get; set; }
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

        public bool VisibleTo(IReadOnlySet<string>? scope, string? workspace = null)
        {
            if (Stopped || Done.Task.IsCompleted) return false;
            var id = Work.Store.WorkspaceId;
            if (workspace != null && id != workspace) return false;
            return scope == null || id != null && scope.Contains(id);
        }

        public bool HasLease(DateTimeOffset now) => Leased && LeaseId != null && Expires > now;

        public CancellationToken StopToken { get; set; }
        public Task LocalExit { get; set; } = Task.CompletedTask;
        public LeaseWrite? Write { get; set; }
        public bool Accepted { get; set; }
        public bool ApplyingFiles { get; set; }
        public Card? MatchHint { get; set; }
        public string? RunnerId { get; set; }
        public string? RecoveryKeyId { get; set; }
        public string? RunnerName { get; set; }
        public DateTimeOffset? LastContact { get; set; }
        /// <summary>The span the step was put here in: the runner's spans join its trace.</summary>
        public string? TraceParent { get; init; }
        public TaskCompletionSource<List<MemberReport>> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public Task<List<MemberReport>> RunAsync(StepWork work, CancellationToken token) => EnqueueAsync(work, null, token);

    // Compete with a runner take under the very same queue lock. Never withdraw a later visit.
    internal bool TryWithdraw(string assignment)
    {
        lock (_gate)
        {
            var item = _waiting.Find(candidate => candidate.Id == assignment);
            if (item == null || item.LeaseId != null || item.Write != null || item.ApplyingFiles ||
                item.Stopped || item.Done.Task.IsCompleted) return false;
            item.Stopped = true;
            return item.Done.TrySetCanceled();
        }
    }

    private DateTimeOffset _drainingUntil;
    internal bool TryDrain()
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (_restoring.Count > 0 || _waiting.Any(w => w.HasLease(now) || w.Write != null || w.ApplyingFiles)) return false;
            // A management client can disappear before replacing the container.
            _drainingUntil = now.AddMinutes(2);
            return true;
        }
    }

    internal bool HasActiveLease(StepWork work)
    {
        lock (_gate)
            return _waiting.Any(item => ReferenceEquals(item.Work, work) && !item.Stopped && item.HasLease(_clock.GetUtcNow()));
    }

    internal Task<List<MemberReport>> RunAgentAsync(StepWork work, AgentDispatch agent, CancellationToken token) =>
        EnqueueAsync(work, null, token, agent);

    private async Task<List<MemberReport>> EnqueueAsync(StepWork work, RunnerTarget? target, CancellationToken token, AgentDispatch? agent = null)
    {
        var now = _clock.GetUtcNow();
        var waiting = CreateWaiting(work, now, Activity.Current?.Id);
        waiting.Agent = agent;
        waiting.StopToken = token;
        if (target != null && work.Job.Assignment == null)
        {
            waiting.RunnerId = target.Id;
            waiting.RunnerName = target.Name;
        }
        // The navigator still owns this card exclusively. Publish it only after recovery.
        if (work.Job.Assignment?.Id == waiting.Id && RestoreDelivery(waiting) is { } delivery)
        {
            lock (_gate)
            {
                _recoveringTargets.Remove(waiting.Id);
                if (delivery.Error == null && waiting.Target is { } held && work.Turn is { } turn)
                    HoldForRouting(held, turn);
                EndRestore(waiting.Id);
            }
            return Results(delivery);
        }
        if (!waiting.ApplyingFiles)
            waiting.MatchHint = await RememberAsync(waiting, waiting.LeaseId != null ? null : $"Step '{work.Step.Name}' waits for a runner: " + WhichRunner(work, work.Job));
        lock (_gate)
        {
            _recoveringTargets.Remove(waiting.Id);
            EndRestore(waiting.Id);
            _stopped.Remove(waiting.Id);
            // Return to the front of this target's queue. An unavailable runner must
            // still leave the target free for other eligible work.
            var before = work.Turn?.Release != null && waiting.Target is { } next
                ? _waiting.FindIndex(item => next.Conflicts(item.Target)) : -1;
            work.Turn?.Dispose();
            if (before < 0) _waiting.Add(waiting);
            else _waiting.Insert(before, waiting);
            KuggTelemetry.StepsWaiting.Add(1, QueueTags(waiting));
            if (waiting.LeaseId != null) Hold(waiting);
            Offered();
        }
        // The owner stopped the card, or the server stops: the runner that has the step hears it in its next pulse.
        using var stopped = token.Register(() =>
        {
            lock (_gate)
            {
                waiting.Stopped = true;
                if (waiting.Write == null) waiting.Done.TrySetCanceled(token);
            }
        });
        try { return await waiting.Done.Task; }
        finally { await CompleteAsync(waiting); }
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

    internal CancellationToken TrackLocalExecution(StepAssignment step, Task exited)
    {
        lock (_gate)
        {
            var waiting = _waiting.Find(item => item.Id == step.Assignment && item.LeaseId == step.LeaseId);
            if (waiting == null || !waiting.HasLease(_clock.GetUtcNow())) return new(canceled: true);
            waiting.LocalExit = exited;
            return waiting.StopToken;
        }
    }

    private async ValueTask CompleteAsync(Waiting waiting)
    {
        Task exited;
        lock (_gate) exited = waiting.LocalExit;
        await exited;
        lock (_gate)
        {
            if (waiting.Stopped) _stopped[waiting.Id] = _clock.GetUtcNow();
            _waiting.Remove(waiting);
            if (waiting.Target is { } target && waiting.Done.Task.IsCompletedSuccessfully && waiting.Work.Turn is { } turn)
                HoldForRouting(target, turn);
            else if (waiting.Target != null) Offered();
            KuggTelemetry.StepsWaiting.Add(-1, QueueTags(waiting));
            Release(waiting);
            Forget();
        }
        // A server that stops leaves the step on its card, for the server that starts next.
        // Accepted results remain recoverable until the navigator saves its route.
        if (stopping.IsCancellationRequested || waiting.Accepted) return;
        var saved = await waiting.Work.Store.Board.UpdateJobAsync(waiting.Work.Job.Id, job =>
        {
            if (!MatchesGrant(waiting, job)) return;
            // The push may already have succeeded. Revoke the writer but keep the exact
            // assignment so its replacement can confirm the saved report without rerunning.
            job.Assignment = waiting.Stopped ? CardStore.StoppedAssignment(waiting.Work.Store, job.Assignment) : null;
            if (waiting.Stopped) job.OwnerStopped = true;
        }, CancellationToken.None);
        // A replacement may still need the same assignment's prepared publication.
        if (saved.Assignment?.Id != waiting.Id) RemoveDeliveryFiles(waiting, saved, abandoned: true);
    }

    internal void WakeIdlePoll(RunnerCall runner)
    {
        lock (_gate)
            if (_idlePolls.TryGetValue((runner.Home, runner.PollId), out var wake)) wake.TrySetResult();
    }

    internal IgnoreFileDesk IgnoreFiles { get; } = new();

    internal Task<IgnoreFileReply> AskIgnoreFileAsync(IgnoreFileRequest request, string workspace, string? person, CancellationToken token)
    {
        List<RunnerCall> online;
        lock (_gate) online = _presence.Snapshot(_clock.GetUtcNow()).OnlineCalls;
        return IgnoreFiles.AskAsync(request, workspace, person, online, () => { lock (_gate) Offered(); }, token);
    }

    public void RequestCleanup(BranchCleanup cleanup)
    {
        lock (_cleanupGate)
            if (!_cleanups.Add(cleanup)) return;
        lock (_gate) Offered();
    }

    public bool HasCleanupFor(RunnerCall runner)
    {
        lock (_cleanupGate) return _cleanups.HasAnyFor(runner);
    }

    public List<BranchCleanup> TakeCleanups(RunnerCall runner)
    {
        lock (_cleanupGate) return _cleanups.TakeFor(runner);
    }

    public async ValueTask CompleteCleanupAsync(Guid id, string? home = null, string? oldWork = null)
    {
        BranchCleanup? item;
        lock (_cleanupGate) item = _cleanups.Complete(id, home);
        if (item is { RunnerId: { } computer, CardDirectory: { } directory })
            await RecordCleanupAsync(directory, item, computer, oldWork);
    }

    private static async Task RecordCleanupAsync(string directory, BranchCleanup item, string computer, string? oldWork)
    {
        if (oldWork == null && !item.ThrowAway) return;
        await new BoardStore(directory).UpdateAsync(state =>
        {
            if (state.Jobs.Find(card => card.Id == item.CardId && card.Ended != null) is not { } job) return;
            var place = new[] { job.WorkPlace }.Concat(job.LeftBehind ?? []).FirstOrDefault(place => place?.RunnerId == computer);
            var name = place?.RunnerName ?? "the computer";
            if (oldWork == null) job.Log($"Old work on {name} was thrown away");
            else
            {
                (job.OldWork ??= []).RemoveAll(old => old.RunnerId == computer && old.Repository == item.Repository);
                job.OldWork.Add(new(computer, name, place?.Owner, item.Repository, oldWork));
                job.Log($"Old work was left on {name}: {oldWork}");
            }
            job.Updated = DateTimeOffset.Now;
        }, CancellationToken.None);
    }

    /// <summary>The next step this runner can run, with a lease on it, or null when none came within
    /// <paramref name="wait"/>.</summary>
    public async Task<StepAssignment?> TakeAsync(RunnerCall runner, TimeSpan wait, CancellationToken token)
    {
        _vault.Prune(_clock.GetUtcNow());
        var seen = NoteRunnerEnter(runner);
        var key = (runner.Home, runner.PollId);
        var wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registered = false;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(wait < TimeSpan.Zero ? TimeSpan.Zero : wait);
            while (true)
            {
                Task offered;
                LeaseWrite? reservation;
                lock (_gate)
                {
                    if (wake.Task.IsCompleted) return null;
                    if (!registered && runner.PollId != null) registered = _idlePolls.TryAdd(key, wake);
                    seen.LastSeen = _clock.GetUtcNow();
                    reservation = Reserve(runner);
                    offered = _offered.Task;
                }
                if (reservation == null && (runner.AcceptCleanups && HasCleanupFor(runner) || IgnoreFiles.HasFor(runner)))
                    return null;
                if (reservation != null)
                {
                    using (reservation)
                    {
                        var candidate = reservation.Item;
                        if (candidate.ApplyingFiles) ResumePending(candidate);
                        else if (await TryClaimAsync(runner, seen, candidate, token) is { } assignment) return assignment;
                    }
                    continue;
                }
                token.ThrowIfCancellationRequested();
                if (limit.IsCancellationRequested) return null;
                // A lease that runs out offers its step again without anything being added: look again in a while.
                await Task.WhenAny(offered, wake.Task, Task.Delay(Recheck, _clock, limit.Token));
            }
        }
        finally
        {
            if (registered) lock (_gate) _idlePolls.Remove(key);
            NoteRunnerLeave(seen);
        }
    }

    private RunnerPresence.SeenRunner NoteRunnerEnter(RunnerCall runner)
    {
        lock (_gate)
        {
            var seen = _presence.Enter(runner, _clock.GetUtcNow());
            // A lease survives a restart. Reattach its live presence for counts and pulses only.
            var id = Target(seen.Key).Id;
            foreach (var item in _waiting)
                if (item.Leased && item.Runner == null && item.RunnerId == id && item.Work.Job.TeamRuns == runner.Team)
                    item.Runner = seen;
            return seen;
        }
    }

    private void NoteRunnerLeave(RunnerPresence.SeenRunner seen)
    {
        lock (_gate) RunnerPresence.Leave(seen, _clock.GetUtcNow());
    }

    /// <summary>Connected/recent runners and currently queued or leased steps, for MCP and diagnostics.</summary>
    internal RunnerQueueSnapshot Snapshot(IReadOnlySet<string>? scope = null)
    {
        int cleanups;
        lock (_cleanupGate) cleanups = _cleanups.CountFor(scope);
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var (runnerInfos, onlineCalls) = _presence.Snapshot(now, scope);
            var queued = new List<QueuedStepInfo>();
            foreach (var item in _waiting)
            {
                if (!item.VisibleTo(scope)) continue;
                // Show the queue's last observed requirements. Dispatch rechecks the current grant on disk.
                var job = item.MatchHint ?? item.Work.Job;
                queued.Add(BuildQueuedStepInfo(item, job, now, onlineCalls));
            }
            return new(ExternalRunnersOnly, runnerInfos, queued, cleanups);
        }
    }

    private string WhichRunner(StepWork work, Card job)
    {
        List<RunnerCall> online;
        lock (_gate) online = _presence.Snapshot(_clock.GetUtcNow()).OnlineCalls.FindAll(call => call.Allows(work.Store.WorkspaceId));
        if (online.FindAll(call => RunnerMatching.MayTake(call, job, work.UsesRepository)) is [var first, ..] able &&
            !able.Exists(call => RunnerMatching.CanRead(call, work.Definition)))
            return RunnerMatching.WhichRunner(job, work.UsesRepository) + $". Update Kugg on {Target(first).Name}: its version cannot read this board";
        return RunnerMatching.WhichRunner(job, work.UsesRepository) + (work.UsesRepository && RunnerMatching.NeedsUpdate(online, job) is { } old
            ? $". Update Kugg on {old}: its version cannot check the repository's .gitignore" : "");
    }

    private QueuedStepInfo BuildQueuedStepInfo(Waiting waiting, Card job, DateTimeOffset now, List<RunnerCall> onlineCalls)
    {
        var leased = waiting.HasLease(now);
        var matching = onlineCalls.Count(call => CanRunAssignment(call, waiting, job));
        var reason = waiting.ApplyingFiles ? "Finishing a saved delivery. Check server storage, permissions and locked files if this persists."
            : !leased && TargetBusy(waiting, now) ? "Waiting for another step on this repository and target branch"
            : WhichRunner(waiting.Work, job);
        return new(
            waiting.Id, job.Progress.Board, job.Id, waiting.Work.Step.Id, waiting.Work.Step.Name,
            leased, waiting.Attempt, reason, waiting.Offered,
            leased ? waiting.Expires : null, matching);
    }

    /// <summary>Keep the lease for another <see cref="Lease"/>, and hear whether the card was stopped.</summary>
    /// <remarks>The dashboard shows the latest accepted <paramref name="state"/> while the step runs.</remarks>
    public async ValueTask<PulseAnswer> PulseAsync(string assignment, string leaseId, Card? state = null,
        string? home = null, CancellationToken token = default, bool discarded = false, string? published = null, IReadOnlyList<RepositoryHeads>? others = null, PushIntent? pushing = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            using (var write = await BeginWriteAsync(assignment, leaseId, token, pulse: true))
            {
                if (write == null) return new(true);
                var waiting = write.Item;
                Card? saved = null;
                Guid? discardedPoint = null;
                Action<Card>? progress = state != null && !Shares(home)
                    ? job => RunnerStepFiles.MergeState(job, state, waiting.Work.UsesRepository) : null;
                if (published != null)
                {
                    if (state != null || discarded || !waiting.Work.UsesRepository || !RunnerMatching.IsValidCommitId(published))
                        throw new InvalidDataException("Invalid report of a pushed branch.");
                    progress = job =>
                    {
                        if (job.PublishedHead != published)
                        {
                            // A step commits all of its work before a push, so the branch now holds the saved draft.
                            discardedPoint = job.Recovery?.Id;
                            job.Recovery = null;
                            job.RecoveryStatus = null;
                            job.CleanStartHead = null;
                        }
                        job.PublishedHead = published;
                        job.PushingHead = null;
                        job.LocalWork = job.OtherRepositories?.Any(other => other.LocalHead != null) == true ? job.LocalWork! with { Head = null } : null;
                    };
                }
                if (others != null)
                {
                    if (state != null || discarded || published != null || others is not [{ PublishedHead: not null }]) throw new InvalidDataException("Invalid report of a pushed branch.");
                    ValidateOthers(waiting, others);
                    progress = job => job.Update(Find(job, others[0].Repo) with { Base = others[0].Base, PublishedHead = others[0].PublishedHead, PushingHead = null, LocalHead = null });
                }
                if (pushing != null)
                {
                    if (state != null || discarded || published != null || others != null || !waiting.Work.UsesRepository || !RunnerMatching.IsValidCommitId(pushing.Head))
                        throw new InvalidDataException("Invalid announcement of a push.");
                    progress = job =>
                    {
                        if (pushing.Repo == null) job.PushingHead = pushing.Head;
                        else job.Update(Find(job, pushing.Repo) with { PushingHead = pushing.Head });
                    };
                }
                if (discarded)
                {
                    if (state != null || !waiting.Work.UsesRepository || home == null || Target(home).Id != waiting.RunnerId)
                        throw new LeaseLostException("The discard confirmation does not match the assigned runner.");
                    progress = job =>
                    {
                        // A replay must never erase a new recovery point.
                        if (!job.DiscardUnfinishedWork) return;
                        discardedPoint = job.Recovery?.Id;
                        job.Recovery = null;
                        job.RecoveryStatus = null;
                        job.DiscardUnfinishedWork = false;
                    };
                }
                var now = _clock.GetUtcNow();
                if (await waiting.Work.Store.Board.TryPulseAsync(waiting.Work.Job.Id, now, Lease,
                    job =>
                    {
                        CheckBeforeCommit(waiting);
                        saved = job;
                        return CurrentGrant(waiting, job);
                    }, progress, attempt, token))
                {
                    _vault.Remove(discardedPoint);
                    // A rejected pulse must not extend the in-memory lease either.
                    lock (_gate)
                    {
                        waiting.ObserveBase(saved!);
                        if (discarded) waiting.MatchHint = saved;
                        waiting.Expires = now + Lease;
                        waiting.LastContact = now;
                        if (waiting.Runner is { } seen) seen.LastSeen = now;
                        if (waiting.Stopped) return new(true);
                        if (waiting.Expires <= _clock.GetUtcNow())
                            throw new LeaseLostException("The renewal expired while saving the pulse.");
                    }
                    return new(false) { Discarded = discarded };
                }
            }
            await Task.Delay(50, token);
        }
    }

    private static JobRepository Find(Card job, string repo) =>
        job.OtherRepositories?.Find(other => other.Repo == repo) ?? throw new InvalidDataException($"The card does not work in '{repo}'.");

    // A runner names only the card's own repositories, and the first base branch it reports stays.
    private static void ValidateOthers(Waiting waiting, IReadOnlyList<RepositoryHeads> others)
    {
        var job = waiting.Work.Store.Board.Find(waiting.Work.Job.Id) ?? throw new LeaseLostException("The assigned card was removed.");
        if (!waiting.Work.UsesRepository || others.Select(other => other.Repo).Distinct().Count() != others.Count)
            throw new InvalidDataException("Invalid repositories in the report.");
        foreach (var other in others)
        {
            var known = Find(job, other.Repo);
            if (string.IsNullOrEmpty(other.Base) || RunnerMatching.IsInvalidBranchName(other.Base) || known.Base.Length > 0 && known.Base != other.Base)
                throw new InvalidDataException($"Invalid base branch for '{other.Repo}'.");
            if (new[] { other.PublishedHead, other.LocalHead }.Any(head => head != null && !RunnerMatching.IsValidCommitId(head)))
                throw new InvalidDataException("Invalid commit ID.");
        }
    }

    private static bool MatchesGrant(Waiting waiting, Card job) =>
        job.Assignment is { } grant && grant.Id == waiting.Id && grant.LeaseId == waiting.LeaseId &&
        grant.RunnerId == waiting.RunnerId && grant.Step == waiting.Work.Step.Id && grant.Visit == waiting.Work.Job.Progress.Visit &&
        job.Stage == grant.Step && job.Progress.Visit == grant.Visit && job.Progress.Board == waiting.Work.Job.Progress.Board;

    private static StepLease CurrentGrant(Waiting waiting, Card job) =>
        MatchesGrant(waiting, job) ? job.Assignment! : throw new LeaseLostException("The assignment changed before this update.");

    private static readonly string OwnHome = RunnerLimits.HomeOf(KuggHome.Directory);

    private static bool Shares(string? home) => home == OwnHome;

    /// <summary>Write on the card which work waits and who has it.</summary>
    /// <remarks>Record <paramref name="says"/> in the card history when the assignment changes.</remarks>
    private static ValueTask<Card> RememberAsync(Waiting waiting, string? says) =>
        waiting.Work.Store.Board.UpdateJobAsync(waiting.Work.Job.Id, job =>
        {
            if (job.Assignment?.LeaseId is { } previous && previous != waiting.LeaseId)
                job.StopAttempts();
            job.Progress.NotBefore = null;
            job.Assignment = new(waiting.Id, waiting.Work.Step.Id, waiting.Work.Job.Progress.Visit, waiting.Attempt, waiting.LeaseId)
            {
                ExclusiveTarget = waiting.Target != null,
                CheckAfter = waiting.CheckAfter, Expires = waiting.Expires, RunnerId = waiting.RunnerId, RecoveryKeyId = waiting.RecoveryKeyId,
                RecoverySequence = job.Assignment?.LeaseId == waiting.LeaseId ? job.Assignment?.RecoverySequence ?? 0 : 0,
                PublicationPending = job.Assignment?.PublicationPending == true,
                RunnerName = waiting.RunnerName, LastContact = waiting.LastContact,
            };
            if (says != null) job.Log(says);
        }, waiting.StopToken);

    private Waiting Held(string assignment, string leaseId) =>
        Held(_waiting.Find(waiting => waiting.Id == assignment), leaseId, reporting: false);

    private Waiting Held(Waiting? waiting, string leaseId, bool reporting)
    {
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
