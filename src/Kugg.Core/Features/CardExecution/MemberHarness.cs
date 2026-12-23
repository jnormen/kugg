using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;

namespace Kugg.Features.CardExecution;

/// <summary>The harness a member runs on. <see cref="Fallback"/> says why a pinned harness was not used.</summary>
internal sealed record MemberHarness(string Cli, string? Fallback)
{
    /// <summary>The models a member tries, first to last, and where they came from.</summary>
    internal sealed record ModelPlan(List<string?> Models, string Source);

    internal static string? Pinned(StepDefinition step, StepMember member) => member.Harness ?? step.Harness;

    /// <summary>A member's own pin wins over its step's. A pin Kugg cannot run, or that
    /// <paramref name="available"/> turns down, falls back to the job's harness.</summary>
    internal static MemberHarness Resolve(StepDefinition step, StepMember member, string jobHarness, Func<string, bool> available) =>
        Pinned(step, member) is not { } pinned || pinned == jobHarness ? new(jobHarness, null)
        : AgentCli.Supported.Contains(pinned) && available(pinned) ? new(pinned, null)
        : new(jobHarness, $"{pinned} is not set up in Harnesses");

    /// <summary>Pinned models first (member, then step); else inherit the job's model when supported.
    /// A harness that lists its models drops the ones it does not offer, and
    /// runs Automatic when none is left. The owner's answer to a model question comes last, for when none of the others starts.</summary>
    internal static ModelPlan Plan(StepDefinition step, StepMember member, string harness, string? jobHarness, string? jobModel,
        string? reserve, IReadOnlyList<string>? offered, string? harnessFallback)
    {
        List<string?> models;
        string source;
        if (harnessFallback != null) (models, source) = ([BoardDefinition.AutomaticModel], "automatic: " + harnessFallback);
        else if (member.Models.Count > 0) (models, source) = ([.. member.Models], "member");
        else if (step.Models.Count > 0) (models, source) = ([.. step.Models], "step");
        else if (jobHarness == null || harness == jobHarness || offered is { Count: > 0 }) (models, source) = ([jobModel], "card");
        else (models, source) = ([BoardDefinition.AutomaticModel], $"automatic: the job's model is for {AgentCli.Label(jobHarness)}");
        if (offered is { Count: > 0 } && harnessFallback == null)
        {
            var kept = models.Where(m => m == null || BoardDefinition.IsAutomaticModel(m) || offered.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
            if (kept.Count == 0)
                (models, source) = ([BoardDefinition.AutomaticModel], $"automatic: {AgentCli.Label(harness)} does not offer {string.Join(", ", models)}");
            else models = kept;
        }
        if (reserve != null && models[^1] != reserve) models = [.. models, reserve];
        return new(models, source);
    }
}
