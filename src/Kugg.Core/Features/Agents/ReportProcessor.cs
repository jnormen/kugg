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
