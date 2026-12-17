using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kugg.Cli.Server;

namespace Kugg.Cli.Mcp;

public sealed record SetupEntryResult(string Target, bool Ok, string Detail);

public sealed record SetupReport(
    IReadOnlyList<SetupEntryResult> Skills,
    IReadOnlyList<SetupEntryResult> McpClients);

/// <summary>
/// Installs Kugg's user-global <c>/factory</c> chat skill and registers the <c>kugg mcp</c>
/// stdio bridge (or explicit HTTP URL) in Claude Code, GitHub Copilot CLI and Codex CLI.
/// </summary>
public static partial class KuggMcpSetup
{
    public const string ServerName = "kugg";
    private static readonly TimeSpan RegistrationTimeout = TimeSpan.FromSeconds(15);
    private const string ClaudeExecutable = "claude";

    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };

    public static async Task<SetupReport> InstallAsync(
        string? explicitHttpUrl = null,
        string? homeOverride = null,
        CancellationToken ct = default,
        bool preserveEdits = false)
    {
        var home = homeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var skills = FactoryLauncher.Apply(home, preserveEdits ? LauncherMode.FirstRun : LauncherMode.Install);
        return new SetupReport(skills, await RegisterClientsAsync(home, explicitHttpUrl, ct));
    }

    internal static async Task<IReadOnlyList<SetupEntryResult>> RegisterClientsAsync(
        string home, string? explicitHttpUrl, CancellationToken ct) =>
    [
        await RegisterClaudeAsync(explicitHttpUrl, ct),
        RegisterCopilot(home, explicitHttpUrl),
        RegisterCodex(home, explicitHttpUrl),
    ];

    private static string CopilotConfig(string home) => Path.Combine(home, ".copilot", "mcp-config.json");
    private static string CodexConfig(string home) => Path.Combine(home, ".codex", "config.toml");
    private static bool HasCodexServer(string path) => File.Exists(path) && CodexSectionRegex().IsMatch(File.ReadAllText(path));

    public static bool IsSetupNeeded(string? homeOverride = null)
    {
        var home = homeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var hasSkills = FactoryLauncher.InstalledForAll(home);
        var copilotPath = CopilotConfig(home);
        var codexPath = CodexConfig(home);
        var hasCopilot = CheckJsonHasKugg(copilotPath);
        var hasCodex = HasCodexServer(codexPath);
        return !(hasSkills && hasCopilot && hasCodex);
    }

    public static IReadOnlyList<SetupEntryResult> CheckStatus(string? homeOverride = null)
    {
        var home = homeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var results = new List<SetupEntryResult>();

        var skills = FactoryLauncher.Apply(home, LauncherMode.Check);
        var skillCount = skills.Count(s => s.Ok);
        results.AddRange(skills.Where(s => !s.Ok));
        results.Add(new SetupEntryResult(
            "/factory skill",
            skillCount > 0 && skillCount == skills.Count,
            skills.Count > 0 ? $"{skillCount} of {skills.Count} installed copies up to date" : "not installed — run 'kugg init'"));

        var copilotPath = CopilotConfig(home);
        var copilotOk = CheckJsonHasKugg(copilotPath);
        results.Add(new SetupEntryResult(
            "Copilot CLI MCP",
            copilotOk,
            copilotOk ? copilotPath : "not configured — run 'kugg init'"));

        var codexPath = CodexConfig(home);
        var codexOk = HasCodexServer(codexPath);
        results.Add(new SetupEntryResult(
            "Codex CLI MCP",
            codexOk,
            codexOk ? codexPath : "not configured — run 'kugg init'"));

        var claudeOnPath = CliProbe.IsOnPath(ClaudeExecutable);
        results.Add(new SetupEntryResult(
            "Claude Code CLI",
            claudeOnPath,
            claudeOnPath ? "on PATH (run 'claude mcp list' to verify)" : "claude not on PATH"));

        return results;
    }

    internal static SetupEntryResult RegisterCopilot(string home, string? explicitHttpUrl)
    {
        var path = CopilotConfig(home);
        try
        {
            EnsureParentDirectory(path);
            var root = File.Exists(path)
                ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new JsonException("Expected a JSON object in " + path)
                : new JsonObject();

            if (root["mcpServers"] is not (null or JsonObject))
                throw new JsonException("Expected an mcpServers object in " + path);
            var servers = root["mcpServers"]?.AsObject() ?? new JsonObject();
            root["mcpServers"] = servers;

            servers[ServerName] = string.IsNullOrWhiteSpace(explicitHttpUrl)
                ? new JsonObject
                {
                    ["type"] = "local",
                    ["command"] = "kugg",
                    ["args"] = new JsonArray("mcp"),
                    ["tools"] = new JsonArray("*"),
                }
                : new JsonObject
                {
                    ["type"] = "http",
                    ["url"] = BuildMcpUrl(explicitHttpUrl),
                    ["tools"] = new JsonArray("*"),
                };

            File.WriteAllText(path, root.ToJsonString(PrettyJson) + Environment.NewLine, new UTF8Encoding(false));
            var mode = string.IsNullOrWhiteSpace(explicitHttpUrl) ? "stdio (kugg mcp)" : BuildMcpUrl(explicitHttpUrl);
            return new SetupEntryResult("Copilot CLI", true, $"{path} → {mode}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new SetupEntryResult("Copilot CLI", false, ex.Message);
        }
    }

    internal static SetupEntryResult RegisterCodex(string home, string? explicitHttpUrl)
    {
        var path = CodexConfig(home);
        try
        {
            EnsureParentDirectory(path);
            var existing = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
            var section = string.IsNullOrWhiteSpace(explicitHttpUrl)
                ? $"[mcp_servers.{ServerName}]\ncommand = \"kugg\"\nargs = [\"mcp\"]\n"
                : $"[mcp_servers.{ServerName}]\nurl = \"{EscapeTomlString(BuildMcpUrl(explicitHttpUrl))}\"\n";

            var updated = UpsertCodexSection(existing, section);
            File.WriteAllText(path, updated, new UTF8Encoding(false));
            var mode = string.IsNullOrWhiteSpace(explicitHttpUrl) ? "stdio (kugg mcp)" : BuildMcpUrl(explicitHttpUrl);
            return new SetupEntryResult("Codex CLI", true, $"{path} → {mode}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SetupEntryResult("Codex CLI", false, ex.Message);
        }
    }

    private static string UpsertCodexSection(string existing, string section)
    {
        if (CodexSectionRegex().IsMatch(existing))
            return CodexSectionRegex().Replace(existing, m => m.Index + m.Length < existing.Length ? section + "\n" : section, 1);
        if (string.IsNullOrWhiteSpace(existing))
            return section;
        return existing.TrimEnd() + "\n\n" + section;
    }

    private static async Task<SetupEntryResult> RegisterClaudeAsync(string? explicitHttpUrl, CancellationToken ct)
    {
        if (!CliProbe.IsOnPath(ClaudeExecutable))
            return new SetupEntryResult("Claude Code", false, "claude not found on PATH (skipped)");

        try
        {
            await RunCliAsync(ClaudeExecutable, ["mcp", "remove", "--scope", "user", ServerName], ct);
            string[] addArgs = string.IsNullOrWhiteSpace(explicitHttpUrl)
                ? ["mcp", "add", "--transport", "stdio", "--scope", "user", ServerName, "--", "kugg", "mcp"]
                : ["mcp", "add", "--transport", "http", "--scope", "user", ServerName, BuildMcpUrl(explicitHttpUrl)];

            var (code, stderr) = await RunCliAsync(ClaudeExecutable, addArgs, ct);
            if (code != 0)
                return new SetupEntryResult("Claude Code", false, string.IsNullOrWhiteSpace(stderr) ? $"exit {code}" : stderr.Trim());

            var mode = string.IsNullOrWhiteSpace(explicitHttpUrl) ? "stdio (kugg mcp)" : BuildMcpUrl(explicitHttpUrl);
            return new SetupEntryResult("Claude Code", true, $"user scope → {mode}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SetupEntryResult("Claude Code", false, ex.Message);
        }
    }

    private static string BuildMcpUrl(string url) => url.TrimEnd('/') + "/mcp";

    private static string EscapeTomlString(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\r", "", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);

    private static void EnsureParentDirectory(string filePath)
    {
        if (Path.GetDirectoryName(filePath) is { Length: > 0 } dir)
            Directory.CreateDirectory(dir);
    }

    private static bool CheckJsonHasKugg(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            return (root?["mcpServers"] as JsonObject)?[ServerName] is not null;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return false;
        }
    }

    private static async Task<(int ExitCode, string Stderr)> RunCliAsync(string file, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = file,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {file}");
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        _ = proc.StandardOutput.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RegistrationTimeout);
        await proc.WaitForExitAsync(timeout.Token);
        return (proc.ExitCode, await stderrTask);
    }

    /// <summary>The <c>[mcp_servers.kugg]</c> table: its header line and every line up to the next header.
    /// Codex rewrites its config with nested tables indented, so the header may have spaces in front.</summary>
    [GeneratedRegex("""^[ \t]*\[[ \t]*mcp_servers[ \t]*\.[ \t]*"?kugg"?[ \t]*\][^\n]*\n?(?:(?![ \t]*\[)[^\n]*\n?)*""", RegexOptions.Multiline)]
    private static partial Regex CodexSectionRegex();
}
