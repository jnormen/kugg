using System.Net;
using System.Text;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Markdig;

namespace Kugg.Dashboard.Features.Guide;

/// <summary>Reader guides shipped in this build. A workspace's editable copies belong in Skills.</summary>
internal static class SkillHandbook
{
    private static readonly Dictionary<string, PackagedSkillFile> Files = KuggSkills.GlobalFiles()
        .Concat(KuggSkills.WorkspaceFiles()).ToDictionary(file => file.RelativePath, StringComparer.Ordinal);

    private const string Source = "/guide/source/skills/";
    private const string Guide = "/GUIDE.md";

    public static string LocalLinks(string markdown)
    {
        foreach (var key in Files.Keys)
        {
            var path = key.StartsWith("guidelines/", StringComparison.Ordinal)
                ? "Guidelines/" + key["guidelines/".Length..] : "Skills/" + key;
            var url = key.EndsWith(Guide, StringComparison.Ordinal) ? "#skill/" + key[..^Guide.Length] : Source + key;
            markdown = markdown.Replace($"(../src/Kugg.Core/Boards/{path})", $"({url})");
        }
        return markdown;
    }

    public static PackagedSkillFile? Find(string path) => Files.GetValueOrDefault(path);

    public static IEnumerable<Handbook.Topic> Readers()
    {
        var pipeline = new MarkdownPipelineBuilder().UsePipeTables().DisableHtml().Build();
        foreach (var key in Files.Keys.Order(StringComparer.Ordinal))
        {
            if (!key.EndsWith(Guide, StringComparison.Ordinal)) continue;
            var id = key[..^Guide.Length];
            var name = SkillProfile.Parse(Read(id + "/SKILL.md")).Name ?? id;
            var text = Read(id + Guide);
            var lines = text.Split('\n', 2);
            var heading = lines[0].TrimStart('#', ' ').Trim();
            var body = Markdown.ToHtml(lines.ElementAtOrDefault(1) ?? "", pipeline);
            foreach (var file in Files.Keys.Where(path => path.StartsWith(id + "/", StringComparison.Ordinal)))
                body = body.Replace($"href=\"{file[(id.Length + 1)..]}\"", $"href=\"{Source}{file}\"");
            var intro = $"<code>{WebUtility.HtmlEncode(id)}</code><p class=\"lead\">{WebUtility.HtmlEncode(heading)}</p>";
            yield return new("skill/" + id, name, intro + body, id.Split('/')[0], Question: heading);
        }
    }

    public static string Directory(IEnumerable<Handbook.Topic> guides)
    {
        var html = new StringBuilder("<div id=\"skill-results\" class=\"directory\">");
        foreach (var group in guides.GroupBy(p => p.Group)
            .OrderBy(group => group.Key switch { "workflow" => 0, "review" => 1, _ => 2 }))
        {
            var title = group.Key switch
            {
                "workflow" => "Work on a card",
                "review" => "Review a change",
                "experts" => "Ask an expert",
                "docs" => "Write requirements and documentation",
                "guidelines" => "Follow project conventions",
                _ => group.Key
            };
            html.Append($"<details><summary>{WebUtility.HtmlEncode(title)} <span>{group.Count()}</span></summary>");
            foreach (var guide in group)
                html.Append($"""
                    <a class="skill-entry" href="{guide.Url}" data-id="{WebUtility.HtmlEncode(guide.Id)}">
                      <strong>{WebUtility.HtmlEncode(guide.Title)}</strong> <code>{WebUtility.HtmlEncode(guide.Id[6..])}</code>
                      <span>{WebUtility.HtmlEncode(guide.Question)}</span>
                    </a>
                    """);
            html.Append("</details>");
        }
        return html.Append("</div>").ToString();
    }

    private static string Read(string path) => Encoding.UTF8.GetString(Files[path].Content).TrimStart('\uFEFF');
}
