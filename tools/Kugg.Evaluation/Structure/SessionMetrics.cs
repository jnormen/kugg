using System.Text.Json;
using Kugg.Features.Agents;
using Kugg.Features.CardExecution;

namespace Kugg.Evaluation.Structure;

/// <summary>A line of the agent's event stream and when it arrived, in milliseconds from launch.</summary>
internal readonly record struct TimedLine(long Ms, string Line);

/// <summary>What an agent did, read from its Codex or Claude Code event stream. Shell reads and searches come from
/// <see cref="ShellCommands"/>, so they are approximate. Commands count every tool call. Input tokens exclude cache
/// reads. Cost is what the CLI reported.</summary>
internal sealed record SessionMetrics(int Commands, int Searches, string[] FilesRead, long? FirstEditMs,
    bool TokensReported, long InputTokens, long CachedInputTokens, long OutputTokens, decimal? CostUsd = null)
{
    private static readonly HashSet<string> ClaudeEdits = new(["Edit", "Write", "MultiEdit", "NotebookEdit"], StringComparer.Ordinal);

    public long PromptTokens => InputTokens + CachedInputTokens;

    public static SessionMetrics Read(IEnumerable<TimedLine> lines)
    {
        var usage = new StepRun { Step = "structure" };
        AgentStream? stream = null;
        var tally = new Tally();
        foreach (var (ms, line) in lines)
        {
            if (!line.StartsWith('{')) continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch (JsonException) { continue; }
            using (doc)
            {
                var e = doc.RootElement;
                var type = e.TryGetProperty("type", out var t) ? t.GetString() : null;
                stream ??= type is "system" or "assistant" or "user" or "result" ? new ClaudeStream() : new CodexStream();
                stream.Accept(line, usage);
                if (stream is ClaudeStream) ReadClaude(e, type, ms, tally);
                else ReadCodex(e, type, ms, tally);
            }
        }
        return new(tally.Commands, tally.Searches, [.. tally.Read], tally.FirstEdit, usage.TokensReported,
            usage.InputTokens + usage.CacheWriteTokens, usage.CacheReadTokens, usage.OutputTokens, usage.CostUsd);
    }

    private static void ReadCodex(JsonElement e, string? type, long ms, Tally tally)
    {
        if (type != "item.completed" || !e.TryGetProperty("item", out var item) || !item.TryGetProperty("type", out var kind)) return;
        if (kind.GetString() == "file_change") tally.FirstEdit ??= ms;
        if (kind.GetString() == "command_execution" && item.TryGetProperty("command", out var command))
            tally.Shell(command.GetString() ?? "");
    }

    private static void ReadClaude(JsonElement e, string? type, long ms, Tally tally)
    {
        if (type != "assistant" || !e.TryGetProperty("message", out var message) || !message.TryGetProperty("content", out var content)
            || content.ValueKind != JsonValueKind.Array) return;
        foreach (var block in content.EnumerateArray())
        {
            if (!block.TryGetProperty("type", out var kind) || kind.GetString() != "tool_use" || !block.TryGetProperty("name", out var n)) continue;
            var input = block.TryGetProperty("input", out var i) ? i : default;
            switch (n.GetString())
            {
                case "Bash":
                    tally.Shell(Text(input, "command") ?? "");
                    break;
                case "Read":
                    tally.Commands++;
                    if (Text(input, "file_path") is { } path) tally.Read.Add(Relative(path));
                    break;
                case "Grep" or "Glob":
                    tally.Commands++;
                    tally.Searches++;
                    break;
                case { } name when ClaudeEdits.Contains(name):
                    tally.Commands++;
                    tally.FirstEdit ??= ms;
                    break;
                default:
                    tally.Commands++;
                    break;
            }
        }
    }

    private static string? Text(JsonElement input, string name) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    /// <summary>Claude reads absolute paths. The checkout folder is temporary, so keep the part below it.</summary>
    internal static string Relative(string path)
    {
        var normal = path.Replace('\\', '/');
        var root = normal.IndexOf("/kugg-structure-", StringComparison.OrdinalIgnoreCase);
        if (root < 0) return normal;
        var below = normal.IndexOf('/', root + 1);
        return below < 0 ? normal : normal[(below + 1)..];
    }

    private sealed class Tally
    {
        public int Commands;
        public int Searches;
        public long? FirstEdit;
        public SortedSet<string> Read { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Shell(string command)
        {
            Commands++;
            foreach (var words in ShellCommands.Segments(command))
            {
                if (ShellCommands.IsSearch(words)) Searches++;
                Read.UnionWith(ShellCommands.ReadTargets(words));
            }
        }
    }
}
