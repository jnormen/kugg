using YamlDotNet.RepresentationModel;

namespace Kugg.Boards;

/// <summary>The board a new workspace starts with, shipped inside the CLI as embedded resources.</summary>
internal static class BoardTemplate
{
    private const string Definitions = "BoardTemplate/";
    private const string Assets = "BoardAsset/";

    /// <summary>Every file of the template: its path below the board folder, with <c>/</c> between
    /// the segments, and its text.</summary>
    private static readonly Lazy<(string Board, string Path, string Text)[]> Packaged = new(() => Read().ToArray());

    public static IReadOnlyList<string> Ids => [.. Packaged.Value.Where(f => f.Path == "board.yaml").Select(f => f.Board)];

    public static IEnumerable<(string Path, string Text)> Files(string board = "dark-factory", string? displayName = null) =>
        Packaged.Value.Where(f => f.Board == board).Select(f => (f.Path,
            f.Path == "board.yaml" && displayName != null ? NamedManifest(f.Text, displayName) : f.Text));

    private static string NamedManifest(string text, string name)
    {
        var yaml = new YamlStream();
        yaml.Load(new StringReader(text));
        ((YamlMappingNode)yaml.Documents.Single().RootNode).Children["name"] = new YamlScalarNode(name);
        using var writer = new StringWriter { NewLine = "\n" };
        yaml.Save(writer, assignAnchors: false);
        return writer.ToString();
    }

    private static IEnumerable<(string Board, string Path, string Text)> Read()
    {
        var assembly = typeof(BoardTemplate).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith(Definitions, StringComparison.Ordinal) && !resource.StartsWith(Assets, StringComparison.Ordinal)) continue;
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
