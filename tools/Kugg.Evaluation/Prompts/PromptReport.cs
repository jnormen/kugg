using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Evaluation.Prompts;

/// <summary>What a member of a shipped board is told before it does anything, and which paragraphs it is told twice.</summary>
/// <summary>Instruction characters in the prompt itself and in the skill files it tells the member to open.
/// Repeats count paragraphs the member receives more than once across both.</summary>
internal sealed record MemberPrompt(string Template, string Board, string Step, string Member, int Chars, int SkillsToOpen,
    int SkillChars, IReadOnlyList<RepeatedParagraph> Repeats)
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
    private const string AssignedSkills = "Open the skill file before applying it:";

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
        return 0;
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
                var skills = SkillsToOpen(prompt).Where(File.Exists).Select(File.ReadAllText).ToList();
                yield return new(template, board, step.Id, member.Id, prompt.Length, skills.Count, skills.Sum(s => s.Length),
                    Repeats([prompt, .. skills]));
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

    /// <summary>Skill files the prompt asks the agent to open, each of which costs a read before work starts.</summary>
    internal static IReadOnlyList<string> SkillsToOpen(string prompt)
    {
        var start = prompt.IndexOf(AssignedSkills, StringComparison.Ordinal);
        if (start < 0) return [];
        return prompt[(start + AssignedSkills.Length)..].TrimStart('\r', '\n').Split("\n\n", 2)[0]
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    internal static string Markdown(IReadOnlyList<MemberPrompt> prompts)
    {
        var text = new StringBuilder();
        text.AppendLine("| Template | Board | Step | Member | Prompt ~tokens | Skills to open | Skill ~tokens | Repeated ~tokens |");
        text.AppendLine("| --- | --- | --- | --- | ---: | ---: | ---: | ---: |");
        foreach (var p in prompts)
            text.AppendLine(CultureInfo.InvariantCulture, $"| {p.Template} | {p.Board} | {p.Step} | {p.Member} | {p.Tokens} | {p.SkillsToOpen} | {p.SkillTokens} | {p.RepeatedChars / 4} |");
        text.AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture, $"{prompts.Count} members. In total {prompts.Sum(p => p.Tokens)} prompt tokens and {prompts.Sum(p => p.SkillTokens)} tokens in skill files to open, {prompts.Sum(p => p.RepeatedChars) / 4} of them repeated. Tokens are estimated as characters / 4. The runner adds a brief for each run, and the agent CLI adds its own system prompt.");
        var repeated = prompts.SelectMany(p => p.Repeats).GroupBy(r => r.Text, StringComparer.Ordinal)
            .OrderByDescending(g => g.Key.Length * g.Count()).Take(10).ToList();
        if (repeated.Count == 0) return text.ToString();
        text.AppendLine();
        text.AppendLine("Repeated paragraphs, largest first:");
        foreach (var group in repeated)
            text.AppendLine(CultureInfo.InvariantCulture, $"- {group.Count()} prompts: {group.Key[..Math.Min(group.Key.Length, 120)]}");
        return text.ToString();
    }
}
