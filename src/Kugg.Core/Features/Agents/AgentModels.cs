using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Processes;

namespace Kugg.Features.Agents;

/// <summary>The models each agent CLI on this machine offers, as the CLI itself lists them. A CLI
/// without a list command offers the names it documents. Answers are kept for a few minutes.</summary>
public sealed partial class AgentModels(ProcessRunner processes, TimeProvider clock)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<string> Models)> answers = new();

    public async Task<IReadOnlyList<string>> ListAsync(string cli, CancellationToken token)
    {
        if (answers.TryGetValue(cli, out var known) && clock.GetUtcNow() - known.At < Fresh) return known.Models;
        var models = await AskAsync(cli, token);
        answers[cli] = (clock.GetUtcNow(), models);
        return models;
    }

    private async Task<IReadOnlyList<string>> AskAsync(string cli, CancellationToken token)
    {
        Func<string, IReadOnlyList<string>>? parse = cli switch
        {
            "codex" => FromCodexCatalog,
            "copilot" => FromCopilotConfigHelp,
            _ => null,
        };
        if (parse == null) return AgentCli.KnownModels(cli);
        if (processes.Locate(cli) == null) return [];
        var output = new StringBuilder();
        try
        {
            var arguments = cli == "codex" ? "debug models" : "help config";
            var exit = await processes.RunTimedAsync(cli, arguments, null, line => output.AppendLine(line), Limit, token);
            return exit == 0 ? parse(output.ToString()) : [];
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException) { return []; }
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
                .Where(m => m.TryGetProperty("visibility", out var v) && v.ValueEquals("list") && m.TryGetProperty("slug", out _))
                .Select(m => m.GetProperty("slug").GetString() ?? "").Where(BoardDefinition.ModelId).Distinct()];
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

    [GeneratedRegex("""^\s+- "([^"]+)"\s*$""")]
    private static partial Regex Choice();
}
