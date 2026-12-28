using System.Globalization;
using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;

namespace Kugg.Features.Agents;

/// <summary>
/// Reads an AI CLI's machine-readable output, one JSON line at a time, into a <see cref="StepRun"/>:
/// what the agent is doing right now, the models it used, its tokens and — only where the CLI
/// reports it — its cost. Each CLI has its own format, so each has its own reader; they all fill
/// the same <see cref="StepRun"/>. Lines that aren't JSON, and events a reader doesn't know, are
/// skipped: a new CLI version may add events, and must not break a running job.
/// Formats taken from real output of claude 2.1.332, codex-cli 0.169.0 and copilot 1.0.115.
/// </summary>
public abstract class AgentStream
{
    public const int RecentLines = 6;
    internal ContextTrace? Trace { get; set; }

    // Some CLIs can exit successfully after reporting an error in the final result.
    internal bool ResultFailed { get; private protected set; }

    private protected string? Reply { get; set; }
    internal string? FinalText => Terminal && !ResultFailed ? Reply : null;

    internal bool Terminal { get; private protected set; }

    internal static AgentStream? ForReplay(string? adapter) => adapter switch
    {
        "codex" or "claude" => For(adapter),
        "copilot" => new CopilotStream(""),
        _ => null
    };

    internal virtual bool DiagnosticLine(string line) => false;

    // No activity clock, callback, external usage file or process during replay.
    internal bool ReplayEvent(string line, StepRun run)
    {
        using var doc = Parse(line);
        if (doc == null || Str(doc.RootElement, "type") is not { } type) return false;
        if (type is "turn.started" or "item.started" or "assistant" or "tool.execution_start") Terminal = false;
        Read(doc.RootElement, run);
        return true;
    }

    private readonly RepeatDetector _repeats = new();

    /// <summary>How many times in a row the agent has made its latest call, or its latest pair of calls.</summary>
    public int Repeats => _repeats.Repeats;

    /// <summary>The agent called a tool or ran a command: what, and with exactly which input.</summary>
    protected void Called(string tool, string? input) => _repeats.Observe($"{tool}\n{input}");

    /// <summary>The reader for a CLI whose whole output is its stream. Copilot's needs its usage
    /// file too: see <see cref="CopilotStream"/>.</summary>
    public static AgentStream For(string tool) => tool switch
    {
        "claude" => new ClaudeStream(),
        "codex" => new CodexStream(),
        _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, "no stream reader for this CLI"),
    };

    /// <summary>Apply one output line to <paramref name="run"/>. Returns a readable line for the
    /// .log file, or null when the event isn't worth a line.</summary>
    public string? Accept(string line, StepRun run)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed[0] != '{')
            return line;
        using var document = Parse(trimmed);
        if (document is null)
            return line;
        var root = document.RootElement;

        // A heartbeat only says the CLI itself is alive. Counting it as activity would hide a hung
        // command from the dashboard's stall warning and from the orchestrator's watchdog.
        if (!IsHeartbeat(root))
            run.LastEventAt = DateTimeOffset.Now;
        var readable = Read(root, run);
        if (readable is not null)
        {
            if (run.LastEventAt is { } at && at >= run.Started)
                run.FirstActivityMs ??= (long)(at - run.Started).TotalMilliseconds;
            Remember(run, readable);
        }
        return readable;
    }

    /// <summary>True for an event a CLI sends on a timer while a command runs.</summary>
    protected virtual bool IsHeartbeat(JsonElement element) => false;

    /// <summary>Called once the process has exited: a last chance to read what only exists then
    /// (Copilot writes its usage to a file).</summary>
    public virtual void Finish(StepRun run) { }

    protected abstract string? Read(JsonElement element, StepRun run);

    // Optional assistant status only. A tool result or a phase never chooses a route.
    protected static string Message(StepRun run, string? text)
    {
        const string prefix = "Phase: ";
        if (text != null && text.StartsWith(prefix, StringComparison.Ordinal) && text.Length <= prefix.Length + 80 &&
            !text.Any(char.IsControl) && text[prefix.Length..].Trim() is { Length: > 0 } phase &&
            run.Phases.LastOrDefault() != phase)
        {
            while (run.PhaseStartedMs.Count < run.Phases.Count) run.PhaseStartedMs.Add(null);
            if (run.Phases.Count == 20)
            {
                run.Phases.RemoveAt(0);
                run.PhaseStartedMs.RemoveAt(0);
            }
            run.Phases.Add(phase);
            run.PhaseStartedMs.Add(run.LastEventAt is { } time && time >= run.Started
                ? (long)(time - run.Started).TotalMilliseconds : null);
        }
        return $"💬 {Short(text)}";
    }

    protected static void Remember(StepRun run, string line)
    {
        run.Recent.Add(line);
        if (run.Recent.Count > RecentLines)
            run.Recent.RemoveRange(0, run.Recent.Count - RecentLines);
    }

    // Only provider metadata may confirm the effort. Never infer it from token counts or a requested flag.
    internal static void RecordEffort(StepRun run, string? effort)
    {
        if (effort is "none" or "minimal" or "low" or "medium" or "high" or "xhigh" or "max" or "ultra" or "persistent")
            run.ReportedEffort = effort;
    }

    protected static void AddModel(StepRun run, string? model)
    {
        if (!string.IsNullOrWhiteSpace(model) && !BoardDefinition.IsAutomaticModel(model) && !run.Models.Contains(model))
            run.Models.Add(model);
    }

    /// <summary>"Bash: dotnet test" — the tool and the most telling bit of its input, kept short.</summary>
    protected string ToolLine(StepRun run, string name, JsonElement input, string? id = null)
    {
        Called(name, input.ValueKind == JsonValueKind.Undefined ? null : input.GetRawText());
        Trace?.Observe(run, name, FileArgument(input), id, Str(input, "command"));
        Signal(run, name, FileArgument(input));
        string? detail = null;
        foreach (var key in new[] { "description", "command", "file_path", "path", "pattern", "url", "query", "prompt" })
            if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
            {
                detail = value.GetString();
                break;
            }
        return detail is null ? $"▶ {name}" : $"▶ {name}: {Short(detail)}";
    }

    protected static string? FileArgument(JsonElement input) =>
        Str(input, "file_path") ?? Str(input, "filePath") ?? Str(input, "path");

    // Keep only tool and explicit path, with a per-attempt sequence for overlapping dashboard polls.
    protected static void Signal(StepRun run, string name, string? path = null)
    {
        var boardFile = false;
        if (path != null && run.DefinitionRoot is { } folder)
        {
            var prefix = folder.Replace('\\', '/').TrimEnd('/') + "/";
            var normalized = path.Replace('\\', '/');
            if (normalized.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                path = normalized[prefix.Length..];
                boardFile = true;
            }
        }
        run.Signals.Add(new((run.Signals.LastOrDefault()?.Sequence ?? 0) + 1,
            run.LastEventAt ?? DateTimeOffset.Now, Short(name), string.IsNullOrWhiteSpace(path) ? null : TextPreview.Prefix(path, 1024), boardFile));
        if (run.Signals.Count > 64) run.Signals.RemoveAt(0);
    }

    protected static string Short(string? text, int max = 110)
    {
        var flat = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= max ? flat : TextPreview.Prefix(flat, max - 1) + "…";
    }

    protected static string? Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    protected static long? TextLength(JsonElement content)
    {
        if (content.ValueKind == JsonValueKind.String) return content.GetString()?.Length;
        if (content.ValueKind != JsonValueKind.Array) return null;
        long count = 0;
        foreach (var block in content.EnumerateArray())
        {
            if (Str(block, "text") is not { } text) return null;
            count += text.Length;
        }
        return count;
    }

    protected static long Num(JsonElement element, string name) => Whole(element, name) ?? 0;

    // An explicit zero is a measurement. A missing counter cannot establish a total.
    protected static bool HasTokenCounts(JsonElement usage, string input, string output) =>
        Whole(usage, input) >= 0 && Whole(usage, output) >= 0;

    /// <summary>A number as a whole one, or null when the property is missing or not a number. A
    /// fraction is cut, not refused: a CLI may report milliseconds as <c>983.5</c>.</summary>
    protected static long? Whole(JsonElement element, string name)
    {
        var value = Obj(element, name);
        if (value.ValueKind != JsonValueKind.Number)
            return null;
        if (value.TryGetInt64(out var whole))
            return whole;
        return value.TryGetDouble(out var real) && double.IsFinite(real) ? (long)real : null;
    }

    protected static decimal? Amount(JsonElement element, string name)
    {
        var value = Obj(element, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var amount) ? amount : null;
    }

    private static JsonDocument? Parse(string json)
    {
        try { return JsonDocument.Parse(json); }
        catch (JsonException) { return null; }
    }

    protected static JsonElement Obj(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;
}

/// <summary>
/// <c>claude -p --output-format stream-json --verbose</c>. Every content block of a message arrives
/// as its own <c>assistant</c> event carrying the message's full usage, so usage is counted once per
/// message id. The closing <c>result</c> event is the truth: exact cost and per-model totals replace
/// the running sums. A session that waited for a background command ends its turn more than once
/// and sends a <c>result</c> each time: cost and tokens in it cover the whole session, turns and
/// duration only the part since the previous one, so those two are added up.
/// </summary>
public sealed class ClaudeStream : AgentStream
{
    private readonly Dictionary<string, JsonElement> _usageByMessage = [];
    private int _turns;
    private long _durationMs;

    /// <summary>Claude sends a <c>tool_progress</c> event every 30 seconds while a tool runs.</summary>
    protected override bool IsHeartbeat(JsonElement element) => Str(element, "type") == "tool_progress";

    protected override string? Read(JsonElement element, StepRun run)
    {
        switch (Str(element, "type"))
        {
            case "system" when Str(element, "subtype") == "init":
                run.SessionId = Str(element, "session_id") ?? run.SessionId;
                AddModel(run, Str(element, "model"));
                RecordEffort(run, Str(element, "effort"));
                return null;

            case "system" when Str(element, "subtype") == "compact_boundary":
                run.Compactions = (run.Compactions ?? 0) + 1;
                return null;

            case "assistant":
                return ReadAssistant(element, run);

            case "user":
                CompleteTools(Obj(Obj(element, "message"), "content"), run);
                return null;

            case "result":
                Terminal = true;
                Reply = Str(element, "result");
                return ReadResult(element, run);

            default:
                return null;
        }
    }

    private void CompleteTools(JsonElement results, StepRun run)
    {
        if (Trace == null || results.ValueKind != JsonValueKind.Array) return;
        foreach (var result in results.EnumerateArray())
        {
            if (Str(result, "type") != "tool_result") continue;
            run.UnavailableTools ??= 0;
            if (Obj(result, "is_error").ValueKind == JsonValueKind.True &&
                Str(result, "content")?.StartsWith("<tool_use_error>Error: No such tool available:", StringComparison.Ordinal) == true)
                run.UnavailableTools = (run.UnavailableTools ?? 0) + 1;
            Trace.Complete(Str(result, "tool_use_id"), run.LastEventAt, Obj(result, "is_error").ValueKind == JsonValueKind.True, TextLength(Obj(result, "content")));
        }
    }

    /// <summary>An assistant message: the model, the tokens so far by message, and the last tool call or text.</summary>
    private string? ReadAssistant(JsonElement element, StepRun run)
    {
        var message = Obj(element, "message");
        AddModel(run, Str(message, "model"));
        if (Str(message, "id") is { } id)
        {
            if (message.TryGetProperty("usage", out var usage)) _usageByMessage[id] = usage.Clone();
            else _usageByMessage.TryAdd(id, default);
            run.TokensReported = _usageByMessage.Values.All(u => HasTokenCounts(u, "input_tokens", "output_tokens"));
            run.TokenDetails = new(_usageByMessage.Values.All(u => Whole(u, "cache_read_input_tokens") >= 0),
                _usageByMessage.Values.All(u => Whole(u, "cache_creation_input_tokens") >= 0), false);
            run.InputTokens = _usageByMessage.Values.Sum(u => Num(u, "input_tokens"));
            run.OutputTokens = _usageByMessage.Values.Sum(u => Num(u, "output_tokens"));
            run.CacheReadTokens = _usageByMessage.Values.Sum(u => Num(u, "cache_read_input_tokens"));
            run.CacheWriteTokens = _usageByMessage.Values.Sum(u => Num(u, "cache_creation_input_tokens"));
            if (Trace != null) Trace.ReportedTokens = run.TokensReported ? run.CountedTokens() : null;
            run.UsageSamples = _usageByMessage.Values.Count(u => HasTokenCounts(u, "input_tokens", "output_tokens"));
        }

        var content = Obj(message, "content");
        if (content.ValueKind != JsonValueKind.Array) return null;
        string? line = null;
        foreach (var block in content.EnumerateArray())
        {
            line = Str(block, "type") switch
            {
                "tool_use" => ToolLine(run, Str(block, "name") ?? "tool", Obj(block, "input"), Str(block, "id")),
                "text" when !string.IsNullOrWhiteSpace(Str(block, "text")) => Message(run, Str(block, "text")),
                _ => line,
            };
        }
        return line;
    }

    /// <summary>The run's result: session, cost, duration, turns and the tokens per model.</summary>
    private string? ReadResult(JsonElement element, StepRun run)
    {
        run.SessionId = Str(element, "session_id") ?? run.SessionId;
        run.CostUsd = Amount(element, "total_cost_usd") ?? run.CostUsd;
        if (Whole(element, "duration_ms") is { } duration)
        {
            run.DurationMs = _durationMs += duration;
            run.DurationSource = "reported";
        }
        if (Whole(element, "num_turns") is { } turns)
            run.Turns = _turns += (int)turns;

        if (Obj(element, "modelUsage") is { ValueKind: JsonValueKind.Object } models && models.EnumerateObject().Any())
        {
            run.Models = [.. models.EnumerateObject().Select(m => m.Name)];
            run.ModelUsage = [.. models.EnumerateObject().Select(m => new ModelUsage(m.Name,
                Whole(m.Value, "inputTokens"), Whole(m.Value, "outputTokens"), Whole(m.Value, "cacheReadInputTokens"),
                Whole(m.Value, "cacheCreationInputTokens"), Whole(m.Value, "thinkingTokens"),
                Whole(m.Value, "contextWindow"), Amount(m.Value, "costUSD")))];
            var windows = run.ModelUsage.Select(m => m.ContextWindow).Distinct().ToList();
            run.ContextWindow = windows.Count == 1 && windows[0] > 0 ? windows[0] : null;
            var all = models.EnumerateObject().Select(m => m.Value).ToList();
            run.TokensReported = all.All(u => HasTokenCounts(u, "inputTokens", "outputTokens"));
            run.InputTokens = all.Sum(m => Num(m, "inputTokens"));
            run.OutputTokens = all.Sum(m => Num(m, "outputTokens"));
            run.CacheReadTokens = all.Sum(m => Num(m, "cacheReadInputTokens"));
            run.CacheWriteTokens = all.Sum(m => Num(m, "cacheCreationInputTokens"));
            run.TokenDetails = new(all.All(m => Whole(m, "cacheReadInputTokens") >= 0),
                all.All(m => Whole(m, "cacheCreationInputTokens") >= 0), all.All(m => Whole(m, "thinkingTokens") >= 0));
            run.ThinkingTokens = all.Sum(m => Num(m, "thinkingTokens"));
        }

        ResultFailed = element.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True;
        return $"■ result: {Str(element, "subtype") ?? "done"}{(ResultFailed ? " (error)" : "")}, {run.Turns} turns, ${run.CostUsd?.ToString("0.####", CultureInfo.InvariantCulture)}";
    }
}

/// <summary>
/// <c>codex exec --json</c>: <c>item.*</c> events for messages, shell commands and file changes, and
/// <c>turn.completed</c> with token usage per turn. Model and effort may be available only in the session metadata.
/// <c>input_tokens</c> includes the cached part, so the uncached input is the difference.
/// </summary>
public sealed class CodexStream : AgentStream
{
    internal override bool DiagnosticLine(string line) => line == "Reading additional input from stdin...";

    private bool _sawItem;

    protected override string? Read(JsonElement element, StepRun run)
    {
        switch (Str(element, "type"))
        {
            case "turn.started":
                Terminal = false;
                Reply = null;
                AddModel(run, Str(element, "model"));
                RecordEffort(run, Str(element, "reasoning_effort"));
                return null;
            case "thread.started":
                run.SessionId = Str(element, "thread_id");
                run.CostNote = "codex reports no cost";
                return null;

            case "item.started" or "item.completed":
                // Codex closes an open plan after the last message. Only new work makes that message outdated.
                if (Str(Obj(element, "item"), "type") is not ("todo_list" or "reasoning" or "error")) Reply = null;
                _sawItem = true;
                return ReadItem(element, run);

            case "turn.failed":
                Reply = null;
                Terminal = true;
                if (Str(Obj(element, "error"), "message") is { Length: <= 2048 } message)
                    run.ModelRejected = StepDiagnostics.NamesMissingModel(message);
                // Only a failed routing lookup establishes that no request reached the model.
                // A reconnect notice or a warning from an optional MCP server is not terminal.
                var error = Str(Obj(element, "error"), "message") switch
                {
                    "workspace routing discovery failed" => "workspace routing discovery failed",
                    string text when text.StartsWith("stream disconnected before completion", StringComparison.OrdinalIgnoreCase) => "stream disconnected before completion",
                    string text when text.StartsWith("Connection failed: error sending request", StringComparison.OrdinalIgnoreCase) => "request could not be sent",
                    _ => null,
                };
                if (error != null)
                {
                    run.ConnectionFailed = true;
                    run.ConnectionFailure = error;
                    run.FailedBeforeWork = !_sawItem && error == "workspace routing discovery failed";
                    ResultFailed = true;
                    return $"Connection failed: {error}";
                }
                return null;

            case "turn.completed":
                Terminal = true;
                return ReadTurn(element, run);

            default:
                return null;
        }
    }

    /// <summary>An item that started or completed: a shell command, web search, MCP call or file change.</summary>
    private string? ReadItem(JsonElement element, StepRun run)
    {
        var item = Obj(element, "item");
        var id = Str(item, "id");
        var type = Str(item, "type");
        if (Str(element, "type") == "item.completed")
        {
            var failed = Str(item, "status") == "failed";
            Trace?.Complete(id, run.LastEventAt, failed || Num(item, "exit_code") != 0,
                TextLength(Obj(item, "aggregated_output")) ?? TextLength(Obj(Obj(item, "result"), "content")));
            return type switch
            {
                "agent_message" => Message(run, Reply = Str(item, "text")),
                "file_change" => $"✎ {Short(FileChanges(item, run, failed))}",
                _ => null
            };
        }

        switch (type)
        {
            case "command_execution":
                var command = Str(item, "command");
                Called("shell", command);
                Trace?.Observe(run, "shell", null, id, command);
                Signal(run, "shell");
                return $"▶ shell: {Short(command)}";
            case "web_search":
                var query = Str(item, "query");
                Called("web search", query);
                Trace?.Observe(run, "web search", null, id);
                Signal(run, "web search");
                return $"▶ web search: {Short(query)}";
            case "mcp_tool_call":
                var tool = Str(item, "tool");
                var name = $"mcp {Str(item, "server")}/{tool}";
                Called(name, item.TryGetProperty("arguments", out var arguments) ? arguments.GetRawText() : null);
                var path = FileArgument(arguments);
                Trace?.Observe(run, tool ?? "mcp", path, id, mcp: true);
                Signal(run, name, path);
                return $"▶ {name}";
            default:
                return null;
        }
    }

    private string FileChanges(JsonElement item, StepRun run, bool failed)
    {
        var paths = Obj(item, "changes") is { ValueKind: JsonValueKind.Array } changes
            ? changes.EnumerateArray().Select(c => Str(c, "path")).OfType<string>().ToArray() : [];
        Trace?.Patch(run.LastEventAt ?? DateTimeOffset.Now, paths, failed);
        foreach (var path in paths) Signal(run, "file change", path);
        return paths.Length == 0 ? "files changed" : string.Join(", ", paths.Select(Path.GetFileName));
    }

    /// <summary>A completed turn: its tokens add to the run's.</summary>
    private string? ReadTurn(JsonElement element, StepRun run)
    {
        var usage = Obj(element, "usage");
        var input = Num(usage, "input_tokens");
        var cached = Num(usage, "cached_input_tokens");
        run.TokensReported = (run.Turns == null || run.TokensReported) &&
            HasTokenCounts(usage, "input_tokens", "output_tokens");
        run.TokenDetails = new(run.TokenDetails?.CacheRead != false && Whole(usage, "cached_input_tokens") >= 0,
            run.TokenDetails?.CacheWrite != false && Whole(usage, "cache_write_input_tokens") >= 0,
            run.TokenDetails?.Reasoning != false && Whole(usage, "reasoning_output_tokens") >= 0);
        run.InputTokens += Math.Max(0, input - cached);
        run.CacheReadTokens += cached;
        run.CacheWriteTokens += Num(usage, "cache_write_input_tokens");
        run.OutputTokens += Num(usage, "output_tokens");
        run.ThinkingTokens += Num(usage, "reasoning_output_tokens");
        run.Turns = (run.Turns ?? 0) + 1;
        if (HasTokenCounts(usage, "input_tokens", "output_tokens")) run.UsageSamples = (run.UsageSamples ?? 0) + 1;
        if (Trace != null) Trace.ReportedTokens = run.TokensReported ? run.CountedTokens() : null;
        return null;
    }
}

/// <summary>
/// <c>copilot -p --output-format json</c>: session, model, message and tool events as they happen.
/// Tokens come only from the file written by <c>--usage-output-file</c> when the run ends. Copilot
/// reports cost in GitHub AI credits (<c>totalNanoAiu</c>, billionths of a credit); a CLI from
/// before AI credits reports premium requests instead, and those are shown as they are.
/// <c>inputTokens</c> there includes cache reads and writes, so the uncached input is the difference.
/// </summary>
public sealed class CopilotStream(string usageFile) : AgentStream
{
    private const decimal NanoPerCredit = 1_000_000_000m;

    protected override string? Read(JsonElement element, StepRun run)
    {
        var data = Obj(element, "data");
        switch (Str(element, "type"))
        {
            case "session.start":
                run.SessionId = Str(data, "sessionId");
                return null;
            case "result":
                Terminal = true;
                ResultFailed = Num(element, "exitCode") != 0;
                return null;
            case "assistant.turn_start":
                Terminal = false;
                Reply = null;
                return null;
            case "session.model_change":
                AddModel(run, Str(data, "newModel"));
                run.ReportedEffort = null;
                RecordEffort(run, Str(data, "reasoningEffort"));
                return null;
            case "assistant.message":
                Reply = Str(data, "content");
                AddModel(run, Str(data, "model"));
                RecordEffort(run, Str(data, "reasoningEffort"));
                return string.IsNullOrWhiteSpace(Str(data, "content")) ? null : Message(run, Str(data, "content"));
            case "tool.execution_start":
                Reply = null;
                return ToolLine(run, Str(data, "toolName") ?? "tool", Obj(data, "arguments"), Str(data, "toolCallId"));
            case "tool.execution_complete":
                Trace?.Complete(Str(data, "toolCallId"), run.LastEventAt, Obj(data, "success").ValueKind == JsonValueKind.False, TextLength(Obj(Obj(data, "result"), "content")));
                return null;
            case "assistant.turn_end":
                run.Turns = (run.Turns ?? 0) + 1;
                return null;
            default:
                return null;
        }
    }

    public override void Finish(StepRun run)
    {
        if (!File.Exists(usageFile))
        {
            run.CostNote ??= "copilot wrote no usage file";
            return;
        }
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(usageFile));
            var usage = document.RootElement;
            if (usage.ValueKind != JsonValueKind.Object)
            {
                run.CostNote = "copilot usage file unreadable";
                return;
            }
            if (usage.TryGetProperty("modelMetrics", out var models) && models.ValueKind == JsonValueKind.Object)
            {
                run.TokensReported = models.EnumerateObject().Any();
                var breakdown = new List<ModelUsage>();
                foreach (var model in models.EnumerateObject())
                {
                    AddModel(run, model.Name);
                    var modelUsage = Obj(model.Value, "usage");
                    run.TokensReported &= HasTokenCounts(modelUsage, "inputTokens", "outputTokens");
                    run.TokenDetails = new(run.TokenDetails?.CacheRead != false && Whole(modelUsage, "cacheReadTokens") >= 0,
                        run.TokenDetails?.CacheWrite != false && Whole(modelUsage, "cacheWriteTokens") >= 0,
                        run.TokenDetails?.Reasoning != false && Whole(modelUsage, "reasoningTokens") >= 0);
                    var cacheRead = Num(modelUsage, "cacheReadTokens");
                    var cacheWrite = Num(modelUsage, "cacheWriteTokens");
                    var uncached = Math.Max(0, Num(modelUsage, "inputTokens") - cacheRead - cacheWrite);
                    breakdown.Add(new(model.Name, Whole(modelUsage, "inputTokens") >= 0 ? uncached : null,
                        Whole(modelUsage, "outputTokens"), Whole(modelUsage, "cacheReadTokens"),
                        Whole(modelUsage, "cacheWriteTokens"), Whole(modelUsage, "reasoningTokens"), null, null));
                    run.InputTokens += uncached;
                    run.OutputTokens += Num(modelUsage, "outputTokens");
                    run.CacheReadTokens += cacheRead;
                    run.CacheWriteTokens += cacheWrite;
                    run.ThinkingTokens += Num(modelUsage, "reasoningTokens");
                }
                run.ModelUsage = [.. breakdown];
            }
            if (Whole(usage, "totalApiDurationMs") is { } duration)
            {
                run.DurationMs = duration;
                run.DurationSource = "reported API";
            }
            if (Amount(usage, "totalNanoAiu") is { } nanoCredits)
                run.Credits = nanoCredits / NanoPerCredit;
            else if (Amount(usage, "totalPremiumRequestCost") is { } requests)
                run.CostNote = FormattableString.Invariant($"{requests:0.##} premium request{(requests == 1 ? "" : "s")}");
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            run.CostNote = "copilot usage file unreadable";
        }
    }
}

internal static class LegacyBilling
{
    // Normalize older cards here too. The UI never needs the conversion rate or note format.
    internal static decimal? Usd(decimal? credits) => credits * 0.01m;
    internal static decimal? Requests(string? note)
    {
        if (note?.Split(' ') is [var count, "premium", "request" or "requests"] &&
            decimal.TryParse(count, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
            return value;
        return null;
    }
}
