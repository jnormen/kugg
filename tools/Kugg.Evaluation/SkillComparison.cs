using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Insights;
using Kugg.Infrastructure.Storage;

namespace Kugg.Evaluation;

/// <summary>One observation per card for a chosen member. Select pairs before inspecting outcomes.</summary>
internal static class SkillComparison
{
    private sealed record Input(string Request, string? Repository, string Base, string? Reference, bool Auto,
        string Board, string Cli, string Model, bool RequestedOnly, string Access, string OtherSkills);
    private sealed record Candidate(Input Input, DateTimeOffset Created, Guid Attempt, bool HasSkill, Observation Run);

    internal sealed record Observation(string? Version, string? Outcome, int Attempts, int Retries, int TechnicalFailures,
        decimal? CostUsd, long? DurationMs, long? Tokens, int? Rework, string? FirstResult, bool? Delivered,
        [property: JsonIgnore] string? Receipt, long? Calls = null, long? Scripts = null, long? PromptChars = null);
    internal sealed record Pair(string Id, string Board, string Cli, string Model, bool RequestedOnly, string WithLabel,
        Observation Without, Observation With);
    internal sealed record BlindPair(string Id, [property: JsonPropertyName("A")] string? A,
        [property: JsonPropertyName("B")] string? B);
    internal sealed record Metric(int Pairs, decimal? Without, decimal? With)
    {
        public decimal? Difference => With - Without;
    }

    internal static int Print(string skill, string step, string member, string[] paths, bool blind)
    {
        var (pairs, excluded) = Match(skill, step, member, paths);
        object report = blind
            ? new { pairs = pairs.Select(p => Blind(p, member)) }
            : new
            {
                skill, step, member, matched = pairs.Length, excluded, totals = Totals(pairs), pairs,
                limitation = "Historical pairs. Equal request text and branch names cannot prove equal source revisions or a causal effect."
            };
        using var output = Console.OpenStandardOutput();
        JsonSerializer.Serialize(output, report, CodexProbe.Json);
        output.WriteByte((byte)'\n');
        return pairs.Length == 0 ? 2 : 0;
    }

    internal static int PrintVersions(string step, string member, string before, string after, string[] paths)
    {
        var (pairs, excluded) = Versions(step, member, before, after, paths);
        var metrics = Totals(pairs).ToDictionary(k => k.Key, k => new
        {
            k.Value.Pairs, before = k.Value.Without, after = k.Value.With, k.Value.Difference
        });
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            step, member, before, after, matched = pairs.Length, excluded, metrics,
            samples = pairs.Select(p => new { p.Id, p.Board, p.Cli, p.Model, p.RequestedOnly, before = p.Without, after = p.With }),
            limitation = "Matched historical runs. Verify source and assessment criteria independently."
        }, CodexProbe.Json));
        return pairs.Length == 0 ? 2 : 0;
    }

    internal static (Pair[] Pairs, Dictionary<string, int> Excluded) Versions(
        string step, string member, string before, string after, string[] paths)
    {
        if (string.IsNullOrWhiteSpace(before) || string.IsNullOrWhiteSpace(after) || before == after)
            throw new ArgumentException("Supply two different board versions.");
        return Match(null, step, member, paths, (before, after));
    }

    internal static (Pair[] Pairs, Dictionary<string, int> Excluded) Match(string? skill, string step, string member,
        string[] paths, (string Before, string After)? versions = null)
    {
        if (paths.Length == 0 || (versions == null && string.IsNullOrWhiteSpace(skill)) || new[] { step, member }.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Supply skill ID, step, member and at least one saved board.json.");
        var excluded = new Dictionary<string, int>();
        var attempts = new HashSet<Guid>();
        var history = versions == null ? null : new HistoricalMetrics();
        var candidates = new List<Candidate>();
        foreach (var path in paths)
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > 128 * 1024 * 1024) throw new InvalidDataException("Board snapshot exceeds 128 MiB.");
            using var board = JsonDocument.Parse(stream);
            if (board.RootElement.ValueKind != JsonValueKind.Object ||
                !board.RootElement.TryGetProperty("jobs", out var jobs) || jobs.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Expected a board.json snapshot with jobs.");
            var root = Path.GetDirectoryName(Path.GetFullPath(path))!;
            foreach (var data in jobs.EnumerateArray())
            {
                var reason = Read(root, data, skill, step, member, attempts, versions, history, out var candidate);
                if (reason != null) excluded[reason] = excluded.GetValueOrDefault(reason) + 1;
                else candidates.Add(candidate!);
            }
        }
        // Pair in creation order, including failures and expensive retries. A run
        // cannot be reused by its next neighbour when the two populations differ.
        var pairs = new List<Pair>();
        foreach (var group in candidates.OrderBy(c => c.Created).ThenBy(c => c.Attempt).GroupBy(c => c.Input))
        {
            var without = group.Where(c => !c.HasSkill).ToArray();
            var withSkill = group.Where(c => c.HasSkill).ToArray();
            foreach (var (a, b) in without.Zip(withSkill))
            {
                var key = group.Key;
                byte[] identity = [.. a.Attempt.ToByteArray(), .. b.Attempt.ToByteArray()];
                var id = Convert.ToHexString(SHA256.HashData(identity))[..16];
                pairs.Add(new(id, key.Board, key.Cli, key.Model, key.RequestedOnly,
                    a.Attempt.CompareTo(b.Attempt) < 0 ? "B" : "A", a.Run, b.Run));
            }
            excluded["unmatchedWithout"] = excluded.GetValueOrDefault("unmatchedWithout") + Math.Max(0, without.Length - withSkill.Length);
            excluded["unmatchedWith"] = excluded.GetValueOrDefault("unmatchedWith") + Math.Max(0, withSkill.Length - without.Length);
        }
        if (versions != null)
        {
            if (excluded.Remove("unmatchedWithout", out var a)) excluded["unmatchedBefore"] = a;
            if (excluded.Remove("unmatchedWith", out var b)) excluded["unmatchedAfter"] = b;
        }
        return ([.. pairs.OrderBy(p => p.Id, StringComparer.Ordinal)], excluded);
    }

    private static string? Read(string root, JsonElement data, string? skill, string step, string member,
        HashSet<Guid> attempts, (string Before, string After)? versions, HistoricalMetrics? history, out Candidate? candidate)
    {
        candidate = null;
        var card = data.Deserialize<Card>(BoardJson.Options) ?? throw new InvalidDataException("Missing card.");
        if (card.Ended == null && card.Stage is not (Stage.Failed or StepStatus.Stopped)) return "unfinished";
        if (card.Steps == null || card.Steps.Any(r => r == null) || card.BoardVersions == null ||
            card.QualityEvents?.Any(e => e == null) == true || !data.TryGetProperty("created", out _)) return "missingHistory";
        var runs = card.Steps.Where(r => r.Step == member && r.WorkspaceRun?.StepId == step).ToArray();
        if (runs.Length == 0) return "noMatchingMember";
        // StepRun defaults to an empty skill list. A missing property on an old
        // snapshot cannot establish that the agent ran without a skill.
        var raw = data.GetProperty("steps");
        if (card.Steps.Where((r, i) => r.Step == member && r.WorkspaceRun?.StepId == step &&
            !raw[i].TryGetProperty("skills", out _)).Any()) return "missingHistory";
        if (runs.Any(MissingHistory)) return "missingHistory";
        var first = runs[0];
        if (runs.Any(r => r.Tool != first.Tool || r.Access != first.Access || r.WorkspaceRun!.Workspace != first.WorkspaceRun!.Workspace
            || !r.Skills.SequenceEqual(first.Skills))) return "mixedAssignment";
        var (model, requested) = Model(first);
        if (model == null || !Comparison.ExplicitModel(model) || runs.Any(r => Model(r) != (model, requested))) return "unknownOrMixedModel";
        if (card.Id is null or "" or "." or ".." || card.Id != Path.GetFileName(card.Id) || member != Path.GetFileName(member))
            return "invalidPath";
        var path = ConfinedFile.Resolve(root, $"jobs/{card.Id}/feature.md");
        if (path == null || new FileInfo(path).Length == 0) return "missingRequest";
        using var request = File.OpenRead(path);
        var board = first.WorkspaceRun!.Workspace!;
        var version = card.BoardVersions.GetValueOrDefault(board);
        if (versions is { } selected && version != selected.Before && version != selected.After) return "otherVersion";
        var key = new Input(Convert.ToHexString(SHA256.HashData(request)), card.Repo, card.Base, card.Reference, card.AutoBuild,
            board, first.Tool!, model, requested, first.Access!, JsonSerializer.Serialize(first.Skills.Where(s => s != skill)));
        if (runs.Any(r => !attempts.Add(r.AttemptId!.Value)))
            throw new InvalidDataException("Repeated attempt ID. Supply non-overlapping snapshots.");
        var receipt = ConfinedFile.Resolve(root, $"jobs/{card.Id}/visit-{first.WorkspaceRun!.Visit}/{member}{StepDelivery.ReceiptFile}");
        var observation = Measure(card, runs, receipt);
        if (history != null)
        {
            var samples = history.Read(card, Path.Combine(root, "jobs"))
                .Where(s => runs.Contains(card.Steps[s.Number - 1])).ToList();
            var complete = samples.Count == runs.Length;
            var tools = complete && samples.All(s => s.Context is { Truncated: false, Activity: not null });
            observation = observation with
            {
                Calls = tools ? samples.Sum(s => (long)s.Context!.Activity!.Calls) : null,
                Scripts = tools ? samples.Sum(s => (long)s.Context!.Activity!.Scripts) : null,
                PromptChars = complete && samples.All(s => s.PromptChars.HasValue) ? samples.Sum(s => (long)s.PromptChars!.Value) : null,
                CostUsd = complete && samples.All(s => s.CostUsd >= 0) ? samples.Sum(s => s.CostUsd) : null,
                Tokens = complete && samples.All(s => s.Tokens >= 0) ? samples.Sum(s => s.Tokens) : null
            };
        }
        var variant = versions is { } pair ? version == pair.After : first.Skills.Contains(skill!);
        candidate = new(key, card.Created, first.AttemptId!.Value, variant, observation);
        return null;
    }

    private static bool MissingHistory(StepRun run) =>
        run.AttemptId == null || run.AttemptId == Guid.Empty || run.Skills == null || run.Models == null ||
        run.Tool is null or "" or "tool" || run.Access is null or "" || run.WorkspaceRun!.Workspace is null or "" ||
        run.Status == StepStatus.Running;

    private static (string? Name, bool RequestedOnly) Model(StepRun run) => run.Models switch
    {
        [] => (run.RequestedModel, true),
        [var model] => (model, false),
        _ => (null, false),
    };

    private static Observation Measure(Card card, StepRun[] runs, string? receipt)
    {
        var first = runs[0].WorkspaceRun!;
        var events = card.QualityEvents;
        var decision = events?.FirstOrDefault(e => e.Kind == "decision" && e.Board == first.Workspace &&
            e.Step == first.StepId && e.Visit == first.Visit);
        var latest = events?.LastOrDefault(e => e.Kind == "decision");
        bool? delivered = card.Decision == "cancelled" ? false :
            card.Ended != null && latest?.Destination == card.Stage && latest?.Visit + 1 == card.Workflow?.Visit
                ? latest?.Delivery switch { "delivered" => true, "declined" => false, _ => (bool?)null } : null;
        return new(card.BoardVersions.GetValueOrDefault(first.Workspace!), runs[0].Outcome, runs.Length,
            runs.Length - runs.DistinctBy(r => r.WorkspaceRun!.Visit).Count(),
            runs.Count(r => r.Status is StepStatus.Error or StepStatus.Timeout or StepStatus.Looping or StepStatus.Stalled),
            runs.All(r => r.KnownCostUsd >= 0) ? runs.Sum(r => r.KnownCostUsd) : null,
            runs.All(r => r.DurationMs >= 0) ? runs.Sum(r => r.DurationMs) : null,
            runs.All(r => r.TokensReported) ? runs.Sum(r => r.PromptTokens + r.OutputTokens) : null,
            decision == null ? null : events!.Where(e => e.Visit >= first.Visit && e.Rework).DistinctBy(e => e.Visit).Count(),
            decision?.Result, delivered, receipt);
    }

    internal static Dictionary<string, Metric> Totals(Pair[] pairs)
    {
        Metric Sum(Func<Observation, decimal?> value)
        {
            var known = pairs.Where(p => value(p.With) != null && value(p.Without) != null).ToArray();
            return known.Length == 0 ? new(0, null, null) :
                new(known.Length, known.Sum(p => value(p.Without)), known.Sum(p => value(p.With)));
        }
        return new()
        {
            ["costUsd"] = Sum(o => o.CostUsd), ["durationMs"] = Sum(o => o.DurationMs), ["tokens"] = Sum(o => o.Tokens),
            ["calls"] = Sum(o => o.Calls), ["scripts"] = Sum(o => o.Scripts), ["promptChars"] = Sum(o => o.PromptChars),
            ["retries"] = Sum(o => o.Retries), ["technicalFailures"] = Sum(o => o.TechnicalFailures),
            ["rework"] = Sum(o => o.Rework), ["delivered"] = Sum(o => o.Delivered switch { true => 1, false => 0, _ => null }),
            ["firstPassed"] = Sum(o => o.FirstResult switch { "passed" => 1, "failed" => 0, _ => null }),
        };
    }

    internal static BlindPair Blind(Pair pair, string member)
    {
        string? Text(Observation run) =>
            run.Receipt is { } path && new FileInfo(path).Length <= 12_000_000 &&
            StepDelivery.ReadReceipt(path) is { } report && report.Id == member && report.Outcome == run.Outcome
                ? report.Text : null;
        return pair.WithLabel == "A" ? new(pair.Id, Text(pair.With), Text(pair.Without)) : new(pair.Id, Text(pair.Without), Text(pair.With));
    }
}
