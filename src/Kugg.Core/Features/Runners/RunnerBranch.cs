using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Repositories;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using Kugg.Infrastructure.Processes;

namespace Kugg.Features.Runners;

/// <summary>Publish only descendants of the version the server handed out.</summary>
internal sealed class RunnerBranch(GitCli git, Func<CancellationToken, Task>? authorize = null)
{
    internal async Task<string?> PrepareAsync(string repo, Card card, CancellationToken token, bool allowUnfinishedWork = false, bool discardUnfinishedWork = false, string? recoveryBase = null, string? publication = null)
    {
        var remotes = await RunAsync(repo, "remote", token);
        var origin = remotes.Split('\n', StringSplitOptions.TrimEntries).Contains("origin");
        if (publication == "local" && origin)
            throw new InvalidOperationException("Local publication needs a checkout without an origin. Choose another checkout or change the step.");
        if (publication == "origin" && !origin)
            throw new InvalidOperationException("Branch publication needs a checkout with an origin.");
        if (!origin)
        {
            if (card.PublishedHead != null || card.CleanStartHead != null) throw new IOException("This card needs its published origin.");
            if (discardUnfinishedWork)
                await AttachWorktreeAsync(repo, card, card.Base, discardUnfinishedWork, token);
            return null;
        }
        await ValidateBranchesAsync(repo, card, token);
        await HideNeverPushedAsync(repo, token);
        // What was pushed holds the draft too: a step commits all of its work before a push.
        if (await AdoptAnnouncedPushAsync(repo, card, token)) recoveryBase = null;
        if (card.CleanStartHead != null)
            return await AttachPublishedAsync(repo, card, false, false, card.CleanStartHead, token);
        if (card.LocalWork?.Head is { } local)
            return await AttachLocalAsync(repo, card, local, allowUnfinishedWork, discardUnfinishedWork, token);
        return await AttachPublishedAsync(repo, card, allowUnfinishedWork, discardUnfinishedWork, recoveryBase, token);
    }

    // The server recorded this commit before a push whose end it never heard of. Only that exact commit is
    // the job's own: any other tip was put there by someone else and is refused below.
    private async Task<bool> AdoptAnnouncedPushAsync(string repo, Card card, CancellationToken token)
    {
        if (card.PushingHead is not { } head || head == card.PublishedHead || card.LocalWork?.Head != null) return false;
        if ((await RunAsync(repo, $"ls-remote --refs origin refs/heads/{card.Branch}", token)).Split('\t')[0] != head) return false;
        card.PublishedHead = head;
        card.CleanStartHead = null;
        return true;
    }

    // The first sentence finds the block again. An earlier version wrote another second one.
    private const string ExcludeStart = "# Kugg: files that jobs never push.";
    private const string ExcludeHint = " Add your own to the repository's .gitignore.";
    private const string ExcludeEnd = "# Kugg: end";

    // Git reads this file in every worktree of the checkout. It is never committed, so the
    // repository's own ignore file stays as it is. The check before a push is what protects.
    private async Task HideNeverPushedAsync(string repo, CancellationToken token)
    {
        var file = await RunAsync(repo, "rev-parse --path-format=absolute --git-path info/exclude", token);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await using var hold = await ExclusiveFile.OpenAsync(file + ".kugg.lock", TimeSpan.FromMinutes(1), token);
        var before = File.Exists(file) ? await File.ReadAllTextAsync(file, token) : "";
        var own = before;
        if (before.IndexOf(ExcludeStart, StringComparison.Ordinal) is >= 0 and var from)
            own = before[..from] + (before.IndexOf(ExcludeEnd, from, StringComparison.Ordinal) is >= 0 and var to
                ? before[(to + ExcludeEnd.Length)..].TrimStart('\r', '\n') : "");
        if (own.Length > 0 && !own.EndsWith('\n')) own += "\n";
        var after = own + string.Join('\n', [ExcludeStart + ExcludeHint, .. SecretFiles.Patterns, ExcludeEnd]) + "\n";
        if (after != before) AtomicFile.Write(file, after);
    }

    // Every commit that would leave this computer counts: a file that a later commit removed can
    // still be read in the history. A file that is already shared passes, as with an ignore file.
    private async Task CheckNeverPushedAsync(string repo, Card card, string head, CancellationToken token)
    {
        var stopped = await NeverPushedAsync(repo, card, head, token);
        if (stopped.Count > 0)
            throw new InvalidOperationException($"Nothing was pushed. The job's commits contain {string.Join(", ", stopped.Take(5))}{(stopped.Count > 5 ? $" and {stopped.Count - 5} more" : "")}, " +
                $"which must not be pushed. The repository's .gitignore names them, or they look like secrets. Remove the files from the commits, not only from the latest version.");
    }

    // Somebody may add a file to .gitignore after its commit was accepted. Taking it out rewrites that commit,
    // which is safe while no other computer has it. Any other rewrite of accepted work is refused.
    private async Task<bool> RemovesStoppedFilesAsync(string repo, Card card, string accepted, string head, CancellationToken token)
    {
        if (card.LocalWork?.Head != accepted || (await NeverPushedAsync(repo, card, accepted, token)).Count == 0) return false;
        var origin = card.PublishedHead ?? await RunAsync(repo, $"merge-base {accepted} refs/remotes/origin/{card.Base}", token);
        return (await git.RunAsync(repo, $"merge-base --is-ancestor {origin} {head}", token)).Succeeded;
    }

    private async Task<List<string>> NeverPushedAsync(string repo, Card card, string head, CancellationToken token)
    {
        var listed = await RunAsync(repo, $"log -c --format= --name-only --diff-filter=d -z {head} --not --remotes=origin", token);
        var paths = listed.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(name => name.Trim('\n')).Where(name => name.Length > 0).Distinct().ToList();
        if (paths.Count == 0) return [];
        // A rule merged to the default branch counts at once, also for a job that starts from an older release branch.
        List<string> shared = [card.Base];
        if (await git.DefaultBranchAsync(repo, token) is { } main && main != card.Base)
        {
            await FetchBaseAsync(repo, main, token);
            shared.Add(main);
        }
        var stopped = paths.Where(SecretFiles.Matches).ToHashSet();
        foreach (var branch in shared) stopped.UnionWith(await SharedIgnoreFiles.IgnoredAsync(git, repo, $"refs/remotes/origin/{branch}", paths, token));
        foreach (var path in stopped.ToList())
            foreach (var branch in shared)
                if ((await git.RunAsync(repo, $"cat-file -e \"refs/remotes/origin/{branch}:{path}\"", token)).Succeeded) stopped.Remove(path);
        return [.. paths.Where(stopped.Contains)];
    }

    private async Task ValidateBranchesAsync(string repo, Card card, CancellationToken token)
    {
        var branch = card.Branch;
        foreach (var name in new[] { branch, card.Base }) await ValidateBranchAsync(repo, name, token);
        if (branch == card.Base) throw new InvalidDataException("The card branch must differ from its base branch.");
    }

    private async Task ValidateBranchAsync(string repo, string name, CancellationToken token)
    {
        if (name.Contains('"') || name.Any(char.IsWhiteSpace) || name.StartsWith('-'))
            throw new InvalidDataException("Invalid Git branch name.");
        await RunAsync(repo, $"check-ref-format refs/heads/{name}", token);
    }

    // Origin decides what a base branch is, also after somebody rewrote its history. The job's own branch
    // is fetched without this: a history that no longer contains the known commits is refused there.
    private Task FetchBaseAsync(string repo, string branch, CancellationToken token) => FetchBranchAsync(repo, branch, token, rewritten: true);

    /// <summary>See what origin's base branch holds now. Without a connection the last known state counts.</summary>
    internal async Task RefreshBaseAsync(string repo, string branch, CancellationToken token)
    {
        if (!(await RunAsync(repo, "remote", token)).Split('\n', StringSplitOptions.TrimEntries).Contains("origin")) return;
        try
        {
            await ValidateBranchAsync(repo, branch, token);
            await FetchBaseAsync(repo, branch, token);
        }
        catch (IOException) { }
    }

    private async Task FetchBranchAsync(string repo, string branch, CancellationToken token, bool rewritten = false)
    {
        var target = $"refs/remotes/origin/{branch}";
        var common = await RunAsync(repo, "rev-parse --path-format=absolute --git-common-dir", token);
        await using var turn = await ExclusiveFile.OpenAsync(Path.Combine(common, "kugg-fetch.lock"), TimeSpan.FromMinutes(10), token);
        var command = $"fetch --no-write-fetch-head --no-tags origin {(rewritten ? "+" : "")}refs/heads/{branch}:{target}";
        var result = await git.RunAsync(repo, command, token);
        if (result.Succeeded) return;
        // Worktrees share remote-tracking refs. Another fetch can advance this ref between
        // negotiation and locking. Require a successful fresh fetch before trusting it.
        if (!result.Error.Contains(target, StringComparison.Ordinal)) throw new IOException(result.Combined);
        await Task.Delay(50, token);
        await RunAsync(repo, command, token);
    }

    private async Task<string?> AttachPublishedAsync(string repo, Card card, bool allowUnfinishedWork, bool discardUnfinishedWork, string? recoveryBase, CancellationToken token)
    {
        var branch = card.Branch;
        if (card.PublishedHead != null)
            await FetchBaseAsync(repo, card.Base, token);
        var source = card.PublishedHead == null ? card.Base : branch;
        string start;
        try
        {
            await (card.PublishedHead == null ? FetchBaseAsync(repo, source, token) : FetchBranchAsync(repo, source, token));
            start = await RunAsync(repo, $"rev-parse refs/remotes/origin/{source}", token);
        }
        // A server can remove a branch when it is merged. The base branch then has all of it.
        catch (IOException) when (card.PublishedHead != null)
        {
            if (!await WasDeliveredAsync(repo, card, token)) throw;
            start = card.PublishedHead;
        }
        if (card.PublishedHead != null && start != card.PublishedHead) throw Changed(branch);
        // A fresh clone can fetch a newer main while the first computer is offline.
        // Recreate the saved base only when the remote still proves its ancestry.
        if (recoveryBase != null && recoveryBase != start)
        {
            if (card.PublishedHead != null || recoveryBase.Length is not (40 or 64) || !recoveryBase.All(char.IsAsciiHexDigit) ||
                !(await git.RunAsync(repo, $"merge-base --is-ancestor {recoveryBase} {start}", token)).Succeeded)
                throw new IOException("Cannot verify the original recovery commit against the remote.");
            start = recoveryBase;
        }
        var tree = await AttachWorktreeAsync(repo, card, start, discardUnfinishedWork, token);
        return await ResolveWorktreeBaseAsync(tree, card, start, allowUnfinishedWork, token);
    }

    private async Task<bool> WasDeliveredAsync(string repo, Card card, CancellationToken token) =>
        (await RunAsync(repo, $"ls-remote --refs origin refs/heads/{card.Branch}", token)).Length == 0 &&
        (await git.RunAsync(repo, $"merge-base --is-ancestor {card.PublishedHead} refs/remotes/origin/{card.Base}", token)).Succeeded;

    // The branch on origin says nothing about these commits. The checkout that made them does.
    private async Task<string> AttachLocalAsync(string repo, Card card, string head, bool allowUnfinishedWork, bool discard, CancellationToken token)
    {
        if (!(await git.RunAsync(repo, $"cat-file -e {head}^{{commit}}", token)).Succeeded)
            throw new IOException($"This computer no longer has the job's unpushed commit {head}. Take over the job and start over.");
        await FetchBaseAsync(repo, card.Base, token);
        var tree = await AttachWorktreeAsync(repo, card, head, discard, token);
        var current = await RunAsync(tree, "rev-parse HEAD", token);
        if (current != head && !(await git.RunAsync(repo, $"merge-base --is-ancestor {head} {current}", token)).Succeeded &&
            await RemovesStoppedFilesAsync(repo, card, head, current, token)) head = current;
        return await ResolveWorktreeBaseAsync(tree, card, head, allowUnfinishedWork, token);
    }

    private async Task<string> AttachWorktreeAsync(string repo, Card card, string start, bool discard, CancellationToken token)
    {
        var tree = StepRunner.Worktree(card);
        var branch = card.Branch;
        if (card.WorkAttempt > 0) await SetAsideAsync(repo, tree, branch, token);
        var attached = await git.EnsureWorktreeAsync(repo, tree, branch, start, token);
        if (!attached.Succeeded) throw new IOException(attached.Combined);
        if (await git.CurrentBranchAsync(tree, token) != branch)
            throw new IOException($"The runner worktree at '{tree}' is on a different branch. Inspect it before resuming.");
        if (discard)
        {
            if (authorize != null) await authorize(token);
            await RunAsync(tree, "reset --hard HEAD", token);
            await RunAsync(tree, "clean -fd", token);
        }
        return tree;
    }

    /// <summary>The name of the branch that keeps earlier work of a card that was started over.</summary>
    internal static string KeptBranch(string branch, string number) => $"{branch}-kept-{number}";

    // Starting over must not build on, or remove, what the earlier attempt left in this checkout.
    private async Task SetAsideAsync(string repo, string tree, string branch, CancellationToken token)
    {
        if (Directory.Exists(tree) && await git.IsCardWorktreeAsync(repo, tree, branch, token)) return;
        if (!(await git.RunAsync(repo, $"show-ref --verify --quiet refs/heads/{branch}", token)).Succeeded) return;
        if (await git.CurrentBranchAsync(repo, token) == branch) return; // The person's own checkout is on it.
        var number = 1;
        while ((await git.RunAsync(repo, $"show-ref --verify --quiet refs/heads/{KeptBranch(branch, $"{number}")}", token)).Succeeded) number++;
        await RunAsync(repo, $"branch -m {branch} {KeptBranch(branch, $"{number}")}", token);
    }

    private readonly record struct WorktreeCheck(string Tree, string Head, string Start, bool Dirty, bool DescendsFromStart);

    private async Task<string> ResolveWorktreeBaseAsync(string tree, Card card, string start, bool allowUnfinishedWork, CancellationToken token)
    {
        var dirty = (await RunAsync(tree, "status --porcelain", token)).Length != 0;
        var head = await RunAsync(tree, "rev-parse HEAD", token);
        var descendsFromStart = head == start || (await git.RunAsync(tree, $"merge-base --is-ancestor {start} {head}", token)).Succeeded;
        var state = new WorktreeCheck(tree, head, start, dirty, descendsFromStart);
        if (allowUnfinishedWork && card.PublishedHead == null && card.LocalWork?.Head == null && await TryFindUnpublishedBaseAsync(state, token) is { } unpublishedBase)
            return unpublishedBase;
        if (dirty)
        {
            // A write step interrupted by a timeout or stop leaves unfinished work on top of the accepted commit;
            // keep it on resume instead of deadlocking the owner, unless origin moved ahead or this step is read-only.
            if (allowUnfinishedWork && descendsFromStart) return start;
            throw new IOException($"The runner worktree at '{tree}' contains unfinished work. Inspect it before resuming.");
        }
        if (head == start || (allowUnfinishedWork && descendsFromStart)) return start;
        await RunAsync(tree, $"merge --ff-only {start}", token);
        if (await RunAsync(tree, "rev-parse HEAD", token) != start) throw Changed(card.Branch);
        return start;
    }

    private async Task<string?> TryFindUnpublishedBaseAsync(WorktreeCheck state, CancellationToken token)
    {
        // Before anything has been published, origin/<base> moving ahead must not deadlock an interrupted
        // write step that still holds uncommitted edits or local unpushed commits from an earlier base.
        if (!state.Dirty && state.DescendsFromStart) return null;
        var common = await git.RunAsync(state.Tree, $"merge-base {state.Head} {state.Start}", token);
        var baseCommit = common.Succeeded ? common.Output.Trim() : "";
        return baseCommit.Length > 0 && (state.Dirty || state.Head != baseCommit) ? baseCommit : null;
    }

    /// <summary>The commit a step hands off, or null when the job has none yet. Nothing leaves this computer.</summary>
    internal async Task<string?> HandoffAsync(string repo, Card card, string start, CancellationToken token)
    {
        var tree = StepRunner.Worktree(card);
        if (!await git.IsCardWorktreeAsync(repo, tree, card.Branch, token)) throw Changed(card.Branch);
        if ((await RunAsync(tree, "status --porcelain", token)).Length != 0)
            throw new IOException("The step left uncommitted files. A write step must commit its intended output before handoff.");
        var head = await RunAsync(tree, "rev-parse HEAD", token);
        if (head == card.PublishedHead) return head;
        // A step that added no commits before anything was published must not create a remote branch.
        if (card.PublishedHead == null && card.LocalWork?.Head == null && head == start) return null;
        if (!(await git.RunAsync(tree, $"merge-base --is-ancestor {start} {head}", token)).Succeeded &&
            !await RemovesStoppedFilesAsync(repo, card, start, head, token))
            throw new IOException("The commits no longer contain the work the job had already accepted. Restore it before resuming.");
        await CheckNeverPushedAsync(repo, card, head, token);
        return head;
    }

    /// <summary>Put the job's commits on its branch at origin. A branch someone else moved is left alone.</summary>
    /// <param name="announce">Tells the server which commit is about to be pushed, and asks whether the step may go on.</param>
    internal async Task<string?> PushAsync(string repo, Card card, string start, CancellationToken token, Func<string, Task>? announce = null)
    {
        // A step can take hours. The ignore file that counts is the one on the base branch now.
        await FetchBaseAsync(repo, card.Base, token);
        var head = await HandoffAsync(repo, card, start, token);
        if (head == null || head == card.PublishedHead) return head;
        var target = $"refs/heads/{card.Branch}";
        var tip = (await RunAsync(repo, $"ls-remote --refs origin {target}", token)).Split('\t')[0];
        // An earlier push may have reached origin without the server hearing of it.
        if (tip == head) return head;
        if (tip != (card.PublishedHead ?? "") && !(tip.Length == 0 ? await WasDeliveredAsync(repo, card, token)
                : (await git.RunAsync(repo, $"merge-base --is-ancestor {tip} {head}", token)).Succeeded))
            throw Changed(card.Branch);
        if (announce != null) await announce(head);
        else if (authorize != null) await authorize(token);
        await RunAsync(repo, $"push --force-with-lease={target}:{tip} origin {head}:{target}", token);
        return head;
    }

    internal async Task<string?> StageAsync(string repo, Card card, string start, string assignment, CancellationToken token)
    {
        await FetchBaseAsync(repo, card.Base, token);
        var head = await HandoffAsync(repo, card, start, token);
        if (head == null || head == card.PublishedHead) return head;
        if (authorize != null) await authorize(token);
        await RunAsync(repo, $"push origin {head}:{PendingRef(assignment, head)}", token);
        return head;
    }

    /// <summary>Remove a finished or cancelled card's branch from <c>origin</c>, if it was pushed.
    /// Never touches the base branch or any branch outside <c>workspace/</c>. Best-effort: never fails an ended card.</summary>
    internal async Task<string?> DeleteRemoteBranchAsync(string repo, string branch, string baseBranch, string expectedHead, CancellationToken token)
    {
        if (string.IsNullOrEmpty(branch) || branch == baseBranch || !branch.StartsWith("workspace/", StringComparison.Ordinal))
            return null;
        var target = $"refs/heads/{branch}";
        var remote = await RunAsync(repo, $"ls-remote --refs origin {target}", token);
        if (remote.Length == 0) return null;
        if (!remote.StartsWith(expectedHead + "\t", StringComparison.Ordinal))
            return $"Remote branch {branch} kept: its head changed after publication.";
        await RunAsync(repo, $"push --force-with-lease={target}:{expectedHead} origin :{target}", token);
        return $"Remote branch {branch} removed";
    }

    // The server has saved the report before it authorizes this transition. Every retry uses
    // the same two object IDs, including when a different machine completes the assignment.
    internal async Task PublishAsync(string repo, Card card, string assignment, string head, CancellationToken token)
    {
        var target = $"refs/heads/{card.Branch}";
        var pending = PendingRef(assignment, head);
        var refs = await RunAsync(repo, $"ls-remote --refs origin {target} {pending}", token);
        var tips = refs.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim().Split('\t')).ToDictionary(parts => parts[1], parts => parts[0]);
        if (tips.GetValueOrDefault(target) == head)
        {
            if (tips.GetValueOrDefault(pending) == head) await RemovePendingAsync(repo, pending, head, token);
            return;
        }
        if (tips.GetValueOrDefault(target) != card.PublishedHead || tips.GetValueOrDefault(pending) != head)
            throw Changed(card.Branch);
        await RunAsync(repo, $"fetch --no-tags origin {pending}", token);
        if (authorize != null) await authorize(token);
        await RunAsync(repo, $"push --force-with-lease={target}:{card.PublishedHead} origin {head}:{target}", token);
        await RemovePendingAsync(repo, pending, head, token);
    }

    // Only the server knows when no surviving lease can still need a prepared publication.
    internal async Task RemoveAbandonedAsync(string repo, Guid assignment, string baseBranch, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(baseBranch))
            throw new InvalidDataException("Cannot clean up a pending publication without its base branch.");
        if (!(await RunAsync(repo, "remote", token)).Split('\n', StringSplitOptions.TrimEntries).Contains("origin")) return;
        var id = assignment.ToString("N");
        var refs = await RunAsync(repo, $"ls-remote --refs origin {PendingRef(id, "*")}", token);
        foreach (var line in refs.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Trim().Split('\t') is not [var head, var target] ||
                head.Length is not (40 or 64) || !head.All(char.IsAsciiHexDigit) ||
                target != PendingRef(id, head) || target == $"refs/heads/{baseBranch}") continue;
            var result = await RemovePendingAsync(repo, target, head, token);
            if (!result.Succeeded) throw new IOException(result.Combined);
        }
    }

    // A cleanup failure cannot invalidate a published commit.
    private Task<ProcessResult> RemovePendingAsync(string repo, string pending, string head, CancellationToken token) =>
        git.RunAsync(repo, $"push --force-with-lease={pending}:{head} origin :{pending}", token);

    private static string PendingRef(string assignment, string head) => $"refs/heads/kugg-pending/{assignment}/{head}";
    private static InvalidOperationException Changed(string branch) =>
        new($"Branch '{branch}' differs from the card's accepted commit. Check its history before resuming.");

    private async Task<string> RunAsync(string repo, string command, CancellationToken token)
    {
        var result = await git.RunAsync(repo, command, token);
        return result.Succeeded ? result.Output.Trim() : throw new IOException(result.Combined);
    }
}
