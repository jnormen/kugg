using YamlDotNet.RepresentationModel;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Removal;
using Kugg.Features.Actions;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Features.Boards.Installation;

/// <summary>Packaged standalone boards and linked board sets. All are installed as editable workspace documents.</summary>
internal static class BoardTemplate
{
    private const string Definitions = "BoardTemplate/";
    private const string Assets = "BoardAsset/";
    internal const string Enterprise = "enterprise";
    internal const string Default = "dark-factory";

    private static readonly Dictionary<string, Dictionary<string, string>> Linked = Documents("EnterpriseTemplate/");
    private static readonly Dictionary<string, Dictionary<string, string>> Standalone = StandaloneBoards();

    private static Dictionary<string, Dictionary<string, string>> Documents(string prefix) =>
        Read(prefix).GroupBy(f => f.Board).ToDictionary(g => g.Key, g => g.ToDictionary(f => f.Path, f => f.Text));

    // Compose only the shipped editions. The editor, snapshots and runner receive ordinary complete YAML.
    private static Dictionary<string, Dictionary<string, string>> StandaloneBoards()
    {
        var editions = Documents(Definitions);
        var delivery = editions[Default];
        var bugs = editions["bug-factory"];
        var github = editions["github-factory"];
        foreach (var (path, text) in Linked["bug-factory"])
            if (path == "columns/diagnose.yaml"
                || path.StartsWith("card-types/", StringComparison.Ordinal))
                bugs.Add(path, text);

        foreach (var (path, text) in delivery)
        {
            // Share the card contracts and state columns, leaving specialist steps in their own edition.
            if (path.StartsWith("card-types/", StringComparison.Ordinal) ||
                path is "instructions/review-health.md" or "instructions/review.md" or "presentation.md" or "instructions.md" or "step-reference.yaml" or "columns/needs-you.yaml" or "columns/done.yaml")
                github.TryAdd(path, text);
            // Design cards share type names and titles, without the delivery board's
            // specification fields, instructions or implementation steps.
            if (path == "presentation.md") editions["ux-factory"].Add(path, text);
            if (path.StartsWith("card-types/", StringComparison.Ordinal) && path.EndsWith(".yaml", StringComparison.Ordinal))
            {
                var type = BoardDefinition.Parse<CardTypeDefinition>(Default, path, text);
                type.Fields.RemoveAll(field => field.Id != "title");
                editions["ux-factory"].Add(path, BoardYamlWriter.CardType(type));
            }
            if (!path.StartsWith("card-types/", StringComparison.Ordinal)
                && path is not ("steps/spec.yaml" or "steps/prepare.yaml" or "columns/spec.yaml"
                    or "columns/prepare.yaml" or "instructions/spec.md" or "columns/build-and-test.yaml"))
                bugs.TryAdd(path, text);
        }
        foreach (var (key, files) in Linked)
        {
            files.TryAdd("config.md", RepoConfig.BoardDefaults);
            files.TryAdd("presentation.md", delivery["presentation.md"]);
            if (key != "ux-factory") files.TryAdd("columns/needs-you.yaml", delivery["columns/needs-you.yaml"]);
            // Enterprise has one intake. The diagnostic board already defines its own handoffs.
            if (key != Default && key != "ux-factory") continue;
            // Enterprise uses the same short delivery flow with provider-neutral PR and merge skills.
            foreach (var (path, text) in key == Default ? github : editions[key])
                if (path is not ("steps/watch.yaml" or "columns/intake.yaml" or "steps/intake.yaml" or "instructions/intake.md" or "columns/approved.yaml"))
                    files.TryAdd(path, text);
        }
        // Enterprise also receives verified fixes straight at PR. Its publication carries the proof.
        var dark = Linked[Default];
        const string reviewPath = "steps/review.yaml";
        var review = BoardDefinition.Parse<StepDefinition>(Default, reviewPath, dark[reviewPath]);
        review.Inputs.Remove("result:Build evidence");
        // This edition has no CI action. Never send a pending check back to a publishing agent.
        var wait = review.Routes.Single(r => r.Outcome == "CI_PENDING");
        wait.Outcome = "WAITING";
        wait.To = review.Id;
        wait.When = "A verified required human review is pending or required checks are still running.";
        wait.DelaySeconds = 900;
        dark[reviewPath] = BoardYamlWriter.Step(review);

        // Standalone specialists classify at their own intake. In Enterprise the same
        // fields are supplied by Orchestrator before the card crosses boards.
        foreach (var key in new[] { "bug-factory", "ux-factory" })
            foreach (var path in editions[key].Keys.Where(p => p.StartsWith("card-types/", StringComparison.Ordinal)
                         && p.EndsWith(".yaml", StringComparison.Ordinal)).ToArray())
            {
                var type = BoardDefinition.Parse<CardTypeDefinition>(key, path, editions[key][path]);
                var source = BoardDefinition.Parse<CardTypeDefinition>("orchestrator", path, Linked["orchestrator"][path]);
                type.Fields[type.Fields.FindIndex(f => f.Id == "title")] = source.Fields.Single(f => f.Id == "title");
                editions[key][path] = BoardYamlWriter.CardType(type);
            }
        return editions;
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Sets { get; } =
        new Dictionary<string, IReadOnlyList<string>> { [Enterprise] = [.. Linked.Keys] };

    public static IReadOnlyList<string> BoardsOf(string template) =>
        Sets.TryGetValue(template, out var boards) ? boards : [template];

    // A linked dispatcher from an earlier Enterprise release now needs another destination.
    // Leave independent boards, local documents and explicit selections on existing boards alone.
    // A dispatcher from this release came with the destination, so a missing one was deleted.
    internal static void UpgradeLinks(WorkspaceInfo ws, List<string> templates, Dictionary<string, string> revisions)
    {
        const string added = "ux-factory";
        if (!templates.Contains(Enterprise) || !revisions.TryGetValue("orchestrator", out var previous)
            || string.IsNullOrEmpty(previous) || previous == WorkspaceTemplates.Revision(Linked["orchestrator"])
            || revisions.ContainsKey(added) || BoardRemoval.WasRemoved(ws, added)
            || Workspaces.ListedBoards(ws.Folder).Contains(added)
            || Directory.Exists(Workspaces.BoardFolder(ws, added))
            || WorkspaceResources.Files(ws.Folder).Values.SelectMany(docs => docs)
                .Any(doc => WorkspaceResources.BoardIdOf(doc) == added)) return;
        revisions.Add(added, "");
    }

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

    public static IReadOnlyList<string> Ids { get; } = [.. Standalone.Keys];

    public static IEnumerable<(string Path, string Text)> Files(string board = Default, string? displayName = null, bool frontend = false, string? installedId = null)
    {
        var additions = frontend ? Read("FrontendMembers/").Where(f => f.Board == board).ToDictionary(f => f.Path, f => f.Text) : null;
        if (!Standalone.TryGetValue(board, out var files)) yield break;
        foreach (var file in files)
        {
            var text = file.Key == "board.yaml" && (displayName ?? installedId) is { } name
                ? NamedManifest(file.Value, name, installedId) : file.Value;
            if (additions != null && additions.TryGetValue(file.Key, out var document))
                text = WithMembers(board, file.Key, text, document);
            yield return (file.Key, text);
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

    private static string NamedManifest(string text, string name, string? installedId)
    {
        var yaml = new YamlStream();
        yaml.Load(new StringReader(text));
        var root = (YamlMappingNode)yaml.Documents.Single().RootNode;
        root.Children["name"] = new YamlScalarNode(name);
        if (installedId != null) root.Children["id"] = new YamlScalarNode(installedId);
        return WorkspaceResources.DocumentText(yaml);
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
