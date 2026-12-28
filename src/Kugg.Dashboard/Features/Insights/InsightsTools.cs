using System.ComponentModel;
using Kugg.Dashboard.Features.Boards;
using Kugg.Dashboard.Infrastructure.Mcp;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Infrastructure.Storage;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Kugg.Dashboard.Features.Insights;

/// <summary>Cost, token, flow and bottleneck analytics over MCP, matching the dashboard's Insights
/// view without assuming any specific board layout or step names.</summary>
[McpServerToolType]
internal sealed partial class InsightsTools(BoardIndex index)
{
    private static readonly HashSet<string> StoppedStatuses = new(StringComparer.OrdinalIgnoreCase)
        { "stalled", "looping", "timeout", "error", "stopped" };

    [McpServerTool(Name = "get_insights", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Measurement coverage and observed tool activity, pull request counts by human or automatic review and median elapsed times, cost, token usage, cache hit rate, cycle times, human wait times, rework returns and breakdowns by step, model, agent and most expensive cards. Each step also reports how often it stopped a card: sent it back to an earlier step or left it waiting for its owner, as a share of the outcomes it chose. Use this to diagnose spending, slow steps, high rework or a step that stops nearly every card, and suggest workflow or model optimizations.")]
    public InsightsReport GetInsights(
        [Description("Optional board ID from list_boards. Leave out to aggregate across all boards.")] string? board = null,
        [Description("Optional lookback window in days (by card creation time), e.g. 7 or 30. Leave out for all time.")] int? days = null) =>
        McpErrors.Explained(() => Compute(board, days));

    private InsightsReport Compute(string? boardId, int? days)
    {
        if (days is <= 0)
            throw new McpException("days must be a positive integer (e.g. 7 or 30), or omitted for all time.");
        var boards = index.All();
        var selected = boardId is { Length: > 0 }
            ? boards.FirstOrDefault(b => b.Id == boardId) ?? throw new McpException($"No board '{boardId}'. Ask list_boards for the IDs.")
            : null;
        var cards = BoardIndex.ReadAllCards(boards, selected);
        var sources = selected == null ? boards : [selected];
        // A job that was archived has still cost what it cost. One that cannot be read is counted, not hidden:
        // it may have been on any board of its workspace.
        var unreadable = 0;
        var archived = BoardIndex.Archived(selected == null ? boards : boards.Where(b => b.Workspace.Id == selected.Workspace.Id),
            (_, _) => unreadable++).ToLookup(card => card.BoardId);
        var now = DateTimeOffset.UtcNow;
        var cutoff = days is { } d ? now - TimeSpan.FromDays(d) : (DateTimeOffset?)null;

        var rows = sources.SelectMany(source => cards[source.Id].Concat(archived[source.Id])
            // A job archived between the two reads is in both.
            .DistinctBy(card => (card.Source.Id, card.Job.Id, card.Job.Created))
            .Where(card => cutoff == null || card.Job.Created >= cutoff.Value)
            .Select(card => MeasureCard(source, card, now))).ToList();
        var runs = rows.SelectMany(row => row.Job.Steps).ToList();
        var agents = runs.Where(s => !IsToolRun(s)).ToList();
        var closed = rows.Where(row => row.Job.Ended != null).ToList();
        var finished = closed.Where(row => !string.Equals(row.Job.Stage, Stage.Rejected, StringComparison.OrdinalIgnoreCase)).ToList();
        var delivered = finished.Count(row => !string.Equals(row.Job.Stage, Stage.Failed, StringComparison.OrdinalIgnoreCase));
        var cost = Costs(runs, agents, closed, finished.Count);
        var returnsByStep = rows.SelectMany(row => row.ReturnsByStep)
            .GroupBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Value), StringComparer.OrdinalIgnoreCase);
        var stopsByStep = rows.SelectMany(row => row.StopsByStep)
            .GroupBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Aggregate(new StepStops(0, 0, 0), (sum, entry) => sum + entry.Value), StringComparer.OrdinalIgnoreCase);
        var topCards = rows.Select(row => row.Insight)
            .OrderByDescending(card => card.CostUsd ?? 0m).ThenByDescending(card => card.ElapsedMs).Take(10).ToList();
        return new InsightsReport(
            new InsightsScope(boardId, days, rows.Count, rows.Count - closed.Count, closed.Count, delivered,
                closed.Count > 0 ? Math.Round(100.0 * delivered / closed.Count, 1) : null, unreadable > 0 ? unreadable : null),
            cost, Tokens(runs), Flow(rows, closed, finished),
            ByStep(runs, returnsByStep, stopsByStep, now), ByModel(agents, cost.TotalUsd), ByAgent(runs), topCards, PullRequests(rows.Select(row => row.Job)), MeasurementCoverage.For(agents));
    }

    private sealed record CardRow(Card Job, CardInsight Insight, long ActiveMs, int Escalations, Dictionary<string, int> ReturnsByStep,
        Dictionary<string, StepStops> StopsByStep);

    /// <summary>What a step did with the cards it decided on: how many outcomes it chose, how many of
    /// them sent the card back to a step it had already been in, and how many left it waiting for its owner.</summary>
    internal sealed record StepStops(int Decisions, int SentBack, int AskedOwner)
    {
        public static StepStops operator +(StepStops a, StepStops b) =>
            new(a.Decisions + b.Decisions, a.SentBack + b.SentBack, a.AskedOwner + b.AskedOwner);

        /// <summary>The share of the step's outcomes that stopped a card, or null for a step that chose none.</summary>
        public double? RatePercent => Decisions > 0 ? Math.Round(100.0 * (SentBack + AskedOwner) / Decisions, 1) : null;
    }

    private static CardRow MeasureCard(BoardSource board, StoredCard stored, DateTimeOffset now)
    {
        var job = stored.Job;
        var elapsed = Math.Max(0L, (long)((job.Ended ?? now) - job.Created).TotalMilliseconds);
        var escalations = Escalations(job);
        var changes = ChangeRequests(job);
        var returns = StepReturns(job, out var returnsByStep);
        var cardRef = BoardTools.Reference(board, stored);
        var insight = new CardInsight(board.Id, cardRef, job.Title, job.Stage, SumUsd(job.Steps), elapsed,
            job.Workflow?.Visit ?? 0, returns, changes);
        return new(job, insight, ActiveMillis(job, now), escalations, returnsByStep, StepDecisions(job));
    }

    private static CostSummary Costs(List<StepRun> runs, List<StepRun> agents, List<CardRow> closed, int finished)
    {
        var credits = runs.Sum(s => s.Credits ?? 0m);
        var priced = agents.Count(s => s.KnownCostUsd != null);
        var premium = runs.Sum(r => r.PremiumRequests ?? 0m);
        var closedRuns = closed.SelectMany(row => row.Job.Steps).ToList();
        var closedCost = closedRuns.Any(s => !IsToolRun(s) && s.KnownCostUsd == null) ? null : SumUsd(closedRuns);
        decimal? perFinished = closedCost != null && finished > 0 ? Math.Round(closedCost.Value / finished, 4) : null;
        return new(SumUsd(runs), credits > 0 ? credits : null, perFinished, priced, agents.Count - priced, premium > 0 ? premium : null);
    }

    private static FlowSummary Flow(List<CardRow> rows, List<CardRow> closed, List<CardRow> finished)
    {
        var closedElapsed = closed.Select(row => row.Insight.ElapsedMs).Order().ToList();
        var waits = rows.SelectMany(row => HumanWaits(row.Job)).Order().ToList();
        var withoutReturns = finished.Count(row => row.Insight.StepReturns == 0);
        return new(Median(closedElapsed), rows.Sum(row => row.ActiveMs), Median(waits), waits.Count,
            rows.Sum(row => row.Escalations), rows.Sum(row => row.Insight.ChangeRequests), rows.Sum(row => row.Insight.StepReturns),
            finished.Count > 0 ? Math.Round(100.0 * withoutReturns / finished.Count, 1) : null);
    }

    private static IReadOnlyList<StepInsight> ByStep(IEnumerable<StepRun> allRuns, IReadOnlyDictionary<string, int> returnCounts,
        IReadOnlyDictionary<string, StepStops> stops, DateTimeOffset now) =>
        allRuns
            .GroupBy(s => s.WorkspaceRun?.StepName ?? s.Step, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var stepId = g.Select(s => s.WorkspaceRun?.StepId).FirstOrDefault(id => !string.IsNullOrEmpty(id)) ?? g.Key;
                var durations = g.Select(s => RunDurationMs(s, now)).Where(ms => ms > 0).ToList();
                var returns = returnCounts.GetValueOrDefault(stepId) + (string.Equals(stepId, g.Key, StringComparison.OrdinalIgnoreCase) ? 0 : returnCounts.GetValueOrDefault(g.Key));
                var stopped = stops.GetValueOrDefault(stepId) ?? new(0, 0, 0);
                return new StepInsight(
                    stepId, g.Key, g.Count(), durations.Sum(), Median(durations),
                    SumUsd(g), g.Count(s => StoppedStatuses.Contains(s.Status)), returns,
                    stopped.Decisions, stopped.SentBack, stopped.AskedOwner, stopped.RatePercent);
            })
            .OrderByDescending(s => s.CostUsd ?? 0m).ThenByDescending(s => s.TotalDurationMs)
            .ToList();

    private static IReadOnlyList<ModelInsight> ByModel(IEnumerable<StepRun> agentRuns, decimal? totalUsd) =>
        agentRuns
            .GroupBy(s => (Cli: s.Tool ?? "", Model: s.Models switch
            {
                [] => s.RequestedModel is { } requested ? requested + " (requested)" : "Unknown",
                [var model] => model,
                _ => "Multiple models"
            }))
            .Select(g =>
            {
                var priced = g.Where(s => s.KnownCostUsd != null).ToList();
                var cost = SumUsd(g);
                var times = g.Select(s => s.DurationMs).Where(d => d.HasValue).Select(d => d!.Value).Order().ToList();
                var tok = g.Where(s => s.TokensReported).ToList();
                return new ModelInsight(
                    string.IsNullOrEmpty(g.Key.Cli) ? null : g.Key.Cli, g.Key.Model, g.Count(),
                    cost, cost != null && priced.Count > 0 ? Math.Round(cost.Value / priced.Count, 4) : null,
                    g.Count() - priced.Count,
                    tok.Count == 0 ? null : tok.Sum(s => s.InputTokens), tok.Count == 0 ? null : tok.Sum(s => s.OutputTokens),
                    tok.Count == 0 || tok.Any(s => s.ReportedDetails?.CacheRead == false) ? null : tok.Sum(s => s.CacheReadTokens),
                    Median(times),
                    cost != null && totalUsd is > 0m ? Math.Round((double)(cost.Value / totalUsd.Value) * 100.0, 1) : null);
            })
            .OrderByDescending(m => m.CostUsd ?? 0m).ThenByDescending(m => m.Runs)
            .ToList();

    private static IReadOnlyList<AgentInsight> ByAgent(IEnumerable<StepRun> allRuns) =>
        allRuns
            .Where(s => s.WorkspaceRun != null && !s.Step.StartsWith("consult-", StringComparison.Ordinal))
            .GroupBy(s => (IsTool: IsToolRun(s), Name: s.Agent ?? s.Step))
            .Select(g =>
            {
                var times = g.Select(s => s.DurationMs).Where(d => d.HasValue).Select(d => d!.Value).Order().ToList();
                var outcomes = g.Where(s => !string.IsNullOrWhiteSpace(s.Outcome))
                    .GroupBy(s => s.Outcome!, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(o => o.Count())
                    .ToDictionary(o => o.Key, o => o.Count());
                return new AgentInsight(
                    g.Key.Name, g.Key.IsTool, g.Count(), SumUsd(g), Median(times),
                    g.Count(s => StoppedStatuses.Contains(s.Status)), outcomes);
            })
            .OrderByDescending(a => a.CostUsd ?? 0m).ThenByDescending(a => a.Runs)
            .ToList();

    private static TokenSummary Tokens(IEnumerable<StepRun> runs)
    {
        var reported = runs.Where(s => s.TokensReported).ToList();
        if (reported.Count == 0) return new(null, null, null, null, null, null, null);
        var prompt = reported.Sum(s => s.PromptTokens);
        var output = reported.Sum(s => s.OutputTokens);
        var cached = reported.Sum(s => s.CacheReadTokens);
        var readsKnown = reported.All(s => s.ReportedDetails?.CacheRead == true);
        var writesKnown = reported.All(s => s.ReportedDetails?.CacheWrite == true);
        return new(prompt + output, reported.Sum(s => s.InputTokens), output, readsKnown ? cached : null,
            writesKnown ? reported.Sum(s => s.CacheWriteTokens) : null,
            reported.All(s => s.ReportedDetails?.Reasoning != false) ? reported.Sum(s => s.ThinkingTokens) : null,
            readsKnown && writesKnown && prompt > 0 ? Math.Round(100.0 * cached / prompt, 1) : null);
    }

    private static bool IsToolRun(StepRun run) => string.Equals(run.Tool, "tool", StringComparison.OrdinalIgnoreCase);

    private static decimal? SumUsd(IEnumerable<StepRun> runs)
    {
        decimal total = 0m;
        var any = false;
        foreach (var run in runs)
            if (run.KnownCostUsd is { } usd) { total += usd; any = true; }
        return any ? Math.Round(total, 4) : null;
    }

    private static long RunDurationMs(StepRun run, DateTimeOffset now)
    {
        if (run.DurationMs is { } ms and > 0) return ms;
        var end = run.Ended ?? (run.Status == StepStatus.Running ? now : (DateTimeOffset?)null);
        return end is { } e ? Math.Max(0L, (long)(e - run.Started).TotalMilliseconds) : 0L;
    }

    private static long ActiveMillis(Card job, DateTimeOffset now) => ActiveMillis(job.Steps, now);

    internal static long ActiveMillis(IEnumerable<StepRun> runs, DateTimeOffset now)
    {
        var intervals = runs
            .Select(s => (Start: s.Started, End: s.Ended ?? (s.Status == StepStatus.Running ? now : s.Started)))
            .Where(i => i.End > i.Start)
            .OrderBy(i => i.Start)
            .ToList();
        if (intervals.Count == 0) return 0;
        long total = 0;
        var curStart = intervals[0].Start;
        var curEnd = intervals[0].End;
        foreach (var (start, end) in intervals.Skip(1))
        {
            if (start <= curEnd) { if (end > curEnd) curEnd = end; }
            else { total += (long)(curEnd - curStart).TotalMilliseconds; (curStart, curEnd) = (start, end); }
        }
        return total + (long)(curEnd - curStart).TotalMilliseconds;
    }

    private static List<long> HumanWaits(Card job)
    {
        var waits = new List<long>();
        DateTimeOffset? asked = null;
        foreach (var ev in job.Events)
        {
            if (ev.AsksOwner) asked = ev.At;
            else if (asked != null && (ev.Text.StartsWith("Human ", StringComparison.Ordinal) || ev.Text.StartsWith("Cancelled by user", StringComparison.Ordinal)))
            {
                waits.Add(Math.Max(0L, (long)(ev.At - asked.Value).TotalMilliseconds));
                asked = null;
            }
        }
        return waits;
    }

    private static int StepReturns(Card job, out Dictionary<string, int> byStep)
    {
        byStep = new(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var board = job.Workflow?.Workspace ?? "";
        var returns = 0;
        string? last = null;
        var answered = false;
        var first = job.Steps.FirstOrDefault(s => s.WorkspaceRun?.Visit == 1)?.WorkspaceRun;
        if (first != null)
        {
            last = $"{first.Workspace ?? board}\n{first.StepId}";
            seen.Add(last);
        }
        foreach (var ev in job.Events)
        {
            if (ev.Text.StartsWith("Transferred from ", StringComparison.Ordinal))
                board = ev.Text.Split(' ')[^1];
            if (ev.Text.StartsWith("Human answered:", StringComparison.Ordinal)) answered = true;
            if (!ev.Text.StartsWith("Entered ", StringComparison.Ordinal)) continue;
            var step = ev.StepId ?? ev.Text["Entered ".Length..];
            var key = $"{ev.Workspace ?? board}\n{step}";
            if (seen.Contains(key) && !((answered || ev.Delayed) && key == last))
            {
                returns++;
                byStep[step] = byStep.GetValueOrDefault(step) + 1;
            }
            seen.Add(key);
            last = key;
            answered = false;
        }
        return returns;
    }

    /// <summary>
    /// Per step of a card, from its events: the outcomes the step chose, and which of them stopped the
    /// card. An outcome stops a card when the card then waits for its owner, or when its route leads
    /// back: to a step the card first entered before it first entered this one. The way forward again
    /// after rework is not a stop. A step that is switched off chose nothing, and a card held at the
    /// board's visit limit was not stopped by the step it came from.
    /// </summary>
    internal static Dictionary<string, StepStops> StepDecisions(Card job)
    {
        var byStep = new Dictionary<string, StepStops>(StringComparer.OrdinalIgnoreCase);
        // Each step with its place in the order the card first reached them.
        var reached = new Dictionary<string, int>(StringComparer.Ordinal);
        void Reach(string key) => reached.TryAdd(key, reached.Count);
        var board = job.Workflow?.Workspace ?? "";
        if (job.Steps.FirstOrDefault(s => s.WorkspaceRun?.Visit == 1)?.WorkspaceRun is { } first)
            Reach($"{first.Workspace ?? board}\n{first.StepId}");
        string? skipped = null;
        (string Step, bool Back)? open = null;
        void Add(string step, StepStops stops) => byStep[step] = (byStep.GetValueOrDefault(step) ?? new(0, 0, 0)) + stops;
        void Close(bool waits)
        {
            if (open is not { } decided) return;
            Add(decided.Step, new(1, !waits && decided.Back ? 1 : 0, waits ? 1 : 0));
            open = null;
        }
        foreach (var ev in job.Events)
        {
            if (ev.Text.StartsWith("Transferred from ", StringComparison.Ordinal)) board = ev.Text.Split(' ')[^1];
            if (ev.AsksOwner)
            {
                Close(waits: !ev.Text.Contains("the board's limit", StringComparison.Ordinal));
                continue;
            }
            if (ev.StepId is not { } step) continue;
            var here = ev.Workspace ?? board;
            if (ev.Text.StartsWith("Skipped ", StringComparison.Ordinal)) { skipped = step; continue; }
            if (ev.Text.StartsWith("Entered ", StringComparison.Ordinal)) { Close(waits: false); Reach($"{here}\n{step}"); continue; }
            if (ev.Outcome == null) continue;
            Close(waits: false);
            if (skipped == step) { skipped = null; continue; }
            Reach($"{here}\n{step}");
            open = (step, reached.TryGetValue($"{here}\n{ev.Destination}", out var destination) && destination < reached[$"{here}\n{step}"]);
        }
        Close(waits: false);
        return byStep;
    }

    private static long? Median(List<long> sorted)
    {
        if (sorted.Count == 0) return null;
        sorted.Sort();
        return (sorted[sorted.Count / 2] + sorted[(sorted.Count - 1) / 2]) / 2;
    }
}

internal sealed record InsightsReport(InsightsScope Scope, CostSummary Cost, TokenSummary Tokens, FlowSummary Flow,
    IReadOnlyList<StepInsight> ByStep, IReadOnlyList<ModelInsight> ByModel, IReadOnlyList<AgentInsight> ByAgent,
    IReadOnlyList<CardInsight> TopCardsByCost, PullRequestSummary PullRequests, MeasurementCoverage Coverage);

internal sealed record MeasurementCoverage(int Attempts, int Tokens, int Priced, int Models, int Turns, int Context,
    int LimitedHistory, int ToolAttempts, long? Calls, long? Results, long? Failures, long? Scripts, long? Inferred,
    long? Searches, long? Reads, long? Writes, long? OpaqueShell)
{
    internal static MeasurementCoverage For(List<StepRun> agents)
    {
        var traces = agents.Select(r => r.Context).OfType<ContextUsage>().ToList();
        var tools = traces.Select(t => t.Activity).OfType<ToolActivity>().ToList();
        long? CallsOf(Func<ToolActivity, long> count) => tools.Count == 0 ? null : tools.Sum(count);
        long? EventsOf(Func<ContextUsage, long> count) => traces.Count == 0 ? null : traces.Sum(count);
        return new(agents.Count, agents.Count(r => r.TokensReported), agents.Count(r => r.KnownCostUsd != null),
            agents.Count(r => r.Models.Count > 0), agents.Count(r => r.Turns != null), traces.Count,
            traces.Count(t => t.Truncated || !t.Saved), tools.Count, CallsOf(a => a.Calls), CallsOf(a => a.Results),
            CallsOf(a => a.Failures), CallsOf(a => a.Scripts), CallsOf(a => a.Inferred), EventsOf(t => t.Searches),
            EventsOf(t => t.Reads), EventsOf(t => t.Writes), EventsOf(t => t.OpaqueShell));
    }
}

internal sealed record InsightsScope(string? Board, int? Days, int CardCount, int OpenCards, int ClosedCards,
    int DeliveredCards, double? DeliveredRatePercent, int? UnreadableArchivedCards = null);

internal sealed record CostSummary(decimal? TotalUsd, decimal? TotalCredits, decimal? CostPerFinishedCardUsd,
    int PricedAgentRuns, int UnpricedAgentRuns, decimal? TotalPremiumRequests);

internal sealed record TokenSummary(long? Total, long? Input, long? Output, long? CacheRead, long? CacheWrite,
    long? Thinking, double? CacheHitRatePercent);

internal sealed record FlowSummary(long? MedianElapsedMs, long TotalActiveMs, long? MedianHumanWaitMs, int HumanWaitCount,
    int Escalations, int ChangeRequests, int TotalStepReturns, double? FinishedWithoutReturnPercent);

internal sealed record StepInsight(string StepId, string StepName, int Runs, long TotalDurationMs, long? MedianDurationMs,
    decimal? CostUsd, int StopsOrFailures, int ReturnsToStep,
    int Outcomes, int SentCardsBack, int LeftCardsWaitingForOwner, double? StoppedCardsPercent);

internal sealed record ModelInsight(string? Cli, string Model, int Runs, decimal? CostUsd, decimal? CostPerRunUsd,
    int UnpricedRuns, long? InputTokens, long? OutputTokens, long? CacheReadTokens, long? MedianDurationMs, double? ShareOfSpendPercent);

internal sealed record AgentInsight(string Agent, bool IsTool, int Runs, decimal? CostUsd, long? MedianDurationMs,
    int StopsOrFailures, IReadOnlyDictionary<string, int> Outcomes);

internal sealed record CardInsight(string Board, string Card, string Title, string Stage, decimal? CostUsd,
    long ElapsedMs, int Visits, int StepReturns, int ChangeRequests);
