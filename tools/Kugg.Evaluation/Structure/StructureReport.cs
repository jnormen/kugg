using System.Globalization;
using System.Text;

namespace Kugg.Evaluation.Structure;

/// <summary>One agent run. <c>error</c> means the harness could not run or score it, so summaries leave it out.</summary>
internal sealed record StructureResult(string Task, string Revision, int Attempt, string Status, bool Succeeded, bool Regressed,
    double Seconds, SessionMetrics Metrics, string[] ChangedFiles, string[] OutsideScope, decimal? CostUsd, string? Reason);

internal sealed record RevisionSummary(string Revision, int Runs, int Errors, double SuccessRate, double RegressionRate,
    double MedianInputTokens, double MedianUncachedInputTokens, double MedianCommands, double MedianSearches, double MedianFilesRead,
    double? MedianFirstEditSeconds, double MedianOutsideScope, decimal? CostPerSuccess);

internal static class StructureReport
{
    public static RevisionSummary[] Summarize(IEnumerable<StructureResult> results, IEnumerable<string> revisions)
    {
        var all = results.ToList();
        return [.. revisions.Select(revision =>
        {
            var mine = all.Where(r => r.Revision == revision).ToList();
            var runs = mine.Where(r => r.Status != "error").ToList();
            var successes = runs.Count(r => r.Succeeded);
            var edits = runs.Where(r => r.Metrics.FirstEditMs != null).Select(r => r.Metrics.FirstEditMs!.Value / 1000.0).ToList();
            decimal? cost = successes == 0 || runs.Any(r => r.CostUsd == null) ? null : runs.Sum(r => r.CostUsd!.Value) / successes;
            return new RevisionSummary(revision, runs.Count, mine.Count - runs.Count,
                Rate(runs, r => r.Succeeded), Rate(runs, r => r.Regressed),
                Median(runs.Select(r => (double)r.Metrics.PromptTokens)), Median(runs.Select(r => (double)r.Metrics.InputTokens)),
                Median(runs.Select(r => (double)r.Metrics.Commands)), Median(runs.Select(r => (double)r.Metrics.Searches)),
                Median(runs.Select(r => (double)r.Metrics.FilesRead.Length)), edits.Count == 0 ? null : Median(edits),
                Median(runs.Select(r => (double)r.OutsideScope.Length)), cost);
        })];
    }

    public static string Markdown(RevisionSummary[] summaries, IEnumerable<StructureResult> results)
    {
        var text = new StringBuilder();
        text.AppendLine("| Revision | Runs | Errors | First-pass success | Regressions | Input tokens | Uncached input | Commands | Searches | Files read | First edit s | Files outside scope | Cost per success |");
        text.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
        foreach (var s in summaries)
            text.AppendLine(CultureInfo.InvariantCulture, $"| {s.Revision} | {s.Runs} | {s.Errors} | {s.SuccessRate:P0} | {s.RegressionRate:P0} | {s.MedianInputTokens:0} | {s.MedianUncachedInputTokens:0} | {s.MedianCommands:0.#} | {s.MedianSearches:0.#} | {s.MedianFilesRead:0.#} | {(s.MedianFirstEditSeconds is { } e ? e.ToString("0", CultureInfo.InvariantCulture) : "-")} | {s.MedianOutsideScope:0.#} | {(s.CostPerSuccess is { } c ? "$" + c.ToString("0.00", CultureInfo.InvariantCulture) : "-")} |");
        text.AppendLine().AppendLine("Medians over runs the harness could score. Reads and searches are recognised from shell command names.").AppendLine();
        text.AppendLine("| Task | Revision | Attempt | Status | Regressed | Input tokens | Files read | Outside scope | Seconds |");
        text.AppendLine("| --- | --- | ---: | --- | --- | ---: | ---: | --- | ---: |");
        foreach (var r in results.OrderBy(r => r.Task, StringComparer.Ordinal).ThenBy(r => r.Revision, StringComparer.Ordinal).ThenBy(r => r.Attempt))
            text.AppendLine(CultureInfo.InvariantCulture, $"| {r.Task} | {r.Revision} | {r.Attempt} | {r.Status}{(r.Reason is { } why ? ": " + why : "")} | {(r.Regressed ? "yes" : "no")} | {r.Metrics.PromptTokens} | {r.Metrics.FilesRead.Length} | {string.Join(", ", r.OutsideScope)} | {r.Seconds:0} |");
        return text.ToString();
    }

    private static double Rate(List<StructureResult> runs, Func<StructureResult, bool> test) =>
        runs.Count == 0 ? 0 : runs.Count(test) / (double)runs.Count;

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0) return 0;
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}
