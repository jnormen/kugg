using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Insights;

namespace Kugg.Dashboard.Features.Insights;

/// <summary>Outcomes describe decisions, not defects or individual panel votes.
/// A missing history or an unclassified decision cannot demonstrate a clean run.</summary>
internal sealed record QualityMetrics(int? Questions, int? Changes, int Passed, int Failed, int Unknown,
    bool? Delivered, bool? FirstPass, int TechnicalFailures, int Stopped, int? Retries,
    int[] ReworkVisits, bool Unresolved, decimal? ReworkUsd, long? ReworkMs, decimal? TotalUsd, int Unpriced,
    long? ReworkTokens, long? TotalTokens, bool? VerifiedDelivery)
{
    internal static QualityMetrics Measure(Card job)
    {
        var events = job.QualityEvents;
        var decisions = events?.Where(e => e.Kind == "decision").ToArray() ?? [];
        var passed = decisions.Count(e => e.Result == "passed");
        var failed = decisions.Count(e => e.Result == "failed");
        var unknown = decisions.Count(e => e.Result is not ("failed" or "passed" or "neutral"));
        var visits = Rework(events ?? [], job.Steps, out var unresolved);
        var delivered = Delivery(job, decisions.LastOrDefault());
        var changes = events?.Where(e => e.Rework).DistinctBy(e => e.Visit).Count();
        var covered = unknown == 0 && decisions.Length > 0;
        var lastCheck = decisions.LastOrDefault(e => e.Result is "passed" or "failed");
        var assessed = covered && delivered.HasValue && lastCheck != null;
        bool? first = assessed ? delivered == true && failed == 0 && changes == 0 : null;
        bool? verified = assessed ? delivered == true && !unresolved && lastCheck?.Result == "passed" : null;

        var runs = job.Steps;
        var placed = runs.All(r => r.WorkspaceRun != null);
        var retries = placed ? runs.GroupBy(r => (r.WorkspaceRun!.Visit, r.Step)).Sum(g => g.Count() - 1) : (int?)null;
        var technical = runs.Count(r => r.Status is StepStatus.Error or StepStatus.Looping or StepStatus.Stalled or StepStatus.Timeout);
        var stopped = runs.Count(r => r.Status == StepStatus.Stopped);
        var unpriced = runs.Count(r => r.KnownCostUsd == null && r.Tool != "tool");
        var repeated = runs.Where(r => r.WorkspaceRun != null && visits.Contains(r.WorkspaceRun.Visit)).ToArray();
        var known = covered && placed && !unresolved && (changes == 0 || repeated.Length > 0);
        return new(events?.Count(e => e.Kind == "question"), changes, passed, failed, unknown,
            delivered, first, technical, stopped, retries, [.. visits.Order()], unresolved,
            known && repeated.All(r => r.KnownCostUsd != null || r.Tool == "tool") ? repeated.Sum(r => r.KnownCostUsd ?? 0m) : null,
            known && repeated.All(r => r.Ended >= r.Started) ? InsightsTools.ActiveMillis(repeated, job.Updated) : null,
            unpriced == 0 && runs.Count > 0 ? runs.Sum(r => r.KnownCostUsd ?? 0m) : null, unpriced,
            known ? Tokens(repeated) : null, runs.Any(r => r.Tool != "tool") ? Tokens(runs) : null, verified);
    }

    private static bool? Delivery(Card job, QualityEvent? latest)
    {
        if (job.Decision == "cancelled") return false;
        if (job.Ended == null || latest == null || latest.Destination != job.Stage ||
            latest.Visit + 1 != job.Workflow?.Visit) return null;
        return latest.Delivery switch { "delivered" => true, "declined" => false, _ => null };
    }

    private static long? Tokens(IEnumerable<StepRun> attempts) =>
        attempts.All(r => r.Tool == "tool" || r.TokensReported)
            ? attempts.Sum(r => r.CountedTokens()) : null;

    // Include the retry and the check that resolves it, never the triggering visit.
    // Overlapping corrections can cover the same visit, but charge its attempts only once.
    private static HashSet<int> Rework(List<QualityEvent> events, List<StepRun> runs, out bool unresolved)
    {
        var visits = new HashSet<int>();
        var pending = new Dictionary<(string Board, string Step), bool>();
        var recorded = runs.Select(r => r.WorkspaceRun?.Visit).OfType<int>().Distinct().Order().ToArray();
        var index = 0;
        foreach (var e in events)
        {
            while (index < recorded.Length && recorded[index] <= e.Visit)
            {
                if (pending.Count > 0) visits.Add(recorded[index]);
                index++;
            }
            var key = (e.Board, e.Step);
            if (e.Kind == "decision" && pending.TryGetValue(key, out var owner)
                && (owner || e.Result == "passed")) pending.Remove(key);
            if (e.Kind == "owner" && e.Rework) pending.TryAdd(key, true);
            else if (e.Rework) pending[key] = false;
        }
        unresolved = pending.Count > 0;
        if (unresolved) visits.UnionWith(recorded.Skip(index));
        return visits;
    }
}
