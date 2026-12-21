using System.Text.Json;
using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.Agents;

// Only this small summary travels with polling and progress updates.
public sealed record ContextUsage(int Events, int Searches, int Reads, int Writes, int OpaqueShell,
    long? FirstProjectWriteMs, bool Truncated, bool Saved, ToolActivity? Activity = null,
    ScriptUsage[]? Scripts = null, SkillRead[]? SkillReads = null, bool GroupsLimited = false,
    ResultSize[]? Output = null, ReadEvidence? ReadEvidence = null, int? PossibleScripts = null);

public sealed record ReadEvidence(int Reported, int Inferred, int Failed, int Unknown);

public sealed record ScriptUsage(string Source, string Path, int Calls, int Results, int Failures, int Timed,
    long ElapsedMs, int? Repeats, int Sized, long? OutputChars, string? Version = null);
public sealed record SkillRead(string Id, int Reads);
public sealed record ResultSize(string Source, int Results, long Chars);

public sealed record ToolActivity(int Calls, int Results, int Failures, int Timed, long ElapsedMs,
    int Shell, int Mcp, int Web, int Scripts, int Other, int Inferred, int? FilesRead, int? FilesWritten,
    int? Directories, int? ReadOnlyFiles, int? RepeatedFiles, int? RepeatedBeforeWrite,
    int? SearchesBeforeWrite, int? FilesBeforeWrite, int ScriptResults, int ScriptFailures,
    int TimedScripts, long ScriptMs);

internal sealed record ContextEvent(DateTimeOffset At, string Operation, string Source, string? Path,
    bool Inferred, DateTimeOffset? End = null, bool Failed = false, bool Returned = false, long? OutputChars = null,
    bool? Repeated = null, long? ReportedTokens = null);

/// <summary>One agent attempt. Keep the event history next to the readable log, never tool payloads.</summary>
public sealed class ContextTrace(string workingDirectory, string? definitionRoot, string? jobRoot = null, bool usesRepository = true)
{
    internal int PossibleScripts { get; set; }
    internal bool Replay { get; init; }
    internal const int MaxLogBytes = 500_000;
    private readonly List<ContextEvent> _events = [];
    private readonly Dictionary<string, int> _pending = [];
    private readonly HashSet<string> _invocations = [];
    // Only the last cumulative usage actually reported by this point in the stream.
    public long? ReportedTokens { get; set; }
    private int _count, _searches, _reads, _writes, _opaque;
    private static readonly JsonSerializerOptions Json = new(BoardJson.Options) { WriteIndented = false };

    private int _calls, _results, _failed, _shell, _mcp, _web, _other, _scripts, _inferred, _timed;
    private long _elapsed, _scriptMs;
    private int _scriptResults, _scriptFailures, _timedScripts;

    /// <summary>One normalized tool request. Pass a local path only when explicitly known.</summary>
    public void Record(DateTimeOffset at, string operation, string? path = null, string? id = null,
        bool inferred = false, bool mcp = false, bool shell = false, string? invocation = null)
    {
        var op = operation is "read" or "write" or "search" or "shell" or "web" or "script" ? operation : "other";
        _calls++;
        if (shell || op is "shell" or "script") _shell++;
        if (mcp) _mcp++;
        if (op == "web") _web++;
        if (op == "other") _other++;
        if (op == "script") _scripts++;
        bool? repeated = op == "script" && invocation is { Length: > 0 and <= 2048 } && _events.Count < 2048
            ? !_invocations.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(invocation))))
            : null;
        ObservePath(at, op, path, id, inferred, repeated);
    }

    // Some adapters only emit the completed patch with a list of files.
    public void Patch(DateTimeOffset at, IReadOnlyList<string> paths, bool failed)
    {
        _calls++;
        _results++;
        if (failed) { _failed++; return; }
        foreach (var path in paths) ObservePath(at, "write", path, null, false);
    }

    private void ObservePath(DateTimeOffset at, string op, string? path, string? id, bool inferred, bool? repeated = null)
    {
        if (inferred) _inferred++;
        _count++;
        if (op == "search") _searches++;
        if (op == "read") _reads++;
        if (op == "write") _writes++;
        if (op == "shell") _opaque++;
        if (_events.Count >= 2048) return;
        var (source, relative) = Locate(path);
        if (id is { Length: > 0 and <= 256 }) _pending[id] = _events.Count;
        _events.Add(new(at, op, source, relative, inferred, Repeated: repeated, ReportedTokens: ReportedTokens));
    }

    public void Complete(string? id, DateTimeOffset? at, bool failed, long? outputChars = null)
    {
        if (Replay) at = null;
        if (id != null && _pending.Remove(id, out var index))
        {
            _results++;
            if (failed) _failed++;
            var item = _events[index];
            if (item.Operation == "script")
            {
                _scriptResults++;
                if (failed) _scriptFailures++;
                if (at >= item.At)
                {
                    _timedScripts++;
                    _scriptMs += (long)(at.Value - item.At).TotalMilliseconds;
                }
            }
            if (at >= item.At)
            {
                _timed++;
                _elapsed += (long)(at.Value - item.At).TotalMilliseconds;
            }
            _events[index] = item with { End = at >= item.At ? at : null, Failed = failed,
                Returned = true, OutputChars = outputChars >= 0 ? outputChars : null };
        }
    }

    public ContextUsage Save(string logBase, DateTimeOffset started) => Summarize(logBase, started);

    internal ContextUsage Observations() => Summarize(null, default);

    private ContextUsage Summarize(string? logBase, DateTimeOffset started)
    {
        var ordered = _events.OrderBy(e => e.At).ToList();
        var first = ordered.FirstOrDefault(e => e is { Operation: "write", Source: "project", Failed: false });
        var activity = Summary(ordered, first);
        var scripts = ordered.Where(e => e.Operation == "script" && e.Path is { Length: <= 256 })
            .GroupBy(e => (e.Source, Path: e.Path!)).Select(g => new ScriptUsage(g.Key.Source, g.Key.Path,
                g.Count(), g.Count(e => e.Returned), g.Count(e => e.Failed), g.Count(e => e.End != null),
                g.Sum(e => e.End is { } end ? (long)(end - e.At).TotalMilliseconds : 0L),
                g.All(e => e.Repeated.HasValue) ? g.Count(e => e.Repeated == true) : null,
                g.Count(e => e.OutputChars != null), g.Any(e => e.OutputChars != null) ? g.Sum(e => e.OutputChars) : null))
            .Take(24).ToArray();
        var skills = ordered.Where(e => e is { Operation: "read", Source: "skill", Failed: false, Path.Length: <= 256 }
                && e.Path.EndsWith("/SKILL.md", StringComparison.OrdinalIgnoreCase) && e.Path.Length > 16)
            .GroupBy(e => e.Path![7..^9]).Select(g => new SkillRead(g.Key, g.Count())).Take(25).ToArray();
        var sizes = ordered.Where(e => e.OutputChars.HasValue)
            .GroupBy(e => e.Operation == "read" ? e.Source : e.Operation)
            .Select(g => new ResultSize(g.Key, g.Count(), g.Sum(e => e.OutputChars!.Value))).ToArray();
        var reads = ordered.Where(e => e.Operation == "read").ToArray();
        var evidence = _reads == 0 ? null : new ReadEvidence(
            reads.Count(e => e.Returned && !e.Failed && !e.Inferred),
            reads.Count(e => e.Returned && !e.Failed && e.Inferred),
            reads.Count(e => e.Failed), _reads - reads.Count(e => e.Returned));
        var saved = logBase != null && SaveEvents(logBase);
        return new(_count, _searches, _reads, _writes, _opaque,
            logBase == null || first == null ? null : Math.Max(0, (long)(first.At - started).TotalMilliseconds),
            _count > _events.Count, saved, activity, scripts, skills.Take(24).ToArray(),
            scripts.Sum(s => s.Calls) < _scripts || skills.Length > 24 || ordered.Count < _count, sizes, evidence, _opaque > 0 ? PossibleScripts : null);
    }

    private bool SaveEvents(string logBase)
    {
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
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    private ToolActivity Summary(List<ContextEvent> events, ContextEvent? first)
    {
        var project = events.Where(e => e.Source == "project" && !e.Failed && e.Path != null).ToList();
        var reads = project.Where(e => e.Operation == "read").ToLookup(e => e.Path!);
        var writes = project.Where(e => e.Operation == "write").Select(e => e.Path!).ToHashSet();
        var before = project.TakeWhile(e => e != first).Where(e => e.Operation == "read").ToLookup(e => e.Path!);
        var full = events.Count == _count;
        return new(_calls, _results, _failed, _timed, _elapsed, _shell, _mcp, _web, _scripts, _other, _inferred,
            full ? reads.Count : null, full ? writes.Count : null,
            full ? reads.Select(g => Path.GetDirectoryName(g.Key)).Distinct().Count() : null,
            full ? reads.Count(g => !writes.Contains(g.Key)) : null, full ? reads.Count(g => g.Count() > 1) : null,
            full && first != null ? before.Count(g => g.Count() > 1) : null,
            full && first != null ? events.TakeWhile(e => e != first).Count(e => e.Operation == "search") : null,
            full && first != null ? before.Count : null,
            _scriptResults, _scriptFailures, _timedScripts, _scriptMs);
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

}
