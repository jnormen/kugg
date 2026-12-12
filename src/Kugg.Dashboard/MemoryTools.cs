using System.ComponentModel;
using System.Text.RegularExpressions;
using Kugg.Boards;
using Kugg.Engine;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Kugg.Dashboard;

/// <summary>Standing board decisions (<c>memory/</c>) over MCP: inspect what a board already
/// remembers and save owner-approved rules from a retrospective.</summary>
[McpServerToolType]
internal sealed partial class MemoryTools(BoardIndex index)
{
    private const int MaxBodyChars = 100_000;
    private static readonly Lock WriteGate = new();

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase)]
    private static partial Regex ReservedWindowsName();

    [McpServerTool(Name = "list_memory", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Every standing memory note on a board (its ID, title, body, originating card, step and date). Agents on the board follow these notes automatically.")]
    public IReadOnlyList<MemoryNoteSummary> ListMemory(
        [Description("The board's ID from list_boards.")] string board) =>
        McpErrors.Explained(() => List(board));

    private IReadOnlyList<MemoryNoteSummary> List(string board)
    {
        var source = FindBoard(board);
        var folder = BoardFolders.DirectoryFor(source.Repo.Path, source.BoardKey);
        return [.. BoardMemory.Notes(folder).Select(n => new MemoryNoteSummary(n.Id, n.Title, n.Body, n.Card, n.Step, n.Date, n.Asked))];
    }

    [McpServerTool(Name = "save_memory", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Create or update a standing memory note on a board so future cards follow it automatically. Call this only after the owner explicitly approves the rule text (for example after a board retrospective).")]
    public MemoryNoteSummary SaveMemory(
        [Description("The board's ID from list_boards.")] string board,
        [Description("Kebab-case note ID (file name without .md), e.g. 'prefer-real-fixtures'.")] string id,
        [Description("Short heading for the memory note.")] string title,
        [Description("Concise Markdown rule text future agents on the board will follow.")] string body,
        [Description("Optional card ID or source label (e.g. 'retrospective' or '012-fix-auth').")] string? card = null,
        [Description("Optional step or area name (e.g. 'review' or 'retrospective').")] string? step = null) =>
        McpErrors.Explained(() => Save(board, id, title, body, card, step));

    private MemoryNoteSummary Save(string board, string id, string title, string body, string? card, string? step)
    {
        var source = FindBoard(board);
        var cleanId = id?.Trim() ?? "";
        if (!BoardDefinition.IsId(cleanId) || cleanId.Length > 100 || ReservedWindowsName().IsMatch(cleanId))
            throw new McpException("Invalid memory ID: use kebab-case letters, digits, and hyphens (up to 100 characters).");
        var cleanTitle = title?.ReplaceLineEndings(" ").Trim() ?? "";
        var cleanBody = body?.Trim() ?? "";
        if (cleanTitle.Length == 0 || cleanBody.Length == 0)
            throw new McpException("Both title and body are required to save a memory note.");
        if (cleanBody.Length > MaxBodyChars)
            throw new McpException($"Memory note body is too large (max {MaxBodyChars} characters).");

        var boardFolder = BoardFolders.DirectoryFor(source.Repo.Path, source.BoardKey);
        var memoryDir = Path.Combine(boardFolder, "memory");
        var path = Path.Combine(memoryDir, cleanId + ".md");
        var content = MemoryNote.Compose(
            string.IsNullOrWhiteSpace(card) ? "retrospective" : card.Trim(),
            string.IsNullOrWhiteSpace(step) ? "retrospective" : step.Trim(),
            DateTime.Now,
            cleanTitle,
            question: null,
            answer: cleanBody);
        var parsed = MemoryNote.Parse(cleanId, content);

        lock (WriteGate)
        {
            BoardFolders.CheckTarget(source.Repo.Path, path);
            Directory.CreateDirectory(memoryDir);
            var tmp = Path.Combine(memoryDir, $".{cleanId}.{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(tmp, content);
                File.Move(tmp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }
        return new(parsed.Id, parsed.Title, parsed.Body, parsed.Card, parsed.Step, parsed.Date, parsed.Asked);
    }

    private BoardSource FindBoard(string board) =>
        index.Find(board) ?? throw new McpException($"No board '{board}'. Ask list_boards for the IDs.");
}

internal sealed record MemoryNoteSummary(
    string Id,
    string Title,
    string Body,
    string? Card,
    string? Step,
    string? Date,
    string? Asked);
