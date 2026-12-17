using YamlDotNet.RepresentationModel;

namespace Kugg.Boards;

/// <summary>Packaged standalone boards and linked board sets. All are installed as editable workspace documents.</summary>
internal static class BoardTemplate
{
    private const string Definitions = "BoardTemplate/";
    private const string Assets = "BoardAsset/";
    internal const string Enterprise = "enterprise";
    internal const string Default = "dark-factory";

    /// <summary>Every file of the template: its path below the board folder, with <c>/</c> between
    /// the segments, and its text.</summary>
    private static readonly (string Board, string Path, string Text)[] Packaged = [.. Read(Definitions)];
    private static readonly Dictionary<string, Dictionary<string, string>> Linked = EnterpriseBoards();

    // A linked set is one choice. Importing any of its boards alone could leave dangling handoffs.
    private static Dictionary<string, Dictionary<string, string>> EnterpriseBoards()
    {
        var boards = Read("EnterpriseTemplate/").GroupBy(f => f.Board)
            .ToDictionary(g => g.Key, g => g.ToDictionary(f => f.Path, f => f.Text));
        foreach (var (key, files) in boards)
        {
            files.TryAdd("config.md", RepoConfig.BoardDefaults);
            // Share delivery definitions with the standalone edition. The entry documents belong
            // only to that edition. Files explicitly supplied in the set take precedence.
            foreach (var file in Packaged)
                if (file.Path is "presentation.md" or "columns/needs-you.yaml" ||
                    file.Board == key && file.Path is not ("columns/intake.yaml" or "steps/intake.yaml" or "instructions/intake.md"))
                    files.TryAdd(file.Path, file.Text);
        }
        return boards;
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Sets { get; } =
        new Dictionary<string, IReadOnlyList<string>> { [Enterprise] = [.. Linked.Keys] };

    public static IReadOnlyList<string> BoardsOf(string template) =>
        Sets.TryGetValue(template, out var boards) ? boards : [template];

    public static IEnumerable<(string Board, Dictionary<string, string> Files)> Materialize(string template, bool demo)
    {
        if (template == Enterprise)
        {
            foreach (var (board, files) in Linked) yield return (board, new(files));
            yield break;
        }
        var name = demo ? $"demo-{template}" : null;
        var standalone = Files(template, name).ToDictionary(f => f.Path, f => f.Text);
        standalone.TryAdd("config.md", RepoConfig.BoardDefaults);
        yield return (template, standalone);
    }

    public static IReadOnlyList<string> Ids { get; } = [.. Packaged.Where(f => f.Path == "board.yaml").Select(f => f.Board)];

    public static IEnumerable<(string Path, string Text)> Files(string board = Default, string? displayName = null, bool frontend = false)
    {
        var additions = frontend ? Read("FrontendMembers/").Where(f => f.Board == board).ToDictionary(f => f.Path, f => f.Text) : null;
        foreach (var file in Packaged.Where(f => f.Board == board))
        {
            var text = file.Path == "board.yaml" && displayName != null ? NamedManifest(file.Text, displayName) : file.Text;
            if (additions != null && additions.TryGetValue(file.Path, out var document))
                text = WithMembers(board, file.Path, text, document);
            yield return (file.Path, text);
        }
    }

    // Only the packaged template supplies the optional members. Installed boards have plain editable steps.
    internal static string WithMembers(string board, string path, string text, string document)
    {
        var step = BoardDefinition.Parse<StepDefinition>(board, path, text);
        var extra = BoardDefinition.Parse<StepDefinition>(board, path, document);
        foreach (var member in extra.Agents)
            if (!step.Agents.Any(m => m.Skill == member.Skill && m.Id == member.Id))
                step.Agents.Add(member);
        return BoardYamlWriter.Step(step);
    }

    private static string NamedManifest(string text, string name)
    {
        var yaml = new YamlStream();
        yaml.Load(new StringReader(text));
        ((YamlMappingNode)yaml.Documents.Single().RootNode).Children["name"] = new YamlScalarNode(name);
        using var writer = new StringWriter { NewLine = "\n" };
        yaml.Save(writer, assignAnchors: false);
        return writer.ToString();
    }

    private static IEnumerable<(string Board, string Path, string Text)> Read(string prefix)
    {
        var assembly = typeof(BoardTemplate).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames().Order(StringComparer.Ordinal))
        {
            if (!resource.StartsWith(prefix, StringComparison.Ordinal) &&
                !(prefix == Definitions && resource.StartsWith(Assets, StringComparison.Ordinal))) continue;
            using var stream = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"Missing embedded resource {resource}.");
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            if (resource.StartsWith(Assets, StringComparison.Ordinal))
            {
                var path = resource[Assets.Length..].Replace('\\', '/');
                var separator = path.IndexOf('/');
                yield return (path[..separator], path[(separator + 1)..], text);
                continue;
            }
            foreach (var document in WorkspaceResources.Split(text))
            {
                var item = WorkspaceResources.Parse(document);
                yield return (item.Board, item.Path, item.Text);
            }
        }
    }
}
