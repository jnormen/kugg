using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kugg.Boards;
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
    private const string ClaudeExecutable = "claude";

    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };

    public static async Task<SetupReport> InstallAsync(
        string? explicitHttpUrl = null,
        string? homeOverride = null,
        CancellationToken ct = default)
    {
        var home = homeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var skills = InstallFactorySkill(home);
        var mcp = new List<SetupEntryResult>
        {
            await RegisterClaudeAsync(explicitHttpUrl, ct),
            RegisterCopilot(home, explicitHttpUrl),
            RegisterCodex(home, explicitHttpUrl),
        };
        return new SetupReport(skills, mcp);
    }

    public static bool IsSetupNeeded(string? homeOverride = null)
    {
        var home = homeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var hasSkills = SkillTargets(home).All(t => File.Exists(Path.Combine(t.Dir, "SKILL.md")));
        var copilotPath = Path.Combine(home, ".copilot", "mcp-config.json");
        var codexPath = Path.Combine(home, ".codex", "config.toml");
        var hasCopilot = CheckJsonHasKugg(copilotPath);
        var hasCodex = File.Exists(codexPath) && CodexSectionRegex().IsMatch(File.ReadAllText(codexPath));
        return !(hasSkills && hasCopilot && hasCodex);
    }

    public static IReadOnlyList<SetupEntryResult> CheckStatus(string? homeOverride = null)
    {
        var home = homeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var results = new List<SetupEntryResult>();

        var skillCount = SkillTargets(home).Count(t => File.Exists(Path.Combine(t.Dir, "SKILL.md")));
        results.Add(new SetupEntryResult(
            "/factory skill",
            skillCount > 0,
            skillCount > 0 ? $"installed in {skillCount} user skill folder(s)" : "not installed — run 'kugg init'"));

        var copilotPath = Path.Combine(home, ".copilot", "mcp-config.json");
        var copilotOk = CheckJsonHasKugg(copilotPath);
        results.Add(new SetupEntryResult(
            "Copilot CLI MCP",
            copilotOk,
            copilotOk ? copilotPath : "not configured — run 'kugg init'"));

        var codexPath = Path.Combine(home, ".codex", "config.toml");
        var codexOk = File.Exists(codexPath) && CodexSectionRegex().IsMatch(File.ReadAllText(codexPath));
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

    internal static IReadOnlyList<SetupEntryResult> InstallFactorySkill(string home)
    {
        var files = KuggSkills.FilesFor("factory");
        var results = new List<SetupEntryResult>();

        foreach (var (name, targetDir) in SkillTargets(home))
        {
            results.Add(WriteSkillFiles(name, targetDir, files));
        }
        return results;
    }

    private static SetupEntryResult WriteSkillFiles(string name, string targetDir, IReadOnlyList<PackagedSkillFile> files)
    {
        try
        {
            Directory.CreateDirectory(targetDir);
            foreach (var file in files)
            {
                var trimmed = file.RelativePath.StartsWith("factory/", StringComparison.OrdinalIgnoreCase)
                    ? file.RelativePath["factory/".Length..]
                    : file.RelativePath;
                var dest = Path.Combine(targetDir, trimmed.Replace('/', Path.DirectorySeparatorChar));
                EnsureParentDirectory(dest);
                File.WriteAllBytes(dest, file.Content);
            }
            return new SetupEntryResult(name, true, targetDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SetupEntryResult(name, false, ex.Message);
        }
    }

    private static (string Name, string Dir)[] SkillTargets(string home) =>
    [
        ("Claude skill", Path.Combine(home, ".claude", "skills", "factory")),
        ("Copilot skill", Path.Combine(home, ".copilot", "skills", "factory")),
        ("Codex skill", Path.Combine(home, ".codex", "skills", "factory")),
        ("Agents skill", Path.Combine(home, ".agents", "skills", "factory")),
    ];

    internal static SetupEntryResult RegisterCopilot(string home, string? explicitHttpUrl)
    {
        var path = Path.Combine(home, ".copilot", "mcp-config.json");
        try
        {
            EnsureParentDirectory(path);
            var root = File.Exists(path)
                ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject()
                : new JsonObject();

            var servers = root["mcpServers"] as JsonObject ?? new JsonObject();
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
        var path = Path.Combine(home, ".codex", "config.toml");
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
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        await proc.WaitForExitAsync(timeout.Token);
        return (proc.ExitCode, await stderrTask);
    }

    /// <summary>The <c>[mcp_servers.kugg]</c> table: its header line and every line up to the next header.
    /// Codex rewrites its config with nested tables indented, so the header may have spaces in front.</summary>
    [GeneratedRegex("""^[ \t]*\[[ \t]*mcp_servers[ \t]*\.[ \t]*"?kugg"?[ \t]*\][^\n]*\n?(?:(?![ \t]*\[)[^\n]*\n?)*""", RegexOptions.Multiline)]
    private static partial Regex CodexSectionRegex();
}
