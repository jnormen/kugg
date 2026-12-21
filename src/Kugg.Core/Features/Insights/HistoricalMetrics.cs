using System.Text;
using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.CardExecution;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Insights;

// Each reader is scoped to one analysis. No replay data is written to a card or returned to the runner.
internal sealed record SavedMeasurement(int Number, string Source, ContextUsage? Context, int? PromptChars,
    long? Tokens, decimal? CostUsd, bool RecoveredTokens, bool RecoveredCost,
    int? UnavailableTools, bool? ModelRejected, bool? ConnectionFailure, int? UsageSamples, int? Compactions);

internal sealed class HistoricalMetrics
{
    internal const int Version = 1;
    private const int FileLimit = 8 * 1024 * 1024;
    private long _remaining = 128 * 1024 * 1024;
    private readonly HashSet<Guid> _ids = [];
    private readonly HashSet<(string, DateTimeOffset, string, string, DateTimeOffset)> _legacy = [];
    internal int Duplicates { get; private set; }

    internal SavedMeasurement[] Read(Card card, string jobsDirectory, CancellationToken token = default)
    {
        var result = new List<SavedMeasurement>();
        var prompts = card.Steps.ToLookup(r => (r.WorkspaceRun?.Visit, r.Step));
        for (var index = 0; index < card.Steps.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var run = card.Steps[index];
            var unique = run.AttemptId is { } id && id != Guid.Empty ? _ids.Add(id) :
                _legacy.Add((card.Id, card.Created, run.Log ?? "", run.Step, run.Started));
            if (!unique) { Duplicates++; continue; }
            var single = prompts[(run.WorkspaceRun?.Visit, run.Step)].Take(2).Count() == 1;
            result.Add(Measure(card, jobsDirectory, run, index + 1, single, token));
        }
        return [.. result];
    }

    private SavedMeasurement Measure(Card card, string root, StepRun run, int number, bool single, CancellationToken token)
    {
        var prompt = run.PromptUsage?.Chars;
        var original = new SavedMeasurement(number, run.Context == null ? "unavailable" : "recorded", run.Context,
            prompt, run.Usage.Tokens, run.KnownCostUsd, false, false, run.UnavailableTools, run.ModelRejected,
            run.ConnectionFailed, run.UsageSamples, run.Compactions);
        if (run.Tool == "tool" || run.Status == StepStatus.Running ||
            !SafeSegment(card.Id) || !SafeSegment(run.Step)) return original;
        if (single && prompt == null && run.WorkspaceRun is { } place)
        {
            var template = ReadFile(root, $"{card.Id}/visit-{place.Visit}/{run.Step}.prompt.txt");
            original = original with { PromptChars = template?.Length };
        }
        if (run.Context?.Activity != null || run.Log is not { } log || !log.StartsWith("logs/", StringComparison.Ordinal) ||
            !log.EndsWith(".log", StringComparison.Ordinal) || !SafeSegment(log[5..]) ||
            AgentStream.ForReplay(run.Tool) is not { } stream ||
            ReadFile(root, $"{card.Id}/{log[..^4]}.jsonl") is not { Length: > 0 } raw) return original;
        try
        {
            var job = Path.Combine(root, card.Id);
            var project = card.Worktree is { } tree && Path.IsPathFullyQualified(tree);
            var trace = new ContextTrace(project ? card.Worktree! : Path.Combine(job, "workspace"),
                null, job, project) { Replay = true };
            stream.Trace = trace;
            var scratch = new StepRun { Step = run.Step, Started = run.Started, LastEventAt = run.Started };
            using var lines = new StringReader(raw);
            int parsed = 0, count = 0;
            var partial = false;
            while (lines.ReadLine() is { } line)
            {
                token.ThrowIfCancellationRequested();
                if (++count > 4096) { partial = true; break; }
                if (string.IsNullOrWhiteSpace(line) || stream.DiagnosticLine(line)) continue;
                if (stream.ReplayEvent(line, scratch)) parsed++;
                else partial = true;
            }
            if (parsed == 0) return original;
            var observed = trace.Observations();
            partial |= !stream.Terminal || observed.Truncated;
            var tokens = !partial && original.Tokens == null ? scratch.Usage.Tokens : null;
            var cost = !partial && original.CostUsd == null ? scratch.KnownCostUsd : null;
            return original with
            {
                Source = partial ? "partial" : "replayed",
                Context = observed with { Truncated = partial },
                Tokens = original.Tokens ?? tokens, CostUsd = original.CostUsd ?? cost,
                RecoveredCost = cost != null, RecoveredTokens = tokens != null,
                ModelRejected = run.ModelRejected ?? scratch.ModelRejected,
                UnavailableTools = run.UnavailableTools ?? scratch.UnavailableTools,
                ConnectionFailure = run.ConnectionFailed ?? scratch.ConnectionFailed,
                UsageSamples = run.UsageSamples ?? scratch.UsageSamples, Compactions = run.Compactions ?? scratch.Compactions
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or OverflowException or IOException)
        {
            return original;
        }
    }

    private static bool SafeSegment(string value) => value is not ("" or "." or "..") &&
        value.IndexOfAny(['/', '\\', ':', '\0']) < 0;

    private string? ReadFile(string root, string relative)
    {
        try
        {
            if (ConfinedFile.Resolve(root, relative) is not { } path) return null;
            using var input = File.OpenRead(path);
            var length = input.Length;
            if (length < 1 || length > FileLimit || length > _remaining) return null;
            _remaining -= length;
            var bytes = new byte[(int)length];
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1) return null;
            return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }
}
