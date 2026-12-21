using System.Globalization;
using System.Text.RegularExpressions;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;

namespace Kugg.Dashboard.Features.Jobs;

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
    internal int CompletedStepCount { get; private set; }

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
        var skip = 0;
        if (!_initialized)
        {
            _initialized = true;
            _lastEventCount = Math.Clamp(afterEvents ?? job.EventCount, 0, job.EventCount);
            skip = afterSteps ?? int.MaxValue;
            if (!isWorking && afterSteps == null && afterEvents == null) return updates;
        }

        if (isWorking) EmitStageHeader(job, updates);
        EmitNewEvents(job, updates);
        EmitCompletedRuns(job, jobFolder, updates, isWorking, skip);
        if (isWorking && includeLiveActions) EmitLiveAction(job, updates);
        return updates;
    }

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
        if (job.EventCount <= _lastEventCount) return;
        if (_lastEventCount < job.EventOffset)
            Add(updates, $"{job.EventOffset - _lastEventCount} earlier events are no longer available.", isMilestone: true);
        for (var i = Math.Max(0, _lastEventCount - job.EventOffset); i < job.Events.Count; i++)
        {
            var entry = job.Events[i];
            if (string.IsNullOrWhiteSpace(entry.Text)) continue;
            var at = entry.At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            Add(updates, $"[{at}]   · {entry.Text.Trim()}", isMilestone: true);
        }
        _lastEventCount = job.EventCount;
    }

    private void EmitCompletedRuns(Card job, string jobFolder, List<CardProgressUpdate> updates, bool working, int skip)
    {
        var now = DateTimeOffset.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        // A numeric cursor can only acknowledge a contiguous prefix. Later parallel
        // members may finish first, but must not take an earlier member's place.
        var count = 0;
        foreach (var run in job.Steps)
        {
            var current = working && run.WorkspaceRun?.Visit == job.Workflow?.Visit;
            if (!IsFinished(run))
            {
                if (current) break;
                continue;
            }
            if (++count <= CompletedStepCount) continue;

            // Process exit, delivery and the atomic receipt are separate writes.
            // A stopped card or an earlier visit must never wait for a missing file.
            var delivering = current && run.WorkspaceRun != null && run.Status == StepStatus.Done;
            var report = delivering || count > skip ? ReadReport(run, jobFolder, delivering) : null;
            if (delivering && report == null) break;
            CompletedStepCount = count;
            if (count <= skip) continue;

            var ok = run.Status == StepStatus.Done
                || (!string.IsNullOrWhiteSpace(run.Outcome) && run.Status is not (StepStatus.Error or StepStatus.Timeout or StepStatus.Stalled or StepStatus.Looping or StepStatus.Stopped));
            var icon = ok ? "✓" : "•";
            var label = StepLabel(run);
            var meta = FormatMeta(run);
            var metaPart = meta.Length > 0 ? $" ({meta})" : "";
            var outcomePart = FormatOutcomeAndSummary(run, report);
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

    private static string FormatOutcomeAndSummary(StepRun run, MemberReport? report)
    {
        var summary = report == null ? null : ExtractFirstSentence(report.Text);
        var outcome = string.IsNullOrWhiteSpace(run.Outcome) ? null : run.Outcome.Trim();
        return (outcome, summary) switch
        {
            ({ } o, { } s) => $" — {o}: {s}",
            ({ } o, null) => $" — {o}",
            (null, { } s) => $" — {s}",
            _ => "",
        };
    }

    private static MemberReport? ReadReport(StepRun run, string jobFolder, bool delivering)
    {
        // Step is the member ID. Agent can name a skill shared by several members.
        if (run.WorkspaceRun?.Visit is not { } visit || !BoardDefinition.IsId(run.Step)
            || string.IsNullOrWhiteSpace(run.Outcome)) return null;
        var path = Path.Combine(jobFolder, $"visit-{visit}", run.Step + StepRunner.ReceiptFile);
        MemberReport? report;
        try { report = StepRunner.ReadReceipt(path); }
        catch (IOException) when (delivering)
        {
            // Publication can still own the file. Retry this member on the next poll.
            return null;
        }
        return report?.Id == run.Step && report.Outcome == run.Outcome && !string.IsNullOrWhiteSpace(report.Text)
            ? report : null;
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

    private static string FormatMeta(StepRun run)
    {
        var parts = new List<string>();
        var elapsed = run.DurationMs is > 0
            ? TimeSpan.FromMilliseconds(run.DurationMs.Value)
            : run.Ended is { } ended ? ended - run.Started : TimeSpan.Zero;
        if (elapsed > TimeSpan.Zero)
            parts.Add(FormatDuration(elapsed));

        var tokens = run.CountedTokens();
        if (tokens > 0)
            parts.Add($"{FormatTokens(tokens)} tok");

        if (run.KnownCostUsd is { } cost and > 0m)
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
