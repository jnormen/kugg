using Kugg.Features.Boards.Definitions;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Processes;
using Kugg.Features.CardExecution;

namespace Kugg.Features.Actions;

internal static class StepActions
{
    internal sealed record Choice(string Id, string Name, string Description, string Repository, bool RequiresInputs, string DefaultOutput, string Format, string Summary, string? Publication = null, bool ExclusiveTarget = false,
        Outcome[]? Outcomes = null, string[]? InputActions = null)
    {
        /// <summary>What the action can also return, on boards that route it. Without the route the step fails instead.</summary>
        public Outcome[] OptionalOutcomes { get; init; } = [];
    }

    internal sealed record Outcome(string Id, string Description, int? RepeatSeconds = null, bool Ask = false);
    internal sealed record Result(string Outcome, string Text);

    private static readonly Outcome[] CheckOutcomes = [new("PASSED", "All required checks passed on this commit."),
                new("PENDING", "Some results are still pending or missing.", RepeatSeconds: 300),
                new("FAILED", "A required check failed.", Ask: true),
                new("UNKNOWN", "The required checks could not be verified.", Ask: true)];

    internal static readonly Choice[] Choices =
    [
        new("collect-reports", "Combine reports", "Save the selected reports in order as one Markdown report.", StepDefinition.RepositoryNone, true, "Combined report", "text", "Gather selected results in one report. No Git or agent needed."),
        new("github-open-change", "Open or reuse GitHub PR", "Uses a published Git branch. Requires gh and KUGG_GITHUB_PR_REPOSITORY on a personal runner. Returns the PR link and both revisions. Never merges.", StepDefinition.RepositoryRequired, false, "Pull request", "object", "Share a published branch for review. Requires a personal runner.", "origin"),
        new("github-open-checked-change", "GitHub PR with required checks", "Open or reuse the PR and return required check results for its exact revision. Requires gh and KUGG_GITHUB_PR_REPOSITORY on a personal runner.", StepDefinition.RepositoryRequired, false, "Pull request", "object", "Open the PR and route on CI before review.", "origin", Outcomes: CheckOutcomes),
        new("github-merge-change", "Merge reviewed GitHub PR", "Choose the PR action result followed by the independent PASS decision. Requires a personal runner, strict branch protection and KUGG_GITHUB_MERGE_REPOSITORY.", StepDefinition.RepositoryRequired, true, "Verified merge", "object", "Merge only the reviewed revisions.", "origin", ExclusiveTarget: true)
            { OptionalOutcomes = [new(GitHubChange.Stale, "The target moved or the branch must be updated before this change can be merged. Nothing was merged in that repository.")] },
        new("github-checks", "Check GitHub CI", "Read the required checks for a Pull request or Verified merge result on a personal runner. Uses the same repository permission as the source action. No checkout or agent needed.", StepDefinition.RepositoryNone, true, "CI evidence", "object", "Watch a PR or merged commit using the target branch’s required checks.",
            Outcomes: CheckOutcomes,
            InputActions: ["github-open-change", "github-open-checked-change", "github-merge-change"])
    ];

    internal static void Validate(StepDefinition step, StepMember member)
    {
        var choice = Choices.SingleOrDefault(c => c.Id == member.Action)
            ?? throw new InvalidDataException($"Unknown action '{member.Action}' on '{step.Id}'.");
        var outcomes = choice.Outcomes?.Select(o => o.Id).ToArray() ?? [BoardDefinition.Completed];
        var routes = step.Routes.Where(r => r == null || choice.OptionalOutcomes.All(o => o.Id != r.Outcome)).ToList();
        if (routes.Count != outcomes.Length || routes.Any(r => r == null || !outcomes.Contains(r.Outcome)))
            throw new InvalidDataException($"'{choice.Name}' needs these routes: {string.Join(", ", outcomes)}.");
        if (step.Agents.Count != 1 ||
            step.Instructions != null || step.Skills.Count > 0 || step.Models.Count > 0 || step.Effort != null ||
            member.Skill != null || member.Instructions.Length > 0 || member.Skills.Count > 0 ||
            member.Models.Count > 0 || member.Effort != null || member.Access is not (null or SkillProfile.ReadOnly))
            throw new InvalidDataException($"'{step.Id}' needs one action and no agent settings.");
        if (step.Repository != choice.Repository || !step.RetainBranch)
            throw new InvalidDataException($"'{step.Id}' needs repository: {choice.Repository} and the default branch retention.");
        if (step.Publication != null && step.Publication != choice.Publication)
            throw new InvalidDataException($"Invalid branch publication for '{choice.Name}'.");
        step.Publication = choice.Publication;
        member.Pushes = choice.Publication == "origin";
        if (member.Format != null && member.Format != choice.Format)
            throw new InvalidDataException($"'{choice.Name}' delivers {choice.Format}.");
        if (member.Output != null) member.Format = choice.Format;
        if (choice.ExclusiveTarget && !step.ExclusiveTarget)
            throw new InvalidDataException($"'{choice.Name}' needs exclusiveTarget: true.");
        if (choice.RequiresInputs && !(step.Inputs?.Count > 0))
            throw new InvalidDataException($"Choose at least one input for '{step.Id}'.");
    }

    /// <summary>A runner from before optional outcomes cannot read a board that routes one.</summary>
    internal static bool RoutesOptionalOutcome(BoardDefinition board) => board.Steps.Values.Any(step =>
        step.Agents is [{ Action: { } id }] && Choices.Single(c => c.Id == id).OptionalOutcomes.Any(o => step.Routes.Exists(r => r.Outcome == o.Id)));

    internal static void ValidateInputs(StepDefinition step, Dictionary<string, (StepDefinition Step, StepMember Member)> outputs)
    {
        if (step.Agents is not [{ Action: { } id }] || Choices.Single(c => c.Id == id).InputActions is not { } allowed) return;
        if (step.Inputs is not [var key] || !outputs.TryGetValue(key, out var item) || !allowed.Contains(item.Member.Action))
            throw new InvalidDataException($"'{step.Name}' requires one named result from {string.Join(" or ", allowed)}.");
    }

    internal static async Task<Result> ExecuteAsync(StepDelivery.MemberTask task, ProcessRunner runner,
        Func<CancellationToken, Task>? authorize, CancellationToken token)
    {
        var inputs = StepDelivery.Results(task).ToList();
        if (task.Member.Action == "github-checks")
            return await GitHubChecks.ExecuteAsync(task, inputs, runner, authorize, token);
        if (task.Member.Action == "github-merge-change")
            return await GitHubChange.OutcomeAsync(task.Step, () => GitHubChange.DeliverAsync(task, inputs, runner, authorize, token));
        var text = task.Member.Action switch
        {
            "github-open-change" or "github-open-checked-change" => await GitHubChange.OpenAsync(task.Job, runner, authorize, token),
            "collect-reports" => string.Join("\n\n", inputs.Select(i =>
                $"## {i.Name ?? i.Step} / {i.Report.Id} · visit {i.Visit} · {i.Report.Outcome}\n\n{i.Report.Text}")),
            _ => throw new InvalidOperationException($"Unknown action '{task.Member.Action}'.")
        };
        if (task.Member.Action == "github-open-checked-change")
        {
            var outcomes = GitHubChange.Receipts(System.Text.Json.JsonElement.Parse(text)).Select(change => change.GetProperty("ci").GetProperty("outcome").GetString()!);
            return new(GitHubChecks.Overall(outcomes), text);
        }
        return new(BoardDefinition.Completed, text);
    }
}
