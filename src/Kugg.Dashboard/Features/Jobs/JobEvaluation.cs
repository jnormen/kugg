using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kugg.Dashboard.Features.Insights;
using Kugg.Dashboard.Features.WorkspaceFolders;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;

namespace Kugg.Dashboard.Features.Jobs;

// Only recorded merge evidence can identify a delivery. A branch tip can move after approval.
internal sealed record DeliveryEvidence(string Commit, string? PullRequest)
{
    internal static DeliveryEvidence? FromReport(string text)
    {
        const string prefix = "Merge commit: ";
        const string milestone = "Milestone: pr.merged ";
        if (!text.Contains(prefix, StringComparison.Ordinal)) return null;
        string? commit = null, pr = null;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                if (commit != null) return null;
                commit = line[prefix.Length..].Trim().ToString();
            }
            if (line.StartsWith(milestone, StringComparison.Ordinal))
            {
                var fields = line[milestone.Length..].Trim();
                if (pr != null || fields.IndexOf(' ') <= 0) return null;
                pr = SafeUrl(fields[..fields.IndexOf(' ')].ToString());
                if (pr == null) return null;
            }
        }
        return Full(commit) && pr != null ? new(commit!, pr) : null;
    }

    internal static DeliveryEvidence? FromAction(string text)
    {
        try
        {
            var json = JsonElement.Parse(text);
            if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("merged", out var sha)
                && sha.ValueKind == JsonValueKind.String && Full(sha.GetString())
                && json.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String
                && SafeUrl(url.GetString()) is { } pr)
                return new(sha.GetString()!, pr);
        }
        catch (JsonException) { }
        return null;
    }

    private static bool Full(string? sha) => sha is { Length: 40 or 64 } && sha.All(char.IsAsciiHexDigit);
    private static string? SafeUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme == "https" && url.UserInfo.Length == 0
            ? url.GetLeftPart(UriPartial.Path).TrimEnd('/') : null;

    internal static DeliveryEvidence? For(Card job, EvaluationCheck[] checks)
    {
        if (job.Ended == null || job.Successful == false || job.Decision == "cancelled") return null;
        var merges = checks.Where(c => c.Matches == true && c.Merge != null &&
            (job.Steps[c.Number - 1] is { Tool: "tool", Agent: "github-merge-change" } ||
             job.Milestones?.Any(m => m.Name == "pr.merged" && m.Visit == c.Visit && SafeUrl(m.Resource) == c.Merge.PullRequest) == true))
            .Select(c => c.Merge!).ToArray();
        var hashes = merges.Select(m => m.Commit).Append(job.MergeCommit).Append(job.PullRequest?.MergeCommit)
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (hashes is not [var commit] || !Full(commit)) return null;
        var urls = PullRequestInsight.Read([job]).Where(p => p.State == "merged").Select(p => SafeUrl(p.Url))
            .Concat(merges.Select(m => m.PullRequest)).OfType<string>().Distinct().ToArray();
        return urls.Length > 1 ? null : new(commit.ToLowerInvariant(), urls.SingleOrDefault());
    }
}

internal sealed record FollowUp(string Kind, string Evidence, string? Control, DateTimeOffset? Occurred)
{
    internal const int Days = 14;
    public bool Miss => Kind is "regression" or "reopened" or "incident" or "correction" or "revert";
    internal bool Valid(DateTimeOffset ended, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(Evidence) || Evidence.Length > 1000 || Control?.Length > 2000) return false;
        if (Kind == "clean") return now - ended >= TimeSpan.FromDays(Days) && Occurred == null;
        return (Kind == "request" || Miss && !string.IsNullOrWhiteSpace(Control)) &&
            Occurred >= ended && Occurred <= now && Occurred - ended < TimeSpan.FromDays(Days);
    }
}

// A visit can have parallel members and retries. Only a delivered attempt owns a report.
internal sealed record EvaluationCheck(int Number, int? Visit, string? Board, string? Step, string Member,
    string Status, string? Outcome, string? Report, bool? Matches, string? Finding, string? Suggestion,
    string? Fingerprint = null, DeliveryEvidence? Merge = null);

internal sealed record EvaluationRatings(decimal? Goal, decimal? Correctness, decimal? Instructions,
    decimal? Evidence, decimal? Decision, decimal? Tools)
{
    internal bool Valid(string? reason)
    {
        decimal?[] scores = [Goal, Correctness, Instructions, Evidence, Decision, Tools];
        return scores.All(s => s is null or 0 or 0.5m or 1)
            && (scores.All(s => s == null) || !string.IsNullOrWhiteSpace(reason));
    }
}

internal sealed record JobEvaluation(Guid Id, DateTimeOffset Saved, DateTimeOffset Ended, int Version,
    int? Visit, EvaluationCheck[] Checks, EvaluationRatings? Ratings, string? Reason, string? Improvement,
    DiscoveryKey? AnswerKey = null, Discovery[]? DiscoveryResults = null, DeliveryEvidence? Delivery = null, FollowUp? FollowUp = null,
    bool? Good = null)
{
    internal const int CurrentVersion = 1;

    internal static EvaluationCheck[] Inspect(Card job, string jobsDirectory) =>
        [.. job.Steps.Select((run, index) => Check(jobsDirectory, job.Id, run, index + 1))];

    private static EvaluationCheck Check(string root, string id, StepRun run, int number)
    {
        var place = run.WorkspaceRun;
        var check = new EvaluationCheck(number, place?.Visit, place?.Workspace, place?.StepId,
            run.Step, run.Status, run.Outcome, null, null, null, null);
        if (run.Status != StepStatus.Done)
            return check with { Finding = $"Attempt ended with status {run.Status}.",
                Suggestion = "Check the attempt log and compare any later attempt before attributing the failure." };
        if (place == null || string.IsNullOrWhiteSpace(run.Outcome))
            return check with { Finding = "Visit or outcome unavailable. Report match is unknown." };

        var stem = $"visit-{place.Visit}/{run.Step}";
        var unknown = check with { Finding = "Report or delivery receipt unavailable. Match is unknown.",
            Suggestion = "Check that the original report and receipt were retained for this visit." };
        if (id is "" or "." or ".." || id != Path.GetFileName(id) || run.Step != Path.GetFileName(run.Step))
            return unknown;
        var path = ConfinedFile.Resolve(root, $"{id}/{stem}.md");
        var receipt = ConfinedFile.Resolve(root, $"{id}/{stem}{StepRunner.ReceiptFile}");
        if (path == null) return unknown;
        try
        {
            // Do not load unbounded agent output into the dashboard process.
            if (new FileInfo(path).Length > 2_000_000 || (receipt != null && new FileInfo(receipt).Length > 12_000_000))
                return unknown with { Finding = "Report or receipt exceeds the local check size limit." };
            var text = File.ReadAllText(path);
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            check = check with { Report = stem + ".md", Fingerprint = fingerprint };
            if (receipt == null || StepRunner.ReadReceipt(receipt) is not { } delivered)
                return unknown with { Report = check.Report, Fingerprint = fingerprint };
            if (delivered.Id != run.Step || delivered.Outcome != run.Outcome ||
                string.IsNullOrWhiteSpace(text) || delivered.Text != text)
                return check with { Matches = false, Finding = "The saved member, outcome or report differs from the receipt, or the report is empty.",
                    Suggestion = "Compare the original delivery with this visit before relying on its conclusions." };
            return check with { Matches = true, Merge = run is { Tool: "tool", Agent: "github-merge-change" }
                ? DeliveryEvidence.FromAction(text) : DeliveryEvidence.FromReport(text) };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return unknown; }
    }

    // Bind the preview to this completion and its evidence. Never trust client-supplied rule scores.
    internal static string Revision(Card job, EvaluationCheck[] checks) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { CurrentVersion, job.Id, job.Created, job.Ended, job.Updated, job.Repo, job.MergeCommit, job.PullRequest, job.Milestones, job.Successful, checks }, BoardJson.Options)));

    internal bool FollowUpOnly => FollowUp != null && Good == null && AnswerKey == null && string.IsNullOrWhiteSpace(Reason) &&
        string.IsNullOrWhiteSpace(Improvement) && (Ratings == null || Ratings.Valid(null));

    internal object Summary(bool currentDelivery) => new
    {
        Id, Saved, Ended, Version, Visit, Ratings,
        Good, FollowUpOnly, CurrentDelivery = currentDelivery, FollowUpKind = FollowUp?.Kind, ConfirmedMiss = FollowUp?.Miss, Commit = Delivery?.Commit,
        Ranked = DiscoveryResults?.Count(r => r.Rank.HasValue),
        TopOne = DiscoveryResults?.Count(r => r.Rank == 1),
        TopThree = DiscoveryResults?.Count(r => r.Rank is >= 1 and <= 3),
        NamesRank = AnswerKey?.NamesRank,
        Attempts = Checks.Length, Completed = Checks.Count(c => c.Status == StepStatus.Done),
        Matched = Checks.Count(c => c.Matches == true), Compared = Checks.Count(c => c.Matches.HasValue),
        Unknown = Checks.Count(c => c.Status == StepStatus.Done && !c.Matches.HasValue)
    };
}
