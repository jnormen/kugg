using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.CardExecution;

/// <summary>One run of an agent: how its CLI ended, whether it left a report, what it wrote as its
/// outcome and which of the step's outcomes that names, if any.</summary>
internal sealed record AgentAttempt(StepRun Run, int Exit, string Log, bool HasReport, string Written, string? Outcome)
{
    /// <summary>The outcome the run delivered, or null: its CLI must end well and leave both a
    /// report and an outcome the step knows.</summary>
    public string? Delivered => Exit == 0 && HasReport && Run.RejectedReport == null ? Outcome : null;

    /// <summary>The runner stopped the run for hanging or going in circles.</summary>
    public bool Stopped => Run.Status is StepStatus.Stalled or StepStatus.Looping;

    /// <summary>True for a run worth one more go: one that finished without what was asked for,
    /// or one the runner stopped. A CLI that failed by itself, or ran out of time, is not.</summary>
    public bool CanStillDeliver => Exit == 0 || Stopped || Run.RejectedReport != null;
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
    internal sealed record PreparedPrompt(string File, string[] Sources, PromptUsage? Usage = null);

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
            // Read one complete version while allowing an atomic replacement on Windows.
            // A sharing violation must reach recovery, which would rerun a missing member.
            using var stream = AtomicFile.Retry(() => new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
            using var reader = new StreamReader(stream);
            return JsonSerializer.Deserialize<MemberReport>(reader.ReadToEnd())
                is { Id.Length: > 0, Outcome.Length: > 0 } report ? report : null;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return null;
        }
    }

    internal sealed record Input(string Step, int Visit, string Path, MemberReport Report, string? Name, object Value);

    internal static string? ApprovalForRepair(StepDefinition step, string? outcome) =>
        step.Routes.Find(r => r.Outcome == outcome)?.Approval != null ? outcome : null;

    internal static string? PendingApproval(IEnumerable<StepRun> runs, string member, StepVisit current) =>
        runs.LastOrDefault(r => r.PendingApprovalOutcome != null && r.Step == member &&
            r.WorkspaceRun is { } visit && visit.Visit == current.Visit && visit.StepId == current.StepId &&
            visit.Workspace == current.Workspace)?.PendingApprovalOutcome;

    internal static void CheckRepair(string? pending, string outcome)
    {
        if (pending != null && pending != outcome)
            throw new InvalidDataException("A report correction cannot replace an outcome requiring approval.");
    }

    // A heading is an optional claim. Its presence says nothing about approval.
    internal static void CheckRevisions(string heading, IReadOnlyList<string> expected, string text)
    {
        if (expected.Count == 0) return;
        var seen = false;
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            var line = raw.Trim();
            if (!line.StartsWith(heading, StringComparison.Ordinal) ||
                line.Length > heading.Length && !char.IsWhiteSpace(line[heading.Length])) continue;
            var ids = line[heading.Length..].ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (seen || !ids.SequenceEqual(expected))
                throw new InvalidDataException("The revision heading must list all recorded source commits once in order. Check the full source and target IDs again.");
            seen = true;
        }
    }

    internal static object ResultValue(StepMember member, string text)
    {
        if (member.Format != "object") return text;
        try
        {
            var value = JsonElement.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (value.ValueKind == JsonValueKind.Object) return value;
        }
        catch (JsonException) { }
        throw new InvalidDataException($"Write '{member.Output}' as one JSON object with unique keys, without Markdown.");
    }

    internal static IEnumerable<Input> Results(MemberTask task)
    {
        var job = task.Job;
        var root = Path.GetDirectoryName(task.Visit)!;
        foreach (var key in task.Step.Inputs)
        {
            var named = task.Definition.Outputs.TryGetValue(key, out var output);
            var source = named ? output.Step.Id : key;
            var runs = job.Steps.Where(r => r.WorkspaceRun is { } place && place.Workspace == job.Progress.Board &&
                place.StepId == source && place.Visit < job.Progress.Visit).ToList();
            var latest = runs.Max(r => r.WorkspaceRun?.Visit)
                ?? throw new InvalidOperationException($"Missing input '{source}' for '{task.Step.Id}'. Run the source first.");
            foreach (var member in task.Definition.Steps[source].Agents)
            {
                if (named && member != output.Member) continue;
                var run = runs.LastOrDefault(r => r.WorkspaceRun!.Visit == latest && r.Step == member.Id);
                var path = ConfinedFile.Resolve(root, $"visit-{latest}/{member.Id}{ReceiptFile}");
                if (run?.Status != StepStatus.Done || path == null || ReadReceipt(path) is not { } report ||
                    report.Id != member.Id || report.Outcome != run.Outcome || string.IsNullOrWhiteSpace(report.Text))
                    throw new InvalidOperationException($"Incomplete input '{source}' from '{member.Id}' at visit {latest}.");
                if (named && BoardDefinition.IsQuestionReport(report.Outcome))
                    throw new InvalidOperationException($"'{member.Output}' is waiting for an answer.");
                yield return new(source, latest, path, report, named ? member.Output : null,
                    named ? ResultValue(member, report.Text) : report.Text);
            }
        }
    }

    internal static MemberReport SaveReceipt(string receipt, MemberReport report)
    {
        AtomicFile.Write(receipt, JsonSerializer.Serialize(report));
        return report;
    }

    internal static string? Title(string output)
    {
        var title = File.Exists(output + ".title") ? File.ReadLines(output + ".title").FirstOrDefault()?.Trim() : null;
        return CardTypeDefinition.ValidShortTitle(title) ? title : null;
    }

    internal static string? ReadType(MemberTask task)
    {
        var file = ConfinedFile.Resolve(task.Visit, Path.GetFileName(task.Output) + ".type");
        return file == null ? null : JobType.Parse(File.ReadLines(file).FirstOrDefault(), task.Definition);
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
        var key = AttemptKey.Of(snapshot);
        var index = job.Steps.FindIndex(run => AttemptKey.Of(run) == key);
        if (index < 0) job.Steps.Add(snapshot);
        else UpdateStep(job.Steps, index, snapshot);
    }

    // Remote pulses carry a whole history. Index it once instead of rescanning
    // every previous attempt for each incoming entry.
    internal static void MergeSteps(Card job, List<StepRun> snapshots)
    {
        var indices = new Dictionary<AttemptKey, int>(job.Steps.Count);
        for (var i = 0; i < job.Steps.Count; i++)
            indices.TryAdd(AttemptKey.Of(job.Steps[i]), i);
        foreach (var snapshot in snapshots)
        {
            var key = AttemptKey.Of(snapshot);
            if (indices.TryAdd(key, job.Steps.Count)) job.Steps.Add(snapshot);
            else UpdateStep(job.Steps, indices[key], snapshot);
        }
    }

    private readonly record struct AttemptKey(Guid? Id, string? Step, DateTimeOffset Started)
    {
        public static AttemptKey Of(StepRun run) => run.AttemptId is { } id
            ? new(id, null, default) : new(null, run.Step, run.Started);
    }

    private static void UpdateStep(List<StepRun> steps, int index, StepRun snapshot)
    {
        var previous = steps[index];
        if (previous.Status != StepStatus.Running &&
            (snapshot.Status == StepStatus.Running || previous.KnownCostUsd != null && snapshot.KnownCostUsd == null ||
             previous.Outcome != null && snapshot.Outcome == null)) return;
        steps[index] = snapshot;
    }
}
