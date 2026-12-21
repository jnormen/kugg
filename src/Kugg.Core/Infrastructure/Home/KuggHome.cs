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
    public static string CardWorktrees => Path.Combine(Directory, "wt");

    /// <summary>True for a card's worktree or a folder inside one. A card works there on its own branch
    /// of some checkout: it is never itself a checkout a workspace or a runner can start cards from.</summary>
    public static bool IsCardWorktree(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return full.StartsWith(CardWorktrees + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static string ShortHash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToLowerInvariant())))[..8];
}
