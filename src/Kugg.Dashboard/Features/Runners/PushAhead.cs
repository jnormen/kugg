using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Dashboard.Features.Runners;

/// <summary>Whether a job still can reach a step that asks for the push, on its board or on one its board hands jobs to.</summary>
internal static class PushAhead
{
    internal static bool IsExpected(string home, BoardDefinition definition)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var boards = new Queue<BoardDefinition>([definition]);
        while (boards.TryDequeue(out var board))
        {
            if (board.PushesOnRequest) return true;
            foreach (var next in board.Steps.Values.Where(step => !step.Disabled).SelectMany(step => step.Routes)
                .Select(route => RouteDefinition.Handoff(route.To)?.Board).OfType<string>().Where(seen.Add))
                if (Load(home, next) is { } destination) boards.Enqueue(destination);
        }
        return false;
    }

    // A destination that cannot be read stops the job when it gets there. It must not stop this step.
    private static BoardDefinition? Load(string home, string board)
    {
        try { return BoardFolders.List(home).Contains(board, StringComparer.Ordinal) ? BoardDefinition.Load(BoardFolders.DirectoryFor(home, board)) : null; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }
}
