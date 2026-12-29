using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;

namespace Kugg.Features.Agents;

/// <summary>The CLI supplies data. Only the runner chooses the two delivery paths.</summary>
internal static class FinalReport
{
    internal static string Instruction(bool scored, IReadOnlyList<string> outcomes, bool tags = false) =>
        " IMPORTANT delivery override for this run. Kugg writes your report and outcome files. " +
        "Do not create those files yourself. Return only the following final response, without fences or preamble. " +
        (scored
            ? "Do inventory and --plan in each changed checkout with the assigned card directory. " +
              "Kugg supplies the context fingerprint automatically. OMIT context in BOTH plan and final JSON. Do NOT invoke --report or put report JSON in a shell. " +
              "Line 1 must be EVIDENCE. Then return a JSON array, one complete scorer input object per changed repository, " +
              "including commit, plan token and all evidence. Include repository from KUGG_REPOSITORIES if commits repeat. " +
              "Checks must cover ONLY production and test IDs, exactly once. For every other ID provide an exclusions entry with file, kind and reason. " +
              "For checks use a short exact anchor unique to one line in the file. OMIT line in checks, Kugg locates it. " +
              $"Keep exact line numbers for findings. Kugg runs the packaged scorer on stdin. If you need the owner, return {BoardDefinition.OwnerQuestion(outcomes)} on line 1 and explain on subsequent lines."
            : "Line 1 must contain just the exact outcome ID from the instructions. From line 2 give the full report." +
              (tags ? $" You cannot write the tags file. When a subject is clear, end with one line: {TagLine} name, name" : ""));

    private const string TagLine = "Tags:";

    /// <summary>Take the tags off the end of a reply, so that the report reads as one written to a file.</summary>
    internal static (string Body, string? Tags) SplitTags(string body)
    {
        var start = body.LastIndexOf('\n') + 1;
        var last = body[start..].Trim();
        return start > 0 && last.StartsWith(TagLine, StringComparison.OrdinalIgnoreCase) && body[..start].Trim() is { Length: > 0 } rest
            ? (rest, last[TagLine.Length..].Trim()) : (body, null);
    }

    internal static (string Outcome, string Body) Parse(string? text, IReadOnlyList<string> outcomes, bool scored)
    {
        if (text is not { Length: > 0 and <= 8388608 } || text.IndexOf('\n') is not > 0)
            throw new InvalidDataException("Expected a result line followed by a report.");
        var line = text.IndexOf('\n');
        var outcome = text[..line].Trim();
        var body = text[(line + 1)..].Trim();
        var question = outcome == BoardDefinition.Ask || outcome == BoardDefinition.OwnerQuestion(outcomes);
        if (body.Length == 0 || !question &&
            (scored ? outcome != "EVIDENCE" : !outcomes.Contains(outcome)))
            throw new InvalidDataException("Missing evidence, unknown outcome or empty report.");
        return (outcome, body);
    }

    internal static async Task DeliverAsync(AgentRunOptions options, string? text, ProcessRunner runner, CancellationToken token)
    {
        var path = options.ReportFile ?? throw new InvalidDataException("No report destination.");
        var (outcome, body) = Parse(text, options.Outcomes, options.Processor != null);
        if (options.Processor is { } processor && outcome == "EVIDENCE")
            (outcome, body) = await processor.VerifyAsync(options, body, runner, token);
        var tags = options.WantsTags ? SplitTags(body) : (Body: body, Tags: null);
        token.ThrowIfCancellationRequested();
        if (tags.Tags != null) AtomicFile.Write(path + CardTagging.Extension, tags.Tags + "\n");
        AtomicFile.Write(path, tags.Body + "\n");
        AtomicFile.Write(path + ".outcome", outcome + "\n");
    }
}
