using System.Text.Json;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Repositories;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Domain.Cards;

internal sealed record CardChanges(string Range, string Patch, bool Truncated, string? Url)
{
    internal const string FileName = "changes.json";
    private const int MaxChars = 500_000;

    internal static async Task CaptureAsync(BoardRuntime store, Card card, GitCli git, CancellationToken token)
    {
        var file = Path.Combine(store.JobDirectory(card.Id), FileName);
        if (!card.DiffUnavailable && card.MergeCommit != null && File.Exists(file)) return;
        var views = (card.OtherRepositories ?? []).Where(other => Directory.Exists(other.Worktree)).Select(other => (Root: other.Checkout!, Card: other.View(card))).ToList();
        var first = await ReadAsync(store.Root, card, git, views.Count == 0 ? null : FolderOf(card.Repo), token);
        var patch = first.Patch;
        foreach (var (root, view) in views)
            patch += (await ReadAsync(root, view, git, FolderOf(view.Repo), token)).Patch;
        // Once merged, the base has the same commits and there is nothing left to compare. Keep what the job changed.
        if (patch.Length == 0 && await SavedAsync(file, token) is { Patch.Length: > 0 } saved && HeadOf(saved.Range) == HeadOf(first.Range)) return;
        var value = first with { Patch = TextPreview.Prefix(patch, MaxChars), Truncated = patch.Length > MaxChars };
        token.ThrowIfCancellationRequested();
        AtomicFile.Write(file, stream => JsonSerializer.Serialize(stream, value, BoardJson.Options));
    }

    private static string HeadOf(string range) => range[(range.LastIndexOf('.') + 1)..];

    private static async Task<CardChanges?> SavedAsync(string file, CancellationToken token)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<CardChanges>(await File.ReadAllTextAsync(file, token), BoardJson.Options) : null; }
        catch (JsonException) { return null; }
    }

    private static string FolderOf(string? repository) => (repository ?? "").Split('/', '\\')[^1];

    // With several repositories each file is shown below the name of its own.
    private static async Task<CardChanges> ReadAsync(string root, Card card, GitCli git, string? folder, CancellationToken token)
    {
        var target = card.Base;
        var remoteBase = "refs/remotes/origin/" + card.Base;
        if ((card.Assignment != null || folder != null) && (await git.RunAsync(root, $"rev-parse --verify {remoteBase}", token)).Succeeded) target = remoteBase;
        var baseResult = await git.RunAsync(StepRunner.Worktree(card), $"rev-parse --verify {target}", token);
        var headResult = await git.RunAsync(StepRunner.Worktree(card), "rev-parse HEAD", token);
        if (!baseResult.Succeeded || !headResult.Succeeded) throw new IOException("Could not resolve the card's diff commits.");
        var range = $"{baseResult.Output.Trim()}...{headResult.Output.Trim()}";
        var diff = await git.RunAsync(StepRunner.Worktree(card), $"diff --no-color --no-ext-diff --find-renames{(folder == null ? "" : $" \"--src-prefix=a/{folder}/\" \"--dst-prefix=b/{folder}/\"")} {range}", token, MaxChars + 1);
        if (!diff.Succeeded) throw new IOException(diff.Combined);
        // Git leaves the prefix out of these two header lines.
        var output = folder == null ? diff.Output : System.Text.RegularExpressions.Regex.Replace(diff.Output, "(?m)^rename (from|to) ", found => $"{found.Value}{folder}/");
        if (folder != null && output.Length > 0 && !output.EndsWith('\n')) output += "\n";
        return new CardChanges(range, output, false,
            card.PullRequest?.Url ?? CompareLink(card.Repo, baseResult.Output.Trim(), headResult.Output.Trim()));
    }

    private static string? CompareLink(string? repository, string start, string head)
    {
        var address = RepoAddress.Normalize(repository ?? "");
        if (address.StartsWith("dev.azure.com/", StringComparison.Ordinal))
            return $"https://{address}/branchCompare?baseVersion=GC{start}&targetVersion=GC{head}";
        return address.StartsWith("github.com/", StringComparison.Ordinal) ? $"https://{address}/compare/{start}...{head}" : null;
    }
}
