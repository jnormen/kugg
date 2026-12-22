using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Boards.Removal;

/// <summary>A card that a changed board has no place for.</summary>
/// <param name="Reference">The card's ID on the board, with its origin when it started elsewhere.</param>
/// <param name="Place">The column it is in now.</param>
/// <param name="Next">The removed column it can still reach, or null when it is already there.</param>
internal sealed record DisplacedCard(BoardRuntime Store, Card Card, string Reference, string Place, string? Next)
{
    public bool Running => CardArchive.IsRunning(Card);
}

/// <summary>Finds the cards a board change would leave without a column. A card keeps the version of the
/// board it started on, so it can also reach a removed step later.</summary>
internal static class DisplacedCards
{
    public static IReadOnlyList<DisplacedCard> Find(WorkspaceInfo workspace, string repo, string key, BoardDefinition next)
    {
        var places = next.Steps.Keys.Concat(next.Board.Columns.SelectMany(column => column.States)).ToHashSet(StringComparer.Ordinal);
        var found = new List<DisplacedCard>();
        foreach (var home in Workspaces.Boards(workspace))
        {
            var store = CardStore.Runtime(repo, home);
            foreach (var card in store.Board.Read().Jobs)
                if (new Journey(repo, key, next, places, card, home).Displaced() is { } gone)
                    found.Add(new(store, card, home == key ? card.Id : $"{card.Id}~{home}", gone.Place, gone.Next));
        }
        return found;
    }

    /// <summary>Where one card is and where its own versions of the boards can still take it.</summary>
    private sealed class Journey(string repo, string key, BoardDefinition next, HashSet<string> places, Card card, string home)
    {
        private readonly Dictionary<string, BoardDefinition?> _boards = [];

        public (string Place, string? Next)? Displaced()
        {
            var board = card.Workflow?.CurrentWorkspace ?? home;
            var at = card.Stage switch
            {
                Stage.NeedsHuman => card.AwaitingRepositoryAt ?? card.Workflow?.PausedAt,
                Stage.Failed => card.FailedAt,
                _ => card.Stage,
            };
            if (at == null) return null;
            if (Gone(board, at)) return (Column(board, at), null);
            return card.Ended != null && card.Stage != Stage.Failed ? null
                : Reach(board, at) is { } removed ? (Column(board, at), Column(key, removed)) : null;
        }

        private bool Gone(string board, string stage) => board == key && !places.Contains(stage);

        private string? Reach(string board, string from)
        {
            var seen = new HashSet<(string, string)> { (board, from) };
            var queue = new Queue<(string Board, string Step)>(seen);
            if (card.Workflow is { PendingWorkspace: { } pending } progress && Entry(pending, progress.PendingStep) is { } entry
                && seen.Add((pending, entry))) queue.Enqueue((pending, entry));
            while (queue.TryDequeue(out var current))
            {
                if (Gone(current.Board, current.Step)) return current.Step;
                if (Definition(current.Board)?.Steps.GetValueOrDefault(current.Step) is not { } step) continue;
                foreach (var target in step.Routes.SelectMany(route => new[] { route.To, route.Approval?.OnRework }).OfType<string>())
                {
                    var handoff = RouteDefinition.Handoff(target);
                    var destination = handoff is { } move ? (move.Board, Step: Entry(move.Board, move.Step)) : (current.Board, Step: target);
                    if (destination.Step is { } name && seen.Add((destination.Item1, name))) queue.Enqueue((destination.Item1, name));
                }
            }
            return null;
        }

        private string? Entry(string board, string? step) => step ?? Definition(board)?.Board.Start;

        private string Column(string board, string stage) =>
            Definition(board)?.Board.Columns.FirstOrDefault(c => c.Steps.Contains(stage) || c.States.Contains(stage))?.Name ?? stage;

        // A board the card has not visited yet is entered as it will be after the change.
        private BoardDefinition? Definition(string board)
        {
            if (_boards.TryGetValue(board, out var known)) return known;
            BoardDefinition? definition = null;
            try
            {
                definition = card.BoardVersions.TryGetValue(board, out var version)
                    ? BoardDefinition.Load(BoardVersions.FolderOf(repo, board, version))
                    : board == key ? next : BoardDefinition.Load(BoardFolders.DirectoryFor(repo, board));
            }
            catch (Exception e) when (e is InvalidDataException or IOException) { /* An unreadable version cannot move the card. */ }
            return _boards[board] = definition;
        }
    }
}
