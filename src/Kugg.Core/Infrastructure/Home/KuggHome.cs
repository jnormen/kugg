using System.Security.Cryptography;
using System.Text;
using Kugg.Features.Repositories;

namespace Kugg.Infrastructure.Home;

/// <summary>The user-wide factory folder: the registry of repos for the dashboard and the worktrees.</summary>
public static class KuggHome
{
    public static string Directory { get; } = Environment.GetEnvironmentVariable("KUGG_FACTORY_HOME") is { Length: > 0 } home
        ? Path.GetFullPath(home)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kugg");

    /// <summary>Where the engine keeps the Git worktrees its cards work in.</summary>
    public static string CardWorktrees => Path.Combine(WorkFolder, "wt");

    /// <summary>Where this computer keeps the code jobs work in: Kugg's own clones and every worktree.
    /// The owner can choose another drive, such as a Dev Drive, with <c>kugg checkout --work-folder</c>.</summary>
    public static string WorkFolder { get; } = ReadWorkFolder(Environment.GetEnvironmentVariable(WorkFolderVariable), Directory);

    internal const string WorkFolderVariable = "KUGG_WORK_FOLDER";
    private const string WorkFolderFile = "work-folder";

    internal static string ReadWorkFolder(string? variable, string home)
    {
        if (!string.IsNullOrWhiteSpace(variable)) return Path.GetFullPath(variable);
        var file = Path.Combine(home, WorkFolderFile);
        return File.Exists(file) && File.ReadAllText(file).Trim() is { Length: > 0 } chosen && Path.IsPathFullyQualified(chosen)
            ? Path.GetFullPath(chosen) : home;
    }

    /// <summary>Remember the folder for the next start. Worktrees that already exist stay where they are.</summary>
    internal static void SaveWorkFolder(string home, string folder)
    {
        if (!Path.IsPathFullyQualified(folder)) throw new InvalidOperationException("Enter the full path of the work folder.");
        System.IO.Directory.CreateDirectory(folder);
        AtomicFile.Write(Path.Combine(home, WorkFolderFile), Path.GetFullPath(folder) + "\n");
    }

    /// <summary>The worktree with this name: the one made before the work folder was changed, or its place in the current one.</summary>
    internal static string CardWorktree(string name)
    {
        var earlier = Path.Combine(Directory, "wt", name);
        return System.IO.Directory.Exists(earlier) ? earlier : Path.Combine(CardWorktrees, name);
    }

    /// <summary>True for a card's worktree or a folder inside one. A card works there on its own branch
    /// of some checkout: it is never itself a checkout a workspace or a runner can start cards from.</summary>
    public static bool IsCardWorktree(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return full.StartsWith(CardWorktrees + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(Path.Combine(Directory, "wt") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static string ShortHash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToLowerInvariant())))[..8];
}
