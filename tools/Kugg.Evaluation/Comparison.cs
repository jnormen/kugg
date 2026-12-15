using System.Text.Json;
using Kugg.Boards;

namespace Kugg.Evaluation;

/// <summary>Pair fresh observations by input, including repetitions. Never substitute zero for missing usage.</summary>
internal static class Comparison
{
    internal static bool ExplicitModel(string? model) =>
        !string.IsNullOrWhiteSpace(model) && model != "CLI default" && !BoardDefinition.IsAutomaticModel(model);

    internal sealed record Tokens(long UncachedInput, long CacheRead, long Output);
    internal sealed record Row(string Mode, string RequestedModel, string Template, string Scenario, int Attempt,
        string Version, string Baseline, string Revision, string Status, string? Outcome, bool? DecisionCorrect,
        Tokens? Tokens, decimal? CostUsd, long ElapsedMs);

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
        Console.WriteLine(JsonSerializer.Serialize(new { model = a[0].RequestedModel,
            before = Summary(a), after = Summary(b) }, CodexProbe.Json));
    }

    internal static void Validate(Row[] a, Row[] b)
    {
        static HashSet<(string, string, int, string, string)> Keys(Row[] rows) =>
            rows.Select(r => (r.Template, r.Scenario, r.Attempt, r.Baseline, r.Revision)).ToHashSet();
        if (a.Length == 0 || a.Length != b.Length || a.Concat(b).Any(r => r is not
              { Mode: "live", RequestedModel.Length: > 0, Version.Length: > 0, Baseline.Length: > 0, Revision.Length: > 0,
                Status: "passed" or "failed" or "blocked" } || !ExplicitModel(r.RequestedModel)
              || r.RequestedModel != a[0].RequestedModel || r.Template != a[0].Template)
            || Keys(a).Count != a.Length || !Keys(a).SetEquals(Keys(b))
            || a.Select(r => r.Version).Distinct().Count() != 1 || b.Select(r => r.Version).Distinct().Count() != 1
            || a[0].Version == b[0].Version)
            throw new InvalidDataException("Compare distinct versions on matching fresh cases, template, attempts, revisions and explicit model.");
    }

    private static object Summary(Row[] rows)
    {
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
            elapsedMs = rows.Sum(r => r.ElapsedMs),
            tokens = rows.All(r => r.Tokens != null) ? new Tokens(rows.Sum(r => r.Tokens!.UncachedInput),
                rows.Sum(r => r.Tokens!.CacheRead), rows.Sum(r => r.Tokens!.Output)) : null,
            costUsd = rows.All(r => r.CostUsd != null) ? rows.Sum(r => r.CostUsd) : null
        };
    }
}
