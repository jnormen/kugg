using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;


namespace Kugg.Infrastructure.Git;

/// <summary>Git operations used by card worktrees, recovery and publication.</summary>
public sealed class GitCli(ProcessRunner runner)
{
    private static readonly IReadOnlyDictionary<string, string> NoPrompt =
        new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" };

    // An SSH clone must fail rather than wait for a passphrase or a host key nobody can answer. Keep the user's own SSH command.
    private static readonly IReadOnlyDictionary<string, string> NoPromptSsh = Environment.GetEnvironmentVariable("GIT_SSH_COMMAND") is { Length: > 0 }
        ? NoPrompt : new Dictionary<string, string>(NoPrompt) { ["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes" };

    internal TimeSpan NetworkTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Run git with long paths on: a worktree sits deeper than the repo, and on Windows a
    /// repo's long file names (snapshot tests, say) otherwise fail checkout with "Filename too long".
    /// Path quoting is off: git otherwise prints <c>å.cs</c> as <c>"\303\245.cs"</c>, which matches
    /// no protected path and no scanner finding.</summary>
    public async Task<ProcessResult> RunAsync(string directory, string arguments, CancellationToken cancellationToken, int? maxCharsPerStream = null)
    {
        Task<ProcessResult> Run(CancellationToken token) =>
            runner.CaptureAsync("git", $"-c core.longpaths=true -c core.quotepath=false {arguments}", directory, token, arguments.StartsWith("clone ", StringComparison.Ordinal) ? NoPromptSsh : NoPrompt, maxCharsPerStream, System.Text.Encoding.UTF8);

        cancellationToken.ThrowIfCancellationRequested();
        var command = arguments.Split(' ', 2)[0];
        if (command is not ("fetch" or "push" or "pull" or "clone" or "ls-remote"))
            return await Run(cancellationToken);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(NetworkTimeout);
        try { return await Run(limit.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && limit.IsCancellationRequested)
        {
            return new ProcessResult(-1, "", $"Git {command} timed out after {NetworkTimeout}.");
        }
    }

    /// <summary>The branch checked out in <paramref name="directory"/>, or null when HEAD is detached.</summary>
    public async Task<string?> CurrentBranchAsync(string directory, CancellationToken cancellationToken)
    {
        var result = await RunAsync(directory, "symbolic-ref --quiet --short HEAD", cancellationToken);
        return result.Succeeded && result.Output.Length > 0 ? result.Output : null;
    }

    /// <summary>The branch origin names as its default, or null when it cannot be asked.</summary>
    internal async Task<string?> DefaultBranchAsync(string directory, CancellationToken token)
    {
        const string prefix = "ref: refs/heads/";
        var remote = await RunAsync(directory, "ls-remote --symref origin HEAD", token);
        var line = remote.Succeeded ? remote.Output.Split('\n').FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal)) : null;
        return line?[prefix.Length..].Split('\t')[0].Trim();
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

    // Git can enumerate another worktree before its commondir file exists. All linked
    // checkouts and runner processes must coordinate on the same file.
    private async Task<FileStream> LockWorktreesAsync(string repo, CancellationToken token)
    {
        var common = await CommonDirectoryAsync(repo, token)
            ?? throw new IOException($"Cannot locate the shared Git directory for '{repo}'.");
        var path = Path.Combine(common, "kugg-worktrees.lock");
        return await ExclusiveFile.OpenAsync(path, TimeSpan.FromMinutes(2), token);
    }

    /// <summary>Make sure the job's worktree exists on its branch: create both from <paramref name="baseBranch"/>
    /// the first time, re-attach the existing branch when only the folder is gone.</summary>
    public async Task<ProcessResult> EnsureWorktreeAsync(string repo, string worktree, string branch, string baseBranch, CancellationToken cancellationToken)
    {
        if (!HasGitMarker(repo)) return new ProcessResult(1, "", $"Missing Git checkout at '{repo}'.");
        using var gate = await LockWorktreesAsync(repo, cancellationToken);
        if (HasGitMarker(worktree))
            return await IsCardWorktreeAsync(repo, worktree, branch, cancellationToken)
                ? new ProcessResult(0, "exists", "")
                : new ProcessResult(1, "", $"Cannot verify repository and branch '{branch}' at '{worktree}'. Inspect it before resuming.");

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
            if (!heldFiles) await RemoveWorktreeLockedAsync(repo, worktree, CancellationToken.None);
            throw;
        }
        if (added.Succeeded) return added;
        if (heldFiles)
            return added with { Error = $"{worktree} holds files but is not a Git worktree, so it was left as it is. Move its files away or delete the folder, then resume. {added.Error}".Trim() };
        await RemoveWorktreeLockedAsync(repo, worktree, CancellationToken.None);
        return added;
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
    /// The branch is kept when it has commits the base branch lacks, here and on origin: after a merge it has none.
    /// Which branch the person has checked out, and whether they pulled the merge, makes no difference.</summary>
    public async Task<string?> ReleaseAsync(string repo, string? worktree, string branch, string baseBranch, CancellationToken cancellationToken)
    {
        if (!HasGitMarker(repo)) throw new IOException($"Missing Git checkout at '{repo}'.");
        using var gate = await LockWorktreesAsync(repo, cancellationToken);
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
        // The card's own branch on origin does not count: it can be removed right after this.
        List<string> bases = [];
        foreach (var known in new[] { $"refs/heads/{baseBranch}", $"refs/remotes/origin/{baseBranch}" })
            if ((await RunAsync(repo, $"show-ref --verify --quiet {known}", cancellationToken)).Succeeded) bases.Add(known);
        var ahead = await RunAsync(repo, $"rev-list --count refs/heads/{branch} --not {(bases.Count == 0 ? baseBranch : string.Join(' ', bases))}", cancellationToken);
        if (!ahead.Succeeded)
        {
            var exists = await RunAsync(repo, $"show-ref --verify --quiet refs/heads/{branch}", cancellationToken);
            if (exists.ExitCode == 1) return held ? "Worktree removed" : null;
            throw new IOException(ahead.Combined);
        }
        if (ahead.Output.Trim() != "0")
            return $"Worktree removed; branch {branch} keeps {ahead.Output.Trim()} commit(s)";
        // Git's own check compares with the branch that happens to be checked out. The one above is the right one.
        var deleted = await RunAsync(repo, $"branch -D {branch}", cancellationToken);
        if (!deleted.Succeeded) throw new IOException(deleted.Combined);
        return "Worktree and empty branch removed";
    }

    /// <summary>What a card's branch holds that exists nowhere else, in words, or null when nothing would be lost.</summary>
    public async Task<string?> OnlyHereAsync(string repo, string? worktree, string branch, string baseBranch, string? pushed, CancellationToken token)
    {
        var dirty = false;
        if (worktree != null && Directory.Exists(worktree))
        {
            var status = await RunAsync(worktree, "status --porcelain", token);
            if (!status.Succeeded) throw new IOException(status.Combined);
            dirty = status.Output.Length > 0;
        }
        var known = pushed != null && (await RunAsync(repo, $"cat-file -e {pushed}^{{commit}}", token)).Succeeded ? " " + pushed : "";
        // A local merge is delivered work, also in a repository that is never pushed.
        var delivered = (await RunAsync(repo, $"show-ref --verify --quiet refs/heads/{baseBranch}", token)).Succeeded ? $" refs/heads/{baseBranch}" : "";
        var ahead = await RunAsync(repo, $"rev-list --count refs/heads/{branch} --not --remotes=origin{known}{delivered}", token);
        if (!ahead.Succeeded) throw new IOException(ahead.Combined);
        var commits = ahead.Output.Trim() switch { "0" => null, "1" => "1 commit that is not pushed", var many => $"{many} commits that are not pushed" };
        return (commits, dirty) switch
        {
            (null, false) => null,
            (null, true) => "uncommitted changes",
            (_, false) => commits,
            _ => commits + " and uncommitted changes",
        };
    }

    /// <summary>Remove a card's branch and worktree with everything in them. Only after their owner chose it.</summary>
    public async Task ThrowAwayAsync(string repo, string? worktree, string branch, CancellationToken token)
    {
        using var gate = await LockWorktreesAsync(repo, token);
        if (worktree != null && Directory.Exists(worktree))
        {
            if (!await IsCardWorktreeAsync(repo, worktree, branch, token))
                throw new IOException($"Cannot verify repository and branch '{branch}' at '{worktree}'.");
            var removed = await RunAsync(repo, $"worktree remove --force \"{worktree}\"", token);
            if (!removed.Succeeded) throw new IOException(removed.Combined);
        }
        var deleted = await RunAsync(repo, $"branch -D {branch}", token);
        if (!deleted.Succeeded) throw new IOException(deleted.Combined);
    }

    /// <summary>Find the linked worktree currently checked out on <paramref name="branch"/>, or null if none.</summary>
    public async Task<string?> FindWorktreeForBranchAsync(string repo, string branch, CancellationToken cancellationToken)
    {
        using var gate = await LockWorktreesAsync(repo, cancellationToken);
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
        using var gate = await LockWorktreesAsync(repo, cancellationToken);
        await RemoveWorktreeLockedAsync(repo, worktree, cancellationToken);
    }

    private async Task RemoveWorktreeLockedAsync(string repo, string worktree, CancellationToken cancellationToken)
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
