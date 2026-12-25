using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Processes;

namespace Kugg.Features.Agents;

/// <summary>A declared processor selects packaged code only. The assignment owns its two route IDs.</summary>
internal sealed record ReportProcessor(string Perfect, string Below, bool SinceBase)
{
    internal static ReportProcessor Resolve(string id, string assignment)
    {
        if (id != "repository-score") throw new InvalidDataException("Unknown report processor.");
        var policy = Regex.Matches(assignment,
            @"(?m) --perfect ([a-zA-Z0-9_][a-zA-Z0-9_-]*) --below ([a-zA-Z0-9_][a-zA-Z0-9_-]*)( --since-base)?[ \t]*\r?$");
        if (policy.Count != 1) throw new InvalidDataException("Declare one --perfect and --below pair for the scorer.");
        var groups = policy[0].Groups;
        return new(groups[1].Value, groups[2].Value, groups[3].Success);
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
            foreach (var file in KuggSkills.FilesFor("review/repository-health"))
                File.WriteAllBytes(Path.Combine(scratch.FullName, Path.GetFileName(file.RelativePath)), file.Content);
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
