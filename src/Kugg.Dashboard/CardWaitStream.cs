using System.Globalization;
using System.Text.RegularExpressions;
using Kugg.Engine;

namespace Kugg.Dashboard;

/// <summary>
/// Tracks a running card during <c>GET /api/card/wait</c> or MCP <c>wait_card</c> and emits compact,
/// high-signal progress lines (stage transitions, card events, and completed step summaries), plus
/// optional live tool-activity lines for zero-token MCP progress notifications.
/// </summary>
internal sealed class CardWaitStream(int? afterSteps = null, int? afterEvents = null)
{
    private const int MaxSummaryChars = 140;
    private const int MaxActionChars = 120;
    private static readonly Regex SummaryHeading = new(@"(?ims)^##\s+Summary\s*\r?\n(.*?)(?=^#{1,2}\s|\z)", RegexOptions.Compiled);

    private bool _initialized;
    private string? _lastStageHeader;
    private string? _lastAction;
    private int _lastEventCount;
    private readonly HashSet<string> _reportedRuns = new(StringComparer.Ordinal);

    /// <summary>True once at least one live progress line has been emitted while the card was working.</summary>
    public bool HasEmitted { get; private set; }

    public IReadOnlyList<string> CollectDelta(Card job, string jobFolder, bool isWorking)
    {
        var updates = CollectUpdates(job, jobFolder, isWorking, includeLiveActions: false);
        return updates.Count == 0 ? [] : [.. updates.Select(u => u.Line)];
    }

    public IReadOnlyList<CardProgressUpdate> CollectUpdates(Card job, string jobFolder, bool isWorking, bool includeLiveActions)
    {
        var updates = new List<CardProgressUpdate>();
        if (!_initialized)
        {
            _initialized = true;
            SeedCursor(job);
            if (afterSteps.HasValue || afterEvents.HasValue)
            {
                if (isWorking)
                    EmitStageHeader(job, updates);
                EmitNewEvents(job, updates);
                EmitCompletedRuns(job, jobFolder, updates);
                if (isWorking && includeLiveActions)
                    EmitLiveAction(job, updates);
                return updates;
            }

            if (!isWorking)
                return updates;

            EmitStageHeader(job, updates);
            if (includeLiveActions)
                EmitLiveAction(job, updates);
            return updates;
        }

        if (isWorking)
            EmitStageHeader(job, updates);

        EmitNewEvents(job, updates);
        EmitCompletedRuns(job, jobFolder, updates);
        if (isWorking && includeLiveActions)
            EmitLiveAction(job, updates);
        return updates;
    }

    public static int CompletedStepCount(Card job) => job.Steps.Count(IsFinished);

    public static string? DescribeActiveAction(Card job)
    {
        var active = job.Steps.LastOrDefault(r => !IsFinished(r));
        if (active == null) return null;

        var label = StepLabel(active);
        var elapsed = DateTimeOffset.UtcNow - active.Started;
        var elapsedPart = elapsed > TimeSpan.Zero ? $" ({FormatDuration(elapsed)})" : "";
        var recent = active.Recent.LastOrDefault(line => !string.IsNullOrWhiteSpace(line))?.Trim();
        if (string.IsNullOrWhiteSpace(recent))
            return $"{label}{elapsedPart}";

        var clipped = recent.Length <= MaxActionChars ? recent : recent[..(MaxActionChars - 1)] + "…";
        return $"{label}{elapsedPart} — {clipped}";
    }

    private void SeedCursor(Card job)
    {
        _lastEventCount = afterEvents.HasValue
            ? Math.Clamp(afterEvents.Value, 0, job.Events.Count)
            : job.Events.Count;

        var skip = afterSteps ?? int.MaxValue;
        var skipped = 0;
        foreach (var run in job.Steps)
        {
            if (!IsFinished(run)) continue;
            if (skipped >= skip) break;
            _reportedRuns.Add(RunKey(run));
            skipped++;
        }
    }

    private void EmitStageHeader(Card job, List<CardProgressUpdate> updates)
    {
        var active = job.Steps.LastOrDefault(r => !IsFinished(r));
        var stage = string.IsNullOrWhiteSpace(job.Workflow?.StepName) ? job.Stage : job.Workflow.StepName;
        var stepLabel = active == null ? null : StepLabel(active);
        var model = active?.Models.LastOrDefault();
        var headerKey = $"{stage}|{stepLabel}|{model}";

        if (string.Equals(headerKey, _lastStageHeader, StringComparison.OrdinalIgnoreCase))
            return;

        _lastStageHeader = headerKey;
        _lastAction = null;
        var now = DateTimeOffset.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        var agentPart = string.IsNullOrWhiteSpace(stepLabel) ? "" : $" · {stepLabel}";
        var modelPart = string.IsNullOrWhiteSpace(model) ? "" : $" ({model})";
        Add(updates, $"[{now}] ▸ {stage}{agentPart}{modelPart}", isMilestone: true);
    }

    private void EmitLiveAction(Card job, List<CardProgressUpdate> updates)
    {
        var active = job.Steps.LastOrDefault(r => !IsFinished(r));
        var recent = active?.Recent.LastOrDefault(line => !string.IsNullOrWhiteSpace(line))?.Trim();
        if (string.IsNullOrWhiteSpace(recent) || string.Equals(recent, _lastAction, StringComparison.Ordinal))
            return;

        _lastAction = recent;
        var clipped = recent.Length <= MaxActionChars ? recent : recent[..(MaxActionChars - 1)] + "…";
        var now = DateTimeOffset.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        Add(updates, $"[{now}]   {clipped}", isMilestone: false);
    }

    private void EmitNewEvents(Card job, List<CardProgressUpdate> updates)
    {
        if (job.Events.Count <= _lastEventCount) return;
        for (var i = _lastEventCount; i < job.Events.Count; i++)
        {
            var entry = job.Events[i];
            if (string.IsNullOrWhiteSpace(entry.Text)) continue;
            var at = entry.At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            Add(updates, $"[{at}]   · {entry.Text.Trim()}", isMilestone: true);
        }
        _lastEventCount = job.Events.Count;
    }

    private void EmitCompletedRuns(Card job, string jobFolder, List<CardProgressUpdate> updates)
    {
        var now = DateTimeOffset.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        foreach (var run in job.Steps)
        {
            if (!IsFinished(run) || !_reportedRuns.Add(RunKey(run))) continue;

            var ok = run.Status == StepStatus.Done
                || (!string.IsNullOrWhiteSpace(run.Outcome) && run.Status is not (StepStatus.Error or StepStatus.Timeout or StepStatus.Stalled or StepStatus.Looping or StepStatus.Stopped));
            var icon = ok ? "✓" : "•";
            var label = StepLabel(run);
            var meta = FormatMeta(run);
            var metaPart = meta.Length > 0 ? $" ({meta})" : "";
            var outcomePart = FormatOutcomeAndSummary(run, jobFolder);
            Add(updates, $"[{now}] {icon} {label}{metaPart}{outcomePart}", isMilestone: true);
        }
    }

    private static bool IsFinished(StepRun run) =>
        run.Ended != null || !string.IsNullOrWhiteSpace(run.Outcome);

    private void Add(List<CardProgressUpdate> updates, string line, bool isMilestone)
    {
        if (isMilestone) HasEmitted = true;
        updates.Add(new(line, isMilestone));
    }

    private static string FormatOutcomeAndSummary(StepRun run, string jobFolder)
    {
        var summary = TryReadOneLineSummary(run, jobFolder);
        var outcome = string.IsNullOrWhiteSpace(run.Outcome) ? null : run.Outcome.Trim();
        return (outcome, summary) switch
        {
            ({ } o, { } s) => $" — {o}: {s}",
            ({ } o, null) => $" — {o}",
            (null, { } s) => $" — {s}",
            _ => "",
        };
    }

    internal static string? TryReadOneLineSummary(StepRun run, string jobFolder)
    {
        if (run.WorkspaceRun?.Visit is not { } visit) return null;
        var member = string.IsNullOrWhiteSpace(run.Agent) ? run.Step : run.Agent;
        if (string.IsNullOrWhiteSpace(member)) return null;

        var receiptPath = Path.Combine(jobFolder, $"visit-{visit}", member + StepRunner.ReceiptFile);
        var report = StepRunner.ReadReceipt(receiptPath);
        if (report == null || string.IsNullOrWhiteSpace(report.Text)) return null;

        return ExtractFirstSentence(report.Text);
    }

    internal static string? ExtractFirstSentence(string reportText)
    {
        var match = SummaryHeading.Match(reportText);
        var body = (match.Success ? match.Groups[1].Value : reportText).Trim();
        foreach (var raw in body.Split('\n'))
        {
            var trimmed = raw.Trim().TrimStart('-', '*', '>', '#').Trim();
            if (trimmed.Length == 0) continue;
            if (raw.TrimStart().StartsWith('#')) continue;
            return trimmed.Length <= MaxSummaryChars ? trimmed : trimmed[..(MaxSummaryChars - 1)] + "…";
        }
        return null;
    }

    private static string StepLabel(StepRun run) =>
        string.IsNullOrWhiteSpace(run.Agent) ? run.Step : run.Agent;

    private static string RunKey(StepRun run) =>
        $"{run.Step}|{run.Agent}|{run.Started.UtcTicks}";

    private static string FormatMeta(StepRun run)
    {
        var parts = new List<string>();
        var elapsed = run.DurationMs is > 0
            ? TimeSpan.FromMilliseconds(run.DurationMs.Value)
            : run.Ended is { } ended ? ended - run.Started : TimeSpan.Zero;
        if (elapsed > TimeSpan.Zero)
            parts.Add(FormatDuration(elapsed));

        var tokens = run.InputTokens + run.OutputTokens;
        if (tokens > 0)
            parts.Add($"{FormatTokens(tokens)} tok");

        if (run.CostUsd is { } cost and > 0m)
            parts.Add(cost < 0.01m ? $"${cost:0.000}" : $"${cost:0.00}");
        else if (run.Credits is { } credits and > 0m)
            parts.Add($"{credits:0.##} cr");

        return string.Join(" · ", parts);
    }

    private static string FormatDuration(TimeSpan elapsed)
    {
        if (elapsed.TotalSeconds < 60) return $"{Math.Max(0, (int)elapsed.TotalSeconds)}s";
        if (elapsed.TotalMinutes < 60) return $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds:D2}s";
        return $"{(int)elapsed.TotalHours}h {elapsed.Minutes:D2}m";
    }

    private static string FormatTokens(long tokens) => tokens switch
    {
        >= 1_000_000 => $"{tokens / 1_000_000.0:0.0}M",
        >= 1_000 => $"{tokens / 1_000.0:0.0}k",
        _ => tokens.ToString(CultureInfo.InvariantCulture),
    };
}

internal readonly record struct CardProgressUpdate(string Line, bool IsMilestone);
