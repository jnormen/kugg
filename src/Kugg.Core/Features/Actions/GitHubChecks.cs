using System.Text.Json;
using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Processes;
using Kugg.Features.CardExecution;

namespace Kugg.Features.Actions;

/// <summary>Read the project's protected-branch profile and compare it with one exact revision.</summary>
internal static class GitHubChecks
{
    internal sealed record Check(string Name, long? AppId, string State);
    internal sealed record Evidence(string Revision, string Outcome, List<Check> Checks, string? Reason = null);

    internal static async Task<Evidence> ReadAsync(string name, string revision, JsonElement profile,
        Func<string, Task<string>> api)
    {
        Evidence Unknown(string reason) => new(revision, "UNKNOWN", [], reason);
        var required = new Dictionary<string, long?>(StringComparer.Ordinal);
        if (profile.TryGetProperty("checks", out var checks))
            foreach (var item in checks.EnumerateArray())
            {
                var app = item.GetProperty("app_id");
                var id = app.ValueKind == JsonValueKind.Null ? -1 : app.GetInt64();
                if (item.GetProperty("context").GetString() is not { Length: > 0 } key ||
                    !required.TryAdd(key, id == -1 ? null : id))
                    return Unknown("Ambiguous required checks.");
            }
        if (profile.TryGetProperty("contexts", out var contexts))
            foreach (var item in contexts.EnumerateArray())
                if (item.GetString() is { Length: > 0 } key) required.TryAdd(key, null);
                else return Unknown("Missing required check name.");
        if (required.Count == 0) return Unknown("No required check profile on the target branch.");

        var root = $"repos/{name}/commits/{revision}";
        var runs = JsonElement.Parse(await api($"{root}/check-runs?filter=latest&per_page=100"));
        var statuses = JsonElement.Parse(await api($"{root}/status?per_page=100"));
        var jobs = runs.GetProperty("check_runs").EnumerateArray().ToArray();
        var legacy = statuses.GetProperty("statuses").EnumerateArray().ToArray();
        if (statuses.GetProperty("sha").GetString() != revision ||
            jobs.Any(j => j.GetProperty("head_sha").GetString() != revision) ||
            jobs.Length != runs.GetProperty("total_count").GetInt32() ||
            legacy.Length != statuses.GetProperty("total_count").GetInt32())
            return Unknown("Incomplete results or a different commit.");

        var results = new List<Check>();
        foreach (var (key, app) in required)
        {
            string? state = null;
            long? observed = null;
            foreach (var job in jobs.Where(j => j.GetProperty("name").GetString() == key))
            {
                if (state != null) return Unknown("Ambiguous required check results.");
                if (job.TryGetProperty("app", out var provider) && provider.ValueKind == JsonValueKind.Object &&
                    provider.TryGetProperty("id", out var id)) observed = id.GetInt64();
                if (app != null && observed != app)
                    return Unknown("The required check provider changed.");
                state = job.GetProperty("status").GetString() switch
                {
                    "completed" => job.GetProperty("conclusion").GetString() ?? "unknown",
                    "queued" or "in_progress" or "waiting" or "requested" or "pending" => "pending",
                    _ => "unknown"
                };
            }
            foreach (var status in legacy.Where(s => s.GetProperty("context").GetString() == key))
            {
                if (app != null) return Unknown("Cannot confirm the provider of a commit status.");
                if (state != null) return Unknown("Ambiguous required check results.");
                state = status.GetProperty("state").GetString() ?? "unknown";
            }
            results.Add(new(key, observed ?? app, state ?? "missing"));
        }
        // A technical interruption provides no verdict on the change. Never request a repair
        // while any required check is indeterminate or the full results are still pending.
        var unknown = results.FirstOrDefault(r => r.State is not ("failure" or "pending" or "missing" or "success"));
        if (unknown != null) return new(revision, "UNKNOWN", results, $"Verify {unknown.Name} ({unknown.State}) before retrying.");
        var outcome = results.Any(r => r.State is "pending" or "missing") ? "PENDING"
            : results.Any(r => r.State == "failure") ? "FAILED" : "PASSED";
        return new(revision, outcome, results);
    }

    internal static async Task<Evidence> ObserveAsync(string name, string branch, string sha, Func<string, Task<string>> api, CancellationToken token)
    {
        try
        {
            var profile = JsonElement.Parse(await api(Protection(name, branch)));
            return await ReadAsync(name, sha, profile, api);
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or FormatException or InvalidOperationException ||
            ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            return new(sha, "UNKNOWN", [], "Cannot verify GitHub protection or CI results. Check access and response coverage.");
        }
    }

    internal static async Task<StepActions.Result> ExecuteAsync(StepDelivery.MemberTask task,
        List<StepDelivery.Input> inputs, ProcessRunner runner, Func<CancellationToken, Task>? authorize, CancellationToken token)
    {
        if (inputs is not [var input] || input.Name == null || input.Value is not JsonElement receipt ||
            task.Definition.Steps[input.Step].Agents is not [{ Action: "github-open-change" or "github-open-checked-change" or "github-merge-change" } producer] ||
            producer.Action == "github-merge-change" && input.Report.Outcome != BoardDefinition.Completed)
            throw new InvalidOperationException("Select the named result of the GitHub PR or merge action.");
        return await ObserveAllAsync(task.Job, receipt, producer.Action == "github-merge-change",
            Environment.GetEnvironmentVariable, GitHubChange.Client(runner, token), authorize, token);
    }

    internal static async Task<StepActions.Result> ObserveAllAsync(Kugg.Domain.Cards.Card job, JsonElement receipt, bool merged,
        Func<string, string?> settings, Func<string, Task<string>> api, Func<CancellationToken, Task>? authorize, CancellationToken token)
    {
        var setting = merged ? "KUGG_GITHUB_MERGE_REPOSITORY" : "KUGG_GITHUB_PR_REPOSITORY";
        var views = GitHubChange.Published(job);
        var receipts = GitHubChange.Receipts(receipt);
        // One delivered before another failed is not opened, reviewed or merged again, so the last result lacks it.
        var earlier = views.FindAll(view => receipts.All(item => item.GetProperty("Repository").GetString() != view.Repo));
        if (receipts.Count + earlier.Count != Math.Max(views.Count, 1)) throw new InvalidOperationException("The result does not cover every repository of the job.");
        List<StepActions.Result> results = [];
        foreach (var item in receipts)
        {
            var view = views.Find(view => view.Repo == item.GetProperty("Repository").GetString()) ?? job;
            results.Add(await ObserveReceiptAsync(view, item, merged, setting, settings(setting), api, authorize, token));
        }
        foreach (var view in earlier)
        {
            var evidence = await ObserveDeliveredAsync(view, merged, setting, settings(setting), api, authorize, token);
            if (evidence != null) results.Add(new(evidence.Outcome, JsonSerializer.Serialize(evidence, JsonSerializerOptions.Web)));
        }
        return new(Overall(results.Select(result => result.Outcome)), GitHubChange.Combine([.. results.Select(result => result.Text)]));
    }

    /// <summary>One verdict for several repositories. As within one, nothing is called failed while a result is missing.</summary>
    internal static string Overall(IEnumerable<string> outcomes)
    {
        var all = outcomes.ToList();
        return new[] { "UNKNOWN", "PENDING", "FAILED" }.FirstOrDefault(all.Contains) ?? "PASSED";
    }

    /// <summary>Prove from GitHub that the base branch has what the job published, then read the checks of its own merge.
    /// A pull request result has nothing more to check there, which is null.</summary>
    private static async Task<Evidence?> ObserveDeliveredAsync(Kugg.Domain.Cards.Card job, bool merged, string setting, string? allowed,
        Func<string, Task<string>> api, Func<CancellationToken, Task>? authorize, CancellationToken token)
    {
        var name = Name(job.Repo);
        if (authorize == null || name == null || !GitHubChange.Allows(allowed, job.Repo) || !GitHubChange.SafeName(job.Base) ||
            !GitHubChange.SafeName(job.Branch) || job.PublishedHead is not { Length: 40 } head || !head.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException($"Use a personal runner with {setting} and a matching card revision.");
        await authorize(token);
        string? status, revision = null;
        try
        {
            status = JsonElement.Parse(await api($"repos/{name}/compare/{Uri.EscapeDataString(job.Base)}...{head}?per_page=1")).GetProperty("status").GetString();
            if (merged)
                foreach (var pull in JsonElement.Parse(await api($"repos/{name}/pulls --method GET -f state=closed -f head={name.Split('/')[0]}:{job.Branch} -F per_page=100")).EnumerateArray())
                    if (pull.GetProperty("merged_at").ValueKind == JsonValueKind.String && pull.GetProperty("head").GetProperty("sha").GetString() == head &&
                        pull.GetProperty("base").GetProperty("ref").GetString() == job.Base)
                        revision = pull.GetProperty("merge_commit_sha").GetString();
        }
        catch (Exception error) when (error is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return new(head, "UNKNOWN", [], $"Cannot verify the delivery of {job.Repo}. Check access and response coverage.");
        }
        if (status is not ("behind" or "identical")) throw new InvalidOperationException("The result does not cover every repository of the job.");
        // Without a merged pull request for this commit, the branch moved on to a commit of the base branch itself.
        return merged ? await ObserveAsync(name, job.Base, revision ?? head, api, token) : null;
    }

    private static string? Name(string? repo) => repo?.Split('/') is ["github.com", var owner, var project] && owner != "." && project != "." &&
        GitHubChange.SafeName(owner) && GitHubChange.SafeName(project) ? $"{owner}/{project}" : null;

    private static async Task<StepActions.Result> ObserveReceiptAsync(Kugg.Domain.Cards.Card job, JsonElement receipt, bool merged, string setting, string? allowed,
        Func<string, Task<string>> api, Func<CancellationToken, Task>? authorize, CancellationToken token)
    {
        var repo = job.Repo;
        var sha = receipt.GetProperty(merged ? "merged" : "Head").GetString();
        var branch = job.Base;
        if (authorize == null || repo == null || !GitHubChange.Allows(allowed, repo) ||
            Name(repo) is not { } name || !GitHubChange.SafeName(branch) ||
            sha is not { Length: 40 } || !sha.All(char.IsAsciiHexDigit) ||
            receipt.GetProperty("Repository").GetString() != repo || receipt.GetProperty("Base").GetString() != branch ||
            !merged && (receipt.GetProperty("Branch").GetString() != job.Branch || sha != job.PublishedHead))
            throw new InvalidOperationException($"Use a personal runner with {setting} and a matching card revision.");
        await authorize(token);
        var evidence = await ObserveAsync(name, branch, sha, api, token);
        if (merged && evidence.Outcome == "FAILED" && receipt.TryGetProperty("previous", out var previous) &&
            previous.GetString() is { Length: 40 } before && before.All(char.IsAsciiHexDigit))
        {
            var baseline = await ObserveAsync(name, branch, before, api, token);
            evidence = evidence with { Reason = $"Compared with {before}: {Compare(evidence, baseline)}" };
        }
        return new(evidence.Outcome, JsonSerializer.Serialize(evidence, JsonSerializerOptions.Web));
    }

    internal static string Compare(Evidence current, Evidence prior) =>
        string.Join(", ", current.Checks.Where(c => c.State != "success").Select(c =>
        {
            var old = prior.Checks.SingleOrDefault(p => p.Name == c.Name && p.AppId == c.AppId);
            var label = c.AppId == null || c.State is not ("failure" or "error") ? "unknown" : old?.State switch
            {
                "success" => "new failure",
                "failure" or "error" => "already failing",
                _ => "unknown"
            };
            return $"{c.Name} ({label})";
        }));

    internal static string Protection(string name, string branch) =>
        $"repos/{name}/branches/{Uri.EscapeDataString(branch)}/protection/required_status_checks";
}
