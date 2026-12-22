using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.Boards.Drafts;

/// <summary>A route on another board that names a step here.</summary>
/// <param name="Board">The sending board's key.</param>
/// <param name="Target">The step here that the route names.</param>
internal sealed record BoardHandoff(string Board, string BoardName, string Step, string StepName, string Outcome, string Target);

/// <summary>The steps of a board that other boards in the workspace depend on.</summary>
internal static class BoardHandoffs
{
    /// <summary>Every route that names a step on <paramref name="key"/>. A board that does not load is left
    /// out: its own editor reports the problem.</summary>
    public static IReadOnlyList<BoardHandoff> Into(string repo, string key)
    {
        var handoffs = new List<BoardHandoff>();
        foreach (var other in BoardFolders.List(repo).Where(other => other != key))
        {
            BoardDefinition board;
            try { board = BoardDefinition.Load(BoardFolders.DirectoryFor(repo, other)); }
            catch (Exception e) when (e is InvalidDataException or IOException) { continue; }
            foreach (var step in board.Steps.Values)
                foreach (var route in step.Routes)
                    if (RouteDefinition.Handoff(route.To) is { Step: { } target } handoff && handoff.Board == key)
                        handoffs.Add(new(other, board.Board.Name, step.Id, step.Name, route.Outcome, target));
        }
        return handoffs;
    }
}
