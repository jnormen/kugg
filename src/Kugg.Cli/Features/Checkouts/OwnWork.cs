using System.Text;
using System.Text.RegularExpressions;
using Kugg.Features.Repositories;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;

namespace Kugg.Cli.Features.Checkouts;

/// <summary>What the person has in the folder that a new job would not get from origin.</summary>
/// <param name="Uncommitted">Changed and new files, without those Git ignores.</param>
/// <param name="Unpushed">Commits that exist only on this computer.</param>
/// <param name="LeftOut">Changed files that Kugg never sends, such as .env.</param>
internal sealed record OwnWork(IReadOnlyList<string> Uncommitted, int Unpushed, IReadOnlyList<string> LeftOut);

/// <summary>Where a job from this folder starts, and what to settle with the person before it does.</summary>
/// <param name="BaseBranch">The branch here when origin has it, else origin's default. Null when neither is known.</param>
/// <param name="PushProblem">Why this computer cannot push to origin.</param>
internal sealed record CheckoutState(string? BaseBranch, string? DefaultBranch, OwnWork? OwnWork, string? PushProblem)
{
    /// <summary>Ends in .txt since it is attached to the job as text.</summary>
    internal const string PatchName = "own-work.patch.txt";
    private const string BranchPrefix = "refs/heads/";
    private static readonly TimeSpan Network = TimeSpan.FromSeconds(20);
    private static readonly Regex Credentials = new(@"//[^/@\s]+@", RegexOptions.NonBacktracking);

    internal static async Task<CheckoutState> ReadAsync(string root, CancellationToken token)
    {
        var git = new GitCli(new ProcessRunner()) { NetworkTimeout = Network };
        var branch = await git.CurrentBranchAsync(root, token);
        var hasOrigin = (await git.RunAsync(root, "remote get-url origin", token)).Succeeded;
        var (start, main) = hasOrigin ? await StartAsync(git, root, branch, token) : (branch, null);
        var problem = hasOrigin ? await PushProblemAsync(git, root, token) : null;
        return new(start, main, await OwnWorkAsync(git, root, hasOrigin, token), problem);
    }

    // A branch that origin removed after its merge is still remembered here, so origin is asked first.
    private static async Task<(string? Start, string? Default)> StartAsync(GitCli git, string root, string? branch, CancellationToken token)
    {
        var remote = await git.RunAsync(root, "ls-remote --symref origin HEAD" + (branch == null ? "" : $" {BranchPrefix}{branch}"), token);
        if (remote.Succeeded)
        {
            var lines = remote.Output.Split('\n').Select(line => line.Trim()).ToList();
            var head = lines.Find(line => line.StartsWith("ref: " + BranchPrefix, StringComparison.Ordinal) && line.EndsWith("\tHEAD", StringComparison.Ordinal));
            var main = head?["ref: ".Length..].Split('\t')[0][BranchPrefix.Length..];
            return (branch != null && lines.Exists(line => line.EndsWith("\t" + BranchPrefix + branch, StringComparison.Ordinal)) ? branch : main, main);
        }
        const string origin = "origin/";
        var remembered = await git.RunAsync(root, "symbolic-ref --quiet --short refs/remotes/origin/HEAD", token);
        var known = remembered.Succeeded && remembered.Output.StartsWith(origin, StringComparison.Ordinal) ? remembered.Output[origin.Length..] : null;
        return (branch != null && (await git.RunAsync(root, $"show-ref --verify --quiet refs/remotes/origin/{branch}", token)).Succeeded ? branch : known, known);
    }

    // Asks origin whether it would accept a branch. A dry run sends nothing, and --no-verify keeps the person's hooks out of it.
    private static async Task<string?> PushProblemAsync(GitCli git, string root, CancellationToken token)
    {
        if (!(await git.RunAsync(root, "rev-parse --verify --quiet HEAD", token)).Succeeded) return null;
        var push = await git.RunAsync(root, "push --dry-run --no-verify origin HEAD:refs/heads/workspace/kugg-access-check", token);
        return push.Succeeded ? null
            : push.Combined.Split('\n').Select(line => Credentials.Replace(line.Trim(), "//")).FirstOrDefault(line => line.Length > 0) ?? "Git refused the push.";
    }

    private static async Task<OwnWork?> OwnWorkAsync(GitCli git, string root, bool hasOrigin, CancellationToken token)
    {
        var tracked = await git.RunAsync(root, "diff --name-only -z HEAD", token);
        var added = await git.RunAsync(root, "ls-files --others --exclude-standard -z", token);
        var files = Paths(tracked).Concat(Paths(added)).Distinct(StringComparer.Ordinal).ToList();
        var stops = await StopsAsync(git, root, "HEAD", token);
        var split = files.ToLookup(stops);
        var commits = hasOrigin ? await git.RunAsync(root, "rev-list --count HEAD --not --remotes=origin", token) : null;
        var unpushed = commits is { Succeeded: true } && int.TryParse(commits.Output, out var count) ? count : 0;
        return files.Count == 0 && unpushed == 0 ? null : new([.. split[false]], unpushed, [.. split[true]]);
    }

    /// <summary>Write everything the folder has beyond the job's start as one patch in <paramref name="folder"/>.
    /// The folder, its index and its branches stay as they are.</summary>
    internal static async Task<string> SaveOwnWorkAsync(string root, string folder, CancellationToken token)
    {
        var processes = new ProcessRunner();
        var git = new GitCli(processes) { NetworkTimeout = Network };
        var state = await ReadAsync(root, token);
        if (state.OwnWork == null) throw new InvalidOperationException("This folder has no work of its own to take along.");
        if ((await RequireAsync(git.RunAsync(root, "ls-files --unmerged", token))).Length > 0)
            throw new InvalidOperationException("This folder has an unfinished merge. Finish it, then try again.");
        var from = "HEAD";
        if (state.DefaultBranch != null || state.OwnWork.Unpushed > 0)
        {
            if (state.BaseBranch == null) throw new InvalidOperationException("Cannot tell which branch on origin this work belongs on.");
            await RequireAsync(git.RunAsync(root, $"fetch --quiet --no-tags origin +refs/heads/{state.BaseBranch}:refs/remotes/origin/{state.BaseBranch}", token));
            from = await RequireAsync(git.RunAsync(root, $"merge-base HEAD refs/remotes/origin/{state.BaseBranch}", token));
        }
        var stops = await StopsAsync(git, root, from, token);
        var index = Path.Combine(folder, "own-work.index");
        var attributes = Path.Combine(folder, "own-work.attributes");
        var patch = Path.Combine(folder, PatchName);
        var aside = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = index };
        Task<ProcessResult> Aside(string arguments) => processes.CaptureAsync("git", $"-c core.longpaths=true -c core.quotepath=false {arguments}", root, token, aside, outputEncoding: Encoding.UTF8);
        try
        {
            await RequireAsync(Aside("read-tree HEAD"));
            await RequireAsync(Aside("add --all"));
            var skipped = Paths(await Aside($"diff --cached --name-only --no-renames -z {from}")).Where(stops)
                .Select(path => $" \":(exclude,top,literal){path}\"");
            Task<string> Diff(string options) => RequireAsync(Aside(
                $"{options}diff --cached --binary --full-index --no-renames --no-color --no-ext-diff --no-textconv --src-prefix=a/ --dst-prefix=b/ \"--output={patch}\" {from} -- \":(top)\"{string.Concat(skipped)}"));
            await Diff("");
            if (!System.Text.Unicode.Utf8.IsValid(await File.ReadAllBytesAsync(patch, token)))
            {
                // A file in an older text encoding goes along as binary, since the patch travels as UTF-8.
                await File.WriteAllTextAsync(attributes, "* -diff\n", token);
                await Diff($"-c \"core.attributesFile={attributes}\" ");
            }
        }
        finally
        {
            File.Delete(index);
            File.Delete(attributes);
        }
        if (new FileInfo(patch).Length == 0) throw new InvalidOperationException("There is nothing to take along. Only files that Kugg never sends have changed.");
        return patch;
    }

    // Secrets, and files that were forced in past the repository's .gitignore. What the start already has is shared.
    private static async Task<Func<string, bool>> StopsAsync(GitCli git, string root, string from, CancellationToken token)
    {
        var forced = Paths(await git.RunAsync(root, "ls-files --cached --ignored --exclude-per-directory=.gitignore -z", token));
        var added = Paths(await git.RunAsync(root, $"diff --cached --name-only --no-renames --diff-filter=A -z {from}", token));
        var ignored = forced.Intersect(added, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        return path => SecretFiles.Matches(path) || ignored.Contains(path);
    }

    private static IEnumerable<string> Paths(ProcessResult result) =>
        result.Succeeded ? result.Output.Split('\0').Select(path => path.Trim('\r', '\n')).Where(path => path.Length > 0) : [];

    private static async Task<string> RequireAsync(Task<ProcessResult> command)
    {
        var result = await command;
        return result.Succeeded ? result.Output.Trim() : throw new InvalidOperationException(result.Combined);
    }
}
