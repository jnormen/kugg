using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Kugg.Features.Boards.Definitions;

namespace Kugg.Features.WorkspaceFolders;

/// <summary>Portable board documents. The execution layout is also the format of existing card snapshots.</summary>
internal static class WorkspaceResources
{
    internal sealed record Resource(string Board, string Kind, string Id, string Text)
    {
        public string Path => Kind switch
        {
            "Board" when Id == Board => "board.yaml",
            "Column" => $"columns/{Id}.yaml",
            "Step" => $"steps/{Id}.yaml",
            "CardType" => $"card-types/{Id}.yaml",
            "File" => Id,
            _ => throw new InvalidDataException($"Unknown resource {Kind}/{Id}.")
        };

        public string Document
        {
            get
            {
                var text = Text.ReplaceLineEndings("\n");
                // Explicit indentation keeps leading spaces in Markdown and whitespace-only files.
                var block = Kind != "File" ? "" : text.EndsWith('\n') ? " |2+" : " |2-";
                if (text.EndsWith('\n')) text = text[..^1];
                var body = string.Join('\n', text.Split('\n').Select(line => line.Length == 0 ? "" : "  " + line));
                var id = Kind == "File" ? Writer.Serialize(Id).TrimEnd() : Id;
                return $"kind: {Kind}\nboard: {Board}\nid: {id}\nspec:{block}\n{body}\n";
            }
        }
    }

    private class Identity
    {
        public string? Kind { get; set; }
        public string? Board { get; set; }
    }

    private sealed class Header : Identity
    {
        public string Id { get; set; } = "";
        public object? Spec { get; set; }
    }

    private static readonly Regex Separator = new(@"(?m)^---(?=[ \t\r\n]|$)[ \t]*(?:#[^\n]*)?(?:\r?\n|$)?");

    internal static IEnumerable<(int Offset, string Text)> Documents(string text)
    {
        static bool Content(string part) =>
            part.Split('\n').Any(line => line.Trim() is { Length: > 0 } content && !content.StartsWith('#'));
        var offset = 0;
        foreach (Match separator in Separator.Matches(text))
        {
            var part = text[offset..separator.Index];
            if (Content(part)) yield return (offset, part);
            offset = separator.Index + separator.Length;
        }
        var last = text[offset..];
        if (Content(last)) yield return (offset, last);
    }

    internal static string[] Split(string text) => Documents(text).Select(d => d.Text).ToArray();

    // YamlDotNet counts lines from the start of each document. Keep the position
    // in the author's file, even when several resources share a single file.
    internal sealed record Source(string File, int Line, string Text)
    {
        internal T Read<T>(Func<string, T> parse)
        {
            try { return parse(Text); }
            catch (YamlException error)
            {
                var line = Line + Math.Max(1, error.Start.Line) - 1;
                var column = Math.Max(1, error.Start.Column);
                var message = error.InnerException?.Message ?? error.Message;
                var unknown = Regex.Match(message, @"^Property '([a-zA-Z][a-zA-Z0-9_-]*)' not found on type");
                var hint = unknown.Success ? $"Unknown key '{unknown.Groups[1].Value}'. Check its spelling and indentation."
                    : message.StartsWith("While ", StringComparison.Ordinal) ? message
                    : "Check the field names, value types, indentation and duplicate keys.";
                throw new YamlException(error.Start, error.End, $"{File}, line {line}, column {column}: {hint}", error);
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"{File}, document starting at line {Line}: {error.Message}", error);
            }
        }
    }

    internal static IEnumerable<Source> Sources(string path)
    {
        var text = BoardDefinition.ReadText(path);
        var line = 1;
        var previous = 0;
        foreach (var (offset, document) in Documents(text))
        {
            line += text.AsSpan(previous, offset - previous).Count('\n');
            previous = offset;
            yield return new(Path.GetFileName(path), line, document);
        }
    }

    internal static Resource FromFile(string board, string path, string text)
    {
        var kind = KindFor(path);
        var id = kind switch { "Board" => board, "File" => path, _ => System.IO.Path.GetFileNameWithoutExtension(path) };
        if (kind == "Board" || kind == "Column") text = References(text, kind, portable: true);
        return new(board, kind, id, text);
    }

    internal static string KindFor(string path) => path.Split('/') switch
        {
            ["board.yaml"] => "Board",
            ["steps", var f] when IsDefinitionFile(f) => "Step",
            ["columns", var f] when IsDefinitionFile(f) => "Column",
            ["card-types", var f] when IsDefinitionFile(f) => "CardType",
            _ => "File"
        };

    private static bool IsDefinitionFile(string name) =>
        name.EndsWith(".yaml", StringComparison.Ordinal) && BoardDefinition.IsId(Path.GetFileNameWithoutExtension(name));

    private static readonly IDeserializer Reader = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance).WithDuplicateKeyChecking().WithEnforceNullability().Build();
    private static readonly IDeserializer IdentityReader = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance).IgnoreUnmatchedProperties().Build();
    private static readonly ISerializer Writer = new SerializerBuilder().WithQuotingNecessaryStrings().Build();

    // Board and column resources refer to their children by ID. The snapshot reader consumes
    // board-relative file references so a running card can use snapshots from either version.
    private static string References(string text, string kind, bool portable)
    {
        text = text.ReplaceLineEndings("\n");
        var yaml = new YamlStream();
        yaml.Load(new StringReader(text));
        if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root)
            throw new InvalidDataException($"The spec of a {kind} must be a mapping.");
        var key = kind == "Board" ? "columns" : "steps";
        if (!root.Children.TryGetValue(key, out var value) || value is not YamlSequenceNode items) return text;
        for (var index = 0; index < items.Children.Count; index++)
        {
            var item = items.Children[index];
            if (portable)
            {
                var file = item switch
                {
                    YamlMappingNode column when kind == "Board" && column.Children.Count == 1 && column.Children.TryGetValue("file", out var path) => (path as YamlScalarNode)?.Value,
                    YamlScalarNode step when kind == "Column" => step.Value,
                    _ => null
                };
                if (file != null && file.StartsWith($"./{key}/", StringComparison.Ordinal) && IsDefinitionFile(Path.GetFileName(file)) && file.Count(c => c == '/') == 2)
                    items.Children[index] = Path.GetFileNameWithoutExtension(file);
            }
            else if (item is YamlScalarNode { Value: { } id } && BoardDefinition.IsId(id))
                items.Children[index] = kind == "Board" ? new YamlMappingNode { { "file", $"./columns/{id}.yaml" } } : new YamlScalarNode($"./steps/{id}.yaml");
        }
        return DocumentText(yaml);
    }

    // Editable files must accept additional fields without opening a second YAML document.
    internal static string DocumentText(YamlStream yaml)
    {
        using var buffer = new StringWriter { NewLine = "\n" };
        yaml.Save(buffer, assignAnchors: false);
        var result = buffer.ToString().ReplaceLineEndings("\n");
        return result.EndsWith("...\n", StringComparison.Ordinal) ? result[..^4] : result;
    }

    internal static Resource Parse(string document)
    {
        var header = Reader.Deserialize<Header>(document);
        if (header?.Board is not { } board || !BoardDefinition.IsId(board) || string.IsNullOrEmpty(header.Id) ||
            (header.Kind != "File" && !BoardDefinition.IsId(header.Id)))
            throw new InvalidDataException("A board resource needs a board and an id.");
        if (header.Kind is not ("Board" or "Column" or "Step" or "CardType" or "File"))
            throw new InvalidDataException($"Unknown resource kind '{header.Kind}'.");
        if (header.Kind == "Board" && header.Id != board)
            throw new InvalidDataException($"The Board id must match board '{board}'.");
        if (header.Kind == "File" && (KindFor(header.Id) != "File" || !IsRelativePath(header.Id)))
            throw new InvalidDataException($"Invalid asset path '{header.Id}'.");
        var text = header.Kind == "File" ? header.Spec as string ?? throw new InvalidDataException("A file needs text.") : SpecText(document, header.Spec);
        if (header.Kind is "Board" or "Column") text = References(text, header.Kind, portable: false);
        return new(board, header.Kind, header.Id, text);
    }

    internal static bool IsRelativePath(string path) => path.Split('/').All(part => part is not ("" or "." or "..") &&
        !part.EndsWith('.') && !part.EndsWith(' ') && !part.Any(c => char.IsControl(c) || "<>:\"\\|?*".Contains(c)));

    private static string SpecText(string document, object? spec)
    {
        // Preserve comments and formatting when spec is the last, indented block.
        var body = Regex.Match(document.ReplaceLineEndings("\n"), @"(?m)^spec:[ \t]*\n(?<body>(?:  [^\n]*\n|\n)+)\z");
        return body.Success ? Regex.Replace(body.Groups["body"].Value, "(?m)^  ", "") : Writer.Serialize(spec);
    }

    private static Identity ReadIdentity(string document)
    {
        try { return IdentityReader.Deserialize<Identity>(document) ?? throw new YamlException("Missing workspace resource."); }
        catch (YamlException)
        {
            // Generated resources put the entire spec last, indented. A broken body
            // must still fail Parse and lint, but need not hide a clear owner during
            // removal. Never guess from a filename or accept another top-level key.
            const string spec = "\nspec:";
            var split = document.IndexOf(spec, StringComparison.Ordinal);
            if (split < 0 || document[(split + spec.Length)..].Split('\n').Skip(1).Any(line => line.Trim().Length != 0 && !line.StartsWith(' ')))
                throw;
            var header = Reader.Deserialize<Header>(document[..split]);
            if (header?.Kind is not ("Board" or "Column" or "Step" or "CardType" or "File")
                || header.Board == null || !BoardDefinition.IsId(header.Board) || string.IsNullOrEmpty(header.Id))
                throw;
            return header;
        }
    }

    internal static string? BoardIdOf(string document)
    {
        var identity = ReadIdentity(document);
        return identity.Kind is null or "Workspace" or "Connection" or "Trigger" ? null : identity.Board;
    }

    internal static bool IsTrigger(string document) => ReadIdentity(document).Kind == "Trigger";

    internal static bool IsConnection(string document) => ReadIdentity(document).Kind == "Connection";

    internal static bool IsWorkspace(string document) => ReadIdentity(document).Kind is null or "Workspace";

    internal static IEnumerable<string> YamlFiles(string folder) =>
        Directory.EnumerateFiles(folder).Where(p => Path.GetExtension(p).ToLowerInvariant() is ".yaml" or ".yml");

    internal static Dictionary<string, string[]> Files(string folder) =>
        YamlFiles(folder).ToDictionary(p => p, p => Split(BoardDefinition.ReadText(p)),
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    internal static string Join(IEnumerable<string> documents) =>
        string.Join("---\n", documents.Select(s => s.EndsWith('\n') ? s : s + "\n"));
}
