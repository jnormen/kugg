using Kugg.Engine;

namespace Kugg.Dashboard;

/// <summary>Outcomes describe decisions, not defects or individual panel votes.
/// A missing history or an unclassified decision cannot demonstrate a clean run.</summary>
internal sealed record QualityMetrics(int? Questions, int? Changes, int Passed, int Failed, int Unknown,
    bool? Delivered, bool? FirstPass, int TechnicalFailures, int Stopped, int? Retries,
    int[] ReworkVisits, bool Unresolved, decimal? ReworkUsd, long? ReworkMs, decimal? TotalUsd, int Unpriced)
{
    internal static QualityMetrics Measure(Card job)
    {
        var events = job.QualityEvents;
        var decisions = events?.Where(e => e.Kind == "decision").ToArray() ?? [];
        var passed = decisions.Count(e => e.Result == "passed");
        var failed = decisions.Count(e => e.Result == "failed");
        var unknown = decisions.Count(e => e.Result is not ("failed" or "passed" or "neutral"));
        var latest = decisions.LastOrDefault();
        bool? delivered = job.Decision == "cancelled" ? false :
            job.Ended != null && latest?.Destination == job.Stage && latest?.Visit + 1 == job.Workflow?.Visit
                ? latest?.Delivery switch { "delivered" => true, "declined" => false, _ => (bool?)null }
                : null;
        var starts = events?.Where(e => e.Rework).DistinctBy(e => e.Visit).ToArray();
        var covered = events != null && unknown == 0 && decisions.Length > 0;
        bool? first = delivered.HasValue && covered && passed + failed > 0
            ? delivered.Value && failed == 0 && starts!.Length == 0 : null;

        var runs = job.Steps;
        var placed = runs.All(r => r.WorkspaceRun != null);
        var retries = placed ? runs.GroupBy(r => (r.WorkspaceRun!.Visit, r.Step)).Sum(g => g.Count() - 1) : (int?)null;
        var technical = runs.Count(r => r.Status is StepStatus.Error or StepStatus.Looping or StepStatus.Stalled or StepStatus.Timeout);
        var stopped = runs.Count(r => r.Status == StepStatus.Stopped);
        var unpriced = runs.Count(r => r.KnownCostUsd == null && r.Tool != "tool");
        var visits = Rework(events ?? [], runs, out var unresolved);
        var repeated = runs.Where(r => r.WorkspaceRun != null && visits.Contains(r.WorkspaceRun.Visit)).ToArray();
        var known = covered && placed && !unresolved && (starts!.Length == 0 || repeated.Length > 0);
        return new(events?.Count(e => e.Kind == "question"), starts?.Length, passed, failed, unknown,
            delivered, first, technical, stopped, retries, [.. visits.Order()], unresolved,
            known && repeated.All(r => r.KnownCostUsd != null || r.Tool == "tool") ? repeated.Sum(r => r.KnownCostUsd ?? 0m) : null,
            known && repeated.All(r => r.Ended >= r.Started) ? InsightsTools.ActiveMillis(repeated, job.Updated) : null,
            unpriced == 0 && runs.Count > 0 ? runs.Sum(r => r.KnownCostUsd ?? 0m) : null, unpriced);
    }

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
