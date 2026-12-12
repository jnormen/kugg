using System.Security.Cryptography;
using System.Text;

namespace Kugg.Boards;

/// <summary>The user-wide factory folder: the registry of repos for the dashboard and the worktrees.</summary>
public static class KuggHome
{
    public static string Directory { get; } = Environment.GetEnvironmentVariable("KUGG_FACTORY_HOME") is { Length: > 0 } home
        ? Path.GetFullPath(home)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kugg");

    public static string ShortHash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToLowerInvariant())))[..8];
}
