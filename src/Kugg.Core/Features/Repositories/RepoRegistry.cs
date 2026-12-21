using System.Text.Json;

using Kugg.Features.Boards.Definitions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.Repositories;

/// <summary>A repository that has run Kugg on this machine.</summary>
/// <param name="Id">This checkout's ID, from its path.</param>
/// <param name="Address">The repository's identity, the same for every clone: see <see cref="RepoAddress"/>.
/// Null without a remote.</param>
public sealed record RegisteredRepo(string Id, string Name, string Path, string? Address = null)
{
    /// <summary>What a card records as its repository: the address, or the path of a repository without a remote.</summary>
    public string Identity => Address ?? Path;
}

/// <summary>
/// <c>repos.json</c> in <see cref="KuggHome"/>: every repository that has run Kugg on this
/// machine, so one dashboard finds the workspaces of all of them. Repositories whose folder is gone
/// are dropped on read.
/// </summary>
public static class RepoRegistry
{
    private static string RegistryPath => Path.Combine(KuggHome.Directory, "repos.json");

    internal static string FilePath => RegistryPath;

    public static IReadOnlyList<RegisteredRepo> All() => All(RegistryPath);

    internal static IReadOnlyList<RegisteredRepo> All(string registryPath)
    {
        if (!File.Exists(registryPath))
            return [];
        try
        {
            var repos = JsonSerializer.Deserialize<List<RegisteredRepo>>(BoardDefinition.ReadText(registryPath), BoardJson.Options) ?? [];
            return [.. repos.Where(r => System.IO.Directory.Exists(r.Path) && !KuggHome.IsCardWorktree(r.Path)).Select(r => r with { Address = RepoAddress.Of(r.Path) })];
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return [];
        }
    }

    internal static RegisteredRepo Describe(string repoRoot)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repoRoot));
        return new RegisteredRepo(KuggHome.ShortHash(path), new DirectoryInfo(path).Name, path, RepoAddress.Of(path));
    }

    /// <summary>Record a local checkout for runners on this machine without creating or joining a local workspace.</summary>
    public static RegisteredRepo Remember(string repoRoot) => Remember(repoRoot, RegistryPath);

    internal static bool Shareable(string? address) => address == null || address.IndexOfAny(['?', '#']) < 0;

    internal static RegisteredRepo? TryRememberForRunner(string repoRoot, string registryPath)
    {
        var repo = Describe(repoRoot);
        return Shareable(repo.Address) ? Remember(repo, registryPath) : null;
    }

    internal static RegisteredRepo Remember(string repoRoot, string registryPath) => Remember(Describe(repoRoot), registryPath);

    private static RegisteredRepo Remember(RegisteredRepo repo, string registryPath)
    {
        if (KuggHome.IsCardWorktree(repo.Path))
            throw new InvalidOperationException($"'{repo.Path}' is a card's worktree, not a checkout. Register the repository it was made from.");
        using var mutex = new Mutex(false, "Kugg.RepoRegistry." + KuggHome.ShortHash(registryPath));
        try { mutex.WaitOne(); }
        catch (AbandonedMutexException) { /* The previous writer exited before releasing the mutex. */ }
        try
        {
            // A registry that is there but cannot be read is not an empty one: writing from it would
            // drop every other repository this machine's runners work in.
            if (File.Exists(registryPath))
            {
                try { JsonSerializer.Deserialize<List<RegisteredRepo>>(BoardDefinition.ReadText(registryPath), BoardJson.Options); }
                catch (JsonException e)
                {
                    throw new InvalidDataException($"The repository registry cannot be read, so it was not changed: {registryPath}. Fix or delete the file. {e.Message}", e);
                }
            }
            var existing = All(registryPath);
            if (existing.Contains(repo)) return repo;
            // A previously registered path may have acquired a private URL. Keep the
            // path for rediscovery but never write that URL back with another entry.
            var repos = existing.Where(r => r.Id != repo.Id).Append(repo)
                .Select(r => Shareable(r.Address) ? r : r with { Address = null })
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase);
            if (Path.GetDirectoryName(registryPath) is { Length: > 0 } dir) System.IO.Directory.CreateDirectory(dir);
            AtomicFile.Write(registryPath, JsonSerializer.Serialize(repos, BoardJson.Options));
            return repo;
        }
        finally { mutex.ReleaseMutex(); }
    }

    /// <summary>Remember the repository for the dashboard, and let it join its workspace.</summary>
    public static RegisteredRepo Register(string repoRoot)
    {
        WorkspaceRepos.Join(repoRoot);
        return Remember(repoRoot);
    }
}
