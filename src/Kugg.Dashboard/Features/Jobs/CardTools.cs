using System.ComponentModel;
using Kugg.Dashboard.Features.Access;
using Kugg.Dashboard.Infrastructure.Mcp;
using Kugg.Features.Repositories;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Kugg.Dashboard.Features.Jobs;

/// <summary>Starting and answering a card from an agent CLI over MCP. The dashboard runs the card,
/// as it runs one started on the page; the session only starts it, reads where it stands and
/// answers. Each tool answers at once with the card's turn: what it does now and what the CLI does.</summary>
[McpServerToolType]
internal sealed class CardTools(McpCards cards, IHttpContextAccessor http)
{
    [McpServerTool(Name = "create_card", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Start a job on any visible board. The dashboard runs it independently. Ask which workspace when several are visible and none was specified, even if a repository matches. Within it use the requested board, the only board or the sole board with an mcp trigger. Otherwise ask which board. Never guess a step.")]
    public Task<CardTurn> CreateCard(
        [Description("What the card should achieve, in the person's words. 'bug: …' makes it a bug.")] string request,
        [Description("Full ID from list_boards (workspace/board), or board ID in the selected workspace. No trigger required. Omit for an unambiguous default.")] string? board = null,
        [Description("Workspace ID from list_workspaces. A full board ID already specifies it.")] string? workspace = null,
        [Description("Exact step ID on this board, only when explicitly requested. Omit to start at the first work step in board order.")] string? step = null,
        [Description("The harness (agent CLI) the card's inheriting steps run on: the one this session runs in. Omit for the first eligible runner's advertised tool.")] string? cli = null,
        [Description("The model the card's inheriting steps run on: this session's own model ID. Omit for Automatic.")] string? model = null,
        [Description("Where the request came from: a ticket key or a URL, one word.")] string? reference = null,
        [Description("Use the attached identity from list_workspaces for the chosen workspace. If the project from 'kugg checkout' is missing, ask permission for attach_repository first. Outside Git omit repo and baseBranch unless explicitly selected.")] string? repo = null,
        [Description("True to hand the card to the team's runner instead of the person's own. Only when the person asks, and only on a server that hands its work to runners.")] bool team = false,
        [Description("Who starts the card: the output of 'git config user.name' in this repository. The person's own worker takes the card by this name.")] string? startedBy = null,
        [Description("The branch the card starts from: baseBranch from 'kugg checkout'. It must exist on origin. Leave out for origin's default branch.")] string? baseBranch = null,
        [Description("IDs returned by 'kugg attach <file>' for images, PDFs or text files the person wants the card to have. Never put file contents here.")] string[]? attachments = null,
        [Description("Other repositories of the workspace that the same job also changes, as identities from list_workspaces. Each gets its own worktree and branch. repo names the one the job starts in.")] string[]? otherRepositories = null,
        [Description("What the job is about in one or two words each, such as Security or Payments, to sort the board by. The person's own or the ticket's tags, else one or two you pick from the request. Reuse the board's tags from list_boards when they fit. Never ask about it. Omit when no subject is clear.")] string[]? tags = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.ExplainedAsync(() =>
        {
            var verified = SharedIdentity.Starter(http.HttpContext);
            return cards.CreateAsync(board, request, new(cli, model, reference, team, startedBy, verified)
                { Workspace = workspace, Step = step, Attachments = attachments ?? [], OtherRepositories = otherRepositories ?? [], Tags = tags ?? [] },
                BuildOrigin(repo, baseBranch, verified ?? startedBy), cancellationToken);
        });

    [McpServerTool(Name = "take_over_card", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Claim and start a card that has no active agent — one created on the dashboard waiting for a CLI, or a stopped, failed, or waiting-for-runner card. Binds it to this CLI, owner and repository and starts it.")]
    public Task<CardTurn> TakeOverCard(
        [Description("The board's ID from list_boards.")] string board,
        [Description("The card's ID from list_cards.")] string card,
        [Description("Optional runner tool ID. Omit for the first eligible runner's advertised tool. An explicit choice is required on the runner.")] string? cli = null,
        [Description("The model the card starts on when a step names none; leave out for the CLI's own.")] string? model = null,
        [Description("Use the identity from 'kugg checkout' (Git root without a remote) only if attached to this workspace and the card has no repository.")] string? repo = null,
        [Description("Who takes over the card: the output of 'git config user.name' in this repository. The person's own worker takes the card by this name.")] string? startedBy = null,
        [Description("The branch the card starts from: baseBranch from 'kugg checkout'. It must exist on origin. Leave out if the card already has a base branch, or for origin's default branch.")] string? baseBranch = null,
        [Description("True to hand the card to the team's runner instead of the person's own. Only when the person asks.")] bool team = false,
        [Description("Optional instructions for the agent to follow when continuing an interrupted or failed step.")] string? instructions = null,
        [Description("True to discard uncommitted files in the card's runner worktree and retry the step from a clean branch. Only when the owner asks to discard unfinished work.")] bool discardUnfinishedWork = false,
        [Description("For a live card waiting for a runner, copy queuedAssignment from get_card. A stale assignment cannot be claimed.")] string? queuedAssignment = null,
        [Description("True to leave a colleague's unpushed commits on their computer and redo the work from the step where they began. The request and finished planning are kept. Only after the person chose this over waiting for the colleague.")] bool startOver = false,
        [Description("Only after explicit consent to lose access to the private draft and redo the step from the shared commit, copy restartWithoutDraft from get_card. Local files are preserved.")] string? restartWithoutDraft = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.ExplainedAsync(() =>
        {
            var verified = SharedIdentity.Starter(http.HttpContext);
            return cards.TakeOverAsync(board, card,
                new(new(cli, model, null, team, startedBy, verified), BuildOrigin(repo, baseBranch, verified ?? startedBy), new(instructions, discardUnfinishedWork), queuedAssignment, restartWithoutDraft, startOver),
                cancellationToken);
        });

    [McpServerTool(Name = "settle_old_work", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Decide about work that a finished card left on a computer and that was never pushed: oldWork in get_card. Ask its owner first. Throwing it away cannot be undone.")]
    public Task<string> SettleOldWork(
        [Description("The board's ID from list_boards.")] string board,
        [Description("The card's ID from list_cards.")] string card,
        [Description("True to remove the worktree and its branch from that computer. False to keep them there and stop asking.")] bool throwAway,
        [Description("runnerId from oldWork. Leave out when there is one entry.")] string? runner = null) =>
        McpErrors.ExplainedAsync(() => cards.SettleOldWorkAsync(board, card, new(runner, throwAway, SharedIdentity.Starter(http.HttpContext))));

    [McpServerTool(Name = "resume_card_here", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Resume an interrupted personal card on this computer through kugg mcp. Use the exact values copied from the dashboard. Keeps the owner, agent and repository. Never fall back to another tool on failure.")]
    public Task<CardTurn> ResumeCardHere(
        [Description("Full board ID from the copied command.")] string board,
        [Description("Card ID from the copied command.")] string card,
        [Description("Dashboard origin from the copied command.")] string server,
        [Description("Exact interruption timestamp from the copied command.")] DateTimeOffset interruptedAt) =>
        McpErrors.ExplainedAsync(() => cards.ResumeHereAsync(board, card, server, interruptedAt,
            SharedIdentity.RunnerHint(http.HttpContext)));

    [McpServerTool(Name = "resume_card", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Run a card again that failed (from the step that failed), that its owner stopped, or whose run was interrupted. Only when the person asks for it.")]
    public Task<CardTurn> ResumeCard(
        [Description("The board's ID from list_boards.")] string board,
        [Description("The card's ID from list_cards.")] string card,
        [Description("Optional instructions telling the agent what to do differently on this retry.")] string? instructions = null,
        [Description("True to discard uncommitted files in the card's runner worktree and retry the step from a clean branch. Only when the owner asks to discard unfinished work.")] bool discardUnfinishedWork = false,
        CancellationToken cancellationToken = default) =>
        McpErrors.ExplainedAsync(() => cards.ResumeAsync(board, card, cancellationToken, new(instructions, discardUnfinishedWork)));

    [McpServerTool(Name = "answer_card", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Answer the question a card waits on, in the person's words. The card then goes on by itself.")]
    public Task<CardTurn> AnswerCard(
        [Description("The board's ID from list_boards.")] string board,
        [Description("The card's ID.")] string card,
        [Description("The person's answer.")] string answer,
        [Description("True to send the card back for the changes the answer asks for, where the question offers that.")] bool rework = false,
        [Description("The visit returned with the question. Prevents a late reply from answering a later question.")] int? visit = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.ExplainedAsync(() => cards.AnswerAsync(board, card, answer, new(rework, visit, SharedIdentity.Starter(http.HttpContext)), cancellationToken));

    [McpServerTool(Name = "wait_card", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Follow a running card directly over MCP without leaving chat or opening another terminal. Streams live stage transitions, tool activity and completed step summaries via MCP notifications/progress, and returns as soon as the card needs an answer, completes a step, finishes, or the wait window elapses (default 45s). Pass the returned stepCount and eventCount as afterSteps and afterEvents on the next call.")]
    public Task<CardWaitTurn> WaitCard(
        RequestContext<CallToolRequestParams> request,
        [Description("The board's ID from list_boards or create_card.")] string board,
        [Description("The card's ID from create_card or list_cards.")] string card,
        [Description("Maximum seconds to wait before returning a live status update (1-300, default 45 to stay below MCP client timeouts).")] int seconds = 45,
        [Description("Completed step count from the previous wait_card result (0 on the first call) so only new steps are reported.")] int afterSteps = 0,
        [Description("Event count from the previous wait_card result (0 on the first call) so only new events are reported.")] int afterEvents = 0,
        [Description("True (default) to return as soon as a step finishes so chat shows step-by-step summaries; false to wait until the card settles or seconds elapses.")] bool stopOnStep = true,
        CancellationToken cancellationToken = default)
    {
        // Await each send so the final tool response cannot overtake the last notification.
        var count = 0;
        Func<string, Task>? notify = request.Params?.ProgressToken is { } token
            ? line => request.Server.NotifyProgressAsync(token,
                new ProgressNotificationValue { Progress = ++count, Message = line }, cancellationToken: cancellationToken)
            : null;
        return McpErrors.ExplainedAsync(() => cards.WatchAsync(board, card,
            new(seconds, afterSteps, afterEvents, stopOnStep, notify), cancellationToken));
    }

    private static CardRepository.Origin? BuildOrigin(string? repo, string? baseBranch, string? startedBy)
    {
        if (repo == null) return null;
        var owner = string.IsNullOrWhiteSpace(startedBy) ? null : startedBy.Trim();
        return new CardRepository.Origin(baseBranch?.Trim() ?? "", owner, repo);
    }

    [McpServerTool(Name = "stop_card", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Stop a running card so it pauses and can be resumed later, or set cancel=true to permanently cancel a waiting, stopped or failed card.")]
    public Task<CardTurn> StopCard(
        [Description("The board's ID from list_boards.")] string board,
        [Description("The card's ID from list_cards.")] string card,
        [Description("False (default) to stop a running card; true to permanently cancel a card that is not currently running.")] bool cancel = false,
        CancellationToken cancellationToken = default) =>
        McpErrors.ExplainedAsync(() => cards.StopAsync(board, card, cancel, cancellationToken));
}
