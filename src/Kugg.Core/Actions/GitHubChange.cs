using System.Text.Json;
using Kugg.Boards;
using Kugg.Engine;

namespace Kugg.Actions;

/// <summary>Open an already published card branch. The board cannot supply a command, host or credentials.</summary>
internal static class GitHubChange
{
    internal sealed record Source(string Repository, string Branch, string Base, string Head, string Target);

    internal static async Task<string> OpenAsync(Card card, ProcessRunner processes, Func<CancellationToken, Task>? authorize, CancellationToken token)
    {
        const string setting = "KUGG_GITHUB_PR_REPOSITORY";
        if (authorize == null || card.Repo == null || !card.Repo.Equals(Environment.GetEnvironmentVariable(setting), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Use a personal runner with {setting} set to the exact github.com/owner/repository.");
        if (card.PublishedHead == null)
            throw new InvalidOperationException("Publish the card branch before opening a change.");
        var directory = StepDelivery.Worktree(card);
        var git = new GitCli(processes);
        async Task<string> Read(string args)
        {
            var result = await git.RunAsync(directory, args, token);
            return result.Succeeded ? result.Output : throw new IOException("Cannot verify the checkout and published revisions.");
        }
        if (!SafeName(card.Base) || !SafeName(card.Branch) || card.Base == card.Branch ||
            !card.Branch.StartsWith("workspace/", StringComparison.Ordinal) ||
            RepoAddress.Normalize(await Read("remote get-url origin")) != card.Repo ||
            await git.CurrentBranchAsync(directory, token) != card.Branch ||
            await Read("rev-parse HEAD") != card.PublishedHead || await Read("status --porcelain") != "")
            throw new InvalidOperationException("Expected a clean checkout of this card's published branch and origin.");
        var target = await Read($"rev-parse refs/remotes/origin/{card.Base}");
        var refs = (await Read($"ls-remote --refs origin refs/heads/{card.Branch} refs/heads/{card.Base}")).Split('\n', StringSplitOptions.TrimEntries);
        if (!refs.Contains($"{card.PublishedHead}\trefs/heads/{card.Branch}") || !refs.Contains($"{target}\trefs/heads/{card.Base}"))
            throw new InvalidOperationException("Source or target changed. Refresh the checkout and verify again.");
        async Task<string> Api(string args)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(1));
            var response = await processes.CaptureAsync("gh", $"api --hostname github.com {args}", AppContext.BaseDirectory, timeout.Token,
                new Dictionary<string, string> { ["GH_PROMPT_DISABLED"] = "1" }, maxCharsPerStream: 1024 * 1024);
            return response.Succeeded ? response.Output :
                throw new IOException("GitHub request failed. Check gh access and the branch, then resume to check for an existing change.");
        }
        return await ReconcileAsync(new(card.Repo, card.Branch, card.Base, card.PublishedHead, target), Api, () => authorize(token));
    }

    private static bool SafeName(string name) => name.Length > 0 && !name.StartsWith('-') &&
        !name.Contains("..", StringComparison.Ordinal) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/');

    internal static async Task<string> ReconcileAsync(Source source, Func<string, Task<string>> api, Func<Task> authorize)
    {
        if (source.Repository.Split('/') is not ["github.com", var owner, var repo] ||
            !SafeName(owner) || !SafeName(repo) || owner == "." || repo == "." || !SafeName(source.Branch) || !SafeName(source.Base))
            throw new InvalidOperationException("Unsupported repository or branch name.");
        var name = $"{owner}/{repo}";
        var endpoint = $"repos/{name}/pulls";
        var matches = JsonSerializer.Deserialize<JsonElement[]>(await api(
            $"{endpoint} --method GET -f state=all -f head={owner}:{source.Branch} -F per_page=2"));
        JsonElement change;
        if (matches is [])
        {
            await authorize();
            change = JsonSerializer.Deserialize<JsonElement>(await api(
                $"{endpoint} --method POST -f head={source.Branch} -f base={source.Base} -f title=\"Kugg {source.Branch}\""));
        }
        else if (matches is [var existing]) change = existing;
        else throw new InvalidOperationException("Multiple changes found for this branch. Resolve them before resuming.");

        bool Matches(JsonElement side, string branch, string sha) =>
            string.Equals(side.GetProperty("repo").GetProperty("full_name").GetString(), name, StringComparison.OrdinalIgnoreCase) &&
            side.GetProperty("ref").GetString() == branch && side.GetProperty("sha").GetString() == sha;

        var number = change.GetProperty("number").GetInt32();
        var url = $"https://github.com/{name}/pull/{number}";
        if (number <= 0 || !url.Equals(change.GetProperty("html_url").GetString(), StringComparison.OrdinalIgnoreCase) ||
            change.GetProperty("state").GetString() != "open" ||
            !Matches(change.GetProperty("head"), source.Branch, source.Head) ||
            !Matches(change.GetProperty("base"), source.Base, source.Target))
            throw new InvalidOperationException("The change is closed or no longer matches the repository, branches and revisions. Verify again.");
        return JsonSerializer.Serialize(new { number, url, state = "open", source.Repository, source.Branch, source.Head, source.Base, source.Target });
    }
}
