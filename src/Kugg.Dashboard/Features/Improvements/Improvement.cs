using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Dashboard.Features.Skills;
using Kugg.Features.Memory;
using Kugg.Infrastructure.Home;

namespace Kugg.Dashboard.Features.Improvements;

/// <summary>One small change in a skill's instructions: a passage that occurs once and what replaces it.</summary>
internal sealed record ImprovementEdit(string Find, string Replace);

internal sealed record SeenJob(string Board, string Job, string Number);

/// <summary>A problem that came back in finished jobs and what could fix it.</summary>
/// <param name="Cause">instruction, repository, kugg or task. Only an instruction can be applied.</param>
/// <param name="Of">How many of the examined jobs used the skill, or were examined at all.</param>
/// <param name="Types">The types of the jobs it was seen in. Its effect is measured on the same types.</param>
internal sealed record Improvement(string Id, DateTimeOffset Found, string Title, string Why, string Cause, string? Skill,
    SeenJob[] Seen, int Of, string[] Types, ImprovementEdit[] Edits, string? Advice = null,
    string Status = Improvement.Pending, DateTimeOffset? Decided = null, SkillProposal? Proposal = null)
{
    internal const string Pending = "pending";
    internal const string Applied = "applied";
    internal const string Dismissed = "dismissed";
    internal const string Undone = "undone";
    internal const string Instruction = "instruction";
    internal const int Most = 3;
    private const int MostAdded = 1500;
    private const char ByteOrderMark = (char)0xFEFF;

    private static readonly string[] Causes = [Instruction, "repository", "kugg", "task"];
    private static readonly Regex Guard = new(@"\b(?:tests?|testing|verif\w*|secur\w*|review\w*|approv\w*|permission\w*|secrets?|safe\w*|validat\w*)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Placeholder = new(@"\{\{[^}]*\}\}", RegexOptions.CultureInvariant);

    /// <summary>True when the change takes away words about tests, security, review or approval. The owner is told to read it with care.</summary>
    public bool Weakens => Edits.Sum(e => Guard.Count(e.Replace)) < Edits.Sum(e => Guard.Count(e.Find));

    private static string Lines(string text) => text.ReplaceLineEndings("\n");

    private static int Count(string text, string part)
    {
        var (count, at) = (0, 0);
        while ((at = text.IndexOf(part, at, StringComparison.Ordinal)) >= 0) (count, at) = (count + 1, at + 1);
        return count;
    }

    /// <summary>The instructions with every edit made, or null when a passage is missing or occurs more than once.</summary>
    internal static string? Change(string body, IEnumerable<ImprovementEdit> edits)
    {
        body = Lines(body);
        foreach (var (find, replace) in edits)
        {
            if (Count(body, Lines(find)) != 1) return null;
            body = body.Replace(Lines(find), Lines(replace), StringComparison.Ordinal);
        }
        return body;
    }

    /// <summary>The instructions with this improvement taken out again. Later changes elsewhere in the text stay.</summary>
    internal static string? Restore(string body, IEnumerable<ImprovementEdit> edits) =>
        Change(body, edits.Reverse().Select(e => new ImprovementEdit(e.Replace, e.Find)));

    private static IEnumerable<string> Placeholders(string text) => Placeholder.Matches(text).Select(m => m.Value).Order(StringComparer.Ordinal);

    private static bool Fits(string body, ImprovementEdit[] edits) =>
        edits is { Length: > 0 and <= 5 }
        && edits.All(e => !string.IsNullOrWhiteSpace(e.Find) && !string.IsNullOrWhiteSpace(e.Replace) && Lines(e.Find) != Lines(e.Replace))
        && edits.Sum(e => e.Replace.Length - e.Find.Length) <= MostAdded
        && edits.All(e => Placeholders(e.Find).SequenceEqual(Placeholders(e.Replace)))
        && Change(body, edits) is { } changed
        && FrontMatter.Split(changed.TrimStart(ByteOrderMark)).Yaml == null
        && Restore(changed, edits) == Lines(body);

    private sealed record Answer(string? Report, Suggestion[]? Suggestions);
    private sealed record Suggestion(string? Title, string? Why, string? Cause, string? Skill, string[]? Jobs, ImprovementEdit[]? Edits, string? Advice);

    /// <summary>Read what the agent suggests. Kugg keeps only what its own evidence supports: jobs it knows had
    /// trouble, a skill it showed in full, and edits that fit the text and can be undone.</summary>
    internal static (string Report, Improvement[] Found) Read(string text, ImprovementEvidence evidence, DateTimeOffset now)
    {
        var (start, end) = (text.IndexOf('{'), text.LastIndexOf('}'));
        if (start < 0 || end <= start) throw new InvalidDataException("The agent did not return its suggestions as JSON.");
        Answer? answer;
        try { answer = JsonSerializer.Deserialize<Answer>(text[start..(end + 1)], JsonSerializerOptions.Web); }
        catch (JsonException) { throw new InvalidDataException("The agent did not return its suggestions as JSON."); }
        if (string.IsNullOrWhiteSpace(answer?.Report)) throw new InvalidDataException("The agent returned no explanation.");
        var all = answer.Suggestions ?? [];
        var found = all.Select(s => Accept(s, evidence, now)).OfType<Improvement>()
            .DistinctBy(i => (i.Skill, i.Title)).Take(Most).ToArray();
        var report = answer.Report.Trim();
        if (all.Length > found.Length) report += $"\n\nKugg left out {all.Length - found.Length} suggestions without enough evidence or with a change that did not fit.";
        return (report, found);
    }

    private static Improvement? Accept(Suggestion s, ImprovementEvidence evidence, DateTimeOffset now)
    {
        if (Line(s.Title, 120) is not { } title || Line(s.Why, 600) is not { } why || !Causes.Contains(s.Cause)) return null;
        var jobs = (s.Jobs ?? []).Distinct().Select(key => evidence.Jobs.GetValueOrDefault(key)).OfType<ExaminedJob>().Where(j => j.Trouble).ToArray();
        string[] types = [.. jobs.Select(j => j.Type).OfType<string>().Distinct()];
        SeenJob[] seen = [.. jobs.Select(j => j.Seen)];
        var id = Guid.NewGuid().ToString("N");
        if (s.Cause != Instruction)
            return jobs.Length == 0 ? null : new(id, now, title, why, s.Cause!, null, seen, evidence.Jobs.Count, types, [],
                s.Advice is { Length: > 0 and <= 2000 } advice ? advice.Trim() : null);
        if (s.Skill == null || !evidence.Skills.TryGetValue(s.Skill, out var body)) return null;
        // One job can fail for any reason. A pattern takes at least two jobs that used the skill.
        jobs = [.. jobs.Where(j => j.Skills.Contains(s.Skill))];
        if (jobs.Length < 2 || !Fits(body, s.Edits ?? [])) return null;
        return new(id, now, title, why, Instruction, s.Skill, [.. jobs.Select(j => j.Seen)],
            evidence.Jobs.Values.Count(j => j.Skills.Contains(s.Skill)), types, s.Edits!);
    }

    private static string? Line(string? text, int most) =>
        text?.Trim() is { Length: > 0 } line && line.Length <= most && !line.Any(char.IsControl) ? line : null;
}
