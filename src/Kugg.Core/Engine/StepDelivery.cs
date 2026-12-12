using System.Text.Json;
using Kugg.Boards;

namespace Kugg.Engine;

/// <summary>One run of an agent: how its CLI ended, whether it left a report, what it wrote as its
/// outcome and which of the step's outcomes that names, if any.</summary>
internal sealed record AgentAttempt(StepRun Run, int Exit, string Log, bool HasReport, string Written, string? Outcome)
{
    /// <summary>The outcome the run delivered, or null: its CLI must end well and leave both a
    /// report and an outcome the step knows.</summary>
    public string? Delivered => Exit == 0 && HasReport ? Outcome : null;

    /// <summary>The runner stopped the run for hanging or going in circles.</summary>
    public bool Stopped => Run.Status is StepStatus.Stalled or StepStatus.Looping;

    /// <summary>True for a run worth one more go: one that finished without what was asked for,
    /// or one the runner stopped. A CLI that failed by itself, or ran out of time, is not.</summary>
    public bool CanStillDeliver => Exit == 0 || Stopped;
}

/// <summary>Shared constants, receipt persistence, card-field merging and worktree path helpers for
/// step runs. Kept separate from step execution so prompts and diagnostics do not depend on
/// the runner itself.</summary>
internal static class StepDelivery
{
    /// <summary>Execution settings shared across runs of a step runner.</summary>
    internal sealed record StepSettings(TimeSpan Timeout, Func<string> ConfigPath, MissingModels Missing);

    /// <summary>Inputs used to decide what happens after one agent attempt ends.</summary>
    internal sealed record AttemptDecisionContext(string? DeliveryError, string? StartupError, bool HasNextModel, bool MayRetry);

    /// <summary>One agent's work in one visit: where it writes its report and with what it runs.</summary>
    internal sealed record MemberTask(BoardDefinition Definition, Card Job, StepDefinition Step, StepMember Member, string Visit)
    {
        public string Output => Path.Combine(Visit, Member.Id + ".md");
    }

    /// <summary>A prompt written to disk and the instruction files that contributed to it.</summary>
    internal sealed record PreparedPrompt(string File, string[] Sources);

    /// <summary>The file beside a member's report that records it was delivered: a resumed visit
    /// does not run that member again.</summary>
    internal const string ReceiptFile = ".receipt.json";

    internal const string OutcomeExtension = ".outcome";
    internal const string ReadOnlyAccess = "read-only";
    internal const string LogsFolder = "logs";

    internal static bool IsReadOnly(StepMember member) =>
        string.Equals(member.Access, ReadOnlyAccess, StringComparison.OrdinalIgnoreCase);

    internal static string Worktree(Card job) =>
        job.Worktree ?? throw new InvalidOperationException($"Card {job.Id} has no worktree on record.");

    /// <summary>What a member delivered, or null when it has not: a receipt without the member or its
    /// outcome says nothing, and the member runs again.</summary>
    internal static MemberReport? ReadReceipt(string file)
    {
        try
        {
            return File.Exists(file) && JsonSerializer.Deserialize<MemberReport>(File.ReadAllText(file))
                is { Id.Length: > 0, Outcome.Length: > 0 } report ? report : null;
        }
        catch (JsonException) { return null; }
    }

    internal static MemberReport SaveReceipt(string receipt, MemberReport report)
    {
        AtomicFile.Write(receipt, JsonSerializer.Serialize(report));
        return report;
    }

    /// <summary>An agent may name the card and say what kind of work it is: the request can be a
    /// paragraph, and a card needs a title and a type to be told apart on the board. Null for what
    /// it left out, and for a title too long to be one.</summary>
    internal static (string? Title, string? Type) TitleAndType(string output)
    {
        var title = File.Exists(output + ".title") ? File.ReadLines(output + ".title").FirstOrDefault()?.Trim() : null;
        var type = File.Exists(output + ".type") ? JobType.Parse(File.ReadLines(output + ".type").FirstOrDefault()) : null;
        return (CardTypeDefinition.ValidShortTitle(title) ? title : null, type);
    }

    /// <summary>Put what an agent filled in on the card: a newer value replaces the field's older one,
    /// in the order the card type lists its fields.</summary>
    internal static void MergeFields(Card job, List<CardFieldValue> fields, CardTypeDefinition type)
    {
        var previous = job.CardFields ?? [];
        if (fields.Find(f => f.Id == "title")?.Text is { } cardTitle) job.Title = cardTitle;
        var values = previous.Concat(fields.Select(f => f with { Visit = job.Progress.Visit })).GroupBy(f => f.Id)
            .ToDictionary(g => g.Key, g => g.Last());
        var order = type.Fields.Select(f => f.Id).Concat(previous.Select(f => f.Id)).Distinct();
        job.CardFields = [.. order.Where(values.ContainsKey).Select(id => values[id])];
        if (fields.Any(f => f.Scenarios != null)) job.CardFieldsVisit = job.Progress.Visit;
    }

    /// <summary>Keep a run's progress on its card, one entry per run. Snapshots can arrive out of
    /// order from the output threads, so a finished run is never overwritten by an older running one.</summary>
    internal static void RecordStep(Card job, StepRun snapshot)
    {
        var index = job.Steps.FindIndex(s => s.Step == snapshot.Step && s.Started == snapshot.Started);
        if (index < 0)
            job.Steps.Add(snapshot);
        else if (!(job.Steps[index].Status != StepStatus.Running && snapshot.Status == StepStatus.Running))
            job.Steps[index] = snapshot;
    }
}
