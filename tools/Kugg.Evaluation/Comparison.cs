using System.Text.Json;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;

namespace Kugg.Evaluation;

/// <summary>Pair fresh observations by input, including repetitions. Never substitute zero for missing usage.</summary>
internal static class Comparison
{
    internal static bool ExplicitModel(string? model) =>
        !string.IsNullOrWhiteSpace(model) && model != "CLI default" && !BoardDefinition.IsAutomaticModel(model);

    internal sealed record Tokens(long UncachedInput, long CacheRead, long Output);
    internal sealed record Row(string Mode, string RequestedModel, string Template, string Scenario, int Attempt,
        string Version, string Baseline, string Revision, string Status, string? Outcome, bool? DecisionCorrect,
        Tokens? Tokens, decimal? CostUsd, long ElapsedMs, string? Environment = null, string? Assignment = null,
        string? Expected = null, string? Destination = null, string? Contract = null);

    private static Row[] Read(string path)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("Archive too large.");
        return JsonSerializer.Deserialize<Row[]>(File.ReadAllText(path), CodexProbe.Json)
            ?? throw new InvalidDataException("Empty run.");
    }

    public static void Print(string before, string after)
    {
        var a = Read(before);
        var b = Read(after);
        Validate(a, b);
        var paired = a.Join(b, r => (r.Scenario, r.Attempt), r => (r.Scenario, r.Attempt),
            (x, y) => new { x.Scenario, x.Attempt, before = x.Status, after = y.Status,
                elapsedChangeMs = y.ElapsedMs - x.ElapsedMs, costChangeUsd = y.CostUsd - x.CostUsd }).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(new { model = a[0].RequestedModel,
            controlsRecorded = a.All(r => r.Environment != null && r.Assignment != null && r.Contract != null && r.Expected != null && r.Destination != null),
            regressions = paired.Count(p => p.before == "passed" && p.after != "passed"),
            recovered = paired.Count(p => p.before != "passed" && p.after == "passed"), paired,
            before = Summary(a), after = Summary(b) }, CodexProbe.Json));
    }

    internal static void Validate(Row[] a, Row[] b)
    {
        static object Key(Row r) => new { r.Template, r.Scenario, r.Attempt, r.Baseline, r.Revision,
            r.Environment, r.Assignment, r.Expected, r.Destination, r.Contract };
        if (a.Length == 0 || a.Length != b.Length || a.Concat(b).Any(r => r is not
              { Mode: "live", RequestedModel.Length: > 0, Version.Length: > 0, Baseline.Length: > 0, Revision.Length: > 0,
                Status: "passed" or "failed" or "blocked" } || !ExplicitModel(r.RequestedModel)
              || r.RequestedModel != a[0].RequestedModel || r.Template != a[0].Template)
            || a.Concat(b).Any(r => string.IsNullOrWhiteSpace(r.Scenario) || r.Attempt < 1 ||
                r.CostUsd < 0 || r.ElapsedMs < 0 || r.Environment != a[0].Environment || r.Contract != a[0].Contract)
            || a.DistinctBy(r => (r.Scenario, r.Attempt)).Count() != a.Length
            || !a.Select(Key).ToHashSet().SetEquals(b.Select(Key))
            || a.Select(r => r.Version).Distinct().Count() != 1 || b.Select(r => r.Version).Distinct().Count() != 1
            || a[0].Version == b[0].Version)
            throw new InvalidDataException("Compare distinct versions on matching cases, attempts, revisions, expectations, assignment, environment and explicit model.");
    }

    internal static object Summary(Row[] rows)
    {
        var times = rows.Select(r => r.ElapsedMs).Order().ToArray();
        var completed = rows.Where(r => r.Status != "blocked").ToArray();
        var controls = completed.Where(r => RunPlan.Healthy(r.Scenario)).ToArray();
        var defects = completed.Where(r => !RunPlan.Healthy(r.Scenario)).ToArray();
        return new
        {
            rows[0].Version, attempts = rows.Length, blocked = rows.Length - completed.Length,
            decisionsCorrect = completed.Count(r => r.DecisionCorrect == true),
            passedWithEvidence = completed.Count(r => r.Status == "passed"),
            planted = defects.Length, detectedWithEvidence = defects.Count(r => r.Status == "passed"),
            healthy = controls.Length, falseStops = controls.Count(r => r.Outcome == "CHANGES"),
            elapsedMs = rows.Sum(r => r.ElapsedMs), minMs = times[0], maxMs = times[^1],
            medianMs = ((decimal)times[(times.Length - 1) / 2] + times[times.Length / 2]) / 2,
            pricedAttempts = rows.Count(r => r.CostUsd != null), tokenAttempts = rows.Count(r => r.Tokens != null),
            tokens = rows.All(r => r.Tokens != null) ? new Tokens(rows.Sum(r => r.Tokens!.UncachedInput),
                rows.Sum(r => r.Tokens!.CacheRead), rows.Sum(r => r.Tokens!.Output)) : null,
            costUsd = rows.All(r => r.CostUsd != null) ? rows.Sum(r => r.CostUsd) : null
        };
    }
}
