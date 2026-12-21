using Kugg.Features.Boards.Definitions;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Infrastructure.Home;

internal static class BoardFolders
{
    /// <summary>The folder of board <paramref name="key"/> in the workspace of the checkout at <paramref name="repo"/>.</summary>
    public static string DirectoryFor(string repo, string key) => DirectoryFor(repo, key, out _);

    internal static string DirectoryFor(string repo, string key, out string workspaceId)
    {
        if (!BoardDefinition.IsId(key)) throw new InvalidDataException($"Invalid board name '{key}'. Use letters, digits, '-' or '_'.");
        var workspace = WorkspaceRepos.WorkspaceOf(repo)
            ?? throw new InvalidOperationException($"{repo} is in no workspace. Add it under Settings › Workspaces in the dashboard.");
        if (workspace.RepositoryError is { } error) throw new InvalidDataException(error);
        workspaceId = workspace.Id;
        return Workspaces.BoardFolder(workspace, key);
    }

    /// <summary>Where the factory keeps what belongs to board <paramref name="key"/> but not to the
    /// checkout: its cards, and the board editor's draft.</summary>
    public static string StateFolder(string repo, string key) => Workspaces.StateFolderOf(DirectoryFor(repo, key));

    /// <summary>The boards a checkout's cards can be on: its workspace's.</summary>
    public static string[] List(string repo) =>
        WorkspaceRepos.WorkspaceOf(repo) is { } workspace ? [.. Workspaces.Boards(workspace)] : [];

    /// <summary>Move a folder that was just written, trying again for a few seconds. On Windows a
    /// virus scanner or the search indexer briefly holds a new file open, and the move is refused with
    /// "Access to the path is denied" although nothing is wrong.</summary>
    internal static void MoveDirectory(string source, string target)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { Directory.Move(source, target); return; }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException && attempt < 20 && Directory.Exists(source) && !Directory.Exists(target))
            {
                Thread.Sleep(Math.Min(50 * attempt, 400));
            }
        }
    }

    internal static void CheckTarget(string repo, string target)
    {
        // Global workspaces are rooted in the factory home. Repo workspaces use the checkout.
        var root = !Inside(repo, target) && Inside(Workspaces.Root, target) ? Workspaces.Root : repo;
        var path = root;
        foreach (var part in Path.GetRelativePath(root, target).Split(Path.DirectorySeparatorChar))
        {
            path = Path.Combine(path, part);
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"Linked workspace setup path: {path}");
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
        }
    }

    private static bool Inside(string folder, string path)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(folder), Path.GetFullPath(path));
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }

    public static void Snapshot(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var item in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"Cannot snapshot linked workspace path {item.FullName}");
            var target = Path.Combine(destination, item.Name);
            if (item is DirectoryInfo) Snapshot(item.FullName, target);
            else File.Copy(item.FullName, target);
        }
    }
}
