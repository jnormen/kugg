using System.Net;
using System.Text;
using Kugg.Boards;
using Markdig;

namespace Kugg.Dashboard;

/// <summary>Reader guides shipped in this build. A workspace's editable copies belong in Skills.</summary>
internal static class SkillHandbook
{
    private static readonly Dictionary<string, PackagedSkillFile> Files = KuggSkills.GlobalFiles()
        .Concat(KuggSkills.WorkspaceFiles()).ToDictionary(file => file.RelativePath, StringComparer.Ordinal);

    public static readonly Lazy<string> Catalog = new(Render);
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

    private static string Render()
    {
        // Keep heading IDs out of the parent handbook. Many guides share the same subheadings.
        var pipeline = new MarkdownPipelineBuilder().UsePipeTables().DisableHtml().Build();
        var html = new StringBuilder();
        var skills = Files.Keys.Where(key => key.EndsWith(Guide, StringComparison.Ordinal))
            .Select(key => key[..^Guide.Length]).Order(StringComparer.Ordinal).GroupBy(id => id.Split('/')[0])
            .OrderBy(group => group.Key switch { "workflow" => 0, "review" => 1, _ => 2 });
        foreach (var group in skills)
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
            foreach (var id in group)
            {
                var name = SkillProfile.Parse(Read(id + "/SKILL.md")).Name ?? id;
                var text = Read(id + Guide);
                var lines = text.Split('\n', 2);
                var heading = lines[0].TrimStart('#', ' ').Trim();
                var body = Markdown.ToHtml(lines.ElementAtOrDefault(1) ?? "", pipeline)
                    .Replace("<h2>", "<h4>").Replace("</h2>", "</h4>");
                foreach (var file in Files.Keys.Where(key => key.StartsWith(id + "/", StringComparison.Ordinal)))
                    body = body.Replace($"href=\"{file[(id.Length + 1)..]}\"", $"href=\"{Source}{file}\"");
                html.Append($"""
                    <section class="skill-entry" id="skill/{WebUtility.HtmlEncode(id)}">
                      <h3><a href="#skill/{WebUtility.HtmlEncode(id)}"><strong>{WebUtility.HtmlEncode(name)}</strong>
                        <code>{WebUtility.HtmlEncode(id)}</code><span>{WebUtility.HtmlEncode(heading)}</span></a></h3>
                      <div hidden>{body}
                        <a href="#skill-guides">Back to skill guides</a></div>
                    </section>
                    """);
            }
            html.Append("</details>");
        }
        return html.ToString();
    }

    private static string Read(string path) => Encoding.UTF8.GetString(Files[path].Content).TrimStart('\uFEFF');
}
