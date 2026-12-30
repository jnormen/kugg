using System.Text.RegularExpressions;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;

namespace Kugg.Features.CardExecution;

/// <summary>Formats failure explanations, recent log activity, unfinished worktree changes and
/// retry prompts for agent step runs.</summary>
internal static class StepDiagnostics
{
    private const int RecentRawLines = 8;
    private const int FallbackRawLines = 2;
    private const int MaxLastWordsLength = 300;
    private const int RecentLogLines = 80;
    private const int TimestampPrefixLength = 11;
    private const int TimestampClosingBracketIndex = 9;
    private const int TimestampSpaceIndex = 10;
    private const int PorcelainPrefixLength = 3;
    private const int MinElapsedMilliseconds = 1000;
    private const int ToolColonStartIndex = 2;

    /// <summary>What the CLI last said in a run that never started, in one line.</summary>
    internal static string LastWords(AgentAttempt attempt)
    {
        var raw = attempt.Log + ".jsonl";
        var lines = File.Exists(raw)
            ? File.ReadLines(raw).Where(line => line.Trim().Length > 0).TakeLast(RecentRawLines).ToList()
            : [];
        var messages = lines
            .SelectMany(line => Regex.Matches(line, "\"message\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"")
                .Select(match => Regex.Unescape(match.Groups[1].Value)))
            .ToList();
        var text = messages.Count > 0 ? messages[^1] : string.Join(" ", lines.TakeLast(FallbackRawLines));
        if (text.Length == 0) return $"exit {attempt.Exit}";
        return text.Length > MaxLastWordsLength ? TextPreview.Prefix(text, MaxLastWordsLength) + "…" : text;
    }

    internal static string NamedModel(string? model) =>
        model is null || BoardDefinition.IsAutomaticModel(model) ? "its own default model" : model;

    internal static bool NamesMissingModel(string diagnostics) =>
        Regex.IsMatch(diagnostics, @"(?i)(model[_ ]not[_ ]found|unknown model|model [^\n]*(unavailable|not available|does not exist|not supported|not found))");

    internal static string WhyFailed(StepDefinition step, AgentAttempt attempt, string? worktreeNote = null)
    {
        var run = attempt.Run;
        var activity = LastActivity(run, attempt.Log + ".log");
        var work = string.IsNullOrWhiteSpace(worktreeNote) ? "" : $" {worktreeNote}";
        if (attempt.Stopped || run.Status == StepStatus.Timeout)
        {
            return $"{run.Step} was stopped because it {WhyStopped(run)}{ElapsedNote(run)}. {activity}.{work} "
                + $"Resume with instructions that tell it what to do differently (unfinished work stays in the worktree), or see {attempt.Log}.log";
        }
        if (run.ConnectionFailure is { } cause)
            return $"{run.Step} lost its connection to {run.Tool} ({cause}).{work} Check connectivity and sign-in, then Resume this card to retry the step. See {attempt.Log}.log";
        return $"{run.Step} failed (exit {attempt.Exit}): {(run.RejectedReport is { } rejection
                ? "Kugg could not accept its report. " + ReportProcessor.Explain(rejection)
                : Undelivered(step, attempt.HasReport, attempt.Written, attempt.Outcome))}. {activity}.{work} See {attempt.Log}.log";
    }

    internal static string LastActivity(StepRun run, string? logFile = null)
    {
        var lines = ReadRecentLogLines(logFile);
        if (lines.Count == 0) lines = [.. run.Recent.Where(line => !string.IsNullOrWhiteSpace(line))];
        if (lines.Count == 0) return "Its last action: nothing yet";
        var last = lines[^1];
        var note = lines.LastOrDefault(line => line.StartsWith("💬", StringComparison.Ordinal));
        var command = lines.LastOrDefault(IsDetailedToolLine);
        var toolSummary = command != null && command != last ? $"{command} (then {last})" : last;
        return note != null && note != last && note != command
            ? $"Last note: {note}. Last tool: {toolSummary}"
            : $"Its last action: {toolSummary}";
    }

    private static bool IsDetailedToolLine(string line) =>
        line.StartsWith("▶ ", StringComparison.Ordinal)
        && line.IndexOf(": ", ToolColonStartIndex, StringComparison.Ordinal) > ToolColonStartIndex;

    private static List<string> ReadRecentLogLines(string? logFile)
    {
        if (string.IsNullOrWhiteSpace(logFile) || !File.Exists(logFile)) return [];
        try
        {
            return [.. File.ReadLines(logFile)
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .TakeLast(RecentLogLines)
                .Select(StripLogTimestamp)
                .Where(line => !string.IsNullOrWhiteSpace(line))];
        }
        catch (IOException) { return []; }
    }

    private static string StripLogTimestamp(string line) =>
        HasTimestampPrefix(line) ? line[TimestampPrefixLength..].Trim() : line.Trim();

    private static bool HasTimestampPrefix(string line) =>
        line.Length >= TimestampPrefixLength
        && line[0] == '['
        && line[TimestampClosingBracketIndex] == ']'
        && line[TimestampSpaceIndex] == ' ';

    internal static string? FormatUnfinishedWork(string porcelain)
    {
        var files = porcelain.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Length > PorcelainPrefixLength ? line[PorcelainPrefixLength..].Trim() : "")
            .Where(path => path.Length > 0)
            .Select(path => path.Contains(" -> ", StringComparison.Ordinal) ? path.Split(" -> ")[^1] : path)
            .Select(path => path.Trim('"'))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (files.Count == 0) return null;
        const int MaxListed = 4;
        var names = files.Take(MaxListed).Select(Path.GetFileName).ToList();
        var tail = files.Count > MaxListed ? $", +{files.Count - MaxListed} more" : "";
        var noun = files.Count == 1 ? "file" : "files";
        return $"Unfinished work in worktree ({files.Count} {noun}: {string.Join(", ", names)}{tail}).";
    }

    private static string ElapsedNote(StepRun run)
    {
        var ms = run.DurationMs ?? (run.Ended is { } ended ? (long)(ended - run.Started).TotalMilliseconds : 0);
        if (ms < MinElapsedMilliseconds) return "";
        var span = TimeSpan.FromMilliseconds(ms);
        return span.TotalMinutes >= 1
            ? $" after {(int)Math.Round(span.TotalMinutes)} min"
            : $" after {Math.Max(1, (int)Math.Round(span.TotalSeconds))}s";
    }

    /// <summary>Why a run that ended by itself does not count as delivered: what is missing from what
    /// it wrote. <paramref name="chosen"/> is the route its outcome file names, when it names one.</summary>
    internal static string Undelivered(StepDefinition step, bool hasReport, string written, string? chosen)
    {
        if (!hasReport) return "it wrote no report";
        if (chosen != null) return "its CLI ended with an error after the report was written";
        return written.Length == 0
            ? "it wrote a report but no outcome"
            : $"it wrote '{written}', expected one of {string.Join(", ", step.Routes.Select(r => r.Outcome))}";
    }

    internal static string RetryNote(StepRun run, bool stopped, string? outcomeFile)
    {
        var note = stopped
            ? $"\nYour previous run was stopped because it {WhyStopped(run)}. Its last action was: {run.Recent.LastOrDefault() ?? "nothing yet"}. "
                + "Do not repeat that command. Continue from what is on disk and finish the report.\n"
            : "\nYour previous run did not deliver the required report. Check its format and finish the report.\n";
        return outcomeFile == null
            ? note
            : note + $"Write exactly one of the outcome IDs listed above, and nothing else, in {outcomeFile}.\n";
    }

    internal static string WhyStopped(StepRun run) => run.Status switch
    {
        StepStatus.Looping => "made the same call over and over",
        StepStatus.Stalled => "produced nothing for too long",
        _ => "ran out of time",
    };
}
