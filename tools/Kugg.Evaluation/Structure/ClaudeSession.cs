using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kugg.Evaluation.Structure;

/// <summary>One Claude Code print session in a structure checkout, signed in with the local login.</summary>
internal sealed partial class ClaudeSession
{
    // Agents and web tools would hide reads in a subagent or bring in outside context. Shell commands are limited to
    // building, testing and reading files; Glob replaces find, whose -exec and -delete can write anywhere.
    private const string Tools = "Bash,Read,Grep,Glob,Edit,Write";
    private static readonly string[] AllowedCommands =
        ["dotnet build", "dotnet test", "git status", "git diff", "ls", "cat", "head", "tail", "wc", "rg", "grep"];

    // Billing and nested-session variables never reach the child, so it bills the login and starts fresh.
    private static readonly HashSet<string> Kept = new(["HOME", "USER", "PATH", "TEMP", "TMP", "USERPROFILE", "SYSTEMROOT",
        "LANG", "LOCALAPPDATA", "APPDATA", "PATHEXT", "CLAUDE_CONFIG_DIR", "PROGRAMFILES", "COMSPEC"], StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\s*(DONE|ASK)\b")]
    private static partial Regex Outcome();

    public List<TimedLine> Lines { get; } = [];

    /// <summary>Runs the prompt and returns DONE, ASK or the final text when it has neither.</summary>
    public async Task<string> ExecuteAsync(string folder, string prompt, string model, IReadOnlyDictionary<string, string> environment,
        CancellationToken token)
    {
        var info = new ProcessStartInfo("claude")
        {
            WorkingDirectory = folder, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in Arguments(model)) info.ArgumentList.Add(argument);
        foreach (var key in info.Environment.Keys.Where(k => !Kept.Contains(k)).ToList()) info.Environment.Remove(key);
        info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        foreach (var (key, value) in environment) info.Environment[key] = value;
        var clock = Stopwatch.StartNew();
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Claude Code did not start.");
        using var stop = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
        });
        var stderr = process.StandardError.ReadToEndAsync(token);
        string? result = null;
        try
        {
            await process.StandardInput.WriteAsync(prompt.AsMemory(), token);
            process.StandardInput.Close();
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
            {
                Lines.Add(new(clock.ElapsedMilliseconds, line));
                result = Result(line) ?? result;
            }
            await process.WaitForExitAsync(token);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 || result == null)
                throw new InvalidOperationException($"Claude Code failed ({process.ExitCode}). {(await stderr).Trim()}");
            return Answer(result);
        }
        finally
        {
            if (!process.HasExited) process.Kill(true);
        }
    }

    /// <summary>DONE or ASK when the answer starts with it, else the start of the answer.</summary>
    internal static string Answer(string result) =>
        Outcome().Match(result) is { Success: true } match ? match.Groups[1].Value : result[..Math.Min(result.Length, 240)];

    internal static IEnumerable<string> Arguments(string model) =>
    [
        "-p", "--output-format", "stream-json", "--verbose", "--model", model, "--tools", Tools,
        "--permission-mode", "acceptEdits", "--allowedTools", string.Join(',', AllowedCommands.Select(c => $"Bash({c}:*)")),
        "--setting-sources", "project", "--settings", """{"disableAllHooks":true}""", "--strict-mcp-config",
        "--disable-slash-commands", "--no-session-persistence"
    ];

    private static string? Result(string line)
    {
        if (!line.StartsWith('{')) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            return e.TryGetProperty("type", out var type) && type.GetString() == "result"
                && e.TryGetProperty("result", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}
