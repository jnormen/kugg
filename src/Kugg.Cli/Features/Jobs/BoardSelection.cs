using Kugg.Cli.Infrastructure.Client;
using Kugg.Cli.Infrastructure.Ui;
using Spectre.Console;

namespace Kugg.Cli.Features.Jobs;

internal static class BoardSelection
{
    public static BoardSnapshot? ResolveBoard(BoardsSnapshot snap, IAnsiConsole console, string? boardId)
    {
        var available = snap.SafeRepos.Where(board => string.IsNullOrEmpty(board.ConfigurationError)).ToList();
        var boards = available.Where(board => board.AcceptsMcp).ToList();

        if (!string.IsNullOrWhiteSpace(boardId))
        {
            var match = available.FirstOrDefault(board => string.Equals(board.Id, boardId, StringComparison.OrdinalIgnoreCase))
                ?? boards.FirstOrDefault(board => string.Equals(board.Name, boardId, StringComparison.OrdinalIgnoreCase));
            if (match is { AcceptsMcp: false })
            {
                KuggTheme.Error(console, $"Board {Markup.Escape(boardId)} does not accept new cards from MCP. Choose a board with an mcp trigger.");
                return null;
            }
            if (match is null)
                KuggTheme.Error(console, $"Board [{KuggTheme.SkyHex}]{Markup.Escape(boardId)}[/] not found.");
            return match;
        }

        if (boards.Count == 0)
        {
            KuggTheme.Error(console, "No board on this Kugg server accepts new cards from MCP.");
            return null;
        }

        if (boards.Count == 1 || !console.Profile.Capabilities.Interactive || Console.IsInputRedirected)
            return boards[0];

        return console.Prompt(
            new SelectionPrompt<BoardSnapshot>()
                .Title($"[{KuggTheme.PurpleHex}]Select a board[/]")
                .HighlightStyle(new Style(KuggTheme.BrandCyan, decoration: Decoration.Bold))
                .UseConverter(FormatBoardChoice)
                .AddChoices(boards));
    }

    internal static string FormatBoardChoice(BoardSnapshot board)
    {
        var suffix = string.IsNullOrWhiteSpace(board.WorkspaceName) ? "" : $" · {board.WorkspaceName}";
        return Markup.Escape($"{board.Name}  ({board.Id}){suffix}");
    }
}
