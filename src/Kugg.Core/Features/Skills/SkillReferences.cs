using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Kugg.Features.Boards.Definitions;

namespace Kugg.Features.Skills;

internal sealed record SkillReference(string Path, string? Context, int Line);
internal sealed record SkillDocument(string Path, string Source, IReadOnlyList<SkillReference> References);

internal static class SkillReferences
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().Build();
    private static readonly HashSet<string> TextFiles =
    [
        with(StringComparer.OrdinalIgnoreCase),
        ".md", ".txt", ".yaml", ".yml", ".json", ".toml", ".cs", ".ts", ".js", ".py", ".ps1", ".sh", ".xml", ".html", ".css"
    ];

    // Every hop must be present in the previous document. A file parameter alone never grants access.
    public static SkillDocument Read(string folder, string skill, string[] trail, IReadOnlySet<string> installed)
    {
        if (!installed.Contains(skill) || trail.Length > 32) throw new InvalidDataException("Invalid skill reference trail.");
        var resolve = SkillCatalog.Resolver(folder);
        var document = Open(resolve, $"{skill}/SKILL.md", installed);
        foreach (var next in trail)
        {
            if (!document.References.Any(reference => reference.Path == next))
                throw new InvalidDataException("This file is no longer referenced by the preceding document.");
            document = Open(resolve, next, installed);
        }
        return document;
    }

    // Follow the same validated links as the inspector, reading each Markdown file once even in a cycle.
    public static Dictionary<string, string[]> Connections(string folder, IEnumerable<string> installed)
    {
        var resolve = SkillCatalog.Resolver(folder);
        var links = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var skills = installed.ToHashSet(StringComparer.Ordinal);
        var pending = new Queue<string>(skills.Select(skill => $"{skill}/SKILL.md"));
        while (pending.TryDequeue(out var path))
        {
            if (!links.TryAdd(path, [])) continue;
            links[path] = LinksOf(resolve, path, skills);
            foreach (var target in links[path].Where(target => target.EndsWith(".md", StringComparison.OrdinalIgnoreCase)))
                pending.Enqueue(target);
        }
        return links;
    }

    /// <summary>What one file links to; none when it is missing or unreadable: a leaf on the map.</summary>
    private static string[] LinksOf(Func<string, SkillEntry?> resolve, string path, IReadOnlySet<string> installed)
    {
        try { return [.. Open(resolve, path, installed).References.Select(r => r.Path)]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return []; }
    }

    private static SkillDocument Open(Func<string, SkillEntry?> resolve, string relative, IReadOnlySet<string> installed)
    {
        var file = ResolveSkillPath(resolve, relative, installed)
            ?? throw new InvalidDataException($"Unknown skill file '{relative}'.");
        if (new FileInfo(file).Length > 1024 * 1024) throw new InvalidDataException("This file exceeds the 1 MiB preview limit.");
        var source = File.ReadAllText(file);
        return file.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            ? new(relative, source, ReferencesIn(source, relative, resolve, installed))
            : new(relative, source, []);
    }

    /// <summary>Resolve a relative path like <c>workflow/build/SKILL.md</c> or <c>review/observability-review/signal-bars.md</c>
    /// against Board &gt; Workspace &gt; Global skill roots.</summary>
    private static string? ResolveSkillPath(Func<string, SkillEntry?> resolve, string relative, IReadOnlySet<string> installed)
    {
        var skillId = MatchingSkillId(relative, installed);
        if (skillId == null) return null;
        var entry = resolve(skillId);
        if (entry == null) return null;
        var subPath = relative[(skillId.Length + 1)..];
        try
        {
            var candidate = BoardDefinition.Resolve(entry.Directory, "./" + subPath);
            return File.Exists(candidate) ? candidate : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static string? MatchingSkillId(string relative, IReadOnlySet<string> installed)
    {
        var parts = relative.Split('/');
        if (parts.Length >= 3)
        {
            var two = $"{parts[0]}/{parts[1]}";
            if (installed.Contains(two)) return two;
        }
        return parts.Length >= 2 && installed.Contains(parts[0]) ? parts[0] : null;
    }

    /// <summary>The files a Markdown document links to or names in code, once each, in order.</summary>
    private static List<SkillReference> ReferencesIn(string source, string relative, Func<string, SkillEntry?> resolve, IReadOnlySet<string> installed)
    {
        var lines = source.ReplaceLineEndings("\n").Split('\n');
        var references = new Dictionary<string, SkillReference>(StringComparer.Ordinal);
        foreach (var inline in Markdown.Parse(source, Pipeline).Descendants<Inline>())
        {
            if (TargetOf(inline) is not { } target || ResolveTarget(resolve, installed, relative, target) is not { } path
                || references.ContainsKey(path)) continue;
            references.Add(path, new(path, ContextOf(inline, lines, target), inline.Line + 1));
        }
        return [.. references.Values];
    }

    /// <summary>The file a link or an inline code span names, or null for anything else.</summary>
    private static string? TargetOf(Inline inline) => inline switch
    {
        LinkInline { IsImage: false, Url: { } url } => Uri.UnescapeDataString(url.Split('#', '?')[0]),
        CodeInline code => code.Content,
        _ => null
    };

    /// <summary>What a reference is for: a link's title, else the cell after it in a reference table,
    /// which often says when to use the file.</summary>
    private static string? ContextOf(Inline inline, string[] lines, string target)
    {
        var context = inline is LinkInline link ? link.Title : null;
        if (!string.IsNullOrWhiteSpace(context)) return context;
        var line = inline.Line >= 0 && inline.Line < lines.Length ? lines[inline.Line].Trim() : "";
        var cellEnd = line.IndexOf('|', Math.Max(0, line.IndexOf(target, StringComparison.Ordinal)));
        return line.StartsWith('|') && cellEnd > 0 ? line[(cellEnd + 1)..].Trim().TrimEnd('|').Trim() : context;
    }

    /// <summary>A target relative to the document that names it, as a path below the skills folder,
    /// or null when it is not a text file of an installed skill that exists inside the folder.</summary>
    private static string? ResolveTarget(Func<string, SkillEntry?> resolve, IReadOnlySet<string> installed, string from, string target)
    {
        if (target.Length is 0 or > 512 || !TextFiles.Contains(Path.GetExtension(target))) return null;
        if (Combine(from, target) is not { Count: >= 2 } parts) return null;
        var relative = string.Join('/', parts);
        try { return ResolveSkillPath(resolve, relative, installed) != null ? relative : null; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The segments of <paramref name="target"/> taken from the folder of <paramref name="from"/>,
    /// or null when it climbs above the skills folder or has a segment no skill file may have.</summary>
    internal static List<string>? Combine(string from, string target)
    {
        var parts = from.Split('/').SkipLast(1).ToList();
        foreach (var segment in target.Split('/'))
        {
            if (segment == ".") continue;
            if (segment == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count - 1);
            }
            else if (IsPlainSegment(segment)) parts.Add(segment);
            else return null;
        }
        return parts;
    }

    /// <summary>A file or folder name with nothing a path could hide behind: no leading dot, no
    /// trailing dot or space, only letters, digits, '_', '-', '.' and spaces.</summary>
    private static bool IsPlainSegment(string segment) =>
        segment.Length > 0 && segment[0] != '.' && !segment.EndsWith('.') && segment == segment.Trim()
        && segment.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ' ');
}
