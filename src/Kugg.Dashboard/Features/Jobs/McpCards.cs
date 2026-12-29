using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using Kugg.Dashboard.Features.Runners;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;

namespace Kugg.Dashboard.Features.Jobs;

/// <summary>Where a card stands, and what the agent CLI that asked does next.</summary>
/// <param name="Status"><c>working</c>: the dashboard runs the card. <c>waiting</c>: the card waits
/// for an answer. <c>done</c>, <c>failed</c>, <c>stopped</c>: the card left the line or stands still.</param>
/// <param name="Next">What the CLI does now, in words: the turn explains itself.</param>
/// <param name="Question">What a waiting card asks.</param>
/// <param name="Note">How a card that no longer runs ended or why it stands still.</param>
/// <param name="Url">The dashboard's address, where the person follows and answers the card.</param>
internal sealed record CardTurn(string Board, string Card, string Stage, string Status, string Next, string Url,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Question = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Visit = null);

/// <summary>Result of MCP <c>wait_card</c>: the card's current turn together with newly emitted milestone
/// lines, the active agent's current action and cursors for the next <c>wait_card</c> call.</summary>
internal sealed record CardWaitTurn(
    string Board,
    string Card,
    string Stage,
    string Status,
    string Next,
    string Url,
    IReadOnlyList<string> Progress,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActiveAction = null,
    int StepCount = 0,
    int EventCount = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Question = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Visit = null);

/// <summary>Execution dependencies shared by MCP card operations.</summary>
internal sealed record CardExecutionHost(IAgentRunner? Agents, IStepExecutor Steps, bool ExternalRunnersOnly = false);

/// <summary>Cards an agent CLI starts and answers over MCP. The dashboard runs such a card as it runs
/// one started on the page: in this process, with an agent CLI it starts without a window. The
/// session that asked is free at once: no call waits for the card's work.</summary>
internal sealed class McpCards(BoardIndex index, CardRuns runs, string url, CardExecutionHost host)
{
    private const int StopWaitSeconds = 5;
    private const int StopPollMilliseconds = 100;

    /// <summary>How often a wait looks at the card.</summary>
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(500);

    /// <summary>The run of each card this class started and that has not ended, by its job folder.</summary>
    private readonly ConcurrentDictionary<string, Task> _running = new();

    internal sealed record LaunchOptions(string? Cli, string? Model, string? Reference, bool Team,
        string? StartedBy = null, string? VerifiedStarter = null)
    {
        internal string? Workspace { get; init; }
        internal string? Step { get; init; }
        internal IReadOnlyList<string> Attachments { get; init; } = [];
        internal IReadOnlyList<string> OtherRepositories { get; init; } = [];
        internal IReadOnlyList<string> Tags { get; init; } = [];

        internal string? Starter(CardRepository.Origin? source) =>
            VerifiedStarter ?? (string.IsNullOrWhiteSpace(StartedBy) ? source?.StartedBy : StartedBy.Trim());
    }

    /// <summary>Optional guidance or worktree cleanup passed when resuming or taking over a card.</summary>
    public sealed record RetryOptions(string? Instructions = null, bool DiscardUnfinishedWork = false);

    internal sealed record TakeOverRequest(LaunchOptions Launch, CardRepository.Origin? Source = null,
        RetryOptions? Retry = null, string? QueuedAssignment = null, string? RestartWithoutDraft = null, bool StartOver = false);

    internal sealed record AnswerOptions(bool Rework = false, int? Visit = null, string? AnsweredBy = null);

    private BoardSource Destination(string? workspace, string? board)
    {
        if (board?.Contains('/') == true)
        {
            var target = BoardLayout(board);
            if (workspace != null && target.Workspace.Id != workspace)
                throw new InvalidDataException($"Board '{board}' does not belong to workspace '{workspace}'.");
            return target;
        }
        if (workspace == null)
        {
            var visible = index.Workspaces();
            if (visible.Count == 0) throw new InvalidDataException("No visible workspace. Check list_workspaces.");
            if (visible.Count > 1) throw new InvalidDataException("Ask which workspace to use. Offer the choices from list_workspaces.");
            workspace = visible[0].Id;
        }
        if (board != null) return BoardLayout($"{workspace}/{board}");

        var choices = index.All().Where(b => b.Workspace.Id == workspace).ToList();
        if (choices.Count == 0) throw new InvalidDataException($"No visible board in workspace '{workspace}'. Check list_boards.");
        if (choices.Count == 1) return choices[0];
        var preferred = choices.Where(b =>
        {
            var definition = BoardIndex.Definition(b, out var error) ?? throw new InvalidDataException(error);
            return definition.Board.Columns.Any(c => c.Triggers.Any(t => t.Source == ColumnTrigger.Mcp));
        }).ToList();
        if (preferred.Count == 1) return preferred[0];
        throw new InvalidDataException($"Ask which board to use in workspace '{workspace}'. Offer the choices from list_boards.");
    }

    public async Task<CardTurn> CreateAsync(string? boardId, string request, LaunchOptions options, CardRepository.Origin? source,
        CancellationToken token)
    {
        var board = Destination(options.Workspace, boardId);
        var starter = options.Starter(source);
        var origin = await ResolveOriginAsync(board, source, starter, token);
        var root = board.Workspace.RepositoryRoot ?? board.Workspace.Folder;
        var tool = AgentTool(options.Cli);
        var id = await Cards.CreateAsync(new(root, board.BoardKey, request.Trim())
        {
            Model = options.Model, Tool = tool, Reference = options.Reference, VerifiedStarter = options.VerifiedStarter, RequestedBy = starter,
            Source = ColumnTrigger.Mcp, McpStep = options.Step, SourceCli = options.Cli, TeamRuns = options.Team, Runners = host.ExternalRunnersOnly, Origin = origin,
            Attachments = options.Attachments, OtherRepositories = options.OtherRepositories, Tags = options.Tags,
        }, token);
        // A card without its repository waits for the answer; there is nothing to run yet.
        if (CardStore.Runtime(root, board.BoardKey).Board.Find(id)?.AwaitingRepositoryAt == null)
            await StartAsync(Find(board.Id, id), new(root, board.BoardKey, id) { Agents = host.Agents, Steps = host.Steps });
        // A card that fails or asks at once (a model its agent CLI does not have, a first question) says
        // so in this answer: a session that cannot be woken later would otherwise never hear of it.
        return await WaitAsync(board.Id, id, FirstLook, token);
    }

    // A board can be read through any checkout in the workspace. Only the caller
    // or a repository-bound workspace can choose the card's repository.
    private async Task<CardRepository.Origin?> ResolveOriginAsync(
        BoardSource board, CardRepository.Origin? source, string? starter, CancellationToken token)
    {
        CardRepository.Origin? withoutRepo = starter is { Length: > 0 } ? new("", starter, "") : null;
        if (source == null) return withoutRepo;
        ValidateOrigin(source);
        var caller = RepoAddress.Identity(source.Repo);
        var checkout = board.Workspace.RepositoryRoot != null || !index.VisibilityConfigured
            ? CardRepository.CheckoutOf(caller, board.Repo.Path) : null;
        if (checkout != null)
        {
            if (!WorkspaceRepos.Is(WorkspaceRepo.At(checkout), caller))
                throw new ModelContextProtocol.McpException("The selected repository no longer matches this checkout.");
            var local = await CardRepository.OriginAsync(checkout, token)
                ?? throw new ModelContextProtocol.McpException("The selected checkout is no longer available.");
            return local with { Base = source.Base.Length > 0 ? source.Base : local.Base, StartedBy = starter ?? local.StartedBy };
        }
        if (host.ExternalRunnersOnly && board.Workspace.RepositoryRoot == null)
        {
            if (WorkspaceRepos.Of(board.Workspace).Any(r => r.Identity == caller))
                return source with { Repo = caller, StartedBy = starter };
            throw new ModelContextProtocol.McpException(
                $"{caller} is not attached to {board.Workspace.Name}. Ask before using attach_repository. Do not retry without the repository.");
        }
        throw new ModelContextProtocol.McpException(
            $"{caller} is not one of {board.Workspace.Name}'s repositories on this machine. Add it under Settings › Workspaces in the dashboard, then try again.");
    }

    /// <summary>How many seconds a new card is watched before its first turn is given.</summary>
    internal int FirstLook { get; init; } = 5;

    /// <summary>Claim a card that has no active agent (unclaimed, stopped, failed, or waiting for a runner)
    /// and start it with this CLI, owner and repository.</summary>
    public async Task<CardTurn> TakeOverAsync(string boardId, string cardId, TakeOverRequest request, CancellationToken token)
    {
        var options = request.Launch;
        var card = await WaitForReleaseAsync(Find(boardId, cardId), token);
        ValidateTakeOverEligible(cardId, card.Job, request);
        var tool = AgentTool(options.Cli);
        var starter = options.Starter(request.Source);
        var (repoId, baseBranch) = await ResolveTakeOverRepositoryAsync(card, request.Source, token);
        RequireSameRepository(card.Board.Workspace, card.Job, repoId);
        card = await WithdrawQueuedAsync(card, request.QueuedAssignment, token);
        var update = new TakeOverUpdate(tool, request, starter, repoId, baseBranch);
        await StartAsync(card, RetryRequest(card, request.Retry, tool) with
        {
            AdmissionToken = token,
            TakeOver = job =>
            {
                if (job.Updated != card.Job.Updated || job.Progress.Visit != card.Job.Progress.Visit || job.Owner?.IsAlive() == true)
                    throw new InvalidOperationException("The card changed before takeover. Refresh its status.");
                ApplyTakeOverFields(card.Board.Workspace, job, update);
            },
        });
        return await WaitAsync(boardId, cardId, FirstLook, token);
    }

    private static void ValidateTakeOverEligible(string cardId, Card job, TakeOverRequest request)
    {
        var options = request.Launch;
        if (request.RestartWithoutDraft != null)
        {
            if (request.RestartWithoutDraft != CardHandoff.RestartWithoutDraft(job, job.Owner?.IsAlive() == true) ||
                request.QueuedAssignment != null || request.Retry is { DiscardUnfinishedWork: true } or { Instructions: not null } ||
                (!options.Team && string.IsNullOrWhiteSpace(options.Starter(request.Source))))
                throw new ModelContextProtocol.McpException("Refresh get_card. Restart requires the current private draft and a named owner or team, without discard or instructions.");
        }
        else if (job.Recovery != null)
            throw new ModelContextProtocol.McpException("A recovery point is bound to this personal card. Use Resume in CLI or resume_card.");
        if (job.Ended != null)
            throw new ModelContextProtocol.McpException($"Card '{cardId}' has left the line: it is in {job.Stage}.");
        if (job.Stage == Stage.NeedsHuman && job.AwaitingRepositoryAt == null)
            throw new ModelContextProtocol.McpException($"Card '{cardId}' waits for an answer: use answer_card.");
        if (CardHandoff.UnpushedWork(job) is { } unpushed)
        {
            if (!request.StartOver && unpushed.Owner != options.Starter(request.Source))
                throw new ModelContextProtocol.McpException(
                    $"{unpushed.Explanation} Ask the person to choose: start over from '{unpushed.StartOverFrom}' (take_over_card with startOver: true), or wait for {unpushed.Owner ?? "that computer"}. Do not choose for them.");
            if (request.StartOver && unpushed.StartOverFrom == null)
                throw new ModelContextProtocol.McpException($"{unpushed.Explanation} It began on another board, so this card cannot start over. Wait, or start a new card.");
        }
        else if (request.StartOver)
            throw new ModelContextProtocol.McpException("This card has no unpushed work to start over from. Take it over without startOver.");
        if (options.Model != null && !BoardDefinition.ModelId(options.Model))
            throw new ModelContextProtocol.McpException("Invalid starting model.");
    }

    private sealed record TakeOverUpdate(string? Tool, TakeOverRequest Request, string? Starter, string? RepoId, string? BaseBranch)
    {
        internal LaunchOptions Options => Request.Launch;
    }

    private async Task<(string? RepoId, string? BaseBranch)> ResolveTakeOverRepositoryAsync(
        FoundCard card, CardRepository.Origin? source, CancellationToken token)
    {
        if (source == null) return (null, null);
        var origin = await ResolveOriginAsync(card.Board, source, null, token);
        return (origin?.Repo, origin?.Base);
    }

    private async Task<FoundCard> WithdrawQueuedAsync(FoundCard card, string? expected, CancellationToken token)
    {
        if (expected == null)
        {
            if (!IsRunning(card)) return card;
            throw new ModelContextProtocol.McpException("This card is live. Check get_card for queuedAssignment or explicitly stop an active run first.");
        }
        token.ThrowIfCancellationRequested();
        if (CardHandoff.QueuedAssignment(card.Job) != expected || host.Steps is not RunnerQueue queue ||
            !queue.TryWithdraw(expected))
            throw new ModelContextProtocol.McpException("The queued assignment changed. Refresh get_card before taking over.");
        var deadline = DateTimeOffset.UtcNow.AddSeconds(StopWaitSeconds);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var updated = Find(card.BoardId, card.Reference);
            if (!IsRunning(updated) && updated.Job.StoppedByOwner && updated.Job.Progress.Visit == card.Job.Progress.Visit)
                return updated;
            await Task.Delay(StopPollMilliseconds, token);
        }
        throw new ModelContextProtocol.McpException("The queue changed during takeover. Refresh get_card.");
    }

    private static void RequireSameRepository(WorkspaceInfo workspace, Card job, string? repository)
    {
        if (repository == null || job.Repo == null || job.Repo == repository) return;
        // A checkout registered before its first remote was identified by its local path.
        // Only a current registration of that exact path can establish the new identity.
        if (Path.IsPathRooted(job.Repo) && WorkspaceRepos.Of(workspace).Any(r =>
            WorkspaceRepos.SamePath(r.Path, job.Repo) && RepoAddress.Of(r.Path) == repository)) return;
        throw new ModelContextProtocol.McpException("This card already has a different repository.");
    }

    private static void ApplyTakeOverFields(WorkspaceInfo workspace, Card job, TakeOverUpdate update)
    {
        // A recovery point can arrive while a takeover waits for the old runner to stop.
        ValidateTakeOverEligible(job.Id, job, update.Request);
        if (update.Request.RestartWithoutDraft != null)
        {
            job.CleanStartHead = job.Recovery!.BaseHead;
            job.Recovery = null;
            job.RecoveryStatus = null;
            job.Progress.Visit++;
            job.Progress.Activities.Clear();
            job.Log($"Restart requested from {job.CleanStartHead} without the private draft. Original local edits were left in place.");
        }
        if (update.Request.StartOver) StartOver(job);
        job.Tool = update.Tool;
        job.AwaitingTakeover = false;
        job.TeamRuns = update.Options.Team;
        if (update.Options.Model != null) job.Progress.StartingModel = update.Options.Model;
        if (update.Starter is { Length: > 0 }) job.StartedBy = update.Starter;
        RequireSameRepository(workspace, job, update.RepoId);
        if (update.RepoId != null) job.Repo = update.RepoId;
        if (string.IsNullOrEmpty(job.Base) && update.BaseBranch is { Length: > 0 }) job.Base = update.BaseBranch;
        ResumeAwaitingRepository(job);
        job.Interactions.Add(new(DateTimeOffset.Now, "takeover", update.Starter));
        job.Log(FormatTakeOverLog(update));
    }

    // The earlier commits stay where they are. The card goes back to where they began, in a worktree of its own.
    private static void StartOver(Card job)
    {
        var (work, place) = (job.LocalWork!, job.WorkPlace);
        if (place != null) job.LeaveBehind(place);
        job.WorkPlace = null;
        job.LocalWork = null;
        job.OtherRepositories = job.OtherRepositories?.Select(other => other with { LocalHead = null }).ToList();
        job.WorkAttempt++;
        job.Stage = work.Step;
        job.FailedAt = job.Note = null;
        job.Assignment = null;
        job.Progress.Visit++;
        job.Progress.Activities.Clear();
        job.Log($"Started over from {work.Step}. The earlier commits stay on {place?.RunnerName ?? "the other computer"}.");
    }

    internal sealed record OldWorkChoice(string? RunnerId, bool ThrowAway, string? VerifiedPerson);

    /// <summary>Carry out what the owner of unpushed work decided about it. The computer removes it when it is next online.</summary>
    internal async Task<string> SettleOldWorkAsync(string boardId, string cardId, OldWorkChoice choice)
    {
        var card = Find(boardId, cardId);
        var entries = (card.Job.OldWork ?? []).Where(old => choice.RunnerId == null || old.RunnerId == choice.RunnerId).ToList();
        if (entries.Count == 0) throw new ModelContextProtocol.McpException($"Card '{cardId}' has no old work to decide about.");
        if (entries.Select(old => old.RunnerId).Distinct().Count() > 1)
            throw new ModelContextProtocol.McpException("Several computers have old work. Name one with runner.");
        var place = entries[0];
        if (choice.VerifiedPerson != null && place.Owner != null && choice.VerifiedPerson != place.Owner)
            throw new ModelContextProtocol.McpException($"Only {place.Owner} can decide about this work.");
        if (choice.ThrowAway)
        {
            if (host.Steps is not { } queue) throw new ModelContextProtocol.McpException("Connect a runner first.");
            foreach (var old in entries)
                queue.RequestCleanup(new(old.Repository, card.Job.Branch, card.Job.Base, card.Job.Id, null)
                    { WorkspaceId = card.Board.Workspace.Id, RunnerId = old.RunnerId, ThrowAway = true, CardDirectory = card.Store.StateDirectory });
        }
        await card.Store.Board.UpdateJobAsync(card.Job.Id, job =>
        {
            job.OldWork?.RemoveAll(old => old.RunnerId == place.RunnerId);
            if (job.OldWork is { Count: 0 }) job.OldWork = null;
            job.Log(choice.ThrowAway ? $"Chose to throw away the old work on {place.RunnerName}" : $"Chose to keep the old work on {place.RunnerName}");
        }, CancellationToken.None);
        return choice.ThrowAway ? $"{place.RunnerName} removes it the next time it is online." : $"It stays on {place.RunnerName}.";
    }

    private static void ResumeAwaitingRepository(Card job)
    {
        if (job.AwaitingRepositoryAt == null || string.IsNullOrEmpty(job.Repo)) return;
        job.Stage = job.AwaitingRepositoryAt;
        job.AwaitingRepositoryAt = null;
        job.Note = null;
    }

    private static string FormatTakeOverLog(TakeOverUpdate update)
    {
        var who = update.Starter is { Length: > 0 } ? $" by {update.Starter}" : "";
        var modelNote = update.Options.Model is { Length: > 0 } ? $" ({update.Options.Model})" : "";
        var tool = update.Tool is { } cli ? $" with {cli}" : "";
        return $"Taken over{who}{tool}{modelNote}";
    }

    private CardRequest RetryRequest(FoundCard card, RetryOptions? retry, string? tool = null) =>
        new(card.Board.Repo.Path, card.Board.BoardKey, card.Reference)
        {
            Tool = tool, Agents = host.Agents, Steps = host.Steps,
            Instructions = string.IsNullOrWhiteSpace(retry?.Instructions) ? null : retry.Instructions.Trim(),
            DiscardUnfinishedWork = retry?.DiscardUnfinishedWork == true,
        };

    private static void ValidateOrigin(CardRepository.Origin source)
    {
        if (IsInvalidRepositoryAddress(source.Repo))
            throw new ModelContextProtocol.McpException("Invalid repository address.");
        if (source.Base.Length > 0 && RunnerMatching.IsInvalidBranchName(source.Base))
            throw new ModelContextProtocol.McpException("Invalid base branch name.");
    }

    private static bool IsInvalidRepositoryAddress(string repo) =>
        string.IsNullOrWhiteSpace(repo) || repo.TrimStart().StartsWith('-') || repo.Any(char.IsControl);

    // A device change preserves the original card identity. In particular it must never
    // invoke takeover, which can rebind the owner, agent or repository.
    internal async Task<CardTurn> ResumeHereAsync(string boardId, string cardId, string server, DateTimeOffset interruptedAt, string? runnerId)
    {
        if (!string.Equals(server?.TrimEnd('/'), url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            throw new ModelContextProtocol.McpException("This command belongs to another server. Check your Kugg server selection.");
        if (!host.ExternalRunnersOnly || host.Steps is not RunnerQueue queue || string.IsNullOrEmpty(runnerId))
            throw new ModelContextProtocol.McpException("Use kugg mcp with a personal runner enabled on this computer.");
        var card = Find(boardId, cardId);
        if (card.Job.Updated != interruptedAt || card.BoardId != boardId || IsRunning(card))
            throw new ModelContextProtocol.McpException("This card has changed. Check its current state in Jobs.");
        var target = queue.ResumeTargets(card.Board, card.Job).FirstOrDefault(t => t.Id == runnerId)
            ?? throw new ModelContextProtocol.McpException("This computer cannot resume this card. Check Runners, Git name, checkout, agent CLI and recovery key.");
        await StartAsync(card, RetryRequest(card, null) with
        {
            Steps = queue.ResumeOn(target), Guard = new(card.Job.Progress.Visit, interruptedAt),
        });
        return Turn(boardId, cardId);
    }

    private async Task<FoundCard> WaitForReleaseAsync(FoundCard card, CancellationToken token)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(StopWaitSeconds);
        // A stop or failure is visible before the old run finishes closing. Returning
        // a working turn in this window would acknowledge a resume that never started.
        while ((card.Job.Stage == Stage.Failed || card.Job.StoppedByOwner) && IsRunning(card))
        {
            if (DateTimeOffset.UtcNow >= deadline)
                throw new ModelContextProtocol.McpException("The previous run is still closing. Retry once it stops.");
            await Task.Delay(StopPollMilliseconds, token);
            card = Find(card.BoardId, card.Reference);
        }
        return card;
    }

    /// <summary>Run a card again that failed, that its owner stopped or whose run was interrupted.</summary>
    public async Task<CardTurn> ResumeAsync(string boardId, string cardId, CancellationToken token, RetryOptions? retry = null)
    {
        var card = await WaitForReleaseAsync(Find(boardId, cardId), token);
        if (card.Job.Ended != null)
            throw new ModelContextProtocol.McpException($"Card '{cardId}' has left the line: it is in {card.Job.Stage}.");
        if (card.Job.AwaitingTakeover)
            throw new ModelContextProtocol.McpException($"Card '{cardId}' has no agent CLI yet: call take_over_card with this CLI, startedBy and any matching repository.");
        if (card.Job.Stage == Stage.NeedsHuman)
            throw new ModelContextProtocol.McpException($"Card '{cardId}' waits for an answer: use answer_card.");
        if (IsRunning(card))
        {
            if (!string.IsNullOrWhiteSpace(retry?.Instructions) || retry?.DiscardUnfinishedWork == true)
                throw new ModelContextProtocol.McpException($"Card '{cardId}' is already running. Call stop_card first if you want to resume with new instructions or discard unfinished work.");
            return Turn(boardId, cardId);
        }
        await StartAsync(card, RetryRequest(card, retry) with
        {
            Guard = new(card.Job.Progress.Visit, card.Job.Updated), AdmissionToken = token,
        });
        return Turn(boardId, cardId);
    }

    public async Task<CardTurn> AnswerAsync(string boardId, string cardId, string answer, AnswerOptions options, CancellationToken token)
    {
        var card = Find(boardId, cardId);
        if (card.Job.Stage != Stage.NeedsHuman)
            throw new ModelContextProtocol.McpException($"Card '{cardId}' does not wait for an answer: it is in {card.Job.Stage}.");
        await StartAsync(card, new(card.Board.Repo.Path, card.Board.BoardKey, card.Reference)
        {
            Agents = host.Agents, Steps = host.Steps, Answer = answer, AnsweredBy = options.AnsweredBy, Rework = options.Rework,
            AdmissionToken = token,
            Guard = new(options.Visit ?? card.Job.Progress.Visit, null),
        });
        return Turn(boardId, cardId);
    }

    /// <summary>Stop a running card (so it can be resumed later) or permanently cancel a non-running card.</summary>
    public async Task<CardTurn> StopAsync(string boardId, string cardId, bool cancel, CancellationToken token)
    {
        var card = Find(boardId, cardId);
        if (card.Job.Ended != null) return Turn(boardId, cardId);
        if (!cancel) return await StopRunningCardAsync(card, boardId, cardId);
        await CancelCardAsync(card, token);
        return Turn(boardId, cardId);
    }

    private async Task<CardTurn> StopRunningCardAsync(FoundCard card, string boardId, string cardId)
    {
        if (!IsRunning(card))
        {
            if (card.Job.StoppedByOwner) return Turn(boardId, cardId);
            throw new ModelContextProtocol.McpException($"Card '{cardId}' is not running (stage {card.Job.Stage}). Pass cancel=true to cancel it.");
        }
        var (refused, _) = await runs.StartAsync(accepted =>
            Cards.ExecuteAsync(new(card.Board.Repo.Path, card.Board.BoardKey, card.Reference)
            {
                Stop = true, Steps = host.Steps, Accepted = accepted,
            }, runs.Output, runs.ReportFailure, runs.Token));
        if (refused != null) throw new ModelContextProtocol.McpException(refused);
        return new(card.BoardId, card.Reference, card.Job.Stage, "stopping",
            "Stop requested. An offline runner may still be working. Check get_card before resuming.",
            url, Note: card.Job.Note);
    }

    private async Task CancelCardAsync(FoundCard card, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(runs.Token, token);
        var guard = new CardGuard(card.Job.Progress.Visit, card.Job.Stage == Stage.NeedsHuman ? null : card.Job.Updated);
        var (cancelRefused, cancelRun) = await runs.StartAsync(accepted =>
            Cards.ExecuteAsync(new(card.Board.Repo.Path, card.Board.BoardKey, card.Reference)
            {
                Cancel = true, Steps = host.Steps, Guard = guard, Accepted = accepted,
            }, runs.Output, runs.ReportFailure, lifetime.Token));
        if (cancelRefused != null) throw new ModelContextProtocol.McpException(cancelRefused);
        await cancelRun.WaitAsync(token);
    }

    /// <summary>Verify the board and card exist before starting a streaming HTTP response.</summary>
    public void EnsureExists(string boardId, string cardId) => _ = Find(boardId, cardId);

    /// <summary>Where the card stands once it needs its owner or no longer runs, or after
    /// <paramref name="seconds"/> while it still works. Without a limit the request is held for as
    /// long as the card works: the one who waits is a background command, not a model.
    /// When <paramref name="onProgress"/> is supplied, compact live progress lines are flushed as steps advance.</summary>
    public Task<CardTurn> WaitAsync(string boardId, string cardId, int? seconds, CancellationToken token,
        Func<string, Task>? onProgress = null) =>
        McpCardWatcher.WaitAsync(() => ReadSnapshot(boardId, cardId), new(Look, seconds, onProgress), token);

    /// <summary>Wait for a card over MCP, streaming live stage, tool and step-summary updates via
    /// <see cref="McpCardWatcher.WatchRequest.OnProgress"/> and returning as soon as the card settles, a new step finishes
    /// (when <see cref="McpCardWatcher.WatchRequest.StopOnStep"/> is true), or <see cref="McpCardWatcher.WatchRequest.Seconds"/> elapses.</summary>
    public Task<CardWaitTurn> WatchAsync(string boardId, string cardId, McpCardWatcher.WatchRequest request, CancellationToken token) =>
        McpCardWatcher.WatchAsync(() => ReadSnapshot(boardId, cardId), Look, request, token);

    private McpCardWatcher.CardSnapshot ReadSnapshot(string boardId, string cardId)
    {
        var found = Find(boardId, cardId);
        return new(found.Job, found.Folder, Turn(found));
    }

    /// <summary>A turn as the background command prints it for the session that reads it.</summary>
    public static string Text(CardTurn turn)
    {
        var text = new System.Text.StringBuilder($"Card {turn.Card} on {turn.Board}: {turn.Status} (stage {turn.Stage}).\n");
        if ((turn.Question ?? turn.Note) is { Length: > 0 } says) text.Append($"\n{says.Trim()}\n");
        if (turn.Visit is { } visit) text.Append($"\nVisit: {visit}\n");
        return text.Append($"\n{turn.Next}\nDashboard: {turn.Url}\n").ToString();
    }

    /// <param name="BoardId">The board the card is on now, and <paramref name="Reference"/> its ID there:
    /// a card a route sent to another board is <c>&lt;id&gt;~&lt;board it started on&gt;</c>.</param>
    private sealed record FoundCard(BoardSource Board, Card Job, BoardRuntime Store, string BoardId, string Reference)
    {
        internal string Folder => Store.JobDirectory(Job.Id);
    }

    private BoardSource BoardLayout(string boardId) =>
        index.Find(boardId) is { BoardKey: not null } board ? board
            : throw new ModelContextProtocol.McpException($"No board '{boardId}' with cards to run. Ask list_boards for the IDs.");

    private FoundCard Find(string boardId, string cardId)
    {
        var board = BoardLayout(boardId);
        if (CardStore.FindCard(board.Repo.Path, board.BoardKey, cardId, followMoves: true) is { } found)
        {
            var current = found.Job.Workflow?.CurrentWorkspace ?? found.Home;
            var target = current == board.BoardKey ? board : BoardLayout(board.IdOf(current));
            var store = CardStore.Runtime(board.Repo.Path, found.Home);
            var reference = current == found.Home ? found.Job.Id : $"{found.Job.Id}~{found.Home}";
            return new(target, found.Job, store, target.Id, reference);
        }
        throw new ModelContextProtocol.McpException($"No card '{cardId}' on board '{boardId}'. Ask list_cards for the IDs.");
    }

    private string? AgentTool(string? cli)
    {
        if (cli != null && !AgentCli.IsToolId(cli))
            throw new ModelContextProtocol.McpException("Name a runner tool or omit cli for automatic selection.");
        return cli ?? host.Agents?.Tool;
    }

    /// <summary>True while a runner in this process works on the card: one this class started, or one
    /// the page started (an answer given there), which the card's live owner shows.</summary>
    private bool IsRunning(FoundCard card) =>
        _running.TryGetValue(card.Folder, out var run) && !run.IsCompleted || card.Job.Owner?.IsAlive() == true;

    private async Task StartAsync(FoundCard card, CardRequest request)
    {
        var (refused, run) = await runs.StartAsync(accepted =>
            Cards.ExecuteAsync(request with { Accepted = accepted }, runs.Output, runs.ReportFailure, runs.Token));
        if (refused != null) throw new ModelContextProtocol.McpException(refused);
        _running[card.Folder] = run;
        _ = run.ContinueWith(ended => _running.TryRemove(KeyValuePair.Create(card.Folder, ended)), TaskScheduler.Default);
    }

    private CardTurn Turn(string boardId, string cardId) => Turn(Find(boardId, cardId));

    private CardTurn Turn(FoundCard card)
    {
        var job = card.Job;
        CardTurn Says(string status, string next, string? question = null, string? note = null, int? visit = null) =>
            new(card.BoardId, card.Reference, job.Stage, status, next, url, question, note, visit);
        if (IsRunning(card))
            return Says(McpCardWatcher.WorkingStatus,
                "The dashboard runs the card by itself: this session does none of its work. "
                + $"Tell the person the card's ID and the dashboard's address, then call wait_card(board: \"{card.BoardId}\", card: \"{card.Reference}\") "
                + "to stream live step progress in this session and receive its question or end directly over MCP. "
                + $"Scripts outside MCP can also stream {McpCardWatcher.WaitCommand(url, card.BoardId, card.Reference)}.");
        return job.Stage switch
        {
            Stage.NeedsHuman => Says("waiting", McpCardWatcher.WaitingNext(job), question: job.Note, visit: job.Progress.Visit),
            Stage.Failed => Says("failed",
                "The card failed: tell the person why (note). Leave it as it is. Only when the person asks to run it again, "
                + "call resume_card: it goes on from the step that failed.", note: job.Note),
            _ when job.Ended != null => Says("done",
                "The card has left the line: tell the person how it ended (stage and note). get_card lists its events and report files.", note: job.Note),
            _ when job.AwaitingTakeover => Says("waiting-for-cli",
                "The card was created without an agent CLI and waits to be claimed. Call take_over_card with this CLI and startedBy. Supply repo only for a matching checkout when the card has none.", note: job.Note),
            _ when job.StoppedByOwner => Says(StepStatus.Stopped,
                "The owner stopped this card on the dashboard: tell the person, and leave it stopped. Only when the person asks to run it again, "
                + "call resume_card.", note: job.Note),
            _ => Says(StepStatus.Stopped,
                "The card is not running: its run was interrupted, or it waits for its repository. Tell the person; resume_card runs it on when they ask.", note: job.Note),
        };
    }
}
