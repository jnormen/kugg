using System.Text.Json;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;

namespace Kugg.Features.Agents;

internal static class CodexSession
{
    // codex exec may emit only a thread ID on stdout. Its own session header records
    // the model and effort. Look up only that thread and never copy the transcript.
    internal static void Complete(AgentRunOptions options, StepRun run)
    {
        if (!Guid.TryParseExact(run.SessionId, "D", out _) || run.Models.Count > 0 && run.ReportedEffort != null) return;
        try
        {
            var home = options.Environment.GetValueOrDefault("CODEX_HOME") ?? Environment.GetEnvironmentVariable("CODEX_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            if (!Path.IsPathFullyQualified(home)) return;
            foreach (var date in new[] { run.Started.LocalDateTime.Date, DateTime.Today }.Distinct())
            {
                var folder = Path.Combine(home, "sessions", date.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture));
                if (!Directory.Exists(folder)) continue;
                var files = Directory.EnumerateFiles(folder, $"rollout-*-{run.SessionId}.jsonl").Take(2).ToArray();
                if (files.Length == 0) continue;
                if (files.Length != 1 || File.GetAttributes(files[0]).HasFlag(FileAttributes.ReparsePoint)) return;
                using var reader = File.OpenText(files[0]);
                Read(reader, options.WorkingDirectory, run);
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // Diagnostics must not change the result of a run.
        }
    }

    internal static void Read(TextReader reader, string cwd, StepRun run)
    {
        static string? Field(JsonElement obj, string key) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value)
                && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        // Count characters as well as records. The CLI writes a variable number of
        // instructions and environment records between the header and the first turn.
        var remaining = 1024 * 1024;
        for (var i = 0; i < 64 && reader.ReadLine() is { } line; i++)
        {
            remaining -= line.Length;
            if (remaining < 0) return;
            if (i > 0 && !line.Contains("\"turn_context\"", StringComparison.Ordinal)) continue;
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            if (i > 0 && Field(root, "type") != "turn_context") continue;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("payload", out var data)) return;
            if (i == 0)
            {
                if (Field(root, "type") != "session_meta" || Field(data, "source") != "exec"
                    || Field(data, "id") != run.SessionId || Field(data, "cwd") != cwd) return;
                continue;
            }
            if (Field(data, "cwd") != cwd || Field(data, "model") is not { Length: > 0 and <= 128 } model
                || !BoardDefinition.ModelId(model) || BoardDefinition.IsAutomaticModel(model)) return;
            if (run.Models.Count == 0) run.Models.Add(model);
            if (run.Models is [var actual] && actual == model && run.ReportedEffort == null)
                AgentStream.RecordEffort(run, Field(data, "effort"));
            return;
        }
    }
}
