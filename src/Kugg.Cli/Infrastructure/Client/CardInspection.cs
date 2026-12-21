using Kugg.Cli.Infrastructure.Ui;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;

namespace Kugg.Cli.Infrastructure.Client;

/// <summary>Board-agnostic helpers over <see cref="Card"/> and <see cref="StepRun"/>.</summary>
public static class CardInspection
{
    /// <summary>True once a card has reached any terminal state on its board or was cancelled (<see cref="Stage.Rejected"/>).</summary>
    public static bool IsTerminal(Card job) =>
        job.Ended is not null || string.Equals(job.Stage, Stage.Rejected, StringComparison.OrdinalIgnoreCase);

    public static bool IsActive(Card job) => !IsTerminal(job);

    public static bool IsCancelled(Card job) =>
        string.Equals(job.Stage, Stage.Rejected, StringComparison.OrdinalIgnoreCase);

    public static int CurrentVisit(Card job) => job.Workflow?.Visit ?? 1;

    public static string StageDisplay(Card job) =>
        string.IsNullOrWhiteSpace(job.Workflow?.StepName) ? job.Stage : job.Workflow.StepName;

    public static long StepTokens(StepRun run) =>
        run.CountedTokens();

    public static long TotalTokens(Card job) => job.Steps.Sum(StepTokens);

    public static decimal TotalCostUsd(Card job) => job.Steps.Sum(run => run.KnownCostUsd ?? 0m);

    public static decimal TotalCredits(Card job) => job.Steps.Sum(run => run.Credits ?? 0m);

    public static string StepLabel(StepRun run)
    {
        var stepName = string.IsNullOrWhiteSpace(run.WorkspaceRun?.StepName) ? run.Step : run.WorkspaceRun.StepName;
        return string.IsNullOrWhiteSpace(run.Agent) || string.Equals(run.Agent, stepName, StringComparison.OrdinalIgnoreCase)
            ? stepName
            : $"{stepName}/{run.Agent}";
    }

    public static string? LatestModel(StepRun run) => run.Models.LastOrDefault();

    public static string? LatestActivity(Card job) =>
        job.Steps.LastOrDefault()?.Recent.LastOrDefault();

    public static string FormatUsage(Card job)
    {
        var parts = new List<string>();
        var tokens = TotalTokens(job);
        if (tokens > 0) parts.Add(KuggTheme.FormatTokens(tokens));
        var cost = KuggTheme.FormatCost(TotalCostUsd(job));
        if (!string.IsNullOrEmpty(cost)) parts.Add(cost);
        else
        {
            var credits = TotalCredits(job);
            if (credits > 0) parts.Add($"{credits:0.##} cr");
        }
        return string.Join(" · ", parts);
    }
}
