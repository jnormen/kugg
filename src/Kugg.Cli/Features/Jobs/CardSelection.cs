using Kugg.Cli.Infrastructure.Client;
using Kugg.Cli.Infrastructure.Ui;
using Spectre.Console;

namespace Kugg.Cli.Features.Jobs;

internal static class CardSelection
{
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

    internal static string FormatCardChoice((BoardSnapshot Board, CardSnapshot Card) entry)
    {
        var job = entry.Card.Job;
        return Markup.Escape($"{job.Id}  [{job.Stage}]  {job.Title}  ({entry.Board.Name})");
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
