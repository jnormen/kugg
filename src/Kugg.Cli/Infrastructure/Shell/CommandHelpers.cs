using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Infrastructure.Client;
using Kugg.Cli.Infrastructure.Ui;
using Kugg.Domain.Cards;
using Kugg.Features.Runners;
using Spectre.Console;

namespace Kugg.Cli.Infrastructure.Shell;

internal sealed record CardSelectionQuery(
    string? CardId,
    Func<CardSnapshot, bool>? Filter = null,
    string PromptTitle = "Select a card");

/// <summary>Shared server connection and board/card selection helpers for CLI commands.</summary>
internal static class CommandHelpers
{
    public static HttpClient CreateHttpClient() => new(Kugg.Features.Runners.ServerAccess.Handler()) { Timeout = TimeSpan.FromMinutes(2) };

    public static async Task<(KuggServerClient? Client, string ServerUrl, GitContext Git)> ConnectAsync(
        IAnsiConsole console,
        HttpClient http,
        string? serverOverride = null,
        int? portOverride = null,
        CancellationToken ct = default,
        bool requireCurrentBuild = false)
    {
        var config = KuggConfig.Load();
        var serverUrl = config.ResolveServerUrl(serverOverride, portOverride);
        var git = await KuggServerClient.DetectGitContextAsync(Environment.CurrentDirectory, ct);

        var ensured = await KuggLocalHost.EnsureRunningAsync(http, serverUrl, git.Root, cancellationToken: ct, requireCurrentBuild: requireCurrentBuild, autoStart: config.AutoStart(serverOverride));
        if (!ensured.Ready)
        {
            KuggTheme.Error(console, Markup.Escape(ensured.Error ?? $"Cannot reach Kugg at {serverUrl}."));
            return (null, serverUrl, git);
        }

        if (serverOverride == null && config.AllowsRunner(serverUrl))
            await PersonalRunner.EnsureRemoteAsync(serverUrl, git.Root, ct);
        if (requireCurrentBuild && ensured.Runtime != null)
            KuggTheme.Info(console, Markup.Escape($"{ensured.Runtime} · local runner"));
        if (ensured.StartedNow)
            KuggTheme.Success(console, $"Started local Kugg server on [{KuggTheme.CyanHex}]{Markup.Escape(KuggConfig.DisplayUrl(serverUrl))}[/]");

        return (new KuggServerClient(http, serverUrl), serverUrl, git);
    }

    public static async Task<(BoardSnapshot? Board, CardSnapshot? Card)> ResolveCardAsync(
        KuggServerClient client,
        IAnsiConsole console,
        CardSelectionQuery query,
        CancellationToken ct = default)
    {
        var snap = await client.GetBoardsAsync(cancellationToken: ct);
        var all = snap.SafeRepos
            .SelectMany(board => board.SafeJobs.Select(card => (Board: board, Card: card)))
            .OrderByDescending(entry => entry.Card.Job.Created)
            .ToList();

        if (!string.IsNullOrWhiteSpace(query.CardId))
            return FindById(all, query.CardId, console);

        var candidates = query.Filter is null ? all : all.Where(entry => query.Filter(entry.Card)).ToList();
        if (candidates.Count == 0)
        {
            KuggTheme.Info(console, "No matching cards found.");
            return (null, null);
        }

        if (candidates.Count == 1)
            return candidates[0];
        if (!console.Profile.Capabilities.Interactive || Console.IsInputRedirected)
            return Ambiguous(candidates, console);

        return console.Prompt(
            new SelectionPrompt<(BoardSnapshot Board, CardSnapshot Card)>()
                .Title($"[{KuggTheme.PurpleHex}]{Markup.Escape(query.PromptTitle)}[/]")
                .HighlightStyle(new Style(KuggTheme.BrandCyan, decoration: Decoration.Bold))
                .UseConverter(FormatCardChoice)
                .AddChoices(candidates));
    }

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

    public static string? DetectDefaultCli() => CliProbe.DetectDefaultAgentCli();

    internal static string FormatCardChoice((BoardSnapshot Board, CardSnapshot Card) entry)
    {
        var job = entry.Card.Job;
        return Markup.Escape($"{job.Id}  [{job.Stage}]  {job.Title}  ({entry.Board.Name})");
    }

    internal static string FormatBoardChoice(BoardSnapshot board)
    {
        var suffix = string.IsNullOrWhiteSpace(board.WorkspaceName) ? "" : $" · {board.WorkspaceName}";
        return Markup.Escape($"{board.Name}  ({board.Id}){suffix}");
    }

    private static (BoardSnapshot? Board, CardSnapshot? Card) FindById(
        List<(BoardSnapshot Board, CardSnapshot Card)> all,
        string cardId,
        IAnsiConsole console)
    {
        var parts = cardId.Split(':', 2);
        var prefix = parts[^1];
        var matches = all.Where(entry => prefix.Length > 0
            && (parts.Length == 1 || string.Equals(entry.Board.Id, parts[0], StringComparison.OrdinalIgnoreCase))
            && entry.Card.Job.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        var exact = matches.Where(entry => entry.Card.Job.Id.Length == prefix.Length).ToList();
        if (exact.Count > 0) matches = exact;
        if (matches.Count == 1) return matches[0];
        if (matches.Count > 1) return Ambiguous(matches, console);
        KuggTheme.Error(console, $"Card [{KuggTheme.SkyHex}]{Markup.Escape(cardId)}[/] not found.");
        return (null, null);
    }

    private static (BoardSnapshot? Board, CardSnapshot? Card) Ambiguous(
        List<(BoardSnapshot Board, CardSnapshot Card)> matches, IAnsiConsole console)
    {
        var examples = string.Join(", ", matches.Take(3).Select(m => $"{m.Board.Id}:{m.Card.Job.Id}"));
        KuggTheme.Error(console, $"Multiple cards match. Specify board-id:card-id, for example {Markup.Escape(examples)}.");
        return (null, null);
    }
}
