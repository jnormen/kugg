using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Processes;

namespace Kugg.Features.Harnesses;

/// <summary>What one agent CLI on a runner offers: the models it lists, and whether its own login
/// works. Null means the CLI has no way to tell.</summary>
public sealed record HarnessReport(IReadOnlyList<string> Models, bool? SignedIn)
{
    // Older board pins and existing jobs may still use the CLI's short names.
    public IReadOnlyList<string> Aliases { get; init; } = [];
    internal IReadOnlyList<string> Accepted => Aliases is { Count: > 0 } ? [.. Models, .. Aliases] : Models;

    /// <summary>Automatic first, then every model one of the runners reports for <paramref name="cli"/>,
    /// in the order the first runner lists them.</summary>
    public static IReadOnlyList<string> Offered(string cli, IEnumerable<IReadOnlyDictionary<string, HarnessReport>> runners, bool includeAliases = false) =>
        [BoardDefinition.AutomaticModel, .. runners.SelectMany(r => r.TryGetValue(cli, out var report) ? (includeAliases ? report.Accepted : report.Models) : [])
            .Where(m => !BoardDefinition.IsAutomaticModel(m)).Distinct()];
}

/// <summary>Asks each agent CLI on this machine for its models and login, as the CLI itself reports
/// them. The background refresh keeps polling independent of slow CLIs.</summary>
public sealed partial class HarnessProbe(ProcessRunner processes, TimeProvider clock)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, HarnessReport Report)> answers = new();
    private readonly ConcurrentDictionary<string, Lazy<Task>> asking = new();

    // Send the first model lists promptly even if no work arrives during the initial long poll.
    internal static int PollSeconds(int requested, IEnumerable<string> clis, IReadOnlyDictionary<string, HarnessReport>? reports) =>
        reports != null && clis.Any(cli => AgentCli.Supported.Contains(cli) && !reports.ContainsKey(cli))
            ? Math.Min(requested, 1) : requested;

    /// <summary>The latest answers for <paramref name="clis"/>. Missing or old ones are asked for again.</summary>
    public IReadOnlyDictionary<string, HarnessReport> Reports(IEnumerable<string> clis)
    {
        var known = new Dictionary<string, HarnessReport>(StringComparer.Ordinal);
        foreach (var cli in clis.Where(AgentCli.Supported.Contains).Distinct())
        {
            if (answers.TryGetValue(cli, out var answer)) known[cli] = answer.Report;
            if (answer.Report == null || clock.GetUtcNow() - answer.At >= Fresh)
                _ = asking.GetOrAdd(cli, id => new Lazy<Task>(() => Task.Run(() => RefreshAsync(id)))).Value;
        }
        return known;
    }

    // A runner can receive work before the first background report. All agents on
    // this harness share the same probe. Cancelling one wait leaves the probe alive.
    internal async Task<IReadOnlyList<string>?> ModelsAsync(string cli, CancellationToken token)
    {
        if (Reports([cli]).TryGetValue(cli, out var report)) return report.Accepted;
        if (asking.TryGetValue(cli, out var pending)) await pending.Value.WaitAsync(token);
        return answers.TryGetValue(cli, out var answer) ? answer.Report.Accepted : null;
    }

    private async Task RefreshAsync(string cli)
    {
        try { answers[cli] = (clock.GetUtcNow(), await AskAsync(cli, CancellationToken.None)); }
        finally { asking.TryRemove(cli, out _); }
    }

    internal async Task<HarnessReport> AskAsync(string cli, CancellationToken token)
    {
        if (processes.Locate(cli) == null) return new([], false);
        if (cli == "claude")
        {
            var signedInToClaude = FromClaudeAuthStatus(await OutputAsync(cli, "auth status --json", token));
            return (await ClaudeCatalogAsync(token)) with { SignedIn = signedInToClaude };
        }
        var models = cli switch
        {
            "codex" => FromCodexCatalog(await OutputAsync(cli, "debug models", token) ?? ""),
            "copilot" => FromCopilotConfigHelp(await OutputAsync(cli, "help config", token) ?? ""),
            _ => [],
        };
        bool? signedIn = cli switch
        {
            "codex" => await OutputAsync(cli, "login status", token) != null,
            _ => null,
        };
        return new(models, signedIn);
    }

    // Ask only for the CLI's initialization metadata. Never send a user turn or load repository tools.
    private async Task<HarnessReport> ClaudeCatalogAsync(CancellationToken token)
    {
        const string args = "-p --input-format stream-json --output-format stream-json --verbose " +
            "--no-session-persistence --strict-mcp-config --tools \"\" --disable-slash-commands " +
            "--setting-sources user --settings \"{\\\"disableAllHooks\\\":true}\"";
        const string request = """{"type":"control_request","request_id":"catalog","request":{"subtype":"initialize"}}""";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(Limit);
        try
        {
            var result = await processes.CaptureAsync("claude", args, Path.GetTempPath(), timeout.Token,
                maxCharsPerStream: 1024 * 1024, unset: AgentCli.PrivateVariables(), inputLine: request);
            if (result.Succeeded) return FromClaudeCatalog(result.Output);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException) { }
        return new([], null);
    }

    internal static HarnessReport FromClaudeCatalog(string output)
    {
        using var lines = new StringReader(output);
        while (lines.ReadLine() is { } line)
        {
            if (!line.Contains("control_response", StringComparison.Ordinal)) continue;
            try
            {
                using var message = JsonDocument.Parse(line);
                var root = message.RootElement;
                if (Text(root, "type") != "control_response" || !root.TryGetProperty("response", out var envelope) ||
                    Text(envelope, "request_id") != "catalog" || Text(envelope, "subtype") != "success" ||
                    !envelope.TryGetProperty("response", out var data) || data.ValueKind != JsonValueKind.Object ||
                    !data.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) continue;

                List<string> ids = [], aliases = [];
                foreach (var model in models.EnumerateArray())
                {
                    if (Text(model, "value") is not { } value || value == "default" || !BoardDefinition.ModelId(value)) continue;
                    var id = Text(model, "resolvedModel") ?? value;
                    if (!BoardDefinition.ModelId(id)) continue;
                    ids.Add(id);
                    if (id != value) aliases.Add(value);
                }
                return new([.. ids.Distinct()], null) { Aliases = [.. aliases.Except(ids)] };
            }
            catch (JsonException) { }
        }
        return new([], null);

        static string? Text(JsonElement item, string key) =>
            item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var field) &&
            field.ValueKind == JsonValueKind.String ? field.GetString() : null;
    }

    /// <summary>What the CLI printed, or null when it failed, ran out of time or could not start.
    /// API keys are left out as they are for agent runs, so the answer is about the login a run uses.</summary>
    private async Task<string?> OutputAsync(string cli, string arguments, CancellationToken token)
    {
        var output = new StringBuilder();
        try
        {
            var exit = await processes.RunTimedAsync(cli, arguments, null, line => output.AppendLine(line), Limit, token,
                unset: AgentCli.ApiKeyVariables);
            return exit == 0 ? output.ToString() : null;
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException) { return null; }
    }

    /// <summary>The slugs <c>codex debug models</c> shows in its model picker.</summary>
    internal static IReadOnlyList<string> FromCodexCatalog(string output)
    {
        var start = output.IndexOf('{');
        if (start < 0) return [];
        try
        {
            using var catalog = JsonDocument.Parse(output[start..(output.LastIndexOf('}') + 1)]);
            if (!catalog.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) return [];
            return [.. models.EnumerateArray()
                .Where(m => m.TryGetProperty("visibility", out var v) && v.ValueEquals("list"))
                .Select(m => m.TryGetProperty("slug", out var slug) ? slug.GetString() ?? "" : "")
                .Where(BoardDefinition.ModelId).Distinct()];
        }
        catch (JsonException) { return []; }
    }

    /// <summary>The choices <c>copilot help config</c> lists under its <c>model</c> setting.</summary>
    internal static IReadOnlyList<string> FromCopilotConfigHelp(string output)
    {
        var lines = output.ReplaceLineEndings("\n").Split('\n');
        var at = Array.FindIndex(lines, line => line.TrimStart().StartsWith("`model`:", StringComparison.Ordinal));
        if (at < 0) return [];
        return [.. lines.Skip(at + 1).Select(line => Choice().Match(line)).TakeWhile(match => match.Success)
            .Select(match => match.Groups[1].Value).Where(BoardDefinition.ModelId).Distinct()];
    }

    /// <summary>Only <c>loggedIn</c> is read. The status also names the account, which stays on the runner.</summary>
    internal static bool FromClaudeAuthStatus(string? output)
    {
        var start = output?.IndexOf('{') ?? -1;
        if (output == null || start < 0) return false;
        try
        {
            using var status = JsonDocument.Parse(output[start..(output.LastIndexOf('}') + 1)]);
            return status.RootElement.TryGetProperty("loggedIn", out var loggedIn) && loggedIn.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    [GeneratedRegex("""^\s+- "([^"]+)"\s*$""")]
    private static partial Regex Choice();
}
