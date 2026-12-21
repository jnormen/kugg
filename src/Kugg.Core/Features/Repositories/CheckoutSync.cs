using Kugg.Features.Runners;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;

namespace Kugg.Features.Repositories;

internal enum CheckoutResult { Updated, Current, WrongCheckout, WrongBranch, WrongUpstream, Busy, Dirty, Diverged, Disabled }

internal static class CheckoutSync
{
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);

    // Only a bounded result crosses the wire. Git diagnostics can contain paths and credentials.
    internal static string Message(this CheckoutResult result) => result switch
    {
        CheckoutResult.Updated => "Personal checkout updated by git pull --rebase --ff-only.",
        CheckoutResult.Current => "Personal checkout already contains the remote tip.",
        CheckoutResult.WrongCheckout => "Checkout sync skipped: repository or Git owner changed.",
        CheckoutResult.WrongBranch => "Checkout sync skipped: the target branch is not checked out.",
        CheckoutResult.WrongUpstream => "Checkout sync skipped: target branch must track the same branch on origin.",
        CheckoutResult.Busy => "Checkout sync skipped: another Git operation is in progress.",
        CheckoutResult.Dirty => "Checkout sync skipped: local changes or a file in the way. Check git status.",
        CheckoutResult.Diverged => "Checkout sync skipped: local and remote history diverged. Inspect local commits.",
        CheckoutResult.Disabled => "Checkout sync disabled in local Git configuration.",
        _ => "Checkout sync result unknown.",
    };

    internal static async Task<CheckoutResult> RunAsync(GitCli git, string checkout, BranchCleanup request, CancellationToken token)
    {
        Task<ProcessResult> Run(string args) => git.RunAsync(checkout, args, token);
        async Task<string?> Read(string args) => await Run(args) is { Succeeded: true } result ? result.Output.Trim() : null;

        // Git quotes backslashes in .git/config on Windows and unescapes them in remote get-url.
        static string Identity(string address) => RepoAddress.Normalize(RepoAddress.Normalize(address).Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(request.SyncOwner) || RepoAddress.Of(checkout) is not { } registered
            || Identity(registered) != Identity(request.Repository)
            || await Read("config user.name") != request.SyncOwner
            || await Read("remote get-url origin") is not { } origin
            || Identity(origin) != Identity(request.Repository))
            return CheckoutResult.WrongCheckout;
        if (await Read("config --bool kugg.syncCheckout") == "false") return CheckoutResult.Disabled;
        if (await Read("symbolic-ref --quiet HEAD") != $"refs/heads/{request.Base}") return CheckoutResult.WrongBranch;
        if (await Read("rev-parse --symbolic-full-name @{upstream}") != $"refs/remotes/origin/{request.Base}")
            return CheckoutResult.WrongUpstream;
        var directory = await Read("rev-parse --absolute-git-dir") ?? throw new IOException("Cannot locate Git metadata.");
        foreach (var marker in new[] { "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "BISECT_START", "sequencer",
                     "rebase-merge", "rebase-apply", "index.lock" })
            if (Path.Exists(Path.Combine(directory, marker))) return CheckoutResult.Busy;
        if (await Read("status --porcelain --untracked-files=no --ignore-submodules=none") != "")
            return CheckoutResult.Dirty;
        var before = await Read("rev-parse HEAD") ?? throw new IOException("Cannot inspect checkout HEAD.");

        // Never switch branches, stash edits, or rewrite someone's local commits on an unattended pull.
        var pull = await Run("pull --rebase --ff-only --no-autostash --no-recurse-submodules");
        if (!pull.Succeeded)
        {
            if ((await Run("merge-base --is-ancestor HEAD @{upstream}")).ExitCode == 1
                && (await Run("merge-base --is-ancestor @{upstream} HEAD")).ExitCode == 1)
                return CheckoutResult.Diverged;
            // Git refuses to overwrite an untracked file. Check with a dry run instead of parsing
            // localized errors or blocking an unrelated file elsewhere in the checkout.
            if (!(await Run("read-tree --dry-run -m -u HEAD @{upstream}")).Succeeded)
                return CheckoutResult.Dirty;
            throw new IOException("Personal checkout pull failed.");
        }
        if (await Read("symbolic-ref --quiet HEAD") != $"refs/heads/{request.Base}"
            || !(await Run("merge-base --is-ancestor @{upstream} HEAD")).Succeeded)
            throw new IOException("Cannot verify personal checkout after pull.");
        return before == await Read("rev-parse HEAD") ? CheckoutResult.Current : CheckoutResult.Updated;
    }
}
