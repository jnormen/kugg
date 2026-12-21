using Kugg.Dashboard.Features.Insights;
using Kugg.Features.CardExecution;

namespace Kugg.Dashboard.Features.WorkspaceFolders;

// The answer key is assessment data. Paths are compared as labels and never opened.
internal sealed record DiscoveryKey(string[] Expected, string[] Excluded, string[] Candidates)
{
    internal static bool TryCreate(string? expected, string? excluded, string? candidates, out DiscoveryKey? key)
    {
        static string[] Paths(string? value) => (value ?? "").Replace('\\', '/')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
        key = new(Paths(expected), Paths(excluded), Paths(candidates));
        var all = key.Expected.Concat(key.Excluded).Concat(key.Candidates).ToArray();
        if (all.Length == 0) { key = null; return true; }
        return key.Expected.Length > 0 && all.Length <= 64 && key.Candidates.Length <= 3
            && !key.Expected.Intersect(key.Excluded).Any()
            && all.All(p => p.Length <= 512 && !p.Contains(':') && !p.Any(char.IsControl)
                && p.Split('/').All(part => part is not ("" or "." or ".." or "~")));
    }

    public int? NamesRank => Candidates.Length == 0 ? null : Array.FindIndex(Candidates, Expected.Contains) + 1;
}

// Rank zero is an observed miss. No rank means the attempt could not be assessed.
internal sealed record Discovery(int Attempt, int? Rank = null, int? Files = null, int? Searches = null,
    long? ElapsedMs = null, long? ReportedTokens = null, int? ExcludedReads = null)
{
    internal static Discovery Measure(DiscoveryKey key, string root, string id, StepRun run, int attempt)
    {
        if (run.Context is not { Truncated: false, OpaqueShell: 0 } context ||
            ContextHistory.Read(root, id, run) is not { } events || events.Length != context.Events ||
            events.Any(e => e.Operation == "read" && !e.Failed && e.Path == null)) return new(attempt);
        var files = new HashSet<string>(StringComparer.Ordinal);
        var searches = 0;
        var excluded = key.Excluded.Length == 0 ? (int?)null : 0;
        Discovery? hit = null;
        foreach (var e in events.OrderBy(e => e.At))
        {
            if (e.Operation == "search") searches++;
            if (e is not { Source: "project", Operation: "read", Failed: false, Path: { } path }) continue;
            if (key.Excluded.Contains(path)) excluded++;
            if (files.Add(path) && hit == null && key.Expected.Contains(path))
                hit = new(attempt, files.Count, files.Count - 1, searches,
                    e.At >= run.Started ? (long)(e.At - run.Started).TotalMilliseconds : null, e.ReportedTokens);
        }
        if (files.Count == 0) return new(attempt);
        return (hit ?? new Discovery(attempt, 0, files.Count, searches)) with { ExcludedReads = excluded };
    }
}
