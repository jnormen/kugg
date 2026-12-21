using System.Text;
using System.Text.RegularExpressions;

namespace Kugg.Features.Boards.Definitions;

public sealed record CardScenario(string Id, string Given, string When, string Then, string Verify);
public sealed record CardFieldValue(string Id, string Label, string? Icon, string? Text, List<CardScenario>? Scenarios, int? Visit = null);

internal sealed class CardTypeDefinition
{
    /// <summary>True for a title a step may give a card: one line of at most 140 user-perceived characters.</summary>
    internal static bool ValidShortTitle(string? title) =>
        !string.IsNullOrWhiteSpace(title) && !title.Contains('\n') && !title.Contains('\r')
        && (title.Length <= 140 || new System.Globalization.StringInfo(title).LengthInTextElements <= 140);

    public sealed class Field
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public string Type { get; set; } = "";
        public string Description { get; set; } = "";
        public string? Icon { get; set; }
        public string? Instructions { get; set; }
        public string? FillAt { get; set; }
        public string? Writer { get; set; }
    }

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    // Missing means the historic shorthand for this ID. An explicit empty list removes it.
    private List<string>? _aliases;
    public List<string> Aliases
    {
        get => _aliases ??= [.. BoardCompatibility.Defaults.CardTypeAliases.GetValueOrDefault(Id) ?? []];
        set => _aliases = value;
    }
    /// <summary>The text Home offers for a new job of this type. Brackets mark what the owner fills in.</summary>
    public string? Starter { get; set; }
    public List<Field> Fields { get; set; } = [];

    public static Dictionary<string, CardTypeDefinition> LoadAll(BoardDefinition board)
    {
        var result = new Dictionary<string, CardTypeDefinition>(StringComparer.Ordinal);
        foreach (var path in Files(board.Folder))
        {
            var id = Path.GetFileNameWithoutExtension(path);
            var type = BoardDefinition.Parse<CardTypeDefinition>(board.Folder, path, board.ReadSource(path));
            type.Validate(board, id);
            result.Add(id, type);
        }
        ValidateAliases(result.Values);
        return result;
    }

    internal static void ValidateAliases(IEnumerable<CardTypeDefinition> types)
    {
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var type in types)
        {
            foreach (var alias in type.Aliases)
                if (!BoardDefinition.IsId(alias) || !aliases.Add(alias))
                    throw new InvalidDataException($"Invalid or repeated alias '{alias}' for card type '{type.Id}'.");
        }
    }

    internal static string? Resolve(string id, IReadOnlyDictionary<string, CardTypeDefinition>? types)
    {
        if (types is not { Count: > 0 })
            return BoardCompatibility.Defaults.CardTypeAliases.FirstOrDefault(pair =>
                pair.Key.Equals(id, StringComparison.OrdinalIgnoreCase) || pair.Value.Contains(id, StringComparer.OrdinalIgnoreCase)).Key;
        if (types.ContainsKey(id)) return id;
        return types.Values.FirstOrDefault(type => type.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Id
            ?? types.Values.FirstOrDefault(type => type.Aliases.Contains(id, StringComparer.OrdinalIgnoreCase))?.Id;
    }

    internal static IEnumerable<string> Files(string boardFolder)
    {
        var folder = new DirectoryInfo(Path.Combine(boardFolder, "card-types"));
        if (!folder.Exists) return [];
        if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Linked workspace path: ./card-types");
        return folder.EnumerateFiles("*.yaml").Select(file => $"./card-types/{file.Name}").Order(StringComparer.Ordinal);
    }

    internal void Validate(BoardDefinition board, string id)
    {
        var path = $"./card-types/{id}.yaml";
        var ids = new HashSet<string>();
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!BoardDefinition.IsId(id) || Id != id || string.IsNullOrWhiteSpace(Name)
            || Fields.Any(f => f == null || !BoardDefinition.IsId(f.Id) || !ids.Add(f.Id)
            || string.IsNullOrWhiteSpace(f.Label) || !labels.Add(f.Label) || f.Label.Contains('\n')
            || string.IsNullOrWhiteSpace(f.Description) || f.Type is not ("markdown" or "text" or "scenarios")))
            throw new InvalidDataException($"Invalid field definition in {path}.");
        if (Starter != null && (string.IsNullOrWhiteSpace(Starter) || Starter.Contains('\n') || Starter.Contains('\r') || Starter.Length > 300))
            throw new InvalidDataException($"{path}: the starter must be one line of at most 300 characters.");
        foreach (var field in Fields)
        {
            if (field.Instructions is { } reference)
            {
                if (!reference.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"{path}: {field.Id} instructions must reference a Markdown file.");
                try { _ = board.ReadSource(reference); }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
                {
                    throw new FileNotFoundException($"{path}: missing instructions '{reference}' for {field.Id}.", reference, e);
                }
            }
            if (field.FillAt == null && field.Writer == null) continue;
            if (field.FillAt == null || !board.Steps.TryGetValue(field.FillAt, out var owner))
                throw new InvalidDataException($"{path}: {Id}.{field.Id}: unknown step '{field.FillAt}'.");
            if (!BoardDefinition.IsId(field.Writer!) || !owner.Agents.Any(m => m.Id == field.Writer && m.Action == null))
                throw new InvalidDataException($"Choose an agent in step '{field.FillAt}' for {Id}.{field.Id}.");
        }
    }

    public bool WritesFields(string step, string member) =>
        Fields.Any(f => Assigned(f, step, member));

    private static bool Assigned(Field field, string step, string member) =>
        field.FillAt == step && field.Writer == member;

    public string Instructions(string step, string member, string folder, ISet<string>? promptFiles = null)
    {
        var assigned = Fields.Where(f => Assigned(f, step, member)).ToList();
        if (assigned.Count == 0) return "";
        promptFiles?.Add($"./card-types/{Id}.yaml");
        var text = new StringBuilder($"\n## Card type: {Name} ({Id})\nRead the request and existing card values. Preserve owner-provided meaning. As part of this assignment, fill the following fields under level-two headings exactly as named.\n");
        foreach (var field in assigned)
        {
            text.AppendLine($"- ## {field.Label} ({field.Type}): {field.Description} Write this section in your report ({{{{output}}}}).");
            if (field.Instructions is { } reference)
                AppendGuidance(reference);
            if (field.Type == "scenarios")
                text.AppendLine("For each criterion write these four lines in this order:\n- AC-1 **Given** <context>\n  **When** <action>\n  **Then** <observable result>\n  Verify: <method and evidence to check>");
        }
        return text.ToString();

        void AppendGuidance(string path)
        {
            text.AppendLine(BoardDefinition.ReadText(BoardDefinition.Resolve(folder, path)));
            promptFiles?.Add(path);
        }
    }

    public List<CardFieldValue> ReadFields(string step, string member, string report)
    {
        var result = new List<CardFieldValue>();
        string? text = null;
        foreach (var field in Fields.Where(f => Assigned(f, step, member)))
        {
            text ??= BoardDefinition.ReadText(report).ReplaceLineEndings("\n");
            var sections = Regex.Matches(text, @"^## " + Regex.Escape(field.Label) + @"[ \t]*\n([\s\S]*?)(?=^## |\z)", RegexOptions.Multiline);
            if (sections.Count != 1 || string.IsNullOrWhiteSpace(sections[0].Groups[1].Value))
                throw new InvalidDataException($"{Path.GetFileName(report)} needs one populated '## {field.Label}' section for {Id}.");
            var content = sections[0].Groups[1].Value.Trim();
            if (field.Id == "title" && !ValidShortTitle(content))
                throw new InvalidDataException("A card title must be one line of at most 140 characters.");
            var scenarios = field.Type == "scenarios" ? ParseScenarios(content) : null;
            result.Add(new(field.Id, field.Label, field.Icon, scenarios == null ? content : null, scenarios));
        }
        return result;
    }

    private static List<CardScenario> ParseScenarios(string content)
    {
        var criteria = new List<CardScenario>();
        var ids = new HashSet<string>();
        foreach (var block in Regex.Split(content, @"\n(?=- AC-)"))
        {
            var parts = Regex.Match(block.Trim(), @"\A- (AC-[1-9]\d*) \*\*Given\*\* (.+)\n\s*\*\*When\*\* (.+)\n\s*\*\*Then\*\* (.+)\n\s*Verify: (.+)\z");
            if (!parts.Success || !ids.Add(parts.Groups[1].Value) || parts.Groups.Cast<Group>().Skip(2).Any(g => string.IsNullOrWhiteSpace(g.Value)))
                throw new InvalidDataException("Each acceptance criterion needs a unique AC-ID, Given, When, Then and Verify.");
            criteria.Add(new(parts.Groups[1].Value, parts.Groups[2].Value.Trim(), parts.Groups[3].Value.Trim(), parts.Groups[4].Value.Trim(), parts.Groups[5].Value.Trim()));
        }
        return criteria;
    }
}
