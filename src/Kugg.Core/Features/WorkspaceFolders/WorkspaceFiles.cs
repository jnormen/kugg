using Kugg.Infrastructure.Home;

namespace Kugg.Features.WorkspaceFolders;

/// <summary>Publishes a staged workspace change, restoring the previous files if any part fails.</summary>
internal static class WorkspaceFiles
{
    internal static void Publish(WorkspaceInfo live, WorkspaceInfo image, IEnumerable<string> paths)
    {
        BoardFolders.CheckTarget(live.RepositoryRoot ?? Workspaces.Root, live.Folder);
        var previous = image.Folder + "-previous";
        Directory.CreateDirectory(previous);
        var changes = new Stack<(string Path, bool Installed, bool Saved)>();
        try
        {
            foreach (var path in paths.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray())
            {
                if (Path.IsPathRooted(path) || path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(segment => segment is "" or "." or ".."))
                    throw new InvalidDataException($"Invalid workspace-relative path '{path}'.");
                var current = Path.Combine(live.Folder, path);
                var next = Path.Combine(image.Folder, path);
                var backup = Path.Combine(previous, path);
                BoardFolders.CheckTarget(live.Folder, current);
                var currentFile = File.Exists(current);
                var nextFile = File.Exists(next);
                if (currentFile && Directory.Exists(next) || Directory.Exists(current) && nextFile)
                    throw new IOException($"A file and a directory have the same workspace path '{path}'.");
                if (EqualTree(current, next)) continue;
                if (currentFile && nextFile)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    AtomicFile.Retry(() => { File.Replace(next, current, backup); return true; });
                    changes.Push((path, true, true));
                    continue;
                }
                if (currentFile || Directory.Exists(current))
                {
                    Move(current, backup);
                    changes.Push((path, false, true));
                }
                if (!nextFile && !Directory.Exists(next)) continue;
                Move(next, current);
                changes.Push((path, true, false));
            }
        }
        catch
        {
            foreach (var (path, installed, saved) in changes)
            {
                var current = Path.Combine(live.Folder, path);
                var backup = Path.Combine(previous, path);
                if (installed && saved) File.Move(backup, current, overwrite: true);
                else if (installed) Move(current, Path.Combine(image.Folder, path));
                else Move(backup, current);
            }
            Directory.Delete(previous, true);
            throw;
        }
        Directory.Delete(previous, true);
    }

    private static bool EqualTree(string live, string next)
    {
        if (File.Exists(live) && File.Exists(next))
            return new FileInfo(live).Length == new FileInfo(next).Length &&
                File.ReadAllBytes(live).AsSpan().SequenceEqual(File.ReadAllBytes(next));
        if (!Directory.Exists(live) || !Directory.Exists(next)) return false;
        var entries = Directory.GetFileSystemEntries(live);
        if (entries.Length != Directory.GetFileSystemEntries(next).Length) return false;
        return entries.All(entry => !File.GetAttributes(entry).HasFlag(FileAttributes.ReparsePoint)
            && EqualTree(entry, Path.Combine(next, Path.GetFileName(entry))));
    }

    private static void Move(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (Directory.Exists(source)) BoardFolders.MoveDirectory(source, destination);
        else File.Move(source, destination);
    }
}
