using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Insights;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Dashboard.Features.Insights;

internal sealed partial class InsightsTools
{
    private static PullRequestSummary PullRequests(IEnumerable<Card> cards)
    {
        var prs = PullRequestInsight.Read(cards);
        var timed = prs.Where(p => p.ElapsedMs.HasValue).ToList();
        long? Time(string? mode = null) =>
            Median([.. timed.Where(p => mode == null || p.Review == mode).Select(p => p.ElapsedMs!.Value)]);
        return new(prs.Count, prs.Count(p => p.Created), prs.Count(p => p.Review == "human"),
            prs.Count(p => p.Review == "automatic"), prs.Count(p => p.Review == "unknown"), prs.Count(p => p.ChangesRequested),
            prs.Count(p => p.State == "merged"), prs.Count(p => p.State == "closed"), prs.Count(p => p.State == "unconfirmed"),
            timed.Count, Time(), Time("human"), Time("automatic"));
    }

    // Derive a report on demand from the same saved history for any card, including a failed or stopped one.
    internal static LearningReport Learning(Card job, DateTimeOffset now)
    {
        var elapsed = Math.Max(0L, (long)((job.Ended ?? now) - job.Created).TotalMilliseconds);
        var runs = job.Steps;
        var waits = HumanWaits(job);
        var outcomes = job.Events.Where(e => e.Outcome != null).Select(e =>
            new LearningDecision(e.At, e.Workspace, e.StepId, e.Outcome!, e.Destination, e.Comparison)).ToList();
        return new(job.Id, job.Type, job.Stage, job.Decision, job.FailedAt, job.StoppedByOwner, job.Created, job.Ended,
            job.PublishedHead, job.MergeCommit, job.BoardVersions,
            elapsed, ActiveMillis(job, now), SumUsd(runs), runs.Count(r => !IsToolRun(r) && r.KnownCostUsd == null),
            StepReturns(job, out _), ChangeRequests(job), Escalations(job), waits.Sum(),
            runs.Count(r => StoppedStatuses.Contains(r.Status)), job.Events.Count >= Card.MaxEvents, job.MilestonesTruncated,
            PullRequestInsight.Read([job]), outcomes,
            [.. runs.Select(r => new LearningRun(r.WorkspaceRun?.Visit, r.WorkspaceRun?.Workspace, r.WorkspaceRun?.StepId,
                r.Step, r.Status, r.Outcome, r.Models, r.Skills, r.KnownCostUsd, r.DurationMs, r.Usage, r.Context, r.Tool, r.RequestedModel, r.ReportedDetails, r.Turns,
                r.PromptUsage, r.UsageSamples, r.ContextWindow, r.Compactions, r.FirstActivityMs, r.Resources, r.ModelUsage))],
            QualityMetrics.Measure(job), job.QualityEvents);
    }

    private static int Escalations(Card job) =>
        job.QualityEvents?.Count(e => e.Kind == "question") ??
        job.Events.Count(ev => ev.Text.StartsWith("Waiting for a response:", StringComparison.Ordinal));

    private static int ChangeRequests(Card job) =>
        job.QualityEvents?.Where(e => e.Rework).DistinctBy(e => e.Visit).Count() ??
        // Legacy reports retain the historical counter. It is never a quality score.
        job.Events.Count(ev => string.Equals(ev.Outcome, "CHANGES", StringComparison.OrdinalIgnoreCase)
            || ev.Text.StartsWith("Human requested changes:", StringComparison.Ordinal));
}

internal sealed record LearningReport(string Card, string? Type, string Stage, string? Decision, string? FailedAt, bool StoppedByOwner,
    DateTimeOffset Created, DateTimeOffset? Ended, string? PublishedHead, string? MergeCommit, IReadOnlyDictionary<string, string> BoardVersions,
    long ElapsedMs, long ActiveMs, decimal? CostUsd, int UnpricedAgentRuns, int StepReturns, int ChangeRequests,
    int OwnerQuestions, long AnsweredWaitMs, int StoppedOrFailedRuns, bool EventHistoryAtLimit, bool MilestonesTruncated,
    IReadOnlyList<PullRequestInsight> PullRequests, IReadOnlyList<LearningDecision> Decisions, IReadOnlyList<LearningRun> Runs,
    QualityMetrics Quality, IReadOnlyList<QualityEvent>? QualityEvents);

internal sealed record LearningDecision(DateTimeOffset At, string? Board, string? Step, string Outcome, string? Destination,
    string? Comparison);
internal sealed record LearningRun(int? Visit, string? Board, string? Step, string Member, string Status, string? Outcome,
    IReadOnlyList<string> Models, IReadOnlyList<string> Skills, decimal? CostUsd, long? DurationMs,
    AttemptUsage Usage, ContextUsage? Context, string? Adapter, string? RequestedModel, TokenDetails? TokenDetails, int? Turns,
    PromptUsage? PromptUsage, int? UsageSamples, long? ContextWindow, int? Compactions, long? FirstActivityMs, Kugg.Infrastructure.Processes.ProcessUsage? Resources,
    ModelUsage[]? ModelUsage);
