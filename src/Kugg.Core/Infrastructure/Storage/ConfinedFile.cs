using Kugg.Features.CardExecution;
using Kugg.Features.Runners;

namespace Kugg.Infrastructure.Storage;

/// <summary>A file below a root that is reached without leaving it: no <c>..</c>, no absolute path and
/// no link on the way. The dashboard reads only files it lets through.</summary>
internal static class ConfinedFile
{
    // Both the requested file and its parents up to and including the storage root must be ordinary entries.
    internal static string? Resolve(string root, string? relative)
    {
        var path = ResolveTarget(root, relative);
        return path != null && File.Exists(path) ? path : null;
    }

    /// <summary>A path to write below <paramref name="root"/>, or null when it leaves <paramref name="root"/>
    /// or crosses a symlink/junction.</summary>
    internal static string? ResolveTarget(string root, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains('\0'))
            return null;
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return null;
        for (FileSystemInfo? entry = new FileInfo(path); entry != null; entry = Directory.GetParent(entry.FullName))
        {
            if (entry.Exists ? entry.Attributes.HasFlag(FileAttributes.ReparsePoint) : entry.LinkTarget != null) return null;
            if (entry.FullName == root) return path;
        }
        return null;
    }

    internal static bool IsReservedCardFile(string root, string fullPath) =>
        IsControlName(Path.GetRelativePath(root, fullPath));

    internal static bool IsControlName(string name) =>
        name.Equals(RunnerLimits.LockFileName, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(CardRunner.StopRequest.FileName, StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(CardRunner.StopRequest.FileName + ".", StringComparison.OrdinalIgnoreCase) ||
        name.Equals(RunnerAuthorization.FileName, StringComparison.OrdinalIgnoreCase);
}
