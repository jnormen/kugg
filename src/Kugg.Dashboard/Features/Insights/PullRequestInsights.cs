using Kugg.Domain.Cards;
using Kugg.Features.Insights;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Dashboard.Features.Insights;

/// <summary>Interpret optional report evidence here, independent of board layout and of the runner.</summary>
internal sealed record PullRequestInsight(string Url, bool Created, DateTimeOffset? OpenedAt, string Review,
    bool ChangesRequested, string State, DateTimeOffset? FinishedAt)
{
    public long? ElapsedMs => FinishedAt >= OpenedAt ? (long)(FinishedAt.Value - OpenedAt.Value).TotalMilliseconds : null;

    internal static IReadOnlyList<PullRequestInsight> Read(IEnumerable<Card> cards)
    {
        var facts = cards.SelectMany(Facts).Where(f => f.Name is "pr.created" or "pr.linked" or "pr.human"
            or "pr.automatic" or "pr.changes" or "pr.merged" or "pr.closed");
        return [.. facts.GroupBy(f => f.Resource, StringComparer.OrdinalIgnoreCase).Select(Describe)];
    }

    private static IEnumerable<ReportMilestone> Facts(Card job)
    {
        if (job.Milestones != null)
            foreach (var fact in job.Milestones) yield return fact;
        // An older card can identify a PR but does not prove who created it or when.
        if (job.PullRequest is not { } pr || !Uri.TryCreate(pr.Url, UriKind.Absolute, out var url)
            || url.Scheme != "https" || url.UserInfo.Length != 0) yield break;
        var id = url.GetLeftPart(UriPartial.Path).TrimEnd('/');
        yield return new("pr.linked", id, null, 0);
        if (pr.RequiresHuman) yield return new("pr.human", id, null, 0);
        if (pr.MergeCommit != null) yield return new("pr.merged", id, null, 0);
    }

    private static PullRequestInsight Describe(IGrouping<string, ReportMilestone> facts)
    {
        bool Has(string name) => facts.Any(f => f.Name == name);
        var changes = Has("pr.changes");
        var review = changes || Has("pr.human") ? "human" : Has("pr.automatic") ? "automatic" : "unknown";
        var state = Has("pr.merged") ? "merged" : Has("pr.closed") ? "closed" : "unconfirmed";
        var opened = facts.Where(f => f.Name is "pr.created" or "pr.linked").Min(f => f.At);
        var finished = facts.Where(f => f.Name == "pr." + state).Max(f => f.At);
        return new(facts.Key, Has("pr.created"), opened, review, changes, state, finished);
    }
}

internal sealed record PullRequestSummary(int Total, int Created, int HumanReview, int Automatic, int ReviewUnknown,
    int ChangesRequested, int Merged, int ClosedWithoutMerge, int Unconfirmed, int Timed,
    long? MedianElapsedMs, long? MedianHumanElapsedMs, long? MedianAutomaticElapsedMs);
