using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Storage;
using static Kugg.Features.CardExecution.StepDelivery;

namespace Kugg.Features.CardExecution;

/// <summary>The agent of a card's first step also says what the card is about, when nobody has. It has read the
/// request anyway. Tags only sort the board: a missing or unusable answer never holds a card up.</summary>
internal static class CardTagging
{
    internal const string Extension = ".tags";

    internal static bool Asks(MemberTask task) =>
        task.Job.Tags == null && task.Definition.IsEntry(task.Step.Id) && task.Step.Agents.Count == 1
        && task.Member is { Action: null, ReportProcessor: null };

    internal static string Instructions(MemberTask task)
    {
        if (!Asks(task)) return "";
        var known = task.Job.TagChoices is { Count: > 0 } choices
            ? $" The board already uses: {string.Join(", ", choices)}. Reuse one of these names when it fits." : "";
        return "\n## Tags\nSay what the request is about in one or two short tags, such as Security or Payments. " +
            "Write them on one line in {{output}}.tags, separated by commas." + known +
            " A tag is a subject, not the card type, a status or a person. Leave the file out when no subject is clear. Never ask about it.\n";
    }

    internal static List<string>? Read(MemberTask task)
    {
        if (!Asks(task) || ConfinedFile.Resolve(task.Visit, Path.GetFileName(task.Output) + Extension) is not { } file) return null;
        return CardTags.Chosen(File.ReadLines(file).FirstOrDefault()?.Split(','), task.Job.TagChoices);
    }

    internal static void Discard(string output) => File.Delete(output + Extension);

    /// <summary>What a person wrote or the ticket had stays. An agent only fills in what is missing.</summary>
    internal static void Fill(Card job, IReadOnlyList<string>? tags)
    {
        job.Tags ??= CardTags.Chosen(tags, job.TagChoices);
        if (job.Tags != null) job.TagChoices = null;
    }
}
