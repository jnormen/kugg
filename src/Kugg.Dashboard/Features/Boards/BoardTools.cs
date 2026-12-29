using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Kugg.Dashboard.Features.Insights;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Dashboard.Infrastructure.Mcp;
using Kugg.Domain.Cards;
using Kugg.Features.Actions;
using Kugg.Infrastructure.Storage;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Kugg.Dashboard.Features.Boards;

/// <summary>The boards over MCP, for an agent CLI (Claude Code, Codex, Copilot) that works on a card:
/// which boards there are, the cards on one, one card in full, its report files and diff, and what
/// a step asks for. They only read; they answer from the same <see cref="BoardIndex"/> as the
/// dashboard's page. A board or card that does not exist is an <see cref="McpException"/>: its
/// message reaches the agent, and says which tool lists the IDs.</summary>
[McpServerToolType]
internal sealed class BoardTools(BoardIndex index, CardFilesApi filesApi)
{
    /// <summary>How many of a card's latest events <see cref="GetCard"/> returns.</summary>
    internal const int RecentEvents = 30;

    /// <summary>Cap returned file or diff text so one call never overflows an MCP client's context.</summary>
    private const int MaxContentChars = 200_000;

    [McpServerTool(Name = "list_boards", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Visible boards with full IDs, workspace, name, first work step (start), columns, step IDs, triggers, card counts and the tags its cards use. Any board can receive create_card. The mcp trigger identifies a preferred board when none is specified.")]
    public IReadOnlyList<BoardSummary> ListBoards() => McpErrors.Explained(Boards);

    private IReadOnlyList<BoardSummary> Boards()
    {
        var boards = index.All();
        var errors = new Dictionary<string, string>();
        var cards = BoardIndex.CardsByBoard(boards, errors);
        return [.. boards.Select(board =>
        {
            var definition = BoardIndex.Definition(board, out var error);
            return new BoardSummary(
                board.Id, board.Workspace.Id, definition?.Board.Name ?? board.BoardKey, definition?.McpEntryStep(),
                [.. definition?.Board.Columns.Select(c => new ColumnSummary(c.Name, c.Steps, c.States, [.. c.Triggers.Select(t => t.Source)])) ?? []],
                cards[board.Id].GroupBy(c => c.Job.Stage).OrderBy(g => g.Key, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Count()),
                error ?? errors.GetValueOrDefault(board.Id), CardTags.InUse(cards[board.Id].Select(c => c.Job)));
        })];
    }

    [McpServerTool(Name = "list_cards", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The cards on one board, newest first: ID, title, type, tags, stage, assigned CLI, whether its runner is alive, whether it waits for a CLI takeover (awaitingTakeover / canTakeOver), and the question it waits on when it waits for a person.")]
    public IReadOnlyList<CardSummary> ListCards([Description("The board's ID from list_boards.")] string board) =>
        McpErrors.Explained(() => Cards(board));

    private IReadOnlyList<CardSummary> Cards(string board)
    {
        var boards = index.All();
        var source = boards.FirstOrDefault(b => b.Id == board) ?? throw new McpException($"No board '{board}'. Ask list_boards for the IDs.");
        var cards = BoardIndex.ReadAllCards(boards, source)[source.Id];
        return [.. cards.OrderByDescending(c => c.Job.Created).Select(c =>
        {
            var live = c.Job.Owner?.IsAlive() == true;
            return new CardSummary(
                Reference(source, c), c.Job.Title, c.Job.Type, c.Job.Stage, live,
                c.Job.Stage == Stage.NeedsHuman ? c.Job.Note : null, c.Job.StartedBy, c.Job.Tool,
                c.Job.AwaitingTakeover, CardHandoff.CanTakeOver(c.Job, live), c.Job.Created, c.Job.Updated, c.Job.Tags);
        })];
    }

    [McpServerTool(Name = "get_card", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One card in full: its request, type, stage and note, branch, reference, who started it, assigned CLI, whether it can be taken over, the actions it allows, its latest events, report files and structured learning report including rework, failures, cost and pull requests.")]
    public CardDetail GetCard(
        [Description("The board's ID from list_boards.")] string board,
        [Description("The card's ID from list_cards.")] string card) =>
        McpErrors.Explained(() => Card(board, card));

    private CardDetail Card(string board, string card)
    {
        var source = index.Find(board) ?? throw new McpException($"No board '{board}'. Ask list_boards for the IDs.");
        var found = index.CardOn(source, card, out var error);
        if (error != null) throw new McpException(error);
        if (found == null) throw new McpException($"No card '{card}' on board '{board}'. Ask list_cards for the IDs.");
        var job = found.Job;
        var live = job.Owner?.IsAlive() == true;
        var folder = found.Store.JobDirectory(job.Id);
        var files = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.md", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/'))
                .Where(f => !f.StartsWith("prompts/", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal).ToList()
            : [];
        return new CardDetail(
            card, job.Title, job.Type, job.Stage, job.Note, job.Branch, job.Base, job.Repo, job.Reference, job.StartedBy, job.Tool, live,
            job.AwaitingTakeover, CardHandoff.CanTakeOver(job, live),
            [.. CardAction.Available(job, live).Select(a => a.Id)],
            [.. job.Events.TakeLast(RecentEvents).Select(e => new CardEvent(e.At, e.Text))],
            files, job.Created, job.Updated, job.Ended, job.PublishedHead, job.Assignment?.RunnerName, job.Recovery?.SavedAt, job.RecoveryStatus,
            [.. job.Steps.Select(step => step.TraceId).OfType<string>().Distinct()], InsightsTools.Learning(job, DateTimeOffset.UtcNow),
            job.Interactions.FirstOrDefault(item => item.Action == "created")?.Actor, CardHandoff.Note(job, live),
            live ? CardHandoff.QueuedAssignment(job) : null, CardHandoff.RestartWithoutDraft(job, live), CardHandoff.UnpushedWork(job), job.OldWork, job.OtherRepositories?.Select(other => other.Repo).ToList(), job.Tags);
    }

    [McpServerTool(Name = "read_card_file", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Read one markdown report file (or agent log under logs/) of a card. Ask get_card for the card's file paths.")]
    public CardFileContent ReadCardFile(
        [Description("The board's ID from list_boards.")] string board,
        [Description("The card's ID from list_cards.")] string card,
        [Description("Relative file path within the card folder, as listed in get_card's files (e.g. 'spec.md', 'visit-1/review.md').")] string path) =>
        McpErrors.Explained(() => ReadFile(board, card, path));

    private CardFileContent ReadFile(string board, string card, string path)
    {
        if (index.Find(board) == null)
            throw new McpException($"No board '{board}'. Ask list_boards for the IDs.");
        if (string.IsNullOrWhiteSpace(card) || card.Contains('/') || card.Contains('\\') || card is "." or "..")
            throw new McpException($"No card '{card}' on board '{board}'. Ask list_cards for the IDs.");
        var clean = path.Trim().Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrWhiteSpace(clean))
            throw new McpException("Provide a relative file path from get_card's files list.");
        var (status, _, body) = filesApi.ReadJobFile(board, $"{card}/{clean}");
        if (status == 500) throw new McpException(Encoding.UTF8.GetString(body));
        if (status != 200)
            throw new McpException($"File '{clean}' was not found on card '{card}' of board '{board}'. Ask get_card for the available files.");
        var text = Encoding.UTF8.GetString(body);
        var truncated = text.Length > MaxContentChars;
        return new(board, card, clean, truncated ? TextPreview.Prefix(text, MaxContentChars) : text, truncated);
    }

    [McpServerTool(Name = "get_card_diff", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Get the unified git diff (and pull request URL when available) of what a card changed in its repository.")]
    public Task<CardDiffResult> GetCardDiff(
        [Description("The board's ID from list_boards.")] string board,
        [Description("The card's ID from list_cards.")] string card,
        CancellationToken cancellationToken = default) =>
        McpErrors.ExplainedAsync(() => ReadDiffAsync(board, card, cancellationToken));

    private async Task<CardDiffResult> ReadDiffAsync(string board, string card, CancellationToken token)
    {
        if (index.Find(board) == null)
            throw new McpException($"No board '{board}'. Ask list_boards for the IDs.");
        var (status, _, body) = await filesApi.ReadJobDiffAsync(board, card, token);
        if (status != 200)
            throw new McpException($"No diff available for card '{card}' on board '{board}': {Encoding.UTF8.GetString(body)}");
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var range = root.TryGetProperty("range", out var r) ? r.GetString() ?? "" : "";
        var patch = root.TryGetProperty("patch", out var p) ? p.GetString() ?? "" : "";
        var truncated = root.TryGetProperty("truncated", out var t) && t.ValueKind == JsonValueKind.True;
        var url = root.TryGetProperty("url", out var u) ? u.GetString() : null;
        if (patch.Length > MaxContentChars)
        {
            patch = TextPreview.Prefix(patch, MaxContentChars);
            truncated = true;
        }
        return new(board, card, range, patch, truncated, url);
    }

    [McpServerTool(Name = "get_step", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What one step of a board asks for: its name, selected inputs, named outputs and formats, runner action, repository mode, whether it is disabled, which outcome it follows while disabled, whether its agents run in parallel or in turn, each member with its primary skill, models and supporting skills, and where each outcome routes the card.")]
    public StepDetail GetStep(
        [Description("The board's ID from list_boards.")] string board,
        [Description("The step's ID, as list_boards lists it under a column.")] string step) =>
        McpErrors.Explained(() => Step(board, step));

    private StepDetail Step(string board, string step)
    {
        var source = index.Find(board) ?? throw new McpException($"No board '{board}'. Ask list_boards for the IDs.");
        var definition = BoardIndex.Definition(source, out var error)
            ?? throw new McpException($"Board '{board}' does not load: {error}");
        var found = definition.Steps.GetValueOrDefault(step)
            ?? throw new McpException($"No step '{step}' on board '{board}'. Steps: {string.Join(", ", definition.Steps.Keys)}.");
        return new StepDetail(
            found.Id, found.Name, found.Execution, found.Disabled, found.Disabled ? found.SkipOutcome : null, found.RetainBranch, found.Repository, found.Publication, found.ExclusiveTarget, found.AskAfterVisits, found.MaxReworkAttempts, found.Inputs,
            [.. found.Agents.Select(a => new StepAgent(a.Id, a.Action, a.Output, a.Format, a.Skill, a.Name, a.Description, a.Models.Count > 0 ? a.Models : found.Models, [.. a.SupportingSkills()]))],
            [.. found.Routes.Select(r => new StepRoute(r.Outcome, r.When, r.To, r.Approval != null, r.DelaySeconds, r.Measurement?.Rework == true))]);
    }

    /// <summary>A card's ID as the board it is on names it: a card that moved here from another
    /// board carries that board's name after a <c>~</c>, as on the dashboard.</summary>
    internal static string Reference(BoardSource board, StoredCard card) =>
        card.Source == board ? card.Job.Id : $"{card.Job.Id}~{card.Source.BoardKey}";
}

internal sealed record BoardSummary(string Id, string Workspace, string Name, string? Start,
    IReadOnlyList<ColumnSummary> Columns, IReadOnlyDictionary<string, int> CardsByStage, string? Error, IReadOnlyList<string>? Tags = null);

internal sealed record ColumnSummary(string Name, IReadOnlyList<string> Steps, IReadOnlyList<string> States, IReadOnlyList<string> Triggers);

internal sealed record CardSummary(string Id, string Title, string? Type, string Stage, bool Live, string? WaitingOn,
    string? StartedBy, string? Cli, bool AwaitingTakeover, bool CanTakeOver, DateTimeOffset Created, DateTimeOffset Updated, IReadOnlyList<string>? Tags = null);

internal sealed record CardDetail(string Id, string Title, string? Type, string Stage, string? Note, string Branch, string Base,
    string? Repo, string? Reference, string? StartedBy, string? Cli, bool Live, bool AwaitingTakeover, bool CanTakeOver,
    IReadOnlyList<string> Actions, IReadOnlyList<CardEvent> RecentEvents,
    IReadOnlyList<string> Files, DateTimeOffset Created, DateTimeOffset Updated, DateTimeOffset? Ended, string? PublishedHead, string? RunnerName,
    DateTimeOffset? RecoverySavedAt, string? RecoveryStatus, IReadOnlyList<string> TraceIds, LearningReport Learning,
    string? CreatedBy, string? HandoffNote, string? QueuedAssignment, string? RestartWithoutDraft, UnpushedWork? UnpushedWork = null, IReadOnlyList<OldWork>? OldWork = null, IReadOnlyList<string>? OtherRepositories = null, IReadOnlyList<string>? Tags = null);

internal sealed record CardFileContent(string Board, string Card, string Path, string Content, bool Truncated);

internal sealed record CardDiffResult(string Board, string Card, string Range, string Patch, bool Truncated, string? Url);

internal sealed record CardEvent(DateTimeOffset At, string Text);

internal sealed record StepDetail(string Id, string Name, string Execution, bool Disabled, string? WhenDisabled, bool RetainBranch, string Repository, string? Publication, bool ExclusiveTarget, int? AskAfterVisits, int? MaxReworkAttempts, IReadOnlyList<string> Inputs, IReadOnlyList<StepAgent> Agents, IReadOnlyList<StepRoute> Routes);

internal sealed record StepAgent(string Id, string? Action, string? Output, string? Format, string? Skill, string? Name, string? Description, IReadOnlyList<string> Models,
    IReadOnlyList<string> Skills);

internal sealed record StepRoute(string Outcome, string? When, string To, bool NeedsApproval, int? DelaySeconds, bool Rework);
