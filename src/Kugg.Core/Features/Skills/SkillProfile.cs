using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Memory;

namespace Kugg.Features.Skills;

/// <summary>
/// A skill or Markdown subagent parsed from <c>SKILL.md</c>. Supports both standard Agent Skills
/// (<c>name</c>, <c>description</c>) and subagent headers (<c>model</c>/<c>models</c>, <c>tools</c>,
/// <c>access</c>, <c>icon</c>, <c>skills</c>). Unknown frontmatter keys are ignored so external
/// skill or agent Markdown files load without edits.
/// </summary>
internal sealed record SkillProfile(
    string? Name,
    string? Description,
    string? Icon,
    IReadOnlyList<string> Models,
    string? Effort,
    string? Access,
    IReadOnlyList<string> Skills,
    IReadOnlyList<string> AllowedTools,
    string Body)
{
    public string? Observer { get; init; }

    /// <summary>The member leaves the worktree as it found it; the runner undoes anything else.</summary>
    public const string ReadOnly = "read-only";

    /// <summary>The member may modify the worktree.</summary>
    public const string Write = "write";

    /// <summary>Reasoning effort levels supported across agent CLIs.</summary>
    public static readonly string[] Efforts = ["low", "medium", "high", "max"];

    public static bool IsEffort(string? value) =>
        value != null && Efforts.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase);

    public static string? NormalizeEffort(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim().ToLowerInvariant();
        return Efforts.Contains(trimmed, StringComparer.Ordinal)
            ? trimmed
            : throw new InvalidDataException($"Invalid effort '{value}'. Use {string.Join(", ", Efforts)}.");
    }

    // Preserve the defaults of legacy subagents. A new tool name says nothing about
    // access: ask for a declaration when the skill is assigned to a member.
    private static readonly HashSet<string> LegacyWriteTools = new(
        ["Edit", "Write", "Bash", "NotebookEdit", "MultiEdit", "Shell", "Terminal"],
        StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> LegacyReadTools = new(["Read", "Grep", "Glob"], StringComparer.OrdinalIgnoreCase);

    private static readonly Regex ToolName = new(@"\A[A-Za-z][A-Za-z0-9_:*()\-]*\z");

    private sealed class Header
    {
        public string? Name { get; set; }
        public string? Description { get; set; }
        public string? Icon { get; set; }
        public string? Model { get; set; }
        public List<string> Models { get; set; } = [];
        public string? Effort { get; set; }
        public string? Access { get; set; }
        public string? Observer { get; set; }
        public List<string> Skills { get; set; } = [];
        public object? Tools { get; set; }
        [YamlMember(Alias = "allowed-tools")]
        public object? AllowedTools { get; set; }
    }

    private static readonly IDeserializer Yaml = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .WithDuplicateKeyChecking()
        .Build();

    public static SkillProfile Parse(string text)
    {
        var (yaml, body) = FrontMatter.Split(text);
        if (yaml == null) return new(null, null, null, [], null, null, [], [], body);
        Header header;
        try { header = Yaml.Deserialize<Header>(yaml) ?? new Header(); }
        catch (YamlException e)
        {
            throw new InvalidDataException($"Invalid skill header, line {e.Start.Line + 1}: {e.InnerException?.Message ?? e.Message}", e);
        }

        if (header.Models is null || header.Skills is null)
            throw new InvalidDataException($"Invalid {(header.Models is null ? "models" : "skills")} list in the skill header. Use [] for an empty list.");
        if (header.Access is not (null or ReadOnly or Write))
            throw new InvalidDataException($"Invalid access '{header.Access}'. Use {ReadOnly} or {Write}.");
        if (header.Observer is { } observer && (!BoardDefinition.IsId(observer) || observer.Length > 64))
            throw new InvalidDataException("Invalid observer ID.");
        var effort = NormalizeEffort(header.Effort);

        var models = new List<string>();
        if (!string.IsNullOrWhiteSpace(header.Model)) models.Add(header.Model.Trim());
        models.AddRange(header.Models.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()));
        models = [.. models.Distinct(StringComparer.Ordinal)];
        if (!models.All(BoardDefinition.ModelId))
            throw new InvalidDataException("Invalid model in the skill header.");

        var skills = header.Skills.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        if (!skills.All(SkillCatalog.IsSkillId) || skills.Distinct(StringComparer.Ordinal).Count() != skills.Count)
            throw new InvalidDataException("Invalid or repeated skill in the skill header.");

        var allowedTools = ParseToolList(header.Tools ?? header.AllowedTools);
        var access = header.Access ?? LegacyAccess(allowedTools);

        return new(
            string.IsNullOrWhiteSpace(header.Name) ? null : header.Name.Trim(),
            string.IsNullOrWhiteSpace(header.Description) ? null : header.Description.Trim(),
            string.IsNullOrWhiteSpace(header.Icon) ? null : header.Icon.Trim(),
            models,
            effort,
            access,
            skills,
            allowedTools,
            body) { Observer = header.Observer };
    }

    /// <summary>The Markdown body without its YAML header: what goes into a prompt.</summary>
    public static string Instructions(string text) => FrontMatter.Split(text).Body;

    private static string? LegacyAccess(IReadOnlyList<string> tools)
    {
        if (tools.Count == 0) return null;
        var names = tools.Select(tool => tool.Split('(')[0]);
        if (names.Any(LegacyWriteTools.Contains)) return Write;
        return names.All(LegacyReadTools.Contains) ? ReadOnly : null;
    }

    private static IReadOnlyList<string> ParseToolList(object? raw)
    {
        var items = raw switch
        {
            null => new List<string>(),
            string s => [.. s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
            IEnumerable<object> list => [.. list.Select(x => x?.ToString()?.Trim() ?? "").Where(x => x.Length > 0)],
            _ => throw new InvalidDataException("Invalid tools list in the skill header. Use a comma-separated string or a YAML list."),
        };
        if (!items.All(t => ToolName.IsMatch(t)))
            throw new InvalidDataException("Invalid tool name in the skill header.");
        return [.. items.Distinct(StringComparer.Ordinal)];
    }
}
