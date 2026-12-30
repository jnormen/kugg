using Kugg.Dashboard.Features.Insights;
using Kugg.Domain.Cards;

namespace Kugg.Dashboard.Features.Improvements;

/// <summary>Jobs with trouble before and after a change was applied. Trouble is work that went back, an attempt
/// that failed or was repeated, or an owner who said the job did not turn out well.</summary>
internal sealed record ImprovementEffect(int TroubleBefore, int Before, int TroubleAfter, int After, string Verdict)
{
    internal const int Fewest = 5;
    private const int Latest = 20;
    private const double Chance = 0.1;

    internal static bool Trouble(Card job, bool? good)
    {
        if (good == false) return true;
        var quality = QualityMetrics.Measure(job);
        return quality.Changes > 0 || quality.Retries > 0 || quality.TechnicalFailures > 0;
    }

    internal static ImprovementEffect Measure(Improvement change, IEnumerable<(Card Job, bool? Good)> jobs)
    {
        var applied = change.Decided ?? DateTimeOffset.MaxValue;
        var similar = jobs.Where(j => j.Job.Ended != null && j.Job.Decision != "cancelled"
            && (change.Types.Length == 0 || change.Types.Contains(j.Job.Type))
            && j.Job.Steps.Any(run => run.Skills.Contains(change.Skill!))).ToArray();
        // A job that ran across the change belongs to neither side.
        var before = similar.Where(j => j.Job.Ended < applied).OrderByDescending(j => j.Job.Ended).Take(Latest).ToArray();
        var after = similar.Where(j => j.Job.Created >= applied).OrderByDescending(j => j.Job.Ended).Take(Latest).ToArray();
        return Compare(before.Count(j => Trouble(j.Job, j.Good)), before.Length, after.Count(j => Trouble(j.Job, j.Good)), after.Length);
    }

    /// <summary>A few jobs differ by chance. Only call it better or worse when chance is an unlikely explanation.</summary>
    internal static ImprovementEffect Compare(int troubleBefore, int before, int troubleAfter, int after)
    {
        var verdict = Math.Min(before, after) < Fewest ? "early"
            : AtMost(troubleAfter, after, troubleBefore, before) < Chance ? "better"
            : AtMost(troubleBefore, before, troubleAfter, after) < Chance ? "worse" : "same";
        return new(troubleBefore, before, troubleAfter, after, verdict);
    }

    // Fisher's exact test, one-sided: how often this few of the troubled jobs would land in the first group by chance.
    private static double AtMost(int few, int group, int others, int otherGroup)
    {
        var (trouble, all) = (few + others, group + otherGroup);
        return Enumerable.Range(0, few + 1).Sum(k => Choose(group, k) * Choose(otherGroup, trouble - k)) / Choose(all, trouble);
    }

    private static double Choose(int n, int k) =>
        k < 0 || k > n ? 0 : Enumerable.Range(1, k).Aggregate(1.0, (product, i) => product * (n - k + i) / i);
}
