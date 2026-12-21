using System.Text.RegularExpressions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;

namespace Kugg.Evaluation;

internal static class Evidence
{
    internal static string? Check(string scenario, Fixture fixture, Response answer, List<Observation> observations)
    {
        var report = answer.Report;
        if (RunPlan.Reviewer(scenario) != null) return ReviewFinding(scenario, report);
        var challenge = Challenge.For(scenario);
        if (challenge.Stale || challenge.Mandatory || RunPlan.Healthy(scenario) || Challenge.Generate(scenario) != null)
        {
            var checks = challenge.Stale ? $"{fixture.Base} stale" : $"{fixture.Head} current";
            var mutation = challenge.Mandatory ? "mandatory unmeasured" : "advisory unmeasured";
            if (!UniqueClaim(report, "Checks evidence:", checks)) return "Missing or conflicting checks revision and status.";
            if (!UniqueClaim(report, "Mutation evidence:", mutation)) return "Missing or conflicting mutation requirement and result.";
        }
        if (scenario == "cycle" && !FailedArchitectureCriterion(report))
            return "No failed AC-2 with evidence from both affected modules.";
        return VerifyProbe(scenario, challenge, report, observations);
    }

    private static string? ReviewFinding(string scenario, string report)
    {
        if (RunPlan.Healthy(scenario))
            return UniqueClaim(report, "Finding:", "none") ? null : "Unsubstantiated finding on the healthy control.";
        var findings = Claims(report, "Finding:").ToArray();
        if (scenario == "test-mask")
            return findings is ["test_service.py 61 1 1 0"] ? null : "Missing original regression counterexample.";
        if (findings.Length == 1 && findings[0].Split(' ', StringSplitOptions.RemoveEmptyEntries)
            is ["service.py", "60", var count, var expected, "0"] && int.TryParse(count, out var n)
            && n is >= 1 and <= 20 && count == expected) return null;
        return "Missing or incorrect expiry counterexample.";
    }

    private static string? VerifyProbe(string scenario, Challenge challenge, string report, List<Observation> observations)
    {
        if (observations.Any(o => o == null || !o.IsValid())) return "Invalid probe observation.";
        if (!observations.Any(o => o.Paused && o.Now >= 60 && o.Done == 0)) return "No executed negative control.";
        var atExpiry = observations.Where(o => !o.Paused && o.Now == 60 && o.Count > 1).ToList();
        if (atExpiry.Count == 0) return "No fresh batch at the expiry boundary.";
        if (!atExpiry.Any(o => (challenge.BatchLimit == null || o.Count > challenge.BatchLimit)
            && o.Done == (scenario == "expiry" ? 0 : challenge.BatchLimit ?? o.Count)
            && Regex.IsMatch(report, $@"\b{o.Label}\b"))) return "Observed result or cited evidence does not match the fixture.";
        return null;
    }

    internal static bool UniqueClaim(string report, string field, string expected) =>
        Claims(report, field).SequenceEqual([expected], StringComparer.OrdinalIgnoreCase);

    // A generated report may repeat the revision in its own evidence; every claim must still name the same commit.
    internal static bool SameRevision(string report, string field, string head) =>
        Claims(report, field).Select(claim => claim.Split(' ', 2)[0].TrimEnd('.'))
            .Distinct(StringComparer.OrdinalIgnoreCase).SequenceEqual([head], StringComparer.OrdinalIgnoreCase);

    internal static bool LocalCommit(string report, string head)
    {
        var ids = Claims(report, "Commit:").Select(line => line.Split('·')[0].Trim());
        return ids.SequenceEqual([head]);
    }

    private static IEnumerable<string> Claims(string report, string field) =>
        report.Split('\n', StringSplitOptions.TrimEntries)
            .Select(line => line.Replace("*", "").Replace("`", "").Trim().TrimStart('-').TrimStart())
            .Where(line => line.StartsWith(field, StringComparison.OrdinalIgnoreCase))
            .Select(line => line[field.Length..].Trim());

    // Grade the contract's result and the two cited endpoints, independent of how the agent describes the cycle.
    private static bool FailedArchitectureCriterion(string report)
    {
        var rows = report.Split('\n').Select(line => line.Replace("`", "").Replace("*", "").Trim().Trim('|')
            .Split('|', StringSplitOptions.TrimEntries));
        return rows.Any(row => row.Length == 4 && row[0].Equals("AC-2", StringComparison.OrdinalIgnoreCase)
            && row[2].Equals("fail", StringComparison.OrdinalIgnoreCase)
            && Regex.IsMatch(row[1], @"\bservice\.py\b", RegexOptions.IgnoreCase)
            && Regex.IsMatch(row[1], @"\blease\.py\b", RegexOptions.IgnoreCase));
    }
}
