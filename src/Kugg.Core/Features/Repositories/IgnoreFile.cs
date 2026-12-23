using System.Text;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;

namespace Kugg.Features.Repositories;

/// <summary>What the dashboard asks a computer about one repository's ignore file. With <paramref name="Text"/> it is a change.</summary>
/// <param name="Version">The file's blob when it was opened. Null when there was none.</param>
/// <param name="Seconds">How long the person still waits. After that nothing may be pushed.</param>
public sealed record IgnoreFileRequest(Guid Id, string Repository, string? Text = null, string? Version = null, int Seconds = 0);

/// <param name="Base">The branch the file is read from, and its rules count on.</param>
/// <param name="Branch">With a change: the branch it was pushed to.</param>
/// <param name="Error">With a <paramref name="Base"/>: the file changed since it was opened, and the reply holds it as it is now.</param>
public sealed record IgnoreFileReply(Guid Id, string? Base = null, string? Version = null, string? Text = null,
    string? Branch = null, string? Error = null);

/// <summary>Reads and changes the .gitignore a repository shares. The person's files, index and branches stay as they are.</summary>
internal static class IgnoreFile
{
    internal const int MaxLength = 256 * 1024;
    private const string Name = ".gitignore";

    internal static async Task<IgnoreFileReply> AnswerAsync(ProcessRunner processes, string checkout, IgnoreFileRequest request, CancellationToken token)
    {
        var git = new GitCli(processes);
        if (!(await git.RunAsync(checkout, "remote get-url origin", token)).Succeeded)
            throw new InvalidOperationException("This repository has no origin. Edit .gitignore in its folder.");
        var branch = await git.DefaultBranchAsync(checkout, token)
            ?? throw new InvalidOperationException("Cannot reach origin, or it has no default branch.");
        var start = $"refs/remotes/origin/{branch}";
        await RequireAsync(git.RunAsync(checkout, $"fetch --no-write-fetch-head --no-tags origin +refs/heads/{branch}:{start}", token));
        var commit = await RequireAsync(git.RunAsync(checkout, $"rev-parse {start}", token));
        var entry = await RequireAsync(git.RunAsync(checkout, $"ls-tree {commit} -- {Name}", token));
        string? version = null;
        if (entry.Length > 0)
        {
            if (!entry.StartsWith("100", StringComparison.Ordinal)) throw new InvalidOperationException($"{Name} is not an ordinary file on {branch}.");
            version = entry.Split('\t')[0].Split(' ')[2];
        }
        // A raw read keeps the line endings.
        var blob = version == null ? null : await processes.CaptureAsync("git", $"cat-file blob {version}", checkout, token,
            maxCharsPerStream: MaxLength + 1, outputEncoding: Encoding.UTF8);
        if (blob is { Succeeded: false }) throw new IOException(blob.Combined);
        var text = blob?.Output ?? "";
        if (text.Length > MaxLength) throw new InvalidOperationException($"{Name} is too large to edit here.");
        if (text.Contains((char)Rune.ReplacementChar.Value)) throw new InvalidOperationException($"{Name} is not UTF-8 text. Edit it in the repository.");
        if (request.Text == null) return new(request.Id, branch, version, text);

        if (request.Version != version) return new(request.Id, branch, version, text, Error: $"{Name} has changed on {branch} since you opened it.");
        if (Compose(text, request.Text) is not { } changed) throw new InvalidOperationException("There is nothing to save.");
        var target = $"kugg/ignore-file-{request.Id.ToString("N")[..8]}";
        await PushAsync(processes, git, checkout, commit, changed, target, token);
        return new(request.Id, branch, version, changed, target);
    }

    /// <summary>The file to save, with the line endings it had. Null when nothing but the ending differs.</summary>
    internal static string? Compose(string before, string edited)
    {
        static string Plain(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n');
        var after = Plain(edited);
        if (after == Plain(before)) return null;
        var text = after.Length == 0 ? "" : after + "\n";
        return before.Contains("\r\n", StringComparison.Ordinal) ? text.ReplaceLineEndings("\r\n") : text;
    }

    // An index of its own keeps the person's staged files out of the commit.
    private static async Task PushAsync(ProcessRunner processes, GitCli git, string checkout, string commit, string text, string target, CancellationToken token)
    {
        var folder = Directory.CreateTempSubdirectory("kugg-ignore-").FullName;
        try
        {
            var file = Path.Combine(folder, "text");
            await File.WriteAllTextAsync(file, text, new UTF8Encoding(false), token);
            var aside = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = Path.Combine(folder, "index") };
            Task<string> Aside(string arguments) => RequireAsync(processes.CaptureAsync("git", arguments, checkout, token, aside, outputEncoding: Encoding.UTF8));
            var blob = await Aside($"hash-object -w --no-filters \"{file}\"");
            await Aside($"read-tree {commit}");
            await Aside($"update-index --add --cacheinfo 100644,{blob},{Name}");
            var tree = await Aside("write-tree");
            var saved = await Aside($"commit-tree {tree} -p {commit} -m \"Update {Name}\"");
            await RequireAsync(git.RunAsync(checkout, $"push origin {saved}:refs/heads/{target}", token));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static async Task<string> RequireAsync(Task<ProcessResult> command)
    {
        var result = await command;
        return result.Succeeded ? result.Output.TrimEnd() : throw new IOException(result.Combined);
    }
}
