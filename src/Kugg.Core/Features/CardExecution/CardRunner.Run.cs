using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;
using Kugg.Features.Repositories;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Observability;
using Kugg.Infrastructure.Storage;

using static Kugg.Features.CardExecution.Workflow;

namespace Kugg.Features.CardExecution;

/// <summary>The card as a caller last saw it: its visit, and when it was interrupted (null when it
/// was waiting for an answer). The dashboard sends it with an action, so that one taken on a page
/// that is out of date is refused.</summary>
internal sealed record CardGuard(int Visit, DateTimeOffset? InterruptedAt)
{
    public bool Matches(Card job) =>
        job.Workflow?.Visit == Visit
        && (InterruptedAt == null ? job.Stage == Stage.NeedsHuman : job.Stage != Stage.NeedsHuman && job.Updated == InterruptedAt);
}

internal sealed record CancelRequest(string Home, string ExpectedWorkspace, CardGuard? Guard);

/// <summary>What a caller asks the runner to do with a card. The card is in the store of
/// <paramref name="Home"/>, the board it started on, and the caller expects it on <paramref name="Workspace"/>.
/// Without an answer or instructions the card is resumed where it is.</summary>
internal sealed record WorkflowRequest(string Home, string Workspace, string JobId)
{
    // The client may withdraw a decision while waiting for the lease. Once accepted,
    // the workflow belongs to the runner and outlives that request.
    internal CancellationToken AdmissionToken { get; init; }

    // Validate on the admission snapshot, then repeat on the current card in the owner write.
    internal Action<Card>? TakeOver { get; init; }

    /// <summary>The owner's answer to the question a card waits on, or the changes asked for with <see cref="Rework"/>.</summary>
    public string? Answer { get; init; }
    internal string? AnsweredBy { get; init; }

    /// <summary>The answer asks for changes: the card takes the rework route of its checkpoint.</summary>
    public bool Rework { get; init; }

    /// <summary>What the owner tells an interrupted or failed step to do differently.</summary>
    public string? Instructions { get; init; }

    /// <summary>Discard uncommitted files in the card's worktree before retrying the step.</summary>
    public bool DiscardUnfinishedWork { get; init; }

    public CardGuard? Guard { get; init; }

    /// <summary>Called once the runner has taken the card, before any step runs.</summary>
    public Action? Accepted { get; init; }

    public CardAction CardAction
    {
        get
        {
            if (Rework) return CardAction.Rework;
            if (Answer != null) return CardAction.Answer;
            return Instructions != null ? CardAction.Instructions : CardAction.Resume;
        }
    }
}

public sealed partial class CardRunner
{
    /// <summary>Take a card as far as it goes without its owner. Returns the card as it is left:
    /// ended, waiting for an answer, failed or stopped.</summary>
    internal async Task<Card> RunWorkflowAsync(WorkflowRequest request, CancellationToken token)
    {
        var directory = workspace.JobDirectory(request.JobId);
        // A process crash releases the lease. An overlapping answer/resume cannot advance the same visit twice.
        using var lease = await CardStore.DecisionLeaseAsync(directory, request.Guard, token, request.AdmissionToken);
        request.AdmissionToken.ThrowIfCancellationRequested();
        var (job, board) = await AdmitAsync(request, token);
        if (request.TakeOver is { } transfer && job.AwaitingRepositoryAt != null)
        {
            var waiting = await workspace.Board.UpdateJobAsync(job.Id, transfer, token);
            request.Accepted?.Invoke();
            return waiting;
        }
        using var stop = new StopRequest(directory, token);
        if (job.Ended != null)
        {
            request.Accepted?.Invoke();
            return job.CleanupPending ? await _worktrees.ReleaseAsync(job, Executor != null, Executor) : job;
        }
        var definition = BoardDefinition.Load(BoardVersions.Checked(workspace.Home, board, job.BoardVersions.GetValueOrDefault(board) ?? throw new InvalidDataException($"Card {job.Id} has no version of board '{board}'.")));
        UseConfigOf(board, definition.Folder);
        if (job.Stage == Stage.NeedsHuman)
        {
            if (string.IsNullOrWhiteSpace(request.Answer)) return job;
            job = _questions.ApplyAnswer(job, request.Answer, request.Rework, definition, board, request.AnsweredBy);
        }
        var previous = job.Owner;
        var navigator = JobOwner.Current() with { Navigator = stop.Navigator };
        job = await ClaimAsync(request, navigator, token);
        previous?.Replaced();
        using var activity = KuggTelemetry.StartCardRun(job, board, workspace.WorkspaceId);
        Exception? failure = null;
        try
        {
            request.Accepted?.Invoke();
            return await NavigateAsync(job, definition, board, request.Home, stop.Token);
        }
        // Also when what the card waited on went away, such as the dashboard its agents were handed out by.
        catch (OperationCanceledException)
        {
            var requested = stop.Requested;
            return await workspace.Board.UpdateJobAsync(job.Id, j =>
            {
                if (requested) j.RecordOwnerStop("");
                else j.Log($"Stopped in {j.Stage}");
            }, CancellationToken.None);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            failure = e;
            RecordError(directory, e);
            return Fail(job, e.Message);
        }
        finally
        {
            Card left;
            try { left = await workspace.Board.UpdateJobAsync(job.Id, ReleaseNavigator, CancellationToken.None); }
            catch
            {
                navigator.ReleaseFailed();
                throw;
            }
            KuggTelemetry.CardRunEnded(activity, board, left, failure, workspace.WorkspaceId);
        }
    }

    /// <summary>The card a request is about and the board it is on, once the card is where the caller
    /// saw it and the request fits its state.</summary>
    private async ValueTask<(Card Job, string Board)> AdmitAsync(WorkflowRequest request, CancellationToken token)
    {
        var job = (await workspace.Board.ReadAsync(token)).Jobs.Find(card => card.Id == request.JobId) ?? throw new InvalidOperationException("Unknown workspace job.");
        var board = job.Progress.CurrentWorkspace ?? request.Home;
        if (board != request.Workspace) throw new InvalidOperationException($"This card has moved to '{board}'.");
        if (request.Guard?.Matches(job) == false)
            throw new InvalidOperationException("This card has already moved. Refresh the board.");
        request.TakeOver?.Invoke(job);
        if (job.CleanStartHead != null && request.DiscardUnfinishedWork)
            throw new InvalidOperationException("Restart on a clean checkout. The previous runner's local work cannot be discarded during handoff.");
        if (job.Assignment?.PublicationPending == true && (request.Instructions != null || request.DiscardUnfinishedWork))
            throw new InvalidOperationException("Resume to finish the saved delivery before changing this step.");
        if (request.Instructions != null && !CanAcceptInstructions(request.Instructions, job))
            throw new InvalidOperationException("New instructions require an interrupted or failed job and a non-empty message.");
        // An ended card is only shown, and so is a waiting one that gets no answer: neither needs an action.
        if (RequiresCardAction(request, job))
            request.CardAction.Require(job);
        return (job, board);
    }

    private static bool CanAcceptInstructions(string instructions, Card job) =>
        !string.IsNullOrWhiteSpace(instructions)
        && (job.IsInterruptedWorkspaceJob || job is { Stage: Stage.Failed, FailedAt: not null });

    private static bool RequiresCardAction(WorkflowRequest request, Card job) =>
        job.Ended == null && (request.Answer != null || request.Instructions != null || job.Stage != Stage.NeedsHuman);

    // A server restart releases the navigator's lock. A runner on the same
    // assignment can still be active and keeps sending progress on its lease.
    private void ReleaseNavigator(Card job)
    {
        if (Executor != null && job.Assignment is { LeaseId: not null } grant &&
            grant.Step == job.Stage && grant.Visit == job.Progress.Visit && !job.StoppedByOwner)
            job.Owner = null;
        else
            job.StopRuns();
    }

    /// <summary>Make this runner the card's owner. New instructions start a visit of their own, and a
    /// failed card goes back to the step it failed in.</summary>
    private ValueTask<Card> ClaimAsync(WorkflowRequest request, JobOwner owner, CancellationToken token) =>
        workspace.Board.UpdateJobAsync(request.JobId, j =>
        {
            request.TakeOver?.Invoke(j);
            var instructions = request.Instructions;
            var discardUnfinishedWork = request.DiscardUnfinishedWork;
            // A discarded patch invalidates the member receipts that described it.
            // Rejoining an existing assignment on startup keeps its visit and intent.
            if (instructions != null || discardUnfinishedWork)
            {
                j.Progress.Visit++;
                j.Progress.Activities.Clear();
            }
            if (instructions != null)
            {
                var name = $"instructions-{j.Progress.Visit}.md";
                File.WriteAllText(Path.Combine(workspace.JobDirectory(request.JobId), name), instructions);
                j.Feedback.Add(name);
                j.Log($"Resumed with instructions: {Headline(instructions)}");
            }
            // A run its owner stopped stays stopped until someone asks for more: this says someone did.
            else if (j.StoppedByOwner)
                j.Log($"Resumed in {j.Stage}");
            j.OwnerStopped = false;
            if (discardUnfinishedWork)
                j.Log("Discarding unfinished work in worktree and retrying");
            if (j.Assignment?.Visit != j.Progress.Visit || j.Assignment.Step != j.Stage)
                j.DiscardUnfinishedWork = discardUnfinishedWork;
            if (j is { Stage: Stage.Failed, FailedAt: { } failedAt })
            {
                j.Stage = failedAt;
                j.FailedAt = j.Note = null;
            }
            ReleaseNavigator(j);
            j.AwaitingTakeover = false;
            j.Owner = owner;
            if (Executor == null) j.Tool = agent.Tool;
        }, token);

    /// <summary>The loop: run the step the card is in and follow the route its outcome has, until the
    /// card is where no step runs. An ended card gives back its worktree.</summary>
    private async Task<Card> NavigateAsync(Card job, BoardDefinition definition, string board, string home, CancellationToken token)
    {
        using var turn = new TargetTurn();
        var visited = new HashSet<string>(StringComparer.Ordinal) { board };
        while (true)
        {
            // An ended card has only its worktree left to release: there is nothing to stop.
            if (job.Ended == null) token.ThrowIfCancellationRequested();
            if (job.Progress.PendingWorkspace is { } target)
                (job, definition, board) = TransferBoard(job, board, target, visited);
            if (!definition.Steps.TryGetValue(job.Stage, out var step)) break;
            if (step.Disabled)
            {
                var scope = new RouteScope(definition, board, visited);
                job = _questions.KeepQuestion(await workspace.Board.UpdateJobAsync(job.Id, j => SkipDisabled(j, scope, step), token));
                continue;
            }
            var usesRepository = CardRepository.UsesRepository(step, job);
            if (usesRepository && string.IsNullOrEmpty(job.Repo))
                return await workspace.Board.UpdateJobAsync(job.Id, j =>
                    CardRepository.AwaitRepository(j, workspace.Home, Executor?.ExternalRunnersOnly == true), token);
            if (usesRepository && string.IsNullOrEmpty(job.Branch))
                job = await workspace.Board.UpdateJobAsync(job.Id, j => CardRepository.PrepareBranch(j, workspace, home), token);
            // The navigator retains the card lock, but no worker lease or agent is held while waiting.
            if (job.Progress.NotBefore is { } start)
            {
                var remaining = start - DateTimeOffset.UtcNow;
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, token);
                // A queued assignment replaces the deadline atomically. A local step has no assignment.
                if (Executor == null) job = await workspace.Board.UpdateJobAsync(job.Id, j => j.Progress.NotBefore = null, token);
            }
            // Persist before dispatch. The member may publish a reference and then lose its lease or be stopped.
            if (step.RetainBranch && job.AllowBranchDeletion)
                job = await workspace.Board.UpdateJobAsync(job.Id, j => j.AllowBranchDeletion = false, token);
            var reports = await RunStepAsync(definition, job, step, home, turn, token);
            job = await RouteAfterAsync(job, new(definition, board, visited), step, reports);
            if (job.Progress.NotBefore != null || job.Progress.PendingWorkspace != null ||
                !definition.Steps.TryGetValue(job.Stage, out var next) || next.Disabled || !next.ExclusiveTarget)
                turn.Dispose();
        }
        if (job.Ended == null) return job;
        job = await _worktrees.ReleaseAsync(job, Executor != null, Executor);
        // An answer may finish the card without executing another step.
        return await _worktrees.SyncCheckoutAsync(job, _configPath, Executor);
    }

    private (Card Job, BoardDefinition Definition, string Board) TransferBoard(
        Card job, string from, string target, HashSet<string> visited)
    {
        var (transferred, definition) = CardStore.Transfer(workspace, job, from, target);
        UseConfigOf(target, definition.Folder);
        visited.Add(target);
        return (_questions.KeepQuestion(transferred), definition, target);
    }

    /// <summary>One visit of a card to a step, reported as a span and in the step duration metric.</summary>
    private async Task<List<MemberReport>> RunStepAsync(BoardDefinition definition, Card job, StepDefinition step, string home, TargetTurn turn, CancellationToken token)
    {
        var board = job.Progress.Board;
        using var activity = KuggTelemetry.StartStep(job, board, step.Id, job.Progress.Visit, workspace.WorkspaceId);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        List<MemberReport>? reports = null;
        Exception? error = null;
        try
        {
            return reports = Executor is { } elsewhere
                ? await elsewhere.RunAsync(new(definition, job, step, workspace, home) { Turn = turn }, token)
                : await VisitStepAsync(definition, job, step, token);
        }
        catch (Exception e) { error = e; throw; }
        finally { KuggTelemetry.StepEnded(activity, board, step.Id, System.Diagnostics.Stopwatch.GetElapsedTime(started), reports?.Select(r => r.Outcome), error, workspace.WorkspaceId); }
    }

    /// <summary>Run one visit of a card that a server keeps: what a runner does with a step it took.
    /// The card, its files and the board's version are in this machine's own Kugg folder.</summary>
    internal Task<List<MemberReport>> RunTakenStepAsync(string board, BoardDefinition definition, Card job, StepDefinition step, CancellationToken token)
    {
        UseConfigOf(board, definition.Folder);
        return VisitStepAsync(definition, job, step, token);
    }

    /// <summary>Run one visit here: attach the card's worktree (or isolated workspace folder for a
    /// step without Git) and run the step's members in it.</summary>
    internal async Task<List<MemberReport>> VisitStepAsync(BoardDefinition definition, Card job, StepDefinition step, CancellationToken token)
    {
        var usesRepository = CardRepository.UsesRepository(step, job);
        if (usesRepository && !ManagesPublication && job.OtherRepositories is { Count: > 0 })
            throw new InvalidOperationException("A job in several repositories needs a runner. Run this card through the runner queue.");
        if (usesRepository && !ManagesPublication && step.Publication != null)
        {
            if (step.Publication == "origin")
                throw new InvalidOperationException("Branch publication needs a publishing runner. Run this card through the runner queue.");
            var remotes = await new GitCli(runner).RunAsync(workspace.Root, "remote", token);
            if (!remotes.Succeeded || remotes.Output.Split('\n', StringSplitOptions.TrimEntries).Contains("origin") || job.PublishedHead != null)
                throw new InvalidOperationException("Local publication needs an unpublished branch and a checkout without an origin.");
        }
        var (worktree, updated) = await PrepareStepWorkspaceAsync(definition, job, token);
        job = updated;
        var visitFolder = Path.Combine(workspace.JobDirectory(job.Id), $"visit-{job.Progress.Visit}");
        Directory.CreateDirectory(visitFolder);
        // A visit that has not started has no receipts yet. One found here was not written by this runner.
        if (job.Progress.Activities.Count == 0)
            foreach (var stray in Directory.EnumerateFiles(visitFolder, "*" + StepRunner.ReceiptFile)) File.Delete(stray);
        await workspace.Board.UpdateJobAsync(job.Id, j =>
        {
            var progress = j.Progress;
            progress.Activities = step.Agents.ToDictionary(a => a.Id, _ => Verdict.Pending);
            progress.Icons = step.Agents.ToDictionary(a => a.Id, a => a.Icon);
            progress.StepName = step.Name;
        }, token);
        var members = () => Steps.RunMembersAsync(definition, job, step, visitFolder, token);
        var reports = usesRepository && step.Agents.All(a => a.Access == SkillProfile.ReadOnly)
            ? await Steps.LeavingWorktreesUntouchedAsync(job, worktree, step.Name, token, members)
            : await members();
        await SaveStepContextAsync(job, requiresWorktree: usesRepository, token);
        return reports;
    }

    /// <summary>Send the card where the outcome of its step leads: into another step, to another board,
    /// to an end state, or to its owner when the route needs an answer or the outcome has no route.</summary>
    private async ValueTask<Card> RouteAfterAsync(Card job, RouteScope scope, StepDefinition step, IReadOnlyList<MemberReport> reports)
    {
        var decided = StepRunner.ModelQuestion(workspace.JobDirectory(job.Id), job.Progress.Visit, reports) ?? Decide(step, reports);
        return _questions.KeepQuestion(await workspace.Board.UpdateJobAsync(job.Id, j =>
        {
            j.Assignment = null;
            FollowRoute(j, scope, step, decided);
        }, CancellationToken.None));
    }

    private async Task<(string Worktree, Card Job)> PrepareStepWorkspaceAsync(BoardDefinition definition, Card job, CancellationToken token)
    {
        if (!CardRepository.UsesRepository(definition, job))
        {
            var folder = Steps.WorkingFolder(definition, job);
            Directory.CreateDirectory(folder);
            var cleared = job.DiscardUnfinishedWork ? await workspace.Board.UpdateJobAsync(job.Id, j => j.DiscardUnfinishedWork = false, token) : job;
            return (folder, cleared);
        }
        var worktree = await _worktrees.AttachAsync(job, token);
        if (!job.DiscardUnfinishedWork) return (worktree, job);
        await _worktrees.DiscardUnfinishedWorkAsync(worktree, job.Branch, token);
        return (worktree, await workspace.Board.UpdateJobAsync(job.Id, j => j.DiscardUnfinishedWork = false, token));
    }

    /// <summary>Close a waiting or interrupted card on its owner's word. The caller handles cleanup.
    /// Refused when the card is no longer as <paramref name="request"/>'s guard saw it.</summary>
    internal static async Task CancelAsync(BoardRuntime store, Card job, CancelRequest request, CancellationToken token)
    {
        // Checked before the lease too: a card with a live runner gets the action's own message, not the lease's.
        CardAction.Cancel.Require(job);
        // ReleaseNavigator clears Owner before RunWorkflowAsync disposes the lease.
        // Only wait for the observed visit. Recheck it under the lease.
        var directory = store.JobDirectory(job.Id);
        using var lease = await CardStore.DecisionLeaseAsync(directory, request.Guard, token);
        token.ThrowIfCancellationRequested();
        await store.Board.UpdateJobAsync(job.Id, j =>
        {
            CardAction.Cancel.Require(j);
            if (j.Workflow is not { } progress || (progress.CurrentWorkspace ?? request.Home) != request.ExpectedWorkspace || request.Guard?.Matches(j) == false)
                throw new InvalidOperationException("The card is no longer available for this decision.");
            j.Stage = Stage.Rejected;
            j.Decision = "cancelled";
            j.Note = "Cancelled by user.";
            j.Ended = DateTimeOffset.Now;
            j.CleanupPending = !string.IsNullOrEmpty(j.Branch);
            j.StopRuns();
            progress.PausedAt = progress.Rework = progress.Destination = progress.PendingWorkspace = progress.PendingStep = progress.QuestionColumn = null;
            progress.Activities.Clear();
            j.Log("Cancelled by user");
        }, token);
    }

    /// <summary>Keep the whole error next to the card's logs: the card itself shows only the message.</summary>
    internal static void RecordError(string jobDirectory, Exception error)
    {
        try
        {
            var logs = Directory.CreateDirectory(Path.Combine(jobDirectory, "logs")).FullName;
            File.AppendAllText(Path.Combine(logs, "runner-errors.log"), $"{DateTimeOffset.Now:O} {error}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The card must fail with the error it had, not with this one.
        }
    }

    /// <summary>
    /// Lets anyone stop the runner that owns a card, from another process: the dashboard or
    /// <c>resume --stop</c> writes <see cref="FileName"/> into the job folder, and the runner cancels
    /// its work as it would on Ctrl+C. The card is then interrupted: it can be resumed, given new
    /// instructions or cancelled.
    /// </summary>
    internal sealed class StopRequest : IDisposable
    {
        public const string FileName = "stop.request";
        private static readonly TimeSpan Every = TimeSpan.FromMilliseconds(500);
        private readonly CancellationTokenSource _source;
        private readonly string _file;

        public StopRequest(string jobDirectory, CancellationToken token)
        {
            _file = PathFor(jobDirectory, Navigator);
            _source = CancellationTokenSource.CreateLinkedTokenSource(token);
            Token = _source.Token;
            _ = WatchAsync(Token);
        }

        public CancellationToken Token { get; }
        public bool Requested { get; private set; }
        public Guid Navigator { get; } = Guid.NewGuid();

        // Older navigators used a fixed name. A late stop for a new run can only reach its own watcher.
        internal static string PathFor(string folder, Guid navigator) =>
            Path.Combine(folder, navigator == Guid.Empty ? FileName : $"{FileName}.{navigator:N}");

        private async Task WatchAsync(CancellationToken token)
        {
            try
            {
                while (true)
                {
                    await Task.Delay(Every, token);
                    if (!File.Exists(_file)) continue;
                    Requested = true;
                    await _source.CancelAsync();
                    return;
                }
            }
            catch (OperationCanceledException) { /* the run ended */ }
        }

        public void Dispose()
        {
            _source.Cancel();
            _source.Dispose();
            if (Requested)
            {
                try { File.Delete(_file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* unique to this run */ }
            }
        }
    }

}
