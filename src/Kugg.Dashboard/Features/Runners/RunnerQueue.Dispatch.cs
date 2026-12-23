using System.Text.Json;
using Kugg.Dashboard.Features.Skills;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Observability;
using Kugg.Infrastructure.Storage;
using Kugg.Dashboard.Infrastructure.Hosting;

namespace Kugg.Dashboard.Features.Runners;

internal sealed partial class RunnerQueue
{
    // A restarted server accepts polls before all card navigators have rejoined the queue.
    private readonly Dictionary<string, (ExclusiveTarget Target, DateTimeOffset Until)> _recoveringTargets = [];

    /// <summary>Every repository and branch the step delivers to. Sharing one of them is a conflict.</summary>
    private sealed class ExclusiveTarget(IReadOnlyList<(string Repo, string Branch)> places)
    {
        private readonly IReadOnlyList<(string Repo, string Branch)> _places = places;

        // A checkout determines an omitted base. Until it is saved, the step
        // could target any branch of this repository, in either polling order.
        internal bool Conflicts(ExclusiveTarget? other) => other != null && _places.Any(place => other._places.Any(taken => place.Repo == taken.Repo &&
            (string.IsNullOrEmpty(place.Branch) || string.IsNullOrEmpty(taken.Branch) || place.Branch == taken.Branch)));

        // Only fills in a base that was open. A known one stays reserved.
        internal ExclusiveTarget Narrow(ExclusiveTarget? saved) => new([.. _places.Select(place => string.IsNullOrEmpty(place.Branch) &&
            saved?._places.FirstOrDefault(known => known.Repo == place.Repo) is { Repo: not null } found ? found : place)]);
    }

    private static ExclusiveTarget? TargetOf(Card job) => job.Repo is { } repo
        ? new([(RepoAddress.Identity(repo), job.Base), .. (job.OtherRepositories ?? []).Select(other => (RepoAddress.Identity(other.Repo), other.Base))]) : null;

    private readonly Dictionary<string, TaskCompletionSource> _restoring = [];

    internal Task RestoreCompleted(string id)
    {
        Task restored;
        lock (_gate) restored = _restoring.TryGetValue(id, out var ready) ? ready.Task : Task.CompletedTask;
        if (!restored.IsCompleted) Logger?.RunnerWaitingForRecovery("assignment recovery");
        return restored;
    }

    internal void EndRestore(string id)
    {
        lock (_gate)
            if (_restoring.Remove(id, out var ready)) ready.TrySetResult();
    }

    internal void RestoreTarget(Card job)
    {
        if (job.Assignment is { LeaseId: not null } grant)
            lock (_gate) _restoring.TryAdd(grant.Id, new(TaskCreationOptions.RunContinuationsAsynchronously));
        if (job.Assignment is not { ExclusiveTarget: true, Attempt: > 0 } lease || TargetOf(job) is not { } target) return;
        // An accepted delivery has surrendered its lease but still owns the
        // route. Bound the reservation in case its navigator cannot restart.
        var now = _clock.GetUtcNow();
        var until = lease.LeaseId == null ? now + Lease : lease.Expires;
        if (until > now)
            lock (_gate) _recoveringTargets[lease.Id] = (target, until.Value);
    }

    private readonly List<ExclusiveTarget> _routingTargets = [];

    private void HoldForRouting(ExclusiveTarget target, TargetTurn turn)
    {
        _routingTargets.Add(target);
        turn.Release = () =>
        {
            lock (_gate)
            {
                _routingTargets.Remove(target);
                Offered();
            }
        };
    }

    // Called under _gate. Include the reservation while its lease is being written outside the lock.
    private bool TargetBusy(Waiting candidate, DateTimeOffset now) =>
        candidate.Target is { } target &&
        (_routingTargets.Any(r => target.Conflicts(r)) || _recoveringTargets.Values.Any(r => target.Conflicts(r.Target) && r.Until > now)
         || _waiting.Any(other => other != candidate && target.Conflicts(other.Target)
             && (other.Write != null || other.HasLease(now) || other.ApplyingFiles)));

    /// <summary>The step that waits longest among those this runner can run and nobody holds.</summary>
    private LeaseWrite? Reserve(RunnerCall runner)
    {
        var now = _clock.GetUtcNow();
        if (now < _drainingUntil) return null;
        foreach (var waiting in _waiting)
        {
            if (!runner.Allows(waiting.Work.Store.WorkspaceId)) continue;
            if (waiting.Write != null || !IsOfferable(waiting, now)) continue;
            if (waiting.ApplyingFiles) return new LeaseWrite(this, waiting);
            if (TargetBusy(waiting, now)) continue;
            if (waiting.Leased)
            {
                Lost(waiting);
                waiting.MatchHint = null; // The expired worker may have supplied recovery data.
            }
            // Ownership changes stop and re-enqueue the work. This hint can only skip a poll.
            // Read the current grant and eligibility again before assigning the step.
            if (waiting.MatchHint is { } hint && !CanRunAssignment(runner, waiting, hint)) continue;
            return new LeaseWrite(this, waiting);
        }
        return null;
    }

    private void ResumePending(Waiting waiting)
    {
        try
        {
            if (TryResumeFiles(waiting) is { } pending) FinishDelivery(waiting, pending);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or LeaseLostException)
        {
            waiting.Done.TrySetException(error);
        }
    }

    // Reserve just this step while reading the board, encrypted recovery and files. Unrelated
    // workers can continue to report and renew leases even while a large bundle is assembled.
    private async ValueTask<StepAssignment?> TryClaimAsync(RunnerCall runner, RunnerPresence.SeenRunner seen, Waiting waiting, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var work = waiting.Work;
            var job = work.Store.Board.Find(work.Job.Id) ?? throw new LeaseLostException("The assigned card was removed.");
            lock (_gate)
            {
                waiting.MatchHint = job;
                if (!IsOfferable(waiting, _clock.GetUtcNow()) || !CanRunAssignment(runner, waiting, job)) return null;
                CurrentGrant(waiting, job);
                if (waiting.Attempt >= MaxAttempts)
                {
                    Abandon(waiting);
                    return null;
                }
            }
            StepInput input;
            try { input = LoadInput(waiting, runner, job); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Defer(waiting, error);
                RecordInputDelay(waiting, job, error);
                return null;
            }
            for (var retry = 0; ; retry++)
            {
                token.ThrowIfCancellationRequested();
                if (waiting.StopToken.IsCancellationRequested) return null;
                if (TryGrant(waiting, seen, input, retry, token) is { } grant)
                {
                    // A cancellation during flush must clean up the exact grant on disk.
                    // Never hand the caller a stopped or already expired grant.
                    lock (_gate)
                        return waiting.StopToken.IsCancellationRequested || waiting.Expires <= _clock.GetUtcNow() ? null : grant;
                }
                await Task.Delay(50, token);
            }
        }
        catch (OperationCanceledException) when (waiting.StopToken.IsCancellationRequested && !token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or LeaseLostException)
        {
            lock (_gate) waiting.Done.TrySetException(error);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The card's own board cannot be read or written, so the delay cannot be noted there either.
            Defer(waiting, error);
            return null;
        }
    }

    // Only this assignment is reserved. Let the same poll take other work.
    // No runner took a lease, and a prepared publication must survive the delay.
    private void Defer(Waiting waiting, Exception error)
    {
        waiting.CheckAfter = _clock.GetUtcNow() + TimeSpan.FromSeconds(10);
        Logger?.InputDeferred(waiting.Id, error.GetType().Name);
    }

    private static void RecordInputDelay(Waiting waiting, Card job, Exception error)
    {
        var cause = error switch
        {
            UnauthorizedAccessException => "access denied",
            InvalidOperationException => "workspace unavailable",
            FileNotFoundException or DirectoryNotFoundException => "file or folder missing",
            _ => "file busy or unavailable",
        };
        var message = $"Step '{waiting.Work.Step.Name}' waits for a runner: the server cannot read the step input ({cause}). Retrying in 10 seconds.";
        if (job.Events.LastOrDefault()?.Text != message) RecordDelay(waiting, message);
    }

    private static void RecordDelay(Waiting waiting, string message)
    {
        // A locked board must not turn a diagnostic into another queue blockage.
        try
        {
            waiting.Work.Store.Board.TryUpdateJob(waiting.Work.Job.Id, current =>
            {
                CurrentGrant(waiting, current);
                if (current.Events.LastOrDefault()?.Text != message) current.Log(message);
            }, 0);
        }
        catch (Exception writeError) when (writeError is IOException or UnauthorizedAccessException)
        {
            // The queue already logged the delay. Try again on the next failed read.
        }
    }

    private static bool IsOfferable(Waiting waiting, DateTimeOffset now) =>
        !waiting.StopToken.IsCancellationRequested && !waiting.Done.Task.IsCompleted
        && !(waiting.CheckAfter > now)
        && (waiting.ApplyingFiles || waiting.LeaseId == null || waiting.Expires <= now);

    private bool CanRunAssignment(RunnerCall runner, Waiting waiting, Card job) =>
        IsEligible(runner, waiting, job) &&
        // Cloning is for a repository no available runner has: do not download what one that can take this step already holds.
        (!waiting.Work.UsesRepository || RunnerMatching.HasCheckout(runner, job) || !_presence.Snapshot(_clock.GetUtcNow()).OnlineCalls.Any(other =>
            RunnerMatching.HasCheckout(other, job) && IsEligible(other, waiting, job)));

    private bool IsEligible(RunnerCall runner, Waiting waiting, Card job)
    {
        var usesRepository = waiting.Work.UsesRepository;
        if (!runner.Allows(waiting.Work.Store.WorkspaceId) || !RunnerMatching.MayTake(runner, job, usesRepository)) return false;
        if (!HasPinnedHarnesses(runner, waiting.Work.Step)) return false;
        // A scheduled personal assignment stays pinned across lease loss. A card resume targets only its first grant.
        if (waiting.Agent?.Personal is { } personal &&
            (runner.Team || string.IsNullOrWhiteSpace(runner.Home) || Target(runner).Id != personal.Id)) return false;
        if (waiting.Agent?.SkillScan == true && !runner.SkillScan) return false;
        if (waiting.Agent?.Optimization is { } optimization && (!runner.SkillOpt ||
            runner.Repositories?.Contains(optimization.Repository, StringComparer.OrdinalIgnoreCase) != true)) return false;
        if (waiting.Attempt == 0 && waiting.RunnerId is { } id && (!CanTarget(runner, job, usesRepository) || Target(runner).Id != id)) return false;
        if (!CanRecover(job, runner) && !File.Exists(RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id))) return false;
        if (!usesRepository || runner.CanPublish) return true;
        return job.PublishedHead == null && !File.Exists(RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id));
    }

    /// <summary>A member pinned to an added harness waits for a runner with it. A pin to a harness
    /// the owner did not add runs on the card's harness instead, so it asks nothing of the runner.</summary>
    private bool HasPinnedHarnesses(RunnerCall runner, StepDefinition step)
    {
        var pinned = step.Agents.Select(member => MemberHarness.Pinned(step, member)).OfType<string>().ToList();
        if (pinned.Count == 0) return true;
        var added = AddedHarnesses();
        return pinned.Where(added.Contains).All(harness => runner.Clis?.Contains(harness, StringComparer.OrdinalIgnoreCase) == true);
    }

    private void Abandon(Waiting waiting)
    {
        var step = waiting.Work.Step;
        KuggTelemetry.StepsAbandoned.Add(1, QueueTags(waiting));
        Logger?.StepAbandoned(step.Id, waiting.Work.Job.Id, MaxAttempts);
        waiting.Done.TrySetException(new InvalidOperationException(
            $"{MaxAttempts} runners in a row took step '{step.Name}' and stopped answering before they reported it. Check the runner, then resume the card."));
    }

    private sealed record StepInput(RunnerCall Runner, Card Card, string Version, WorkspaceInfo Workspace, RunnerCall? Prepared,
        string? RecoveryKey, RecoveryPacket? Recovery, List<RunnerFile> Files, IReadOnlyList<string>? NeverPush, IReadOnlyDictionary<string, IReadOnlyList<string>>? OtherNeverPush, bool PushesLater);

    private StepInput LoadInput(Waiting waiting, RunnerCall runner, Card job)
    {
        if (!job.BoardVersions.TryGetValue(job.Progress.Board, out var version) || string.IsNullOrEmpty(version))
            throw new InvalidDataException("This card has no saved board version for the requested step.");
        var workspace = WorkspaceRepos.WorkspaceOf(waiting.Work.Store.Home)
            ?? throw new InvalidOperationException($"{waiting.Work.Store.Home} is in no workspace.");
        if (!runner.Allows(workspace.Id) || waiting.Work.Store.WorkspaceId is { } original && original != workspace.Id)
            throw new LeaseLostException("The assignment's workspace changed.");
        var preparedPath = RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id);
        var prepared = File.Exists(preparedPath) ? RunnerStepFiles.ReadPrepared(preparedPath) : null;
        if (job.Assignment?.PublicationPending == true && prepared?.PublishedHead == null)
            throw new InvalidDataException("The saved publication is missing. Inspect the remote branch before retrying.");
        var key = RecoveryKeyFor(waiting, runner);
        RecoveryPacket? recovery = null;
        if (prepared == null && !job.DiscardUnfinishedWork && job.Recovery is { } point)
        {
            if (key != point.KeyId || point.Step != waiting.Work.Step.Id || point.Board != job.Progress.Board)
                throw new InvalidDataException("This recovery point belongs to a different step.");
            try { recovery = _vault.Read(point, _clock.GetUtcNow()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { throw new InvalidDataException("Could not read the recovery point.", ex); }
        }
        return new(runner, job, version, workspace, prepared, key, recovery,
            Shares(runner.Home) ? [] : RunnerStepFiles.Bundle(waiting.Work, version),
            waiting.Work.UsesRepository ? RepositorySettings.Of(workspace).NeverPushFor(job.Repo) : null,
            waiting.Work.UsesRepository && job.OtherRepositories is { Count: > 0 } others
                ? others.ToDictionary(other => other.Repo, other => (IReadOnlyList<string>)RepositorySettings.Of(workspace).NeverPushFor(other.Repo)) : null,
            waiting.Work.UsesRepository && PushAhead.IsExpected(waiting.Work.Store.Home, waiting.Work.Definition));
    }

    private StepAssignment? TryGrant(Waiting waiting, RunnerPresence.SeenRunner seen, StepInput input, int retry, CancellationToken token)
    {
        var now = _clock.GetUtcNow();
        var target = Target(input.Runner);
        var lease = Guid.NewGuid().ToString("N");
        var attempt = waiting.Attempt + 1;
        var grant = new StepLease(waiting.Id, waiting.Work.Step.Id, waiting.Work.Job.Progress.Visit, attempt, lease)
        {
            ExclusiveTarget = waiting.Target != null,
            PublicationPending = input.Prepared != null,
            RunnerId = target.Id, RunnerName = target.Name, RecoveryKeyId = input.RecoveryKey,
            LastContact = now, Expires = now + Lease, CheckAfter = waiting.CheckAfter,
        };
        var job = waiting.Work.Store.Board.TryUpdateJob(waiting.Work.Job.Id, current =>
        {
            Assign(waiting, input, current, grant);
            token.ThrowIfCancellationRequested();
            waiting.StopToken.ThrowIfCancellationRequested();
        }, retry);
        if (job == null) return null;
        lock (_gate)
        {
            waiting.ObserveBase(job);
            waiting.Attempt = attempt;
            waiting.LeaseId = lease;
            waiting.Expires = now + Lease;
            waiting.RunnerId = target.Id;
            waiting.RunnerName = target.Name;
            waiting.RecoveryKeyId = input.RecoveryKey;
            waiting.LastContact = now;
            waiting.Runner = seen;
            waiting.MatchHint = null;
            Hold(waiting);
        }
        KuggTelemetry.StepWait.Record((now - waiting.Offered).TotalSeconds, QueueTags(waiting));
        return new(waiting.Id, input.Workspace.Id, input.Workspace.Name, job.Progress.Board, waiting.Work.HomeBoard, input.Version, job.Id, waiting.Work.Step.Id, job.Progress.Visit,
            [.. waiting.Work.Step.Agents.Select(member => member.Id)], attempt, lease, (int)Lease.TotalSeconds, job.Tool, job.Repo)
        {
            UsesRepository = waiting.Work.UsesRepository,
            NeverPush = input.NeverPush, OtherNeverPush = input.OtherNeverPush,
            KeepsLocalWork = waiting.Work.UsesRepository, PushesLater = input.PushesLater,
            SkillScan = waiting.Agent?.SkillScan == true,
            Optimization = waiting.Agent?.Optimization,
            SharesCardStore = Shares(input.Runner.Home),
            Harnesses = AddedHarnesses(),
            RecoveryEnabled = waiting.RecoveryKeyId != null && input.Prepared == null,
            Recovery = input.Recovery,
            PreparedMerge = input.Prepared?.State?.MergeCommit != null,
            PreparedPublication = input.Prepared == null || input.Prepared.RequiresPublication,
            PreparedHead = input.Prepared?.PublishedHead,
            State = job, Files = input.Files, TraceParent = waiting.TraceParent,
        };
    }

    private void Assign(Waiting waiting, StepInput input, Card current, StepLease grant)
    {
        var before = CurrentGrant(waiting, current);
        if (!CanRunAssignment(input.Runner, waiting, current) || current.BoardVersions.GetValueOrDefault(current.Progress.Board) != input.Version ||
            current.Recovery != input.Card.Recovery || current.DiscardUnfinishedWork != input.Card.DiscardUnfinishedWork)
            throw new LeaseLostException("The assigned work changed before it could be handed out.");
        if (before.LeaseId != null) current.StopAttempts();
        // A grant can be lost before reaching the worker. Keep the requested
        // reset and its recovery point until the worker confirms the reset.
        if (!waiting.Work.UsesRepository) current.DiscardUnfinishedWork = false;
        current.Progress.NotBefore = null;
        current.Tool = RunnerMatching.SelectTool(input.Runner, current);
        current.Assignment = grant;
        if (waiting.Work.UsesRepository)
        {
            // A card can move between computers once its work is pushed. Remember where a worktree is left.
            if (current.WorkPlace is { } earlier && earlier.RunnerId != grant.RunnerId) current.LeaveBehind(earlier);
            current.WorkPlace = new(grant.RunnerId!, grant.RunnerName!, current.StartedBy);
        }
        current.Log($"A runner took step '{waiting.Work.Step.Name}'" + (grant.Attempt > 1 ? $" (attempt {grant.Attempt}: the runner before it stopped answering)" : ""));
    }

    internal void RejectAssignment(StepAssignment found, string message)
    {
        lock (_gate)
            Held(found.Assignment, found.LeaseId).Done.TrySetException(new InvalidDataException(message));
    }
}
