
namespace Kugg.Engine;

/// <summary>The handful of git operations the orchestrator owns: worktrees, commits and the merge.
/// Committing is the orchestrator's job, not the builder's, because Codex's sandbox protects
/// <c>.git</c> — doing it here makes every CLI behave the same.</summary>
public sealed class GitCli(ProcessRunner runner)
{
    private static readonly IReadOnlyDictionary<string, string> NoPrompt =
        new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" };

    /// <summary>Run git with long paths on: a worktree sits deeper than the repo, and on Windows a
    /// repo's long file names (snapshot tests, say) otherwise fail checkout with "Filename too long".
    /// Path quoting is off: git otherwise prints <c>å.cs</c> as <c>"\303\245.cs"</c>, which matches
    /// no protected path and no scanner finding.</summary>
    public Task<ProcessResult> RunAsync(string directory, string arguments, CancellationToken cancellationToken, int? maxCharsPerStream = null) =>
        runner.CaptureAsync("git", $"-c core.longpaths=true -c core.quotepath=false {arguments}", directory, cancellationToken, NoPrompt, maxCharsPerStream, System.Text.Encoding.UTF8);

    /// <summary>What the branch checked out in <paramref name="worktree"/> changed since it left
    /// <paramref name="baseBranch"/>: <c>git diff</c> with <paramref name="options"/>, limited to
    /// <paramref name="pathspec"/>. Check the result: a diff that failed has no output, and no
    /// output reads as "the branch changed nothing".</summary>
    public Task<ProcessResult> BranchDiffAsync(string worktree, string baseBranch, string options, CancellationToken cancellationToken, string pathspec = "") =>
        RunAsync(worktree, $"diff {options} {baseBranch}...HEAD -- {pathspec}", cancellationToken);

    /// <summary>The branch checked out in <paramref name="directory"/>, or null when HEAD is detached.</summary>
    public async Task<string?> CurrentBranchAsync(string directory, CancellationToken cancellationToken)
    {
        var result = await RunAsync(directory, "symbolic-ref --quiet --short HEAD", cancellationToken);
        return result.Succeeded && result.Output.Length > 0 ? result.Output : null;
    }

    private static bool HasGitMarker(string folder)
    {
        var marker = Path.Combine(folder, ".git");
        return File.Exists(marker) || Directory.Exists(marker);
    }

    // Git walks up to a parent repository when the worktree loses its .git file.
    // Even a valid checkout on a branch of the same name can belong to a different clone.
    internal async Task<bool> IsCardWorktreeAsync(string repo, string tree, string branch, CancellationToken token)
    {
        if (!HasGitMarker(tree) || !HasGitMarker(repo) || await CurrentBranchAsync(tree, token) != branch) return false;
        var expected = await CommonDirectoryAsync(repo, token);
        return expected != null && expected == await CommonDirectoryAsync(tree, token);
    }

    internal async Task<string?> MainCheckoutAsync(string folder, CancellationToken token)
    {
        var common = await CommonDirectoryAsync(folder, token);
        return Path.GetFileName(common) == ".git" ? Path.GetDirectoryName(common) : null;
    }

    private async Task<string?> CommonDirectoryAsync(string folder, CancellationToken token)
    {
        var result = await RunAsync(folder, "rev-parse --path-format=absolute --git-common-dir", token);
        return result.Succeeded && Path.IsPathFullyQualified(result.Output) ? result.Output : null;
    }

    /// <summary>Make sure the job's worktree exists on its branch: create both from <paramref name="baseBranch"/>
    /// the first time, re-attach the existing branch when only the folder is gone.</summary>
    public async Task<ProcessResult> EnsureWorktreeAsync(string repo, string worktree, string branch, string baseBranch, CancellationToken cancellationToken)
    {
        if (HasGitMarker(worktree))
            return await IsCardWorktreeAsync(repo, worktree, branch, cancellationToken)
                ? new ProcessResult(0, "exists", "")
                : new ProcessResult(1, "", $"Cannot verify repository and branch '{branch}' at '{worktree}'. Inspect it before resuming.");
        if (!HasGitMarker(repo)) return new ProcessResult(1, "", $"Missing Git checkout at '{repo}'.");

        // What was in the folder before this call is not this call's to remove: without its .git it
        // cannot be told from a card's work that lost its pointer, and it may be the only copy.
        var heldFiles = Directory.Exists(worktree) && Directory.EnumerateFileSystemEntries(worktree).Any();
        await RunAsync(repo, "worktree prune", cancellationToken);
        if (Path.GetDirectoryName(worktree) is { Length: > 0 } parent)
            Directory.CreateDirectory(parent);
        var branchExists = (await RunAsync(repo, $"rev-parse --verify --quiet refs/heads/{branch}", cancellationToken)).Succeeded;

        // A failed or stopped checkout leaves a half-populated folder that would pass the "exists"
        // check above on the next run. Remove it, so a retry or resume starts from a clean checkout.
        // Only a folder this call made: one that held files already is left as it was.
        ProcessResult added;
        try
        {
            added = branchExists
                ? await RunAsync(repo, $"worktree add \"{worktree}\" {branch}", cancellationToken)
                : await RunAsync(repo, $"worktree add -b {branch} \"{worktree}\" {baseBranch}", cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!heldFiles) await RemoveWorktreeAsync(repo, worktree, CancellationToken.None);
            throw;
        }
        if (added.Succeeded) return added;
        if (heldFiles)
            return added with { Error = $"{worktree} holds files but is not a Git worktree, so it was left as it is. Move its files away or delete the folder, then resume. {added.Error}".Trim() };
        await RemoveWorktreeAsync(repo, worktree, CancellationToken.None);
        return added;
    }

    /// <summary>Commit whatever the builder left uncommitted; a clean tree is a success with nothing to do.</summary>
    public async Task<ProcessResult> CommitAllAsync(string worktree, string message, CancellationToken cancellationToken)
    {
        var status = await RunAsync(worktree, "status --porcelain", cancellationToken);
        if (!status.Succeeded || status.Output.Length == 0)
            return status;
        var add = await RunAsync(worktree, "add -A", cancellationToken);
        if (!add.Succeeded)
            return add;
        return await RunAsync(worktree, $"commit -m \"{message.Replace('"', '\'')}\"", cancellationToken);
    }

    /// <summary>Bring the base branch's new commits into the job branch, so what is merged is what was
    /// tested: another job may have merged since this one was gated. A conflict is aborted and reported.</summary>
    public async Task<(bool Synced, int Behind, string Message)> SyncWithBaseAsync(string worktree, string baseBranch, CancellationToken cancellationToken)
    {
        var count = await RunAsync(worktree, $"rev-list --count HEAD..{baseBranch}", cancellationToken);
        // A count that could not be read is not a count of zero: the branch may be far behind.
        if (!count.Succeeded || !int.TryParse(count.Output, out var behind))
            return (false, 0, $"could not compare with {baseBranch}: {count.Combined}");
        if (behind == 0)
            return (true, 0, "up to date");

        var merge = await RunAsync(worktree, $"merge --no-edit {baseBranch}", cancellationToken);
        if (merge.Succeeded)
            return (true, behind, merge.Output);
        await RunAsync(worktree, "merge --abort", cancellationToken);
        return (false, behind, merge.Combined);
    }

    /// <summary>Merge the job branch into the base branch in the main checkout. Refuses (instead of
    /// stashing or switching) when the main checkout is on another branch or has tracked changes, and
    /// aborts a conflicting merge, so a human's work in progress is never touched.</summary>
    public async Task<(bool Merged, string Message)> MergeAsync(string repo, Card job, CancellationToken cancellationToken)
    {
        var current = await CurrentBranchAsync(repo, cancellationToken);
        if (current != job.Base)
            return (false, $"the main checkout is on '{current ?? "detached HEAD"}', not '{job.Base}'");

        var dirty = await RunAsync(repo, "status --porcelain --untracked-files=no", cancellationToken);
        if (!dirty.Succeeded || dirty.Output.Length > 0)
            return (false, $"the main checkout has uncommitted changes to tracked files");

        var merge = await RunAsync(repo, $"merge --no-ff {job.Branch} -m \"factory: {job.Id} {job.Title.Replace('"', '\'')}\"", cancellationToken);
        if (!merge.Succeeded)
        {
            await RunAsync(repo, "merge --abort", cancellationToken);
            return (false, $"git merge failed: {merge.Combined}");
        }
        return (true, merge.Output);
    }

    /// <summary>The commit a worktree is on when it has no changes at all, or null when it has
    /// changes. Throws when git fails: a worktree that cannot be read is not known to have changes.</summary>
    public async Task<string?> CleanHeadAsync(string worktree, CancellationToken cancellationToken)
    {
        if (!HasGitMarker(worktree)) throw new InvalidOperationException($"could not read the worktree: missing .git at '{worktree}'");
        var status = await RunAsync(worktree, "status --porcelain", cancellationToken);
        if (!status.Succeeded) throw new InvalidOperationException($"could not read the worktree: {status.Combined}");
        if (status.Output.Length != 0) return null;
        var head = await RunAsync(worktree, "rev-parse HEAD", cancellationToken);
        return head.Succeeded ? head.Output.Trim() : throw new InvalidOperationException($"could not read the worktree's commit: {head.Combined}");
    }

    /// <summary>The tracked files a worktree changes, staged or not. Throws when git fails.</summary>
    public async Task<IReadOnlyList<string>> TrackedChangesAsync(string worktree, CancellationToken cancellationToken)
    {
        var status = await RunAsync(worktree, "status --porcelain --untracked-files=no", cancellationToken);
        return status.Succeeded ? StatusPaths(status.Output) : throw new InvalidOperationException($"git status failed: {status.Combined}");
    }

    /// <summary>What <see cref="SetAsideUntrackedAsync"/> moved, and the path it could not move with
    /// the reason, when a move failed. The paths are relative to the worktree, with <c>/</c>.</summary>
    public sealed record SetAside(IReadOnlyList<string> Moved, string? Failed = null, string? Error = null);

    /// <summary>Move every file git reports as untracked out of <paramref name="worktree"/> into
    /// <paramref name="destination"/>, each at its place relative to the worktree. Ignored files stay
    /// where they are. A link (symlink or junction) is moved as the link itself, never through it, so
    /// nothing outside the worktree moves. Stops at the first path it cannot move.</summary>
    public async Task<SetAside> SetAsideUntrackedAsync(string worktree, string destination, CancellationToken cancellationToken)
    {
        // -z: each path as it is on disk, without the quotes git puts around a name with a space.
        // --untracked-files=all: each file by name, so an untracked folder's ignored files are left alone.
        var status = await RunAsync(worktree, "status --porcelain -z --untracked-files=all", cancellationToken);
        if (!status.Succeeded) throw new InvalidOperationException($"git status failed: {status.Combined}");
        var moved = new List<string>();
        foreach (var path in UntrackedPaths(status.Output).Select(path => OutermostLink(worktree, path) ?? path.TrimEnd('/')).Distinct())
        {
            var relative = path.Replace('/', Path.DirectorySeparatorChar);
            var source = Path.Combine(worktree, relative);
            var target = Path.Combine(destination, relative);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                // A folder here is a link or a nested repository: git names no other folder with -uall.
                if (Directory.Exists(source)) Directory.Move(source, target);
                else File.Move(source, target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new SetAside(moved, path, e.Message);
            }
            moved.Add(path);
        }
        return new SetAside(moved);
    }

    /// <summary>The outermost link (symlink or junction) on <paramref name="path"/> inside the worktree,
    /// the path itself included; else null.</summary>
    private static string? OutermostLink(string worktree, string path)
    {
        var parts = path.TrimEnd('/').Split('/');
        for (var i = 1; i <= parts.Length; i++)
        {
            var prefix = string.Join('/', parts[..i]);
            var full = Path.Combine(worktree, prefix.Replace('/', Path.DirectorySeparatorChar));
            if ((File.Exists(full) || Directory.Exists(full) || new FileInfo(full).LinkTarget != null)
                && File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint))
                return prefix;
        }
        return null;
    }

    /// <summary>The untracked paths in the output of <c>git status --porcelain -z</c>. A rename or
    /// copy entry is followed by its original path, which is skipped.</summary>
    internal static IReadOnlyList<string> UntrackedPaths(string porcelainZ)
    {
        var entries = porcelainZ.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var untracked = new List<string>();
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry.Length <= 3) continue;
            if (entry.StartsWith("?? ", StringComparison.Ordinal)) untracked.Add(entry[3..]);
            else if (entry[0] is 'R' or 'C') i++;
        }
        return untracked;
    }

    /// <summary>Put a worktree back on <paramref name="head"/> with no changes, and say what was undone:
    /// the changed paths, or the commits made since. Null when it was already there. Throws when git
    /// fails: what the worktree then holds is unknown, and nothing may be built on it.</summary>
    public async Task<string?> RestoreAsync(string worktree, string head, CancellationToken cancellationToken)
    {
        async Task<string> GitAsync(string arguments)
        {
            if (!HasGitMarker(worktree)) throw new InvalidOperationException($"could not restore the worktree: missing .git at '{worktree}'");
            var result = await RunAsync(worktree, arguments, cancellationToken);
            return result.Succeeded ? result.Output
                : throw new InvalidOperationException($"could not restore the worktree: {result.Combined}");
        }
        var status = await GitAsync("status --porcelain");
        var committed = int.TryParse(await GitAsync($"rev-list --count {head}..HEAD"), out var count) ? count : 0;
        // No new commits is also what a branch moved back to an older commit has: compare the commit itself.
        var moved = (await GitAsync("rev-parse HEAD")).Trim() != head;
        if (status.Length == 0 && !moved)
            return null;
        await GitAsync($"reset --hard {head}");
        await GitAsync("clean -fd");
        var paths = StatusPaths(status);
        return string.Join(", ", ((string[])(committed > 0 ? [$"{committed} commit(s)"] : moved ? ["a branch moved to another commit"] : [])).Concat(paths.Take(8)))
            + (paths.Count > 8 ? $" and {paths.Count - 8} more" : "");
    }

    /// <summary>The paths in the output of <c>git status --porcelain</c>. Each line is a two-letter
    /// status, a space and the path, and the status of a file that is changed but not staged starts
    /// with a space: a line is never trimmed at its start.</summary>
    internal static IReadOnlyList<string> StatusPaths(string porcelain) =>
        [.. porcelain.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd())
            .Where(line => line.Length > 3)
            .Select(line => line[3..])];

    /// <summary>Give back what an ended card holds, and say what happened, or null when it held
    /// nothing. A worktree with uncommitted changes is kept: it may be the only copy of that work.
    /// The branch is kept when it has commits the base branch lacks: after a merge it has none.</summary>
    public async Task<string?> ReleaseAsync(string repo, string? worktree, string branch, string baseBranch, CancellationToken cancellationToken)
    {
        if (!HasGitMarker(repo)) throw new IOException($"Missing Git checkout at '{repo}'.");
        var held = Directory.Exists(worktree);
        if (held && worktree != null)
        {
            if (!await IsCardWorktreeAsync(repo, worktree, branch, cancellationToken))
                return $"Worktree kept: cannot verify repository and branch '{branch}' at '{worktree}'.";
            var status = await RunAsync(worktree, "status --porcelain", cancellationToken);
            if (!status.Succeeded) throw new IOException(status.Combined);
            if (status.Output.Length != 0)
                return $"Worktree kept: it has uncommitted changes ({worktree})";
            var removed = await RunAsync(repo, $"worktree remove --force \"{worktree}\"", cancellationToken);
            if (!removed.Succeeded) throw new IOException(removed.Combined);
        }
        var ahead = await RunAsync(repo, $"rev-list --count {baseBranch}..{branch}", cancellationToken);
        if (!ahead.Succeeded)
        {
            var exists = await RunAsync(repo, $"show-ref --verify --quiet refs/heads/{branch}", cancellationToken);
            if (exists.ExitCode == 1) return held ? "Worktree removed" : null;
            throw new IOException(ahead.Combined);
        }
        if (ahead.Output.Trim() != "0")
            return $"Worktree removed; branch {branch} keeps {ahead.Output.Trim()} commit(s)";
        var deleted = await RunAsync(repo, $"branch -d {branch}", cancellationToken);
        if (!deleted.Succeeded) throw new IOException(deleted.Combined);
        return "Worktree and empty branch removed";
    }

    /// <summary>Find the linked worktree currently checked out on <paramref name="branch"/>, or null if none.</summary>
    public async Task<string?> FindWorktreeForBranchAsync(string repo, string branch, CancellationToken cancellationToken)
    {
        var list = await RunAsync(repo, "worktree list --porcelain", cancellationToken);
        if (!list.Succeeded) throw new IOException(list.Combined);
        var target = $"refs/heads/{branch}";
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repo));
        string? current = null;
        foreach (var raw in list.Output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) { current = null; continue; }
            if (line.StartsWith("worktree ", StringComparison.Ordinal)) current = line["worktree ".Length..].Trim();
            else if (line == $"branch {target}" && current != null
                && !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(current)), root, StringComparison.OrdinalIgnoreCase))
                return current;
        }
        return null;
    }

    /// <summary>Remove a worktree and its folder. One that is not there is not an error.</summary>
    public async Task RemoveWorktreeAsync(string repo, string worktree, CancellationToken cancellationToken)
    {
        await RunAsync(repo, $"worktree remove --force \"{worktree}\"", cancellationToken);
        // Git forgets the worktree but can leave its folder behind with the build output in it
        // (hundreds of megabytes per job for a real solution), so what is left is deleted here.
        try
        {
            if (Directory.Exists(worktree))
                Directory.Delete(worktree, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A build server still holds a file: the folder stays, and nothing depends on it.
        }
        await RunAsync(repo, "worktree prune", cancellationToken);
    }
}
