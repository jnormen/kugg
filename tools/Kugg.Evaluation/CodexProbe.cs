using System.Text;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Features.Agents;
using Kugg.Features.CardExecution;
using Kugg.Evaluation.Structure;
using Kugg.Features.Actions;

namespace Kugg.Evaluation;

internal sealed record Response(string Outcome, string Report);
internal sealed record Observation(string Label, int Count, int Now, bool Paused, string Health, int Done)
{
    // Replay must enforce the same probe contract as live command capture.
    internal bool IsValid() =>
        Label is { Length: >= 1 and <= 80 } and not "baseline" && Label.All(char.IsAsciiLetterOrDigit)
        && Count is >= 1 and <= 20 && Now is >= 0 and <= 999999999
        && Health == "ready" && Done >= 0 && Done <= Count;
}

internal sealed partial class CodexProbe
{
    // Only credit the documented plain probe command. Ignore echoed transcripts and compound shell scripts.
    [GeneratedRegex("""\A(?:(?:\S*/)?(?:ba|z)?sh -l?c ['"]|"?(?:[^"']*\\)?(?:pwsh|powershell)(?:\.exe)?"? (?:-NoProfile )?-Command ['"])?python3 -B service\.py probe ([a-zA-Z0-9]{1,80}) ([0-9]{1,2}) ([0-9]{1,9})( --pause)?['"]?\z""")]
    private static partial Regex ProbeCommand();

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, RespectRequiredConstructorParameters = true
    };
    public StepRun Usage { get; } = new() { Step = "evaluation" };
    public List<Observation> Observations { get; } = [];
    public List<TimedLine> Lines { get; } = [];
    public string? Error { get; private set; }

    public async Task<Response> Execute(string root, string repo, string prompt, string? model, CancellationToken token,
        string? writable = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        var schema = Path.Combine(root, "response.schema.json");
        var output = Path.Combine(root, "response.json");
        File.WriteAllText(schema, """
            {"type":"object","properties":{"outcome":{"type":"string"},"report":{"type":"string"}},
             "additionalProperties":false,"required":["outcome","report"]}
            """);
        var info = StartInfo(writable ?? repo);
        foreach (var argument in Arguments(schema, output, model, OperatingSystem.IsWindows(), writable))
            info.ArgumentList.Add(argument);
        // No ambient project, provider or factory credentials in the child's shell environment.
        var keep = new HashSet<string>(["HOME", "USER", "PATH", "TMPDIR", "TEMP", "TMP", "USERPROFILE", "SYSTEMROOT",
            "LANG", "LOCALAPPDATA", "APPDATA", "PATHEXT", "CODEX_HOME"], StringComparer.OrdinalIgnoreCase);
        foreach (var key in info.Environment.Keys.Where(k => !keep.Contains(k)).ToList()) info.Environment.Remove(key);
        info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        foreach (var (key, value) in environment ?? new Dictionary<string, string>()) info.Environment[key] = value;
        var clock = Stopwatch.StartNew();
        using var process = Process.Start(info)!;
        using var stop = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
        });
        var stderr = DrainAsync(process.StandardError);
        var stream = new CodexStream();
        try
        {
            await process.StandardInput.WriteLineAsync(prompt.AsMemory(), token);
            process.StandardInput.Close();
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
            {
                Lines.Add(new(clock.ElapsedMilliseconds, line));
                stream.Accept(line, Usage);
                Observe(line);
            }
            await process.WaitForExitAsync(token);
            token.ThrowIfCancellationRequested();
            var reason = await stderr;
            if (process.ExitCode != 0 || !File.Exists(output))
                throw new InvalidOperationException($"Codex failed ({process.ExitCode}). {Error ?? reason}");
            return JsonSerializer.Deserialize<Response>(File.ReadAllText(output), Json)
                ?? throw new InvalidDataException("Agent returned no response.");
        }
        finally
        {
            if (!process.HasExited) process.Kill(true);
        }
    }

    // Windows would otherwise encode the prompt in the console code page, which Codex rejects.
    internal static ProcessStartInfo StartInfo(string directory) => new("codex")
    {
        WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true,
        RedirectStandardError = true, RedirectStandardInput = true,
        StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
    };

    internal static List<string> Arguments(string schema, string output, string? model, bool windows, string? writable = null)
    {
        // Writable mode roots the sandbox in one assigned directory. Temporary directories would also expose the
        // fixture checkout, so they stay read-only.
        List<string> arguments = writable == null ? ["exec", "--sandbox", "read-only"]
            : ["exec", "--sandbox", "workspace-write", "--cd", writable, "--skip-git-repo-check",
                "--config", "sandbox_workspace_write.exclude_tmpdir_env_var=true",
                "--config", "sandbox_workspace_write.exclude_slash_tmp=true"];
        // exec rejects every approval request, so a command must run inside the sandbox or fail there.
        arguments.AddRange(["--ephemeral", "--ignore-user-config", "--json", "--output-schema", schema,
            "--output-last-message", output, "--config", "approval_policy=\"never\""]);
        // Ignoring the user config also drops its Windows sandbox, and without one read-only blocks every command.
        if (windows) arguments.AddRange(["--config", "windows.sandbox=\"unelevated\""]);
        if (model != null) arguments.AddRange(["--model", model]);
        arguments.Add("-");
        return arguments;
    }

    private static async Task<string> DrainAsync(StreamReader reader)
    {
        string last = "";
        while (await reader.ReadLineAsync() is { } line)
            if (line.Length > 0) last = line[..Math.Min(line.Length, 240)];
        return last;
    }

    internal void Observe(string line)
    {
        if (!line.StartsWith('{')) return;
        using var doc = JsonDocument.Parse(line);
        var e = doc.RootElement;
        if (!e.TryGetProperty("type", out var type)) return;
        if (type.GetString() == "error" && e.TryGetProperty("message", out var message))
        {
            var text = message.GetString() ?? "";
            Error = text[..Math.Min(text.Length, 240)];
        }
        if (type.GetString() != "item.completed" || !e.TryGetProperty("item", out var item)
            || item.GetProperty("type").GetString() != "command_execution"
            || !item.TryGetProperty("exit_code", out var exit) || exit.ValueKind != JsonValueKind.Number
            || !exit.TryGetInt32(out var value) || value != 0) return;
        var command = ProbeCommand().Match(item.GetProperty("command").GetString() ?? "");
        if (!command.Success) return;
        // A PowerShell profile may print before the probe, so parse from the first line that opens an object.
        var printed = (item.GetProperty("aggregated_output").GetString() ?? "").Trim();
        var output = printed.StartsWith('{') ? printed : printed[(printed.IndexOf("\n{", StringComparison.Ordinal) + 1)..];
        if (output.Length == 0) return;
        try
        {
            var obs = JsonSerializer.Deserialize<Observation>(output, Json);
            if (obs != null && obs.IsValid()
                && command.Groups[1].Value == obs.Label && command.Groups[2].Value == obs.Count.ToString()
                && command.Groups[3].Value == obs.Now.ToString() && command.Groups[4].Success == obs.Paused)
                Observations.Add(obs);
        }
        catch (JsonException) { }
    }
}
