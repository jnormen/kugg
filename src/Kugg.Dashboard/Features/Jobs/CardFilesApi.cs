using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Dashboard.Features.Insights;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Jobs;

/// <summary>A card's files and diff: <c>/api/file</c> and <c>/api/diff</c>.</summary>
internal sealed partial class CardFilesApi(DashboardContext context)
{
    /// <summary>The most a diff answer carries: past this the page shows what it has and says the rest is cut.</summary>
    private const int MaxDiffChars = 2_000_000;

    /// <summary>The most of a log the page gets: its end, where a failed run says why.</summary>
    private const int MaxLogBytes = 512 * 1024;

    public (int, string, byte[]) Learning(string? repoId, string? jobId)
    {
        var board = context.FindBoard(repoId);
        if (board == null || string.IsNullOrWhiteSpace(jobId)) return Text(404, "Unknown board or card.");
        var card = context.Index.RecordedCard(board, jobId, out var error);
        if (error != null) return Text(500, error);
        return card == null ? Text(404, "Unknown card.") : Json(InsightsTools.Learning(card.Job, DateTimeOffset.UtcNow));
    }

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,120}\.png\z", RegexOptions.CultureInvariant)]
    private static partial Regex PreviewName();

    public (int, string, byte[]) ReadPreview(string? repoId, string? jobId, string? file)
    {
        var board = context.FindBoard(repoId);
        if (board == null || string.IsNullOrEmpty(jobId) || file == null || !PreviewName().IsMatch(file))
            return Text(404, "Unknown preview.");
        var card = context.Index.RecordedCard(board, jobId, out var error);
        if (error != null) return Text(500, error);
        if (card == null) return Text(404, "Unknown card.");
        var path = ConfinedFile.Resolve(card.Store.JobsDirectory, $"{card.Job.Id}/previews/{file}");
        if (path == null) return Text(404, "Unknown preview.");
        using var stream = File.OpenRead(path);
        if (stream.Length is < 8 or > RunnerLimits.MaxFileBytes) return Text(413, "Invalid preview size.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (!bytes.AsSpan(0, 8).SequenceEqual((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]))
            return Text(415, "Expected PNG.");
        return (200, "image/png", bytes);
    }

    public (int, string, byte[]) ReadJobFile(string? repoId, string? relativePath)
    {
        var repo = context.FindBoard(repoId);
        if (repo is null || string.IsNullOrWhiteSpace(relativePath))
            return Text(404, "not found");

        BoardRuntime storage;
        var parts = relativePath.Split('/', 2);
        if (parts[0].Contains('~'))
        {
            var card = context.Index.RecordedCard(repo, parts[0], out var error);
            if (error != null) return Text(500, error);
            if (card == null || parts.Length != 2) return Text(404, "Unknown card.");
            storage = card.Store;
            relativePath = card.Job.Id + "/" + parts[1];
        }
        else storage = repo.Open();
        var full = ConfinedFile.Resolve(storage.JobsDirectory, relativePath);
        if (full == null) return Text(404, "not found");
        // A run's readable log sits in the job's logs folder. Nothing else there is served.
        var log = full.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(Path.GetDirectoryName(full)) == "logs";
        if (!log && !full.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            return Text(404, "not found");

        return log ? (200, "text/plain", Tail(full)) : (200, "text/markdown", File.ReadAllBytes(full));
    }

    private static byte[] Tail(string path)
    {
        // The agent may still be writing it.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = stream.Length;
        var bytes = new byte[Math.Min(MaxLogBytes, length)];
        stream.Position = length - bytes.Length;
        stream.ReadExactly(bytes);
        if (bytes.Length == length) return bytes;
        var line = Array.IndexOf(bytes, (byte)'\n');
        var start = line + 1;
        // A single long line can fill the window. Skip any partial UTF-8 character at its start.
        while (start < bytes.Length && (bytes[start] & 0xC0) == 0x80) start++;
        return [.. "[earlier output left out]\n"u8, .. bytes.AsSpan(start)];
    }

    /// <summary>What a job changes, as one unified diff — see <see cref="DiffRange"/>.</summary>
    public async Task<(int, string, byte[])> ReadJobDiffAsync(string? repoId, string? jobId, CancellationToken token)
    {
        var repo = context.FindBoard(repoId);
        if (repo is null || string.IsNullOrWhiteSpace(jobId))
            return Text(404, "not found");
        var card = context.Index.RecordedCard(repo, jobId, out var error);
        if (error != null) return Text(500, error);
        if (card == null) return Text(404, "Unknown card.");
        var job = card.Job;
        if (job.DiffUnavailable) return Text(404, "Diff unavailable for the latest visit.");
        var saved = Path.Combine(card.Store.JobDirectory(job.Id), CardChanges.FileName);
        if (File.Exists(saved))
        {
            var changes = JsonSerializer.Deserialize<CardChanges>(await File.ReadAllTextAsync(saved, token), BoardJson.Options);
            if (changes != null) return Json(changes with { Url = job.PullRequest?.Url ?? changes.Url });
        }
        if (DiffRange(job) is not { } range)
            return Text(404, "nothing to show: the job has no branch to compare");

        var processes = new ProcessRunner();
        if (processes.Locate("git") is null
            || (!Directory.Exists(Path.Combine(repo.Repo.Path, ".git")) && !File.Exists(Path.Combine(repo.Repo.Path, ".git"))))
            return Text(404, "The repository is unavailable on this machine.");

        var diff = await new GitCli(processes)
            .RunAsync(repo.Repo.Path, $"diff --no-color --no-ext-diff --find-renames {range}", token, MaxDiffChars + 1);
        if (!diff.Succeeded)
            return Text(404, job.MergeCommit == null
                ? "The card and base branches could not be compared."
                : "The recorded commit could not be compared with its first parent.");
        var truncated = diff.Output.Length > MaxDiffChars;
        return Json(new { Range = range, Patch = truncated ? TextPreview.Prefix(diff.Output, MaxDiffChars) : diff.Output, Truncated = truncated });
    }

    /// <summary>The git range a job's change is: its branch against the base it merges into while the
    /// job runs, the merge commit against its first parent (~1, safe in any shell) once it is merged. Null when the board's
    /// names are not plain ref names: only those reach the git command line.</summary>
    public static string? DiffRange(Card job)
    {
        if (job.MergeCommit is { } merge)
            return CommitId().IsMatch(merge) ? $"{merge}~1 {merge}" : null;
        return RefName().IsMatch(job.Base) && RefName().IsMatch(job.Branch) && !$"{job.Base}{job.Branch}".Contains("..", StringComparison.Ordinal)
            ? $"{job.Base}...{job.Branch}" : null;
    }

    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex CommitId();

    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9._/-]*$")]
    private static partial Regex RefName();
}
