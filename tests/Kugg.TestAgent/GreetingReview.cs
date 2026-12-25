using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Infrastructure.Processes;

internal static class GreetingReview
{
    // Exercise the same inventory, planning and runner-owned scoring as a real reviewer.
    internal static async Task SubmitAsync(string prompt, string job, string? rejectedGreeting)
    {
        var match = Regex.Match(prompt, @"""([^""]+/score\.py)"" --plan");
        if (!match.Success) throw new InvalidOperationException("Missing scorer in review instructions");
        async Task<JsonElement> ScoreAsync(string arguments, string? input = null)
        {
            var result = await new ProcessRunner().CaptureAsync("python3",
                $"-I -B \"{match.Groups[1].Value}\" {arguments}", Environment.CurrentDirectory, inputLine: input);
            if (!result.Succeeded) throw new InvalidOperationException(result.Combined);
            return JsonElement.Parse(result.Output);
        }

        var inventory = await ScoreAsync("");
        var commit = inventory.GetProperty("commit").GetString();
        var files = inventory.GetProperty("files").EnumerateObject().ToDictionary(
            p => int.Parse(p.Name, CultureInfo.InvariantCulture), p => p.Value.GetString()!);
        // On a later visit the docs step may already have described the delivered greeting.
        var target = File.Exists("greeting.txt") ? "greeting.txt" : "docs/greeting.md";
        var greeting = files.Single(p => p.Value == target);
        var file = greeting.Key;
        var anchor = File.ReadLines(greeting.Value).First();
        var production = file.ToString(CultureInfo.InvariantCulture);
        var docs = files.Keys.Where(id => id != file).ToArray();
        var other = string.Join(",", docs);
        var plan = await ScoreAsync($"--plan --card-dir \"{job}\"",
            JsonSerializer.Serialize(new { commit, production, tests = "", other }));
        var repair = anchor == rejectedGreeting;
        var part = new
        {
            commit, production, tests = "", other, plan = plan.GetProperty("plan"),
            exclusions = docs.Select(id => new { file = id, kind = "non-code", reason = "Supporting documentation" }),
            summary = repair ? "Correct the greeting." : "No confirmed findings.",
            evidence = "Read the greeting in the assigned revision.",
            complexity = "The greeting is literal text with no branches.",
            cohesion = "Only the greeting file defines the output.",
            checks = new[] { new { file, anchor, challenge = "Does the greeting leak the task name?", evidence = anchor } },
            findings = repair ? new[] { new
            {
                file, line = 1, kind = "task name in greeting", severity = "severe",
                impact = "Readers see the internal title.", fix = "Remove the title.", verify = "Check the first line."
            }} : [],
            resolutions = plan.GetProperty("prior").EnumerateObject().ToDictionary(
                p => p.Name, _ => "The revised greeting no longer exposes the title.")
        };
        var text = "EVIDENCE\n" + JsonSerializer.Serialize(new[] { part });
        Console.WriteLine(JsonSerializer.Serialize(new { type = "item.completed", item = new { type = "agent_message", text } }));
        Console.WriteLine("""{"type":"turn.completed","usage":{"input_tokens":88,"cached_input_tokens":50,"output_tokens":12}}""");
    }
}
