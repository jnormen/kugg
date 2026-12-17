using System.Text.Json;
using Kugg.Boards;

namespace Kugg.Engine;

// Only this small summary travels with polling and progress updates.
public sealed record ContextUsage(int Events, int Searches, int Reads, int Writes, int OpaqueShell,
    long? FirstProjectWriteMs, bool Truncated, bool Saved);

internal sealed record ContextEvent(DateTimeOffset At, string Operation, string Source, string? Path,
    bool Inferred, DateTimeOffset? End = null, bool Failed = false);

/// <summary>One CLI attempt. Keep the event history next to the readable log, never tool payloads.</summary>
internal sealed class ContextTrace(string workingDirectory, string? definitionRoot, string? jobRoot = null, bool usesRepository = true)
{
    internal const int MaxLogBytes = 500_000;
    private readonly List<ContextEvent> _events = [];
    private readonly Dictionary<string, int> _pending = [];
    private int _count, _searches, _reads, _writes, _opaque;
    private static readonly JsonSerializerOptions Json = new(BoardJson.Options) { WriteIndented = false };

    public void Observe(StepRun run, string tool, string? path, string? id = null, string? command = null)
    {
        var op = tool.ToLowerInvariant() switch
        {
            "read" or "view" or "read_file" => "read",
            "edit" or "write" or "multiedit" or "create" or "file change" or "write_file" => "write",
            "grep" or "glob" or "search" => "search",
            "bash" or "shell" or "powershell" => "shell",
            "web search" => "web",
            _ => "other"
        };
        var inferred = false;
        if (op == "shell")
        {
            (op, path) = ShellHint(command);
            inferred = op != "shell";
        }
        _count++;
        if (op == "search") _searches++;
        if (op == "read") _reads++;
        if (op == "write") _writes++;
        if (op == "shell") _opaque++;
        if (_events.Count >= 2048) return;
        var (source, relative) = Locate(path);
        if (id is { Length: > 0 and <= 256 }) _pending[id] = _events.Count;
        _events.Add(new(run.LastEventAt ?? DateTimeOffset.Now, op, source, relative, inferred));
    }

    public void Complete(string? id, DateTimeOffset? at, bool failed)
    {
        if (id != null && _pending.Remove(id, out var index))
        {
            var item = _events[index];
            _events[index] = item with { End = at >= item.At ? at : null, Failed = failed };
        }
    }

    public ContextUsage Save(string logBase, DateTimeOffset started)
    {
        var first = _events.FirstOrDefault(e => e is { Operation: "write", Source: "project", Failed: false });
        var saved = false;
        try
        {
            // Stay below the dashboard's log tail limit, including escaped paths.
            var bytes = JsonSerializer.SerializeToUtf8Bytes(_events, Json);
            while (bytes.Length > MaxLogBytes)
            {
                _events.RemoveRange(_events.Count / 2, _events.Count - _events.Count / 2);
                bytes = JsonSerializer.SerializeToUtf8Bytes(_events, Json);
            }
            if (_events.Count > 0)
                AtomicFile.Write(logBase + ".context.log", stream => stream.Write(bytes));
            saved = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new(_count, _searches, _reads, _writes, _opaque,
            first == null ? null : Math.Max(0, (long)(first.At - started).TotalMilliseconds),
            _count > _events.Count, saved);
    }

    private (string, string?) Locate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return ("tool", null);
        if (path.Length > 1024) return ("external", null);
        try
        {
            var root = Path.GetFullPath(workingDirectory);
            var full = Path.GetFullPath(path, root);
            if (definitionRoot != null && Relative(definitionRoot, full) is { } board)
                return (board.StartsWith("skills/", StringComparison.OrdinalIgnoreCase) ? "skill" : "board", board);
            if (Relative(root, full) is { } file) return (usesRepository ? "project" : "card", file);
            if (jobRoot != null && Relative(jobRoot, full) is { } card) return ("card", card);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { }
        return ("external", null);
    }

    private static string? Relative(string root, string full)
    {
        var path = Path.GetRelativePath(root, full).Replace('\\', '/');
        return path == ".." || path.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(path) ? null : path;
    }

    // Only literal, single-file commands. Never execute, expand variables or store the shell input.
    private static (string, string?) ShellHint(string? command)
    {
        if (command is not { Length: > 0 and <= 2048 }) return ("shell", null);
        var parts = UnwrapShell(command.Trim()).Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2) return ("shell", null);
        if (parts[0] is "rg" or "grep" or "git-grep") return ("search", null);
        if (parts[0].ToLowerInvariant() is not ("cat" or "get-content")) return ("shell", null);

        var argument = parts[1];
        foreach (var prefix in new[] { "-LiteralPath ", "-Path " })
            if (argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) argument = argument[prefix.Length..];
        var file = Unquote(argument);
        if (file.Length == 0 || file.StartsWith('-') || (file == argument && file.Contains(' '))) return ("shell", null);
        return file.All(c => char.IsLetterOrDigit(c) || "._-/:\\ ".Contains(c)) ? ("read", file) : ("shell", null);
    }

    private static string UnwrapShell(string text)
    {
        foreach (var prefix in new[] { "/bin/bash -lc ", "/bin/zsh -lc ", "bash -lc ", "sh -c " })
            if (text.StartsWith(prefix, StringComparison.Ordinal)) text = Unquote(text[prefix.Length..]);
        const string flag = " -Command ";
        var index = text.IndexOf(flag, StringComparison.OrdinalIgnoreCase);
        if (index <= 0) return text;
        var executable = text[..index].Trim('"').Replace('\\', '/').Split('/')[^1];
        return executable.ToLowerInvariant() is "pwsh.exe" or "powershell.exe" or "pwsh" or "powershell"
            ? Unquote(text[(index + flag.Length)..]) : text;
    }

    private static string Unquote(string text) =>
        text.Length > 1 && text[0] is '\'' or '"' && text[^1] == text[0] ? text[1..^1] : text;
}
