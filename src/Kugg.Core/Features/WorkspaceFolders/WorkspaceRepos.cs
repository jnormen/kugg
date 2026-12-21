using System.Text.Json;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Repositories;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.WorkspaceFolders;

/// <param name="Identity">The repository's git address, or the path of one without a remote.</param>
/// <param name="Path">Local checkout, or empty for an identity available only through runners.</param>
public sealed record WorkspaceRepo(string Identity, string Name, string Path)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool RunnerOnly => string.IsNullOrEmpty(Path);

    /// <summary>The repository checked out at <paramref name="root"/>, named by the last part of its
    /// address (the same on every machine), or by its folder without a remote.</summary>
    public static WorkspaceRepo At(string root)
    {
        var path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root));
        var address = RepoAddress.Of(path);
        return new(address ?? path, address?.Split('/')[^1] ?? new DirectoryInfo(path).Name, path);
    }
}

/// <summary>
/// The repositories a workspace works in, in <c>workspaces/&lt;id&gt;/repos.json</c>: each one's identity and
/// this machine's checkout of it. A checkout belongs to one workspace, and through it finds its boards.
/// </summary>
public static class WorkspaceRepos
{
    private const string FileName = "repos.json";

    private static long _changes;
    internal static long Changes => Volatile.Read(ref _changes);

    // In-process readers can arrive before the filesystem watcher reports the rename.
    private static void Save(WorkspaceInfo workspace, IEnumerable<WorkspaceRepo> repositories)
    {
        AtomicFile.Write(Path.Combine(workspace.Folder, FileName), JsonSerializer.Serialize(repositories, BoardJson.Options));
        Interlocked.Increment(ref _changes);
    }

    private static IReadOnlyList<WorkspaceRepo> ReadList(string file)
    {
        var repos = JsonSerializer.Deserialize<List<WorkspaceRepo>>(BoardDefinition.ReadText(file), BoardJson.Options);
        if (repos == null || repos.Any(repo => repo?.Path == null || string.IsNullOrWhiteSpace(repo.Identity)))
            throw new JsonException("Expected a list of repositories with identities and checkout paths.");
        return repos;
    }

    public static IReadOnlyList<WorkspaceRepo> Of(WorkspaceInfo workspace)
    {
        if (workspace.RepositoryRoot is { } root) return [WorkspaceRepo.At(root)];
        var file = Path.Combine(workspace.Folder, FileName);
        if (!File.Exists(file)) return [];
        // A workspace removed while it is read has no repositories.
        try { return ReadList(file); }
        catch (Exception e) when (e is JsonException or IOException) { return []; }
    }

    /// <summary>The list as it must be known before it is written again, or before a checkout is given
    /// to another workspace. A list that is there but cannot be read is not an empty list: writing
    /// from it would drop every repository on it. Throws instead, naming the file.</summary>
    internal static IReadOnlyList<WorkspaceRepo> Known(WorkspaceInfo workspace)
    {
        if (workspace.RepositoryRoot is { } root) return [WorkspaceRepo.At(root)];
        var file = Path.Combine(workspace.Folder, FileName);
        try { return ReadList(file); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return []; }
        catch (JsonException e)
        {
            throw new InvalidDataException($"The repository list of workspace '{workspace.Name}' cannot be read, so it was not changed: {file}. Fix or restore the file. {e.Message}", e);
        }
    }

    /// <summary>Record the checkout at <paramref name="root"/>. A second clone of the same repository
    /// replaces the first: the workspace's cards for it then work in the one used last.</summary>
    public static WorkspaceRepo Add(WorkspaceInfo workspace, string root) => Link(workspace, root, transfer: false);

    /// <summary>Transfer the checkout from any other workspace.</summary>
    public static WorkspaceRepo Assign(WorkspaceInfo workspace, string root) => Link(workspace, root, transfer: true);

    private static WorkspaceRepo Link(WorkspaceInfo workspace, string root, bool transfer)
    {
        // A process started inside a card's worktree shares the repository's address. Listing it would
        // replace the real checkout, and the card's next step would look for its worktree somewhere else.
        if (KuggHome.IsCardWorktree(root))
            throw new InvalidOperationException($"'{root}' is a card's worktree, not a checkout. Add the repository it was made from.");
        var repo = WorkspaceRepo.At(root);
        using (Workspaces.Exclusive())
        {
            if (workspace.RepositoryRoot is { } pinned)
            {
                if (!SamePath(pinned, repo.Path)) throw new InvalidOperationException("This workspace is locked to its repository.");
                return repo;
            }
            if (WorkspaceOf(repo.Path) is { RepositoryRoot: not null })
                throw new InvalidOperationException("This checkout belongs to a repository workspace. Disconnect it first.");
            var repos = Known(workspace);
            if (transfer) Transfer(workspace, repo, repos);
            else AddCheckout(workspace, repo, repos);
            return repo;
        }
    }

    private static void AddCheckout(WorkspaceInfo workspace, WorkspaceRepo repo, IReadOnlyList<WorkspaceRepo> repos)
    {
        if (repos.Contains(repo)) return;
        // A repository whose folder is away for the moment (an unmounted drive) stays on the list.
        var kept = repos.Where(r => r.Identity != repo.Identity && !SamePath(r.Path, repo.Path));
        Save(workspace, kept.Append(repo).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase));
    }

    // Validate all lists before the first removal. Keep the originals under the same
    // workspace lock so a failed destination write can restore the old links.
    private static void Transfer(WorkspaceInfo target, WorkspaceRepo repo, IReadOnlyList<WorkspaceRepo> repos)
    {
        var sources = Workspaces.All().Where(w => w.Id != target.Id)
            .Select(w => (Workspace: w, Repos: Known(w)))
            .Where(s => s.Repos.Any(r => SamePath(r.Path, repo.Path))).ToList();
        if (sources.Any(s => s.Workspace.RepositoryRoot != null))
            throw new InvalidOperationException("This checkout belongs to a repository workspace. Disconnect it first.");
        var removed = 0;
        try
        {
            foreach (var source in sources)
            {
                Save(source.Workspace, source.Repos.Where(r => !SamePath(r.Path, repo.Path)));
                removed++;
            }
            AddCheckout(target, repo, repos);
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            List<Exception> errors = [failure];
            foreach (var source in sources.Take(removed))
            {
                try { Save(source.Workspace, source.Repos); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { errors.Add(error); }
            }
            if (errors.Count > 1)
                throw new IOException("Repository transfer failed and previous links could not all be restored.", new AggregateException(errors));
            throw;
        }
    }

    /// <summary>A runner's identity is never a path on the server, even for a Git root without a remote.</summary>
    internal static WorkspaceRepo AttachRunner(WorkspaceInfo workspace, string identity)
    {
        using var hold = Workspaces.Exclusive();
        if (workspace.RepositoryRoot != null) throw new InvalidOperationException("This workspace is locked to its repository.");
        var repos = Known(workspace);
        if (repos.FirstOrDefault(r => r.Identity == identity) is { } existing) return existing;
        var repo = new WorkspaceRepo(identity, identity.Replace('\\', '/').Split('/')[^1], "");
        Save(workspace, repos.Append(repo).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase));
        return repo;
    }

    internal static void DetachRunner(WorkspaceInfo workspace, string identity)
    {
        using var hold = Workspaces.Exclusive();
        var repos = Known(workspace);
        if (!repos.Any(r => r.RunnerOnly && r.Identity == identity)) return;
        Save(workspace, repos.Where(r => !r.RunnerOnly || r.Identity != identity));
    }

    /// <summary>Take the checkout at <paramref name="root"/> off <paramref name="workspace"/>. Its cards stay on the boards.</summary>
    public static void Remove(WorkspaceInfo workspace, string root)
    {
        var path = WorkspaceRepo.At(root).Path;
        using (Workspaces.Exclusive())
        {
            var repos = Known(workspace);
            if (!repos.Any(r => SamePath(r.Path, path))) return;
            if (workspace.RepositoryRoot != null) throw new InvalidOperationException("Disconnect the workspace to release this checkout.");
            Save(workspace, repos.Where(r => !SamePath(r.Path, path)));
        }
    }

    /// <summary>The workspace of the checkout at <paramref name="root"/>: a checkout no workspace has yet
    /// joins the default workspace, made on first use.</summary>
    public static WorkspaceInfo Join(string root)
    {
        if (WorkspaceOf(root) is { } member) return member;
        // "No workspace has it" must be known, not assumed from a list that could not be read: the
        // checkout would otherwise end up in two workspaces.
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (Workspaces.All().FirstOrDefault(w => Known(w).Any(r => SamePath(r.Path, path))) is { } unlisted) return unlisted;
        var workspace = Workspaces.Default(root);
        Add(workspace, root);
        return workspace;
    }

    /// <summary>The workspace the checkout at <paramref name="root"/> belongs to, or null. A workspace's own folder
    /// belongs to the workspace: it stands in for a checkout where the workspace has none on this machine.</summary>
    public static WorkspaceInfo? WorkspaceOf(string root)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (IsWorkspaceFolder(path) is { } own) return own;
        return MembershipCache.Find(path, () => Workspaces.All().FirstOrDefault(workspace => Of(workspace).Any(r => SamePath(r.Path, path))));
    }

    /// <summary>This machine's checkout of <paramref name="identity"/> in <paramref name="workspace"/>, or null.</summary>
    public static string? CheckoutOf(WorkspaceInfo workspace, string identity) =>
        Of(workspace).FirstOrDefault(r => Is(r, identity) && Directory.Exists(r.Path))?.Path;

    /// <summary>True when <paramref name="identity"/> names this repository: its address, or its folder for a
    /// card that started before the repository had a remote.</summary>
    internal static bool Is(WorkspaceRepo repo, string identity) => repo.Identity == identity || SamePath(repo.Path, identity);

    /// <summary>The workspace whose folder <paramref name="path"/> is, or null.</summary>
    public static WorkspaceInfo? IsWorkspaceFolder(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent == null || !SamePath(parent, Workspaces.Root) && Path.GetFileName(parent) != "workspaces") return null;
        var workspace = Workspaces.Find(Path.GetFileName(path));
        return workspace != null && SamePath(path, workspace.Folder) ? workspace : null;
    }

    internal static bool SamePath(string first, string second) =>
        string.Equals(Path.TrimEndingDirectorySeparator(first), Path.TrimEndingDirectorySeparator(second),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Which workspace each checkout belongs to, as last read. A board's folder is found through its
    /// checkout's workspace on every poll of the dashboard; the answers hold until a workspace's files change.
    /// Goes away once boards are found by their workspace instead of through a checkout.
    /// </summary>
    private static class MembershipCache
    {
        /// <summary>A stamp and the answers read under it, replaced as one: a reader never sees one
        /// stamp with another stamp's answers.</summary>
        private sealed record Known(string Stamp, Dictionary<string, WorkspaceInfo?> Workspaces);

        private static Known _known = new("", new(StringComparer.Ordinal));

        public static WorkspaceInfo? Find(string path, Func<WorkspaceInfo?> read)
        {
            var stamp = $"{Changes}:{Stamp()}";
            var known = Volatile.Read(ref _known);
            if (known.Stamp != stamp) Volatile.Write(ref _known, known = new(stamp, new(StringComparer.Ordinal)));
            lock (known.Workspaces)
            {
                if (known.Workspaces.TryGetValue(path, out var workspace))
                    return workspace?.RepositoryRoot == null ? workspace : Workspaces.Find(workspace.Id);
                return known.Workspaces[path] = read();
            }
        }

        private static string Stamp() => !Directory.Exists(Workspaces.Root) ? ""
            : string.Join('|', Directory.EnumerateDirectories(Workspaces.Root).Order().Select(folder =>
                $"{folder}:{File.GetLastWriteTimeUtc(Path.Combine(folder, RepositoryWorkspace.Link)).Ticks}:{File.GetLastWriteTimeUtc(Path.Combine(folder, FileName)).Ticks}:{File.GetLastWriteTimeUtc(Path.Combine(folder, HomeLayout.WorkspaceFile)).Ticks}"));
    }
}
