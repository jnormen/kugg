using System.Text.RegularExpressions;
using Kugg.Features.Skills;

namespace Kugg.Features.Boards.Definitions;

/// <summary>Puts together what an agent is told from the board's files and resolved skills:
/// global/workspace/board skills, board/column/step instructions, and supporting skills.</summary>
internal static class StepPrompts
{
    /// <summary><c>{{skill:name}}</c> or <c>{{skill:folder/name}}</c> in a board file: a prompt gets that skill's folder in its place.</summary>
    public static readonly Regex SkillPlaceholder = new(@"\{\{skill:([\w-]+(?:/[\w-]+)?)\}\}");

    /// <summary>The skill files a member is told to open before it applies them.</summary>
    internal static IReadOnlyList<string> SupportingSkillFiles(BoardDefinition definition, StepMember member) =>
        [.. member.SupportingSkills().Select(id => ResolveSkillFile(definition, id).Replace('\\', '/'))];

    public static string AgentInstructions(BoardDefinition definition, StepMember member, ISet<string>? promptFiles = null,
        Action<string, string, string>? measure = null)
    {
        var supporting = SupportingSkillFiles(definition, member);
        var assigned = supporting.Count == 0 ? "" :
            "Use the following assigned skills where applicable. Open the skill file before applying it:\n" + string.Join("\n", supporting) + "\n\n";
        var hasPresentation = File.Exists(Path.Combine(definition.Folder, "presentation.md"));
        var presentation = hasPresentation
            ? File.ReadAllText(BoardDefinition.Resolve(definition.Folder, "./presentation.md"))
            : "Lead a human decision with the question, choices and recommendation, followed by evidence.";
        if (hasPresentation) promptFiles?.Add("./presentation.md");
        var parts = new List<string>();
        if (member.AllowedTools.Count > 0)
            parts.Add($"Limit your work to the declared capabilities ({string.Join(", ", member.AllowedTools)}). " +
                "Use the report channel for requested outputs. If a necessary check is unavailable, state what evidence is missing.");
        if (member.ColumnInstructions is { } column) parts.Add(Instructions(definition, column, promptFiles: promptFiles).Trim());
        if (member.StepInstructions is { } shared) parts.Add(Instructions(definition, shared, promptFiles: promptFiles).Trim());
        if (member.Skill is { Length: > 0 } primary)
        {
            var body = SkillInstructions(definition, primary, promptFiles: promptFiles, measure: measure).Trim();
            if (body.Length > 0) parts.Add(body);
        }
        if (member.Instructions.Length > 0)
        {
            var raw = definition.ReadSource(member.Instructions);
            promptFiles?.Add(member.Instructions);
            var text = ExpandSkillPlaceholders(definition, raw, null);
            if (member.InstructionsSkill() is { } inline)
            {
                text = SkillProfile.Instructions(text);
                measure?.Invoke(inline, raw, text.Trim());
            }
            parts.Add(text.Trim());
        }
        var instructions = string.Join("\n\n", parts.Where(p => p.Length > 0));
        return assigned + BoardInstructions(definition, promptFiles: promptFiles) + instructions + "\n\nWorkspace presentation guidelines:\n" + presentation;
    }

    /// <summary>What the board is for, from the file <c>board.yaml</c> names: the context every agent on
    /// it reads first. Empty when the board names none.</summary>
    public static string BoardInstructions(BoardDefinition definition, ISet<string>? referencedSkills = null, ISet<string>? promptFiles = null, Dictionary<string, HashSet<string>>? includes = null)
    {
        if (definition.Board.Instructions is not { } path) return "";
        var text = Instructions(definition, path, referencedSkills, promptFiles, includes).Trim();
        return text.Length == 0 ? ""
            : "About this board — what it is for. Your own instructions below say what to do in this step and win where they are more specific.\n\n"
              + text + "\n\n";
    }

    public static string Instructions(BoardDefinition definition, string reference, ISet<string>? referencedSkills = null, ISet<string>? promptFiles = null, Dictionary<string, HashSet<string>>? includes = null)
    {
        var text = definition.ReadSource(reference);
        promptFiles?.Add(reference);
        return ExpandSkillPlaceholders(definition, text, referencedSkills);
    }

    /// <summary>The body of a primary skill, with its <c>{{skill:...}}</c> placeholders expanded.</summary>
    public static string SkillInstructions(BoardDefinition definition, string skillId, ISet<string>? referencedSkills = null, ISet<string>? promptFiles = null,
        Action<string, string, string>? measure = null)
    {
        var entry = definition.ResolveSkill(skillId)
            ?? throw new InvalidDataException($"{definition.Folder}: Unknown skill '{skillId}'.");
        promptFiles?.Add($"./skills/{skillId}/SKILL.md");
        var raw = BoardDefinition.ReadText(entry.SkillFile);
        var text = ExpandSkillPlaceholders(definition, SkillProfile.Instructions(raw), referencedSkills);
        measure?.Invoke(skillId, raw, text.Trim());
        return text;
    }

    private static string ExpandSkillPlaceholders(BoardDefinition definition, string text, ISet<string>? referencedSkills) =>
        SkillPlaceholder.Replace(text, m =>
        {
            var id = m.Groups[1].Value;
            referencedSkills?.Add(id);
            return Path.GetDirectoryName(ResolveSkillFile(definition, id))!.Replace('\\', '/');
        });

    private static string ResolveSkillFile(BoardDefinition definition, string id) =>
        definition.ResolveSkill(id)?.SkillFile
        ?? BoardDefinition.Resolve(definition.Folder, $"./skills/{id}/SKILL.md");

    public static SortedSet<string> ReferencedSkills(BoardDefinition definition, StepMember agent, Dictionary<string, HashSet<string>>? includes = null)
    {
        var skills = new SortedSet<string>(StringComparer.Ordinal);
        BoardInstructions(definition, skills, includes: includes);
        if (agent.ColumnInstructions is { } column) Instructions(definition, column, skills, includes: includes);
        if (agent.StepInstructions is { } shared) Instructions(definition, shared, skills, includes: includes);
        if (agent.Skill is { Length: > 0 } primary)
        {
            skills.Add(primary);
            if (definition.ResolveSkill(primary) != null)
                SkillInstructions(definition, primary, skills);
        }
        if (agent.Instructions.Length > 0) Instructions(definition, agent.Instructions, skills, includes: includes);
        if (agent.InstructionsSkill() is { } name) skills.Add(name);
        return skills;
    }
}
