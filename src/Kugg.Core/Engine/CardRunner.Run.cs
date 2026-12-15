using Kugg.Boards;

using static Kugg.Engine.Workflow;

namespace Kugg.Engine;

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
    /// <summary>The owner's answer to the question a card waits on, or the changes asked for with <see cref="Rework"/>.</summary>
    public string? Answer { get; init; }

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
    /// <summary>The suffix of the file that records what a member delivered, next to its report. Tools
    /// write files of their own into the visit folder, so a receipt is told apart by this name.</summary>


    /// <summary>Take a card as far as it goes without its owner. Returns the card as it is left:
    /// ended, waiting for an answer, failed or stopped.</summary>
    internal async Task<Card> RunWorkflowAsync(WorkflowRequest request, CancellationToken token)
    {
        var directory = workspace.JobDirectory(request.JobId);
        // A process crash releases the lease. An overlapping answer/resume cannot advance the same visit twice.
        using var lease = CardStore.RunnerLease(directory);
        using var stop = new StopRequest(directory, token);
        var (job, board) = Admit(request);
        if (job.Ended != null) return job;
        var definition = BoardDefinition.Load(BoardVersions.Checked(workspace.Home, board, job.BoardVersions.GetValueOrDefault(board) ?? throw new InvalidDataException($"Card {job.Id} has no version of board '{board}'.")));
        UseConfigOf(board, definition.Folder);
        if (job.Stage == Stage.NeedsHuman)
        {
            if (string.IsNullOrWhiteSpace(request.Answer)) return job;
            job = _questions.ApplyAnswer(job, request.Answer, request.Rework, definition, board);
        }
        job = Claim(job.Id, request.Instructions, request.DiscardUnfinishedWork);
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
            return workspace.Board.UpdateJob(job.Id, j => j.Log(requested ? $"{Card.StoppedByOwnerText} in {j.Stage}" : $"Stopped in {j.Stage}"));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            failure = e;
            RecordError(directory, e);
            return Fail(job, e.Message);
        }
        finally
        {
            var left = workspace.Board.UpdateJob(job.Id, ReleaseNavigator);
            KuggTelemetry.CardRunEnded(activity, board, left, failure, workspace.WorkspaceId);
        }
    }

    /// <summary>The card a request is about and the board it is on, once the card is where the caller
    /// saw it and the request fits its state.</summary>
    private (Card Job, string Board) Admit(WorkflowRequest request)
    {
        var job = workspace.Board.Find(request.JobId) ?? throw new InvalidOperationException("Unknown workspace job.");
        var board = job.Progress.CurrentWorkspace ?? request.Home;
        if (board != request.Workspace) throw new InvalidOperationException($"This card has moved to '{board}'.");
        if (request.Guard?.Matches(job) == false)
            throw new InvalidOperationException("This card has already moved. Refresh the board.");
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
    private Card Claim(string jobId, string? instructions, bool discardUnfinishedWork) =>
        workspace.Board.UpdateJob(jobId, j =>
        {
            if (instructions != null)
            {
                // Keep completed receipts in the previous visit. New instructions need fresh reports.
                var name = $"instructions-{++j.Progress.Visit}.md";
                File.WriteAllText(Path.Combine(workspace.JobDirectory(jobId), name), instructions);
                j.Feedback.Add(name);
                j.Log($"Resumed with instructions: {Headline(instructions)}");
            }
            // A run its owner stopped stays stopped until someone asks for more: this says someone did.
            else if (j.StoppedByOwner)
                j.Log($"Resumed in {j.Stage}");
            if (discardUnfinishedWork)
                j.Log("Discarding unfinished work in worktree and retrying");
            j.DiscardUnfinishedWork = discardUnfinishedWork;
            if (j is { Stage: Stage.Failed, FailedAt: { } failedAt })
            {
                j.Stage = failedAt;
                j.FailedAt = j.Note = null;
            }
            ReleaseNavigator(j);
            j.AwaitingTakeover = false;
            j.Owner = JobOwner.Current();
            j.Tool = agent.Tool;
        });

    /// <summary>The loop: run the step the card is in and follow the route its outcome has, until the
    /// card is where no step runs. An ended card gives back its worktree.</summary>
    private async Task<Card> NavigateAsync(Card job, BoardDefinition definition, string board, string home, CancellationToken token)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal) { board };
        while (true)
        {
            // An ended card has only its worktree left to release: there is nothing to stop.
            if (job.Ended == null) token.ThrowIfCancellationRequested();
            if (job.Progress.PendingWorkspace is { } target)
                (job, definition, board) = await TransferBoardAsync(job, new(board, target, home), visited, token);
            if (!definition.Steps.TryGetValue(job.Stage, out var step)) break;
            if (step.Disabled)
            {
                var scope = new RouteScope(definition, board, visited);
                job = _questions.KeepQuestion(workspace.Board.UpdateJob(job.Id, j => SkipDisabled(j, scope, step)));
                continue;
            }
            // The navigator retains the card lock, but no worker lease or agent is held while waiting.
            if (job.Progress.NotBefore is { } start)
            {
                var remaining = start - DateTimeOffset.UtcNow;
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, token);
                // A queued assignment replaces the deadline atomically. A local step has no assignment.
                if (Executor == null) job = workspace.Board.UpdateJob(job.Id, j => j.Progress.NotBefore = null);
            }
            // Persist before dispatch. The member may publish a reference and then lose its lease or be stopped.
            if (step.RetainBranch && job.AllowBranchDeletion)
                job = workspace.Board.UpdateJob(job.Id, j => j.AllowBranchDeletion = false);
            var reports = await RunStepAsync(definition, job, step, home, token);
            job = RouteAfter(job, new(definition, board, visited), step, reports);
        }
        if (job.Ended == null) return job;
        job = await _worktrees.ReleaseAsync(job, Executor != null, Executor);
        return definition.Board.UsesRepository
            ? await _worktrees.SyncCheckoutAsync(job, _configPath, Executor)
            : job;
    }

    private sealed record BoardTransfer(string From, string Target, string Home);

    private async Task<(Card Job, BoardDefinition Definition, string Board)> TransferBoardAsync(
        Card job, BoardTransfer transfer, HashSet<string> visited, CancellationToken token)
    {
        var (transferred, definition) = CardStore.Transfer(workspace, job, transfer.From, transfer.Target);
        UseConfigOf(transfer.Target, definition.Folder);
        transferred = _questions.KeepQuestion(transferred);
        visited.Add(transfer.Target);
        if (definition.Board.UsesRepository && string.IsNullOrEmpty(transferred.Repo) && transferred.Ended == null)
            transferred = await AttachTransferredRepositoryAsync(transferred, transfer.Home, token);
        return (transferred, definition, transfer.Target);
    }

    /// <summary>Run the members of the step the card is in, and return what each delivered.</summary>
    /// <summary>One visit of a card to a step, reported as a span and in the step duration metric.</summary>
    private async Task<List<MemberReport>> RunStepAsync(BoardDefinition definition, Card job, StepDefinition step, string home, CancellationToken token)
    {
        var board = job.Progress.Board;
        using var activity = KuggTelemetry.StartStep(job, board, step.Id, job.Progress.Visit, workspace.WorkspaceId);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        List<MemberReport>? reports = null;
        Exception? error = null;
        try
        {
            return reports = Executor is { } elsewhere
                ? await elsewhere.RunAsync(new(definition, job, step, workspace, home), token)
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

    /// <summary>A card from a repository-less board entered a board that needs a Git repository:
    /// attach the single checkout when this board lives inside one, otherwise pause and ask which repository it is for.</summary>
    private async Task<Card> AttachTransferredRepositoryAsync(Card job, string home, CancellationToken token)
    {
        var origin = await CardRepository.OriginAsync(workspace.Home, token);
        return workspace.Board.UpdateJob(job.Id, j =>
        {
            if (string.IsNullOrEmpty(j.Branch)) j.Branch = $"workspace/{home}/{j.Id}";
            j.Worktree = Path.Combine(KuggHome.Directory, "wt", KuggHome.ShortHash(workspace.StateDirectory + j.Id));
            if (origin != null)
            {
                j.Repo = origin.Repo;
                j.Base = origin.Base;
                j.StartedBy ??= origin.StartedBy;
                j.Log($"Repository: {origin.Repo}");
            }
            else
            {
                CardRepository.AwaitRepository(j, workspace.Home, Executor?.ExternalRunnersOnly == true);
            }
        });
    }

    /// <summary>Run one visit here: attach the card's worktree (or isolated workspace folder for a
    /// repository-less board) and run the step's members in it.</summary>
    internal async Task<List<MemberReport>> VisitStepAsync(BoardDefinition definition, Card job, StepDefinition step, CancellationToken token)
    {
        var usesRepository = definition.Board.UsesRepository;
        var (worktree, updated) = await PrepareStepWorkspaceAsync(definition, job, token);
        job = updated;
        var visitFolder = Path.Combine(workspace.JobDirectory(job.Id), $"visit-{job.Progress.Visit}");
        Directory.CreateDirectory(visitFolder);
        // A visit that has not started has no receipts yet. One found here was not written by this runner.
        if (job.Progress.Activities.Count == 0)
            foreach (var stray in Directory.EnumerateFiles(visitFolder, "*" + StepRunner.ReceiptFile)) File.Delete(stray);
        workspace.Board.UpdateJob(job.Id, j =>
        {
            var progress = j.Progress;
            progress.Activities = step.Agents.ToDictionary(a => a.Id, _ => Verdict.Pending);
            progress.Icons = step.Agents.ToDictionary(a => a.Id, a => a.Icon);
            progress.StepName = step.Name;
        });
        var members = () => Steps.RunMembersAsync(definition, job, step, visitFolder, token);
        var reports = usesRepository && step.Agents.All(a => a.Access == SkillProfile.ReadOnly)
            ? await Steps.LeavingWorktreeUntouchedAsync(job.Id, worktree, step.Name, token, members)
            : await members();
        await SaveStepContextAsync(job, requiresWorktree: usesRepository, token);
        return reports;
    }

    /// <summary>Send the card where the outcome of its step leads: into another step, to another board,
    /// to an end state, or to its owner when the route needs an answer or the outcome has no route.</summary>
    private Card RouteAfter(Card job, RouteScope scope, StepDefinition step, IReadOnlyList<MemberReport> reports)
    {
        var decided = Decide(step, reports);
        return _questions.KeepQuestion(workspace.Board.UpdateJob(job.Id, j =>
        {
            j.Assignment = null;
            FollowRoute(j, scope, step, decided);
        }));
    }

    private async Task<(string Worktree, Card Job)> PrepareStepWorkspaceAsync(BoardDefinition definition, Card job, CancellationToken token)
    {
        if (!definition.Board.UsesRepository)
        {
            var folder = Steps.WorkingFolder(definition, job);
            Directory.CreateDirectory(folder);
            var cleared = job.DiscardUnfinishedWork ? workspace.Board.UpdateJob(job.Id, j => j.DiscardUnfinishedWork = false) : job;
            return (folder, cleared);
        }
        var worktree = await _worktrees.AttachAsync(job, token);
        if (!job.DiscardUnfinishedWork) return (worktree, job);
        await _worktrees.DiscardUnfinishedWorkAsync(worktree, job.Branch, token);
        return (worktree, workspace.Board.UpdateJob(job.Id, j => j.DiscardUnfinishedWork = false));
    }

    /// <summary>Close a waiting or interrupted card on its owner's word. The caller handles cleanup.
    /// Refused when the card is no longer as <paramref name="request"/>'s guard saw it.</summary>
    internal static void Cancel(BoardRuntime store, Card job, CancelRequest request)
    {
        // Checked before the lease too: a card with a live runner gets the action's own message, not the lease's.
        CardAction.Cancel.Require(job);
        // The runner owns this lease until all step work has finished.
        using var lease = CardStore.RunnerLease(store.JobDirectory(job.Id));
        store.Board.UpdateJob(job.Id, j =>
        {
            CardAction.Cancel.Require(j);
            if (j.Workflow is not { } progress || (progress.CurrentWorkspace ?? request.Home) != request.ExpectedWorkspace || request.Guard?.Matches(j) == false)
                throw new InvalidOperationException("The card is no longer available for this decision.");
            j.Stage = Stage.Rejected;
            j.Decision = "cancelled";
            j.Note = "Cancelled by user.";
            j.Ended = DateTimeOffset.Now;
            j.StopRuns();
            progress.PausedAt = progress.Rework = progress.Destination = progress.PendingWorkspace = progress.PendingStep = progress.QuestionColumn = null;
            progress.Activities.Clear();
            j.Log("Cancelled by user");
        });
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
            _file = Path.Combine(jobDirectory, FileName);
            // A request nobody was running to hear is not meant for this run.
            File.Delete(_file);
            _source = CancellationTokenSource.CreateLinkedTokenSource(token);
            Token = _source.Token;
            _ = WatchAsync(Token);
        }

        public CancellationToken Token { get; }
        public bool Requested { get; private set; }

        private async Task WatchAsync(CancellationToken token)
        {
            try
            {
                while (true)
                {
                    await Task.Delay(Every, token);
                    if (!File.Exists(_file)) continue;
                    try { File.Delete(_file); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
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
        }
    }

}
