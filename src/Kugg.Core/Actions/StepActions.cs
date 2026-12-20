using Kugg.Boards;
using Kugg.Engine;

namespace Kugg.Actions;

internal static class StepActions
{
    internal sealed record Choice(string Id, string Name, string Description, string Repository, bool RequiresInputs, string DefaultOutput, string Format, string Summary, string? Publication = null, bool ExclusiveTarget = false);

    internal static readonly Choice[] Choices =
    [
        new("collect-reports", "Combine reports", "Save the selected reports in order as one Markdown report.", StepDefinition.RepositoryNone, true, "Combined report", "text", "Gather selected results in one report. No Git or agent needed."),
        new("github-open-change", "Open or reuse GitHub PR", "Uses a published Git branch. Requires gh and KUGG_GITHUB_PR_REPOSITORY on a personal runner. Returns the PR link and both revisions. Never merges.", StepDefinition.RepositoryRequired, false, "Pull request", "object", "Share a published branch for review. Requires a personal runner.", "origin"),
        new("github-merge-change", "Merge reviewed GitHub PR", "Choose the PR action result followed by the independent PASS decision. Requires a personal runner, strict branch protection and KUGG_GITHUB_MERGE_REPOSITORY.", StepDefinition.RepositoryRequired, true, "Verified merge", "object", "Merge only the reviewed revisions.", "origin", ExclusiveTarget: true)
    ];

    internal static void Validate(StepDefinition step, StepMember member)
    {
        var choice = Choices.SingleOrDefault(c => c.Id == member.Action)
            ?? throw new InvalidDataException($"Unknown action '{member.Action}' on '{step.Id}'.");
        if (step.Agents.Count != 1 || step.Routes.Count != 1 || step.Routes[0]?.Outcome != BoardDefinition.Completed ||
            step.Instructions != null || step.Models.Count > 0 || step.Effort != null ||
            member.Skill != null || member.Instructions.Length > 0 || member.Skills.Count > 0 ||
            member.Models.Count > 0 || member.Effort != null || member.Access is not (null or SkillProfile.ReadOnly))
            throw new InvalidDataException($"'{step.Id}' needs one action, no agent settings and a single completed route.");
        if (step.Repository != choice.Repository || !step.RetainBranch)
            throw new InvalidDataException($"'{step.Id}' needs repository: {choice.Repository} and the default branch retention.");
        if (step.Publication != null && step.Publication != choice.Publication)
            throw new InvalidDataException($"Invalid branch publication for '{choice.Name}'.");
        step.Publication = choice.Publication;
        if (member.Format != null && member.Format != choice.Format)
            throw new InvalidDataException($"'{choice.Name}' delivers {choice.Format}.");
        if (member.Output != null) member.Format = choice.Format;
        if (choice.ExclusiveTarget && !step.ExclusiveTarget)
            throw new InvalidDataException($"'{choice.Name}' needs exclusiveTarget: true.");
        if (choice.RequiresInputs && !(step.Inputs?.Count > 0))
            throw new InvalidDataException($"Choose at least one input for '{step.Id}'.");
    }

    internal static async Task<string> ExecuteAsync(StepDelivery.MemberTask task, ProcessRunner runner,
        Func<CancellationToken, Task>? authorize, CancellationToken token)
    {
        var inputs = StepDelivery.Results(task).ToList();
        return task.Member.Action switch
        {
            "github-open-change" => await GitHubChange.OpenAsync(task.Job, runner, authorize, token),
            "github-merge-change" => await GitHubChange.DeliverAsync(task, inputs, runner, authorize, token),
            "collect-reports" => string.Join("\n\n", inputs.Select(i =>
                $"## {i.Name ?? i.Step} / {i.Report.Id} · visit {i.Visit} · {i.Report.Outcome}\n\n{i.Report.Text}")),
            _ => throw new InvalidOperationException($"Unknown action '{task.Member.Action}'.")
        };
    }
}
