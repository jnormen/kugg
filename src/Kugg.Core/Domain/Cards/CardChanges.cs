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
        var target = card.Base;
        var remoteBase = "refs/remotes/origin/" + card.Base;
        if (card.Assignment != null && (await git.RunAsync(store.Root, $"rev-parse --verify {remoteBase}", token)).Succeeded) target = remoteBase;
        var baseResult = await git.RunAsync(StepRunner.Worktree(card), $"rev-parse --verify {target}", token);
        var headResult = await git.RunAsync(StepRunner.Worktree(card), "rev-parse HEAD", token);
        if (!baseResult.Succeeded || !headResult.Succeeded) throw new IOException("Could not resolve the card's diff commits.");
        var range = $"{baseResult.Output.Trim()}...{headResult.Output.Trim()}";
        var diff = await git.RunAsync(StepRunner.Worktree(card), $"diff --no-color --no-ext-diff --find-renames {range}", token, MaxChars + 1);
        if (!diff.Succeeded) throw new IOException(diff.Combined);
        var value = new CardChanges(range, TextPreview.Prefix(diff.Output, MaxChars), diff.Output.Length > MaxChars,
            card.PullRequest?.Url ?? CompareLink(card.Repo, baseResult.Output.Trim(), headResult.Output.Trim()));
        token.ThrowIfCancellationRequested();
        AtomicFile.Write(file, stream => JsonSerializer.Serialize(stream, value, BoardJson.Options));
    }

    private static string? CompareLink(string? repository, string start, string head)
    {
        var address = RepoAddress.Normalize(repository ?? "");
        if (address.StartsWith("dev.azure.com/", StringComparison.Ordinal))
            return $"https://{address}/branchCompare?baseVersion=GC{start}&targetVersion=GC{head}";
        return address.StartsWith("github.com/", StringComparison.Ordinal) ? $"https://{address}/compare/{start}...{head}" : null;
    }
}
