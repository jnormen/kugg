using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kugg.Boards;

namespace Kugg.Dashboard;

// A visit can have parallel members and retries. Only a delivered attempt owns a report.
internal sealed record EvaluationCheck(int Number, int? Visit, string? Board, string? Step, string Member,
    string Status, string? Outcome, string? Report, bool? Matches, string? Finding, string? Suggestion,
    string? Fingerprint = null);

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
    DiscoveryKey? AnswerKey = null, Discovery[]? DiscoveryResults = null)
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
            return check with { Matches = true };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return unknown; }
    }

    // Bind the preview to this completion and its evidence. Never trust client-supplied rule scores.
    internal static string Revision(Card job, EvaluationCheck[] checks) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { CurrentVersion, job.Id, job.Created, job.Ended, job.Updated, checks }, BoardJson.Options)));

    internal object Summary() => new
    {
        Id, Saved, Ended, Version, Visit, Ratings,
        Ranked = DiscoveryResults?.Count(r => r.Rank.HasValue),
        TopOne = DiscoveryResults?.Count(r => r.Rank == 1),
        TopThree = DiscoveryResults?.Count(r => r.Rank is >= 1 and <= 3),
        NamesRank = AnswerKey?.NamesRank,
        Attempts = Checks.Length, Completed = Checks.Count(c => c.Status == StepStatus.Done),
        Matched = Checks.Count(c => c.Matches == true), Compared = Checks.Count(c => c.Matches.HasValue),
        Unknown = Checks.Count(c => c.Status == StepStatus.Done && !c.Matches.HasValue)
    };
}
