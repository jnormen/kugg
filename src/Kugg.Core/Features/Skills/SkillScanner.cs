using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Skills;

internal sealed record ScanFinding(string Severity, string Finding, string? File, int? Line, string? Recommendation, string? Rule, string? Explanation);
internal sealed record ScanReport(string State, string Fingerprint, DateTimeOffset Scanned, int Total, List<ScanFinding> Findings);

/// <summary>Only the execution host selects the executable. Skill files are input data in a disposable copy.</summary>
internal static class SkillScanner
{
    internal const string Version = "2.13.0";
    private static readonly SemaphoreSlim Slots = new(2);
    internal const string Revision = "091a509b3d6ba8ff5be528966e1f43c2e68cf214";
    internal static string ToolRoot => Path.Combine(KuggHome.Directory, "tools", "skillspector");
    internal static string EnvironmentFolder => Path.Combine(ToolRoot, Version);
    internal static string ManagedCommand => Path.Combine(EnvironmentFolder, "env",
        OperatingSystem.IsWindows() ? @"Scripts\skillspector.exe" : "bin/skillspector");

    // Remote deployments require an explicit administrator-selected executable.
    internal static string? Command(bool shared)
    {
        var path = Environment.GetEnvironmentVariable("KUGG_SKILLSPECTOR");
        if (string.IsNullOrEmpty(path) && !shared && File.Exists(Path.Combine(EnvironmentFolder, ".ready")))
            path = ManagedCommand;
        return path != null && Path.IsPathFullyQualified(path) && File.Exists(path) ? path : null;
    }

    internal static async Task VerifyAsync(string command, string folder, CancellationToken token)
    {
        var check = await new ProcessRunner().CaptureAsync(command, "--version", folder, token, maxCharsPerStream: 256, unset: AgentCli.PrivateVariables());
        if (!check.Succeeded || check.Output.Trim() != "SkillSpector v" + Version)
            throw new InvalidOperationException($"Install SkillSpector {Version} to match Kugg’s scanner.");
    }

    // Include filenames and lengths as well as bytes. A new companion file invalidates the report.
    internal static string Snapshot(string directory, string? copy, string version, CancellationToken token, Dictionary<string, byte[]>? files = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(version + "\0"));
        long bytes = 0;
        var count = 0;
        void Walk(DirectoryInfo folder)
        {
            if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Cannot scan linked folders.");
            foreach (var item in folder.EnumerateFileSystemInfos().OrderBy(i => i.Name, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("Cannot scan linked files or folders.");
                if (++count > 1000) throw new InvalidDataException("Scan limit exceeded (1,000 entries).");
                if (item is DirectoryInfo child) { Walk(child); continue; }
                var relative = Path.GetRelativePath(directory, item.FullName);
                var path = ConfinedFile.Resolve(directory, relative) ?? throw new InvalidDataException("Skill contents changed.");
                if ((bytes += ((FileInfo)item).Length) > 16 * 1024 * 1024)
                    throw new InvalidDataException("Scan limit exceeded (16 MiB per skill).");
                var content = File.ReadAllBytes(path);
                relative = relative.Replace(Path.DirectorySeparatorChar, '/');
                files?.Add(relative, content);
                hash.AppendData(Encoding.UTF8.GetBytes(relative + "\0"));
                hash.AppendData(BitConverter.GetBytes(content.Length));
                hash.AppendData(content);
                if (copy == null) continue;
                var target = Path.Combine(copy, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, content);
            }
        }
        Walk(new DirectoryInfo(directory));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static async Task<ScanReport> InspectAsync(string command, string directory, bool run, CancellationToken token,
        string? machine = null, Func<string, Task<string>>? send = null, bool transient = false)
    {
        var version = machine != null || transient ? Revision : $"{Revision}|{command}|{File.GetLastWriteTimeUtc(command).Ticks}";
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(machine == null ? directory : machine + "\0" + directory)));
        var cache = Path.Combine(KuggHome.Directory, "quality", "scans");
        var path = Path.Combine(cache, key + ".json");
        if (!run)
        {
            if (!File.Exists(path)) return new("unscanned", "", default, 0, []);
            var cached = JsonSerializer.Deserialize<ScanReport>(File.ReadAllText(path), BoardJson.Options)
                ?? throw new InvalidDataException("Unreadable scan result. Scan again.");
            return cached.Fingerprint == Snapshot(directory, null, version, token) ? cached : new("stale", "", default, 0, []);
        }

        await Slots.WaitAsync(token);
        try
        {
            if (send != null)
            {
                Dictionary<string, byte[]> bundle = [];
                var expected = Snapshot(directory, null, version, token, bundle);
                var input = JsonSerializer.SerializeToUtf8Bytes(bundle);
                if (input.Length > RunnerLimits.MaxFileBytes) throw new InvalidDataException("Skill exceeds the 8 MiB runner transfer limit after encoding.");
                var result = JsonSerializer.Deserialize<ScanReport>(await send(Encoding.UTF8.GetString(input)), BoardJson.Options);
                if (result is not { State: "complete" or "partial", Findings.Count: <= 100 } ||
                    result.Total < result.Findings.Count || result.Fingerprint != expected)
                    throw new InvalidDataException("Runner report does not match the requested scan.");
                if (expected != Snapshot(directory, null, version, token)) return new("stale", "", default, 0, []);
                Directory.CreateDirectory(cache);
                AtomicFile.Write(path, JsonSerializer.Serialize(result, BoardJson.Options));
                return result;
            }
            var temp = Directory.CreateTempSubdirectory("kugg-scan-");
            try
            {
                var fingerprint = Snapshot(directory, Path.Combine(temp.FullName, "skill"), version, token);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromMinutes(2));
                var runner = new ProcessRunner();
                await VerifyAsync(command, temp.FullName, limit.Token);
                var result = await runner.CaptureAsync(command, "scan skill --no-llm --format json --output report.json",
                    temp.FullName, limit.Token, maxCharsPerStream: 512, unset: AgentCli.PrivateVariables());
                var report = new FileInfo(Path.Combine(temp.FullName, "report.json"));
                if (result.ExitCode is not (0 or 1) || !report.Exists || report.Length > 16 * 1024 * 1024)
                    throw new InvalidDataException("SkillSpector did not return a usable report.");
                var scan = Parse(File.ReadAllText(report.FullName), fingerprint);
                if (fingerprint != Snapshot(directory, null, version, token))
                    return new("stale", "", default, 0, []);
                if (transient) return scan;
                Directory.CreateDirectory(cache);
                AtomicFile.Write(path, JsonSerializer.Serialize(scan, BoardJson.Options));
                return scan;
            }
            finally { temp.Delete(true); }
        }
        finally { Slots.Release(); }
    }

    internal static ScanReport Parse(string json, string fingerprint)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var meta = root.GetProperty("metadata");
        if (meta.GetProperty("skillspector_version").GetString() != Version || meta.GetProperty("llm_requested").GetBoolean()
            || !root.GetProperty("execution_successful").GetBoolean())
            throw new InvalidDataException("Scan did not complete in static mode.");
        var complete = root.GetProperty("analysis_completeness").GetProperty("is_complete").GetBoolean();
        var issues = root.GetProperty("issues");
        static string? Field(JsonElement value, string name) =>
            value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        var total = issues.GetArrayLength();
        List<ScanFinding> findings = [];
        foreach (var issue in issues.EnumerateArray().Take(100))
        {
            var hasLocation = issue.TryGetProperty("location", out var loc) && loc.ValueKind == JsonValueKind.Object;
            findings.Add(new(issue.GetProperty("severity").GetString() ?? "unknown",
                issue.GetProperty("finding").GetString() ?? "Review this finding",
                hasLocation && loc.TryGetProperty("file", out var file) ? file.GetString() : null,
                hasLocation && loc.TryGetProperty("start_line", out var line) && line.ValueKind == JsonValueKind.Number ? line.GetInt32() : null,
                Field(issue, "remediation"), Field(issue, "id"), Field(issue, "explanation")));
        }
        return new(complete ? "complete" : "partial", fingerprint, DateTimeOffset.UtcNow, total, findings);
    }
}
