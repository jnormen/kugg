using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kugg.Cli.Features.LocalServer;
using Tomlyn;
using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace Kugg.Cli.Features.Mcp;

public static partial class KuggMcpSetup
{
    private const string NotConnected = "Not connected. Nothing to remove.";

    /// <summary>Remove only Kugg's own MCP entry and unedited <c>/factory</c> files from the named clients.</summary>
    internal static async Task<IReadOnlyList<SetupEntryResult>> DisconnectAsync(
        string home, IReadOnlyList<AgentClient> clients, CancellationToken ct,
        Func<string[], CancellationToken, Task<(int ExitCode, string Stderr)>>? claude = null)
    {
        var results = new List<SetupEntryResult>();
        if (clients.Contains(AgentClient.Claude)) results.Add(await DisconnectClaudeAsync(home, ct, claude));
        if (clients.Contains(AgentClient.Codex)) results.Add(DisconnectCodex(home));
        if (clients.Contains(AgentClient.Copilot)) results.Add(DisconnectCopilot(home));
        results.AddRange(FactoryLauncher.Remove(home, clients));
        return results;
    }

    private static async Task<SetupEntryResult> DisconnectClaudeAsync(string home, CancellationToken ct,
        Func<string[], CancellationToken, Task<(int ExitCode, string Stderr)>>? claude)
    {
        var name = AgentClient.Claude.Name;
        if (!CheckJsonHasKugg(ClaudeConfig(home))) return new(name, true, NotConnected);
        if (claude == null && !CliProbe.IsOnPath(ClaudeExecutable))
            return new(name, false, "claude not found on PATH. The registration is unchanged.");
        try
        {
            claude ??= (args, token) => RunCliAsync(ClaudeExecutable, args, token);
            var (code, stderr) = await claude(["mcp", "remove", "--scope", "user", ServerName], ct);
            return code == 0 ? new(name, true, "Removed the kugg MCP registration.")
                : new(name, false, string.IsNullOrWhiteSpace(stderr) ? $"exit {code}" : stderr.Trim());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(name, false, ex.Message);
        }
    }

    internal static SetupEntryResult DisconnectCopilot(string home)
    {
        var name = AgentClient.Copilot.Name;
        var path = CopilotConfig(home);
        try
        {
            if (!File.Exists(path)) return new(name, true, NotConnected);
            var root = JsonNode.Parse(File.ReadAllText(path), documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject;
            if (root?["mcpServers"] is not JsonObject servers || !servers.Remove(ServerName))
                return new(name, true, NotConnected);
            WriteConfig(path, root.ToJsonString(PrettyJson) + Environment.NewLine);
            return new(name, true, $"Removed kugg from {path}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(name, false, ex.Message);
        }
    }

    internal static SetupEntryResult DisconnectCodex(string home)
    {
        var name = AgentClient.Codex.Name;
        var path = CodexConfig(home);
        try
        {
            var existing = File.Exists(path) ? File.ReadAllText(path) : "";
            if (CodexEntry(existing) == null) return new(name, true, NotConnected);
            var updated = RemoveCodexTables(existing);
            if (CodexEntry(updated) != null)
                return new(name, false, $"Cannot safely remove mcp_servers.kugg. Remove it by hand in {path}.");
            WriteConfig(path, updated);
            return new(name, true, $"Removed kugg from {path}.");
        }
        catch (TomlException)
        {
            return new(name, false, $"Cannot safely edit mcp_servers.kugg. Check the TOML in {path}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(name, false, ex.Message);
        }
    }

    // Stop at the last setting instead of the next header, so a comment above that header survives.
    private static string RemoveCodexTables(string existing)
    {
        var document = SyntaxParser.Parse(existing);
        if (document.HasErrors) throw new IOException("Cannot safely edit config.toml.");
        var text = new StringBuilder(existing);
        foreach (var table in document.Tables.Where(IsKuggTable).Reverse())
        {
            var start = existing.LastIndexOf('\n', table.OpenBracket!.Span.Start.Offset) + 1;
            var last = table.Items.LastOrDefault()?.Value?.Span ?? table.CloseBracket!.Span;
            var lineEnd = existing.IndexOf('\n', last.End.Offset);
            text.Remove(start, (lineEnd < 0 ? existing.Length : lineEnd + 1) - start);
        }
        return text.ToString();
    }

    private static bool IsKuggTable(TableSyntaxBase table) =>
        KeyText(table.Name?.Key) == "mcp_servers" && table.Name?.DotKeys is { ChildrenCount: > 0 } parts
            && KeyText(parts.First().Key) == ServerName;
}
