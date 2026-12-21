using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Evaluation.Prompts;

/// <summary>Instruction characters in the prompt itself and in the skill files it tells the member to open.
/// Repeats count paragraphs the member receives more than once across both.</summary>
internal sealed record MemberPrompt(string Template, string Board, string Step, string Member, int Chars, int SkillsToOpen,
    int SkillChars, IReadOnlyList<RepeatedParagraph> Repeats, IReadOnlyList<string> MissingSkills)
{
    public int Tokens => Chars / 4;
    public int SkillTokens => SkillChars / 4;
    public int RepeatedChars => Repeats.Sum(r => r.Text.Length * (r.Count - 1));
}

internal readonly record struct RepeatedParagraph(string Text, int Count);

/// <summary>Measures the instructions every member of every shipped template receives, without running an agent.</summary>
internal static partial class PromptReport
{
    // Short lines such as headings or list markers repeat by design. Only whole paragraphs count.
    private const int MinimumParagraph = 60;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex ParagraphBreak();

    public static int Run()
    {
        using var home = new TemporaryHome();
        var prompts = new List<MemberPrompt>();
        foreach (var template in BoardTemplate.Ids.Concat(BoardTemplate.Sets.Keys).Distinct(StringComparer.Ordinal))
            prompts.AddRange(Measure(template));
        Console.WriteLine(Markdown(prompts));
        return prompts.Any(p => p.MissingSkills.Count > 0) ? 1 : 0;
    }

    private static IEnumerable<MemberPrompt> Measure(string template)
    {
        var workspace = WorkspaceSetup.Create(template, template: template);
        foreach (var board in Workspaces.Boards(workspace))
        {
            var definition = BoardDefinition.Load(Workspaces.BoardFolder(workspace, board));
            foreach (var step in definition.Steps.Values.Where(s => !s.Disabled))
            foreach (var member in step.Agents)
            {
                var prompt = StepPrompts.AgentInstructions(definition, member);
                var files = StepPrompts.SupportingSkillFiles(definition, member);
                var skills = files.Where(File.Exists).Select(File.ReadAllText).ToList();
                yield return new(template, board, step.Id, member.Id, prompt.Length, skills.Count, skills.Sum(s => s.Length),
                    Repeats([prompt, .. skills]), [.. files.Where(f => !File.Exists(f))]);
            }
        }
    }

    /// <summary>Paragraphs that occur more than once across the texts, compared without surrounding whitespace.</summary>
    internal static IReadOnlyList<RepeatedParagraph> Repeats(IEnumerable<string> texts) =>
        [.. texts.SelectMany(t => ParagraphBreak().Split(t.Replace("\r\n", "\n", StringComparison.Ordinal)))
            .Select(p => Whitespace().Replace(p, " ").Trim())
            .Where(p => p.Length >= MinimumParagraph)
            .GroupBy(p => p, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => new RepeatedParagraph(g.Key, g.Count()))];

    internal static string Markdown(IReadOnlyList<MemberPrompt> prompts)
    {
        var text = new StringBuilder();
        text.AppendLine("| Template | Board | Step | Member | Prompt ~tokens | Skills to open | Skill ~tokens | Repeated ~tokens |");
        text.AppendLine("| --- | --- | --- | --- | ---: | ---: | ---: | ---: |");
        foreach (var p in prompts)
            text.AppendLine(CultureInfo.InvariantCulture, $"| {p.Template} | {p.Board} | {p.Step} | {p.Member} | {p.Tokens} | {p.SkillsToOpen} | {p.SkillTokens} | {p.RepeatedChars / 4} |");
        text.AppendLine();
        text.AppendLine("| Template | Members | Prompt ~tokens per member | Skill ~tokens per member | Repeated ~tokens |");
        text.AppendLine("| --- | ---: | ---: | ---: | ---: |");
        foreach (var template in prompts.GroupBy(p => p.Template, StringComparer.Ordinal))
            text.AppendLine(CultureInfo.InvariantCulture,
                $"| {template.Key} | {template.Count()} | {template.Sum(p => p.Tokens) / template.Count()} | {template.Sum(p => p.SkillTokens) / template.Count()} | {template.Sum(p => p.RepeatedChars) / 4} |");
        text.AppendLine();
        text.AppendLine("Tokens are estimated as characters / 4. The prompt here is the member's instructions and assigned skills. "
            + "Each run also gets a brief with the card, the language preface, board memory and card-type fields, and the agent CLI adds its own system prompt.");
        foreach (var p in prompts.Where(p => p.MissingSkills.Count > 0))
            text.AppendLine(CultureInfo.InvariantCulture, $"- Missing skill files for {p.Template} / {p.Step} / {p.Member}: {string.Join(", ", p.MissingSkills)}");
        var repeated = prompts.SelectMany(p => p.Repeats.Select(r => (p.Member, r))).GroupBy(x => x.r.Text, StringComparer.Ordinal)
            .OrderByDescending(g => g.Key.Length * g.Sum(x => x.r.Count - 1)).Take(10).ToList();
        if (repeated.Count == 0) return text.ToString();
        text.AppendLine();
        text.AppendLine("Repeated paragraphs, most repeated text first:");
        foreach (var group in repeated)
            text.AppendLine(CultureInfo.InvariantCulture, $"- {group.Count()} members: {group.Key[..Math.Min(group.Key.Length, 120)]}");
        return text.ToString();
    }
}
