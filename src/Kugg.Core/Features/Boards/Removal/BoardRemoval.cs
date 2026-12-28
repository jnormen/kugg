using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Boards.Removal;

internal static class BoardRemoval
{
    private const string ArchivePrefix = ".deleted-";

    /// <summary>True when this Kugg home archived a board with this key. The archive outlives the board.</summary>
    internal static bool WasRemoved(WorkspaceInfo workspace, string key)
    {
        var state = Workspaces.StateFolderOf(Workspaces.BoardFolder(workspace, key));
        return Directory.Exists(state) && Directory.EnumerateDirectories(state, ArchivePrefix + "*").Any();
    }

    // The caller holds Workspaces.Exclusive while resolving the displayed board and confirming its name.
    internal static void Archive(WorkspaceInfo workspace, string key, string name)
    {
        RepositoryWorkspace.ValidateFiles(workspace);
        var keys = Workspaces.Boards(workspace);
        if (!keys.Contains(key)) throw new InvalidOperationException("The board is no longer listed.");
        var folder = Workspaces.BoardFolder(workspace, key);
        BoardFolders.CheckTarget(workspace.Folder, folder);
        // BoardsApi shows the board key when its definition cannot be loaded.
        if ((TryLoad(folder)?.Board.Name ?? key) != name)
            throw new InvalidOperationException("The board name does not match. Refresh and try again.");
        var state = Workspaces.StateFolderOf(folder);
        BoardFolders.CheckTarget(KuggHome.Directory, state);
        var store = new BoardStore(state);
        store.Archive(() => ArchiveLocked(store, workspace, key, keys, state));
    }

    private static void ArchiveLocked(BoardStore store, WorkspaceInfo workspace, string key,
        IEnumerable<string> keys, string state)
    {
        foreach (var card in store.Read().Jobs)
        {
            if (CardArchive.IsRunning(card))
                throw new InvalidOperationException("Stop running cards before deleting the board.");
            if (card.Workflow?.CurrentWorkspace is { Length: > 0 } current && current != key)
                throw new InvalidOperationException($"Card {card.Id} is on {current} and still uses this board's storage. Remove it first.");
        }
        foreach (var other in keys.Where(id => id != key))
        {
            var source = Workspaces.BoardFolder(workspace, other);
            BoardFolders.CheckTarget(workspace.Folder, source);
            if (Workspaces.StateFolderOf(source) == state)
                throw new InvalidOperationException($"This card store is shared with {other}. Resolve the duplicate board IDs first.");
            if (RoutesTo(source, key))
                throw new InvalidOperationException($"Remove the handoff from {other} to this board first.");
            var cards = new BoardStore(Workspaces.StateFolderOf(source)).Read().Jobs;
            if (cards.Any(card => card.Workflow?.CurrentWorkspace == key || card.Workflow?.PendingWorkspace == key))
                throw new InvalidOperationException($"A card from {other} is on this board. Remove it first.");
        }

        // Keep job directories in place. NextJobId must never reuse an old card or Git worktree.
        var archive = Directory.CreateDirectory(Path.Combine(state, ArchivePrefix + Guid.NewGuid().ToString("N"))).FullName;
        var moved = new List<string>();
        try
        {
            foreach (var file in new[] { "board.json", "board-draft.json" }
                .Concat(Directory.EnumerateFiles(state, CardArchive.Pattern).Select(path => Path.GetFileName(path)).ToList()))
            {
                var path = Path.Combine(state, file);
                BoardFolders.CheckTarget(state, path);
                if (!File.Exists(path)) continue;
                File.Move(path, Path.Combine(archive, file));
                moved.Add(file);
            }
            WorkspaceDocuments.RemoveBoard(workspace, key, archive);
        }
        catch
        {
            foreach (var file in moved) File.Move(Path.Combine(archive, file), Path.Combine(state, file));
            Directory.Delete(archive, true);
            throw;
        }
    }

    private static BoardDefinition? TryLoad(string folder)
    {
        try { return BoardDefinition.Load(folder); }
        catch (Exception e) when (e is InvalidDataException or FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static bool RoutesTo(string folder, string key)
    {
        bool TargetsBoard(StepDefinition step) => step.Routes.Any(route =>
            route?.To is { } destination && RouteDefinition.Handoff(destination)?.Board == key);
        if (TryLoad(folder) is { } board) return board.Steps.Values.Any(TargetsBoard);

        // A broken manifest can hide a valid incoming handoff. Inspect the remaining
        // step documents without following links or ignoring file access failures.
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var file in Directory.EnumerateFiles(folder, "*.yaml", options))
        {
            var text = BoardDefinition.ReadText(file);
            if (!text.Contains("routes", StringComparison.Ordinal)) continue;
            try
            {
                if (TargetsBoard(BoardDefinition.Parse<StepDefinition>(folder, file, text))) return true;
            }
            catch (InvalidDataException) { /* Not a readable step. */ }
        }
        return false;
    }
}
