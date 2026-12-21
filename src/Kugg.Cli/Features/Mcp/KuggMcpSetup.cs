using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kugg.Cli.Features.LocalServer;
using Kugg.Features.Actions;
using Kugg.Infrastructure.Home;
using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace Kugg.Cli.Features.Mcp;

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
        return new SetupReport(skills, await RegisterClientsAsync(home, explicitHttpUrl, ct, preserveEdits));
    }

    internal static async Task<IReadOnlyList<SetupEntryResult>> RegisterClientsAsync(
        string home, string? explicitHttpUrl, CancellationToken ct, bool preserveEdits = false,
        Func<string[], CancellationToken, Task<(int ExitCode, string Stderr)>>? claude = null) =>
    [
        await RegisterClaudeAsync(explicitHttpUrl, ct, preserveEdits, claude),
        RegisterCopilot(home, explicitHttpUrl, preserveEdits),
        RegisterCodex(home, explicitHttpUrl, preserveEdits),
    ];

    private static string CopilotConfig(string home) => Path.Combine(home, ".copilot", "mcp-config.json");
    private static string CodexConfig(string home) => Path.Combine(home, ".codex", "config.toml");
    private static bool HasCodexServer(string path)
    {
        try { return File.Exists(path) && CodexEntry(File.ReadAllText(path)) != null; }
        catch (Exception ex) when (ex is TomlException or IOException or UnauthorizedAccessException) { return false; }
    }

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

    internal static SetupEntryResult RegisterCopilot(string home, string? explicitHttpUrl, bool preserveEdits = false)
    {
        var path = CopilotConfig(home);
        try
        {
            EnsureParentDirectory(path);
            var root = File.Exists(path)
                ? JsonNode.Parse(File.ReadAllText(path), documentOptions: new() { AllowDuplicateProperties = false })
                    as JsonObject ?? throw new JsonException("Expected a JSON object in " + path)
                : new JsonObject();

            if (root["mcpServers"] is not (null or JsonObject))
                throw new JsonException("Expected an mcpServers object in " + path);
            var servers = root["mcpServers"]?.AsObject() ?? new JsonObject();
            root["mcpServers"] = servers;

            if (servers[ServerName] is not (null or JsonObject))
                throw new JsonException("Expected a kugg object in " + path);
            if (preserveEdits && servers[ServerName] != null)
                return new("Copilot CLI", true, $"Kept existing registration in {path}.");
            var entry = servers[ServerName]?.AsObject() ?? new JsonObject();
            var url = string.IsNullOrWhiteSpace(explicitHttpUrl) ? null : BuildMcpUrl(explicitHttpUrl);
            if (!SameCopilotTarget(entry, url) && HasServerSettings(entry))
                return UnsafeChange("Copilot CLI", path, "mcpServers.kugg");
            servers[ServerName] = entry;
            if (!entry.ContainsKey("tools")) entry["tools"] = new JsonArray("*");
            if (url == null)
            {
                entry.Remove("url");
                entry["type"] = "local";
                entry["command"] = "kugg";
                entry["args"] = new JsonArray("mcp");
            }
            else
            {
                entry.Remove("command");
                entry.Remove("args");
                entry["type"] = "http";
                entry["url"] = url;
            }
            WriteConfig(path, root.ToJsonString(PrettyJson) + Environment.NewLine);
            var mode = url ?? "stdio (kugg mcp)";
            return new SetupEntryResult("Copilot CLI", true, $"{path} → {mode}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new SetupEntryResult("Copilot CLI", false, ex.Message);
        }
    }

    private static bool SameCopilotTarget(JsonObject entry, string? url) => url != null
        ? JsonNode.DeepEquals(entry["url"], url) && JsonNode.DeepEquals(entry["type"], "http")
            && !entry.ContainsKey("command") && !entry.ContainsKey("args")
        : !entry.ContainsKey("url") && JsonNode.DeepEquals(entry["type"], "local") && JsonNode.DeepEquals(entry["command"], "kugg")
            && JsonNode.DeepEquals(entry["args"], new JsonArray("mcp"));

    // Both clients support connection settings in nested objects. Inspect keys, never
    // values: an enabled tool may itself be named "get_token". Keep client preferences.
    private static bool HasServerSettings(object? value) => value switch
    {
        JsonObject obj => obj.Any(pair => ServerKey(pair.Key) || HasServerSettings(pair.Value)),
        TomlTable table => table.Any(pair => ServerKey(pair.Key) || HasServerSettings(pair.Value)),
        JsonArray array => array.Any(HasServerSettings),
        TomlArray array => array.Any(HasServerSettings),
        TomlTableArray array => array.Any(HasServerSettings),
        _ => false
    };

    private static bool ServerKey(string key)
    {
        var name = string.Concat(key.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
        return name is "cwd" or "resource" or "scope" or "scopes" or "user" or "username" or "clientid"
            || name.StartsWith("env", StringComparison.Ordinal) || CredentialKeyRegex().IsMatch(name);
    }

    [GeneratedRegex("auth|header|token|bearer|apikey|privatekey|secret|credential|password|passwd|cookie|certificate|tls|issuer")]
    private static partial Regex CredentialKeyRegex();

    private static SetupEntryResult UnsafeChange(string client, string path, string entry) =>
        new(client, false, $"Review {entry} in {path} before switching targets. Remove credentials and other server-specific settings first.");

    internal static SetupEntryResult RegisterCodex(string home, string? explicitHttpUrl, bool preserveEdits = false)
    {
        var path = CodexConfig(home);
        try
        {
            EnsureParentDirectory(path);
            var existing = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
            var url = string.IsNullOrWhiteSpace(explicitHttpUrl) ? null : BuildMcpUrl(explicitHttpUrl);
            var entry = CodexEntry(existing);
            if (preserveEdits && entry != null)
                return new("Codex CLI", true, $"Kept existing registration in {path}.");
            var mode = url ?? "stdio (kugg mcp)";
            if (entry != null && SameCodexTarget(entry, url))
                return new SetupEntryResult("Codex CLI", true, $"{path} → {mode}");
            if (HasServerSettings(entry))
                return UnsafeChange("Codex CLI", path, "mcp_servers.kugg");
            var transport = url == null ? "command = \"kugg\"\nargs = [\"mcp\"]\n"
                : $"url = \"{EscapeTomlString(url)}\"\n";
            var updated = UpsertCodexSection(existing, transport);
            if (CodexEntry(updated) is not { } result || !SameCodexTarget(result, url))
                return UnsafeChange("Codex CLI", path, "mcp_servers.kugg");
            WriteConfig(path, updated);
            return new SetupEntryResult("Codex CLI", true, $"{path} → {mode}");
        }
        catch (TomlException)
        {
            return new SetupEntryResult("Codex CLI", false, $"Cannot safely edit mcp_servers.kugg. Check the TOML in {path}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SetupEntryResult("Codex CLI", false, ex.Message);
        }
    }

    // Read the complete table, including dotted keys and child tables elsewhere in
    // the file. Keep the text edit narrow so comments and unrelated tables survive.
    private static TomlTable? CodexEntry(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        var root = TomlSerializer.Deserialize<TomlTable>(content);
        if (root == null || !root.TryGetValue("mcp_servers", out var value)) return null;
        if (value is not TomlTable servers) throw new IOException("Expected an mcp_servers table in config.toml.");
        if (!servers.TryGetValue(ServerName, out var entry)) return null;
        return entry as TomlTable ?? throw new IOException("Expected an mcp_servers.kugg table in config.toml.");
    }

    private static bool SameCodexTarget(TomlTable entry, string? url) => url != null
        ? entry.TryGetValue("url", out var address) && address as string == url
            && !entry.ContainsKey("command") && !entry.ContainsKey("args")
        : !entry.ContainsKey("url") && entry.TryGetValue("command", out var command) && command is "kugg"
            && entry.TryGetValue("args", out var args) && args is TomlArray { Count: 1 } arguments && arguments[0] is "mcp";

    // Edit only parsed assignments. Examples inside multiline strings can look exactly
    // like a transport setting or a table header. Keep unrelated bytes and comments.
    private static string UpsertCodexSection(string existing, string transport)
    {
        var document = SyntaxParser.Parse(existing);
        if (document.HasErrors) throw new IOException("Cannot safely edit config.toml.");
        var server = document.Tables.OfType<TableSyntax>().FirstOrDefault(t =>
            KeyText(t.Name?.Key) == "mcp_servers" && t.Name?.DotKeys is { ChildrenCount: 1 } parts
                && KeyText(parts.First().Key) == ServerName);
        if (server == null)
            return (existing.Length == 0 ? "" : existing + "\n\n") + $"[mcp_servers.{ServerName}]\n" + transport;

        var text = new StringBuilder(existing);
        foreach (var item in server.Items.Reverse())
        {
            if (item.Key?.DotKeys is { ChildrenCount: > 0 } ||
                KeyText(item.Key?.Key) is not ("command" or "args" or "url")) continue;
            var value = item.Value!.Span;
            if (value.Start.Line != value.End.Line)
                throw new IOException("Cannot safely update a multiline Kugg transport setting. Check config.toml.");
            var start = item.Key!.Span.Start.Offset;
            var end = value.End.Offset + 1;
            var lineEnd = existing.IndexOf('\n', end);
            if (lineEnd < 0) lineEnd = existing.Length;
            if (existing.AsSpan(end, lineEnd - end).IsWhiteSpace())
            {
                start = existing.LastIndexOf('\n', start) + 1;
                end = Math.Min(existing.Length, lineEnd + 1);
            }
            text.Remove(start, end - start);
        }
        var newline = existing.IndexOf('\n', server.CloseBracket!.Span.End.Offset);
        return (newline < 0 ? text.Append('\n').Append(transport) : text.Insert(newline + 1, transport)).ToString();

        static string? KeyText(BareKeyOrStringValueSyntax? key) => key switch
        {
            BareKeySyntax bare => bare.Key?.Text,
            StringValueSyntax quoted => quoted.Value,
            _ => null
        };
    }

    private static void WriteConfig(string path, string content)
    {
        if (File.Exists(path)) path = File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        AtomicFile.Write(path, stream =>
        {
            if (!OperatingSystem.IsWindows() && stream is FileStream file)
                File.SetUnixFileMode(file.SafeFileHandle, File.Exists(path) ? File.GetUnixFileMode(path)
                    : UnixFileMode.UserRead | UnixFileMode.UserWrite);
            stream.Write(Encoding.UTF8.GetBytes(content));
        });
    }

    private static async Task<SetupEntryResult> RegisterClaudeAsync(string? explicitHttpUrl, CancellationToken ct,
        bool preserveEdits, Func<string[], CancellationToken, Task<(int ExitCode, string Stderr)>>? claude)
    {
        if (claude == null && !CliProbe.IsOnPath(ClaudeExecutable))
            return new SetupEntryResult("Claude Code", false, "claude not found on PATH (skipped)");

        try
        {
            claude ??= (args, token) => RunCliAsync(ClaudeExecutable, args, token);
            if (preserveEdits)
            {
                if ((await claude(["mcp", "get", ServerName], ct)).ExitCode == 0)
                    return new("Claude Code", true, "Kept existing registration.");
            }
            else await claude(["mcp", "remove", "--scope", "user", ServerName], ct);
            string[] addArgs = string.IsNullOrWhiteSpace(explicitHttpUrl)
                ? ["mcp", "add", "--transport", "stdio", "--scope", "user", ServerName, "--", "kugg", "mcp"]
                : ["mcp", "add", "--transport", "http", "--scope", "user", ServerName, BuildMcpUrl(explicitHttpUrl)];

            var (code, stderr) = await claude(addArgs, ct);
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

    internal static async Task<(int ExitCode, string Stderr)> RunCliAsync(string file, string[] args, CancellationToken ct,
        TimeSpan? limit = null)
    {
        ct.ThrowIfCancellationRequested();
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
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var duration = limit ?? RegistrationTimeout;
        timeout.CancelAfter(duration);
        try
        {
            var stderr = proc.StandardError.ReadToEndAsync(timeout.Token);
            var stdout = proc.StandardOutput.ReadToEndAsync(timeout.Token);
            await Task.WhenAll(proc.WaitForExitAsync(timeout.Token), stdout, stderr).WaitAsync(timeout.Token);
            return (proc.ExitCode, await stderr);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException($"{file} did not finish registration within {duration.TotalSeconds} seconds.");
        }
    }
}
