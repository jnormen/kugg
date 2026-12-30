using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Processes;

namespace Kugg.Features.Agents;

/// <summary>A declared processor selects packaged code only. The assignment owns its two route IDs.</summary>
internal sealed record ReportProcessor(string Perfect, string Below, bool SinceBase)
{
    private const string Skill = "review/repository-health";

    /// <summary>The scorer's documents as the card saved them. The plan covers their contents, also when the
    /// owner has edited them. Null when the skill keeps no scorer of its own.</summary>
    private IReadOnlyDictionary<string, byte[]>? Documents { get; init; }

    private const string Rejected = "Evidence rejected. ";
    private const string Rules = "Run --plan again. Check the plan token, exact source anchors and that checks cover production and tests only. Give a separate exclusion for each other ID";

    // The scorer's own messages, with numbers only. Anything else can hold text from the agent or the repository.
    private static readonly Regex Known = new(@"\A(?:" + string.Join('|',
        @"Expected a unique source anchor for file \d{1,9}",
        @"Source fragment does not match file \d{1,9} at line \d{1,9}",
        @"Explain the observed result separately for file \d{1,9}",
        @"Invalid or unresolved check for file \d{1,9}",
        @"Check outside reviewed source in file \d{1,9}",
        @"Repeated evidence for different source in file \d{1,9}",
        @"Expected one check per included file\. Missing IDs \[[\d, ]{0,120}\]",
        @"Missing exclusion reasons for file IDs \[[\d, ]{0,120}\]",
        @"Incomplete review\. Missing file IDs: \[[\d, ]{0,120}\]",
        @"Invalid exclusion: \d{1,9}",
        @"File \d{1,9} classified twice",
        @"Line \d{1,9} of file \d{1,9} differs from the base\. Leave out before, so the finding counts as new",
        "No base revision to compare with\\. Leave out before, so the finding counts as new",
        "Finding outside reviewed source", "Expected an array of findings", "Expected per-file checks",
        "Expected repository evidence", "An ambiguous commit requires its assigned repository ID",
        "Provide evidence once per changed repository", "Missing or stale review plan",
        "Review plan missing or changed\\. Plan again", "Concurrent review updated the baseline\\. Plan again",
        "HEAD moved during review", "Source moved during assessment") + @")\z", RegexOptions.CultureInvariant);

    private static readonly string[] Fields = ["commit", "plan", "production", "tests", "other", "summary", "evidence", "complexity",
        "cohesion", "findings", "checks", "file", "line", "anchor", "challenge", "kind", "severity", "impact", "fix", "verify", "reason", "path"];

    /// <summary>What the agent is told about evidence that did not pass. Only Kugg's own wording and numbers
    /// get through: the message becomes part of the agent's instructions.</summary>
    internal static string Rejection(string error) => Rejected + (Cause(error) is { } cause ? cause + ". " : "") + Rules;

    /// <summary>The same reason for the owner, without the instructions to the agent.</summary>
    internal static string Explain(string rejection)
    {
        if (!rejection.StartsWith(Rejected, StringComparison.Ordinal)) return rejection;
        var cause = rejection[Rejected.Length..].Replace(Rules, "", StringComparison.Ordinal).Trim().TrimEnd('.');
        return cause.Length == 0 ? "The evidence did not pass Kugg's check" : cause;
    }

    private static string? Cause(string error)
    {
        const string marker = "Review incomplete: ";
        var at = error.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return error is "Invalid or duplicate JSON in the evidence." or "Expected an array of evidence." ? error.TrimEnd('.') : null;
        var reason = error[(at + marker.Length)..].TrimEnd('\r', '\n');
        if (reason == "Expected a non-empty single line")
            return "Every text value must be one line without line breaks and must not be empty. Check summary, evidence, complexity, cohesion, "
                + "each check, each finding, each exclusion reason and each resolution";
        if (Regex.Match(reason, @"\ARecheck prior finding (\d{1,9}) at ") is { Success: true } prior)
            return $"Recheck prior finding {prior.Groups[1].Value} from the plan and explain the result in resolutions under \"{prior.Groups[1].Value}\"";
        if (Fields.FirstOrDefault(field => reason == $"'{field}'") is { } missing) return $"The field {missing} is missing";
        return Known.IsMatch(reason) ? reason : null;
    }

    internal static ReportProcessor Resolve(string id, string assignment, string? skillFile = null)
    {
        if (id != "repository-score") throw new InvalidDataException("Unknown report processor.");
        var policy = Regex.Matches(assignment,
            @"(?m) --perfect ([a-zA-Z0-9_][a-zA-Z0-9_-]*) --below ([a-zA-Z0-9_][a-zA-Z0-9_-]*)( --since-base)?[ \t]*\r?$");
        if (policy.Count != 1) throw new InvalidDataException("Declare one --perfect and --below pair for the scorer.");
        var groups = policy[0].Groups;
        return new(groups[1].Value, groups[2].Value, groups[3].Success) { Documents = ReadDocuments(skillFile) };
    }

    // The agent plans with the card's saved scorer and this runner grades with its own. Another
    // script can never deliver, so say it before an agent has spent a review on it.
    private static Dictionary<string, byte[]>? ReadDocuments(string? skillFile)
    {
        if (Path.GetDirectoryName(skillFile) is not { Length: > 0 } folder || !File.Exists(Path.Combine(folder, "score.py"))) return null;
        var documents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var different = new List<string>();
        foreach (var packaged in KuggSkills.FilesFor(Skill))
        {
            var name = Path.GetFileName(packaged.RelativePath);
            if (name == "GUIDE.md") continue; // For people. No part of a review reads it.
            var path = Path.Combine(folder, name);
            var saved = File.Exists(path) ? File.ReadAllBytes(path) : null;
            if (saved == null || name.EndsWith(".py", StringComparison.Ordinal) && !saved.AsSpan().SequenceEqual(packaged.Content)) different.Add(name);
            else documents[name] = saved;
        }
        return different.Count == 0 ? documents : throw new InvalidDataException(
            $"The review did not start. The job's copy of {Skill} has other scorer files than this runner: {string.Join(", ", different)}. "
            + "Restore those files in the skill, or update Kugg so the server and the runner have the same version. Then start a new job. Changes to SKILL.md and checks.md are fine.");
    }

    internal async Task<(string Outcome, string Body)> VerifyAsync(AgentRunOptions options, string json,
        ProcessRunner runner, CancellationToken token)
    {
        if (!options.UsesRepository || !options.Outcomes.Contains(Perfect) || !options.Outcomes.Contains(Below) || Perfect == Below)
            throw new InvalidDataException("The scorer requires a checkout and two declared outcomes.");
        try
        {
            if (JsonElement.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false }).ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Expected an array of evidence.");
        }
        catch (JsonException) { throw new InvalidDataException("Invalid or duplicate JSON in the evidence."); }

        var scratch = Directory.CreateTempSubdirectory("kugg-score-");
        try
        {
            foreach (var file in KuggSkills.FilesFor(Skill))
            {
                var name = Path.GetFileName(file.RelativePath);
                File.WriteAllBytes(Path.Combine(scratch.FullName, name), Documents?.GetValueOrDefault(name) ?? file.Content);
            }
            var report = Path.Combine(scratch.FullName, "result.md");
            var card = options.Environment["KUGG_JOB_DIR"];
            var command = $"-I -B \"{scratch.FullName}/score.py\" --deliver --report \"{report}\" --card-dir \"{card}\"" +
                $" --perfect {Perfect} --below {Below}" + (SinceBase ? " --since-base" : "");
            var result = await runner.CaptureAsync("python3", command, options.WorkingDirectory, token,
                options.Environment, maxCharsPerStream: 1024, outputEncoding: Encoding.UTF8,
                unset: AgentCli.PrivateVariables(), inputLine: json);
            if (!result.Succeeded || !File.Exists(report) || !File.Exists(report + ".outcome"))
                throw new InvalidDataException("Scorer did not deliver. " + result.Error.Trim());
            var outcome = File.ReadAllText(report + ".outcome");
            var body = File.ReadAllText(report);
            if (outcome != Perfect && outcome != Below || string.IsNullOrWhiteSpace(body))
                throw new InvalidDataException("Invalid scorer response.");
            return (outcome, body);
        }
        finally { scratch.Delete(recursive: true); }
    }
}
