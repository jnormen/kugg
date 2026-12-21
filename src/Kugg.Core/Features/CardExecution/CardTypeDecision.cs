using Kugg.Domain.Cards;
using Kugg.Features.Decisions;
using Kugg.Infrastructure.Storage;
using static Kugg.Features.CardExecution.StepDelivery;

namespace Kugg.Features.CardExecution;

/// <summary>Bind the runner's report channel to a choice from this visit's saved board.</summary>
internal sealed record CardTypeDecision(DecisionOption[] Options)
{
    public const string Capability = DecisionTool.Name + "(card-type)";
    private const string Question = "Which card type best matches the original request?";

    public static CardTypeDecision? For(MemberTask task)
    {
        var (board, job, step, member, _) = task;
        if (job.Type != null || !member.AllowedTools.Contains(Capability)
            || step.Agents.Count != 1 || !board.IsEntry(step.Id) || board.CardTypes.Count == 0) return null;

        // Some boards collect their first fields only after classification.
        var types = board.TypesToClassify(step).ToList();
        if (types.Count == 0) types.AddRange(board.CardTypes.Values);
        return new([.. types.Select(t => new DecisionOption(t.Id,
            t.Starter == null ? t.Name : $"{t.Name} — {t.Starter}"))]);
    }

    public string Instructions() =>
        $"\n## {Capability}\n{Question}\n" +
        string.Join("\n", Options.Select(o => $"- {o.Id} — {o.Description}")) +
        "\nSubmit one ID in {{output}}.type through the report channel. The runner validates it locally. " +
        "If the evidence is insufficient, use ASK and omit the type. The route outcome is a separate choice.\n";

    public async Task<string> ReadAsync(MemberTask task, string jobDirectory, DecisionTool tool, CancellationToken token)
    {
        var path = ConfinedFile.Resolve(task.Visit, Path.GetFileName(task.Output) + ".type")
            ?? throw new InvalidDataException("Deliver one of the offered card type IDs in the report's .type file.");
        var raw = (await File.ReadAllTextAsync(path, token)).Trim();
        var selected = JobType.Parse(raw, task.Definition)
            ?? throw new InvalidDataException("The .type file must contain one card type ID from the saved board.");
        var source = ConfinedFile.Resolve(jobDirectory, "feature.md")
            ?? throw new InvalidDataException("Missing original card request.");
        var input = await File.ReadAllTextAsync(source, token);
        var result = await tool.DecideAsync(new(Question, input, Options, selected), token);
        return result.Choice ?? throw new InvalidDataException("Ask the owner to clarify the card type using ASK.");
    }
}
