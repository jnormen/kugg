using System.Text.Json.Serialization;
using Kugg.Cli.Infrastructure.Ui;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Cli.Infrastructure.Client;

public sealed record KuggInstance(string Dashboard, string Version, string? HomeDirectory);
public sealed record RepositorySnapshot(string Identity);

public sealed record BoardsSnapshot(DateTimeOffset Now, List<BoardSnapshot>? Repos, bool Workspaces, bool Runners)
{
    public IReadOnlyList<BoardSnapshot> SafeRepos => Repos ?? [];
}

public sealed record BoardSnapshot(
    string Id,
    string RepositoryId,
    string Name,
    string WorkspaceId,
    string TeamId,
    string TeamName,
    string WorkspaceName,
    string? Color,
    string? Purpose,
    string? ConfigurationError,
    List<CardSnapshot>? Jobs)
{
    public IReadOnlyList<CardSnapshot> SafeJobs => Jobs ?? [];
    public List<BoardColumn>? Columns { get; init; }
    public List<RepositorySnapshot> Repositories { get; init; } = [];

    // Older servers omit columns. In that case the server validates the entry when the request arrives.
    [JsonIgnore]
    public bool AcceptsMcp => Columns == null || Columns.Any(c => c.Triggers.Any(t => t.Source == ColumnTrigger.Mcp));
}

public sealed record CardActionSummary(string Id, string Label);

public sealed record CardDocument(string Path, string? Tone, DateTimeOffset Written);

public sealed record CardSnapshot(
    Card Job,
    bool Live,
    List<CardDocument>? Files,
    List<CardActionSummary>? Actions)
{
    public IReadOnlyList<CardDocument> SafeFiles => Files ?? [];
    public IReadOnlyList<CardActionSummary> SafeActions => Actions ?? [];
}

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

public sealed record CreateCardRequest(
    string BoardId,
    string Request,
    string? Cli = null,
    string? Model = null,
    string? Reference = null,
    string? Repo = null,
    string? StartedBy = null,
    string? BaseBranch = null,
    bool Team = false);

public sealed record AnswerCardRequest(
    string BoardId,
    string CardId,
    string Answer,
    bool Rework = false,
    int? Visit = null);

public sealed record TakeOverCardRequest(
    string BoardId,
    string CardId,
    string? Cli = null,
    string? Model = null,
    string? Repo = null,
    string? StartedBy = null,
    string? BaseBranch = null,
    bool Team = false,
    string? QueuedAssignment = null,
    string? RestartWithoutDraft = null);

public sealed record CardTurnResult(
    string Board,
    string Card,
    string Stage,
    string Status,
    string Next,
    string Url,
    string? Question = null,
    string? Note = null,
    int? Visit = null);

public sealed record CardDetailResult(
    string Card,
    string? Title,
    string? Type,
    string? Stage,
    string? Note,
    string? Branch,
    string? Base,
    string? Repo,
    string? Reference,
    string? StartedBy,
    string? Tool,
    bool Live,
    List<string>? Files,
    string? QueuedAssignment = null,
    string? RestartWithoutDraft = null);

public sealed record McpBoardSummary(
    string Id,
    string Name,
    string? Workspace,
    [property: JsonPropertyName("mcpTriggers")] List<string>? McpTriggers = null);

public sealed record GitContext(string? Root, string? RemoteUrl, string? Branch, string? UserName);
