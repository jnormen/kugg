using System.Text;
using System.Text.RegularExpressions;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;

namespace Kugg.Features.Runners;

/// <summary>Save the net change since the assigned commit, including new files, staged
/// edits and local commits. No commit, ref, stash or real index is written.</summary>
internal sealed partial class RecoveryPatch(ProcessRunner processes)
{
    private readonly GitCli _git = new(processes);
    private const string Diff = "diff --binary --full-index --no-color --no-ext-diff --no-renames --no-textconv --ita-invisible-in-index --src-prefix=a/ --dst-prefix=b/";
    private static readonly string Excludes = string.Join(' ', new[]
    {
        ".env*", "*.pem", "*.key", "*.pfx", "*.p12", "*.jks", ".npmrc", ".netrc", ".pypirc", "id_rsa*",
        "id_ed25519*", "*.kdbx", "credentials*", "secrets.*", "appsettings.*.local.json", ".aws/**", ".ssh/**"
    }.Select(pattern => $":(glob,icase,exclude)**/{pattern}"));

    [GeneratedRegex(@"^GIT binary patch|^(?:old mode |new mode |new file mode |deleted file mode |index \w+\.\.\w+ )(?:120000|160000)|-----BEGIN [\w ]*PRIVATE KEY-----|(?:gh[pousr]_|github_pat_|AKIA|sk-)[a-zA-Z0-9_-]{16,}|(?:password|client_secret|api[_-]?key|access[_-]?token)[""']?\s*[:=]\s*[""']?[^\s""']{8,}", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex UnsafePatch();

    public async Task<byte[]> CaptureAsync(string repo, Card job, string start, CancellationToken token)
    {
        var tree = StepRunner.Worktree(job);
        if (!await _git.IsCardWorktreeAsync(repo, tree, job.Branch, token))
            throw new InvalidDataException("Cannot verify recovery worktree.");
        using var temp = new Scratch();
        var env = new Dictionary<string, string>
        {
            ["GIT_INDEX_FILE"] = Path.Combine(temp.Root, "index"),
            ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_TERMINAL_PROMPT"] = "0",
        };
        async Task Run(string args)
        {
            var result = await processes.CaptureAsync("git", $"-c core.hooksPath=\"{temp.Root}\" -c core.longpaths=true {args}",
                tree, token, env, maxCharsPerStream: 1024);
            if (!result.Succeeded) throw new IOException("Git could not capture a recovery patch.");
        }
        await Run($"merge-base --is-ancestor {start} HEAD");
        await Run($"read-tree {start}");
        await Run($"add --intent-to-add -- . {Excludes}");
        await Run($"{Diff} --output=\"{temp.File}\" {start} -- . {Excludes}");
        if (new FileInfo(temp.File).Length > RecoveryPacket.Limit)
            throw new InvalidDataException("Recovery patch exceeds 4 MiB.");
        var patch = await File.ReadAllBytesAsync(temp.File, token);
        Check(patch);
        return patch;
    }

    private static void Check(byte[] patch)
    {
        if (UnsafePatch().IsMatch(Encoding.UTF8.GetString(patch)))
            throw new InvalidDataException("Recovery skipped a patch containing binary or sensitive data, links or submodules.");
    }

    public async Task<string> RestoreAsync(string repo, Card job, string start, byte[] patch, bool originalTree, CancellationToken token)
    {
        Check(patch);
        var tree = StepRunner.Worktree(job);
        if (!await _git.IsCardWorktreeAsync(repo, tree, job.Branch, token))
            throw new InvalidDataException("Cannot verify recovery worktree.");
        var head = await _git.RunAsync(tree, "rev-parse HEAD", token);
        var status = await _git.RunAsync(tree, "status --porcelain --untracked-files=normal", token);
        if (!head.Succeeded || !status.Succeeded) throw new IOException("Could not check the local worktree.");
        if (head.Output != start || status.Output.Length != 0)
        {
            if (originalTree) return "Kept existing changes in the original worktree.";
            if ((await CaptureAsync(repo, job, start, token)).AsSpan().SequenceEqual(patch))
                return "The recovery patch is already present.";
            throw new IOException("Recovery stopped. The destination contains different local changes. Keep them safe and use a clean checkout.");
        }
        using var temp = new Scratch();
        await File.WriteAllBytesAsync(temp.File, patch, token);
        foreach (var check in new[] { "--check", "" })
        {
            var result = await _git.RunAsync(tree, $"apply {check} --whitespace=nowarn \"{temp.File}\"", token);
            if (!result.Succeeded) throw new IOException("Recovery patch conflicts with this worktree. Inspect it before resuming.");
        }
        return "Restored unfinished edits from an encrypted recovery point.";
    }

    private sealed class Scratch : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("kugg-patch-").FullName;
        public string File => Path.Combine(Root, "changes.patch");
        public void Dispose() => Directory.Delete(Root, true);
    }
}
