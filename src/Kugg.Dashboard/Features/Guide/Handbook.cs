using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Kugg.Dashboard.Infrastructure.Hosting;
using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Guide;

/// <summary>One address and one HTML document per task, reference topic or packaged reader guide.</summary>
internal static class Handbook
{
    internal sealed record Topic(string Id, string Title, string Body, string Group, string Icon = "docs",
        string? Question = null)
    {
        public string SearchText { get; } = WebUtility.HtmlDecode(Regex.Replace(Body, "<[^>]+>", " "));
        public string Url => "/guide/wiki/" + Id;
        public string Link => $"<a href=\"{Url}\">{WebUtility.HtmlEncode(Title)}</a>";
    }

    private const string Reference = "reference";
    private const string Skills = "skill-guides";
    private static readonly (string Id, string Title, string Icon)[] Contents =
    [
        ("intro", "Introduction", "context"),
        ("setup", "Set up a board", "board"),
        ("columns", "Columns", "columns"),
        ("steps", "Steps", "bot"),
        ("routes", "Routes & approvals", "decision"),
        ("triggers", "Triggers", "trigger"),
        ("connections", "Connections", "link"),
        ("templates", "Templates", "layers"),
        ("enterprise", "Enterprise", "intake"),
        ("dark-factory", "Dark Factory", "build"),
        ("improvements", "Improvements", "observability"),
        ("optimize-flows", "Optimize flows", "observability"),
        ("evaluate-jobs", "Evaluate jobs", "gate"),
        ("read-metrics", "Read Insights and job metrics", "observability"),
        (Skills, "Skill guides", "book"),
        ("yaml", "Edit YAML by hand", "docs"),
        ("release-notes", "Release notes", "git"),
        (Reference, "Reference", "docs")
    ];

    private static readonly Lazy<Dictionary<string, Topic>> Topics = new(Build);
    internal static IEnumerable<Topic> Pages => Topics.Value.Values;

    private static Dictionary<string, Topic> Build()
    {
        var pages = new Dictionary<string, Topic>(StringComparer.Ordinal);
        foreach (var (id, title, icon) in Contents)
            pages.Add(id, new(id, title, DashboardHtml($"handbook/{id}.html"), id, icon));
        foreach (var guide in SkillHandbook.Readers()) pages.Add(guide.Id, guide);
        foreach (var page in ReferencePages()) pages.Add(page.Id, page);
        return pages;
    }

    private static IEnumerable<Topic> ReferencePages()
    {
        var pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
            .DisableHtml().Build();
        // Split rendered headings only. Markdown headings inside YAML and other code samples stay in their example.
        var html = Markdown.ToHtml(GuideApi.WorkspaceMarkdown(), pipeline)
            .Replace("href=\"#", "href=\"/guide/wiki/")
            .Replace("<img src=\"/guide/screenshots/", "<img loading=\"lazy\" src=\"/guide/screenshots/");
        var headings = Regex.Matches(html, """<h[1-4] id="([^"]+)">(.+?)</h[1-4]>""");
        var parent = Reference;
        for (var i = 0; i < headings.Count; i++)
        {
            var heading = headings[i];
            var id = heading.Groups[1].Value;
            if (id == Skills) continue;
            var title = WebUtility.HtmlDecode(Regex.Replace(heading.Groups[2].Value, "<[^>]+>", ""));
            var end = i + 1 == headings.Count ? html.Length : headings[i + 1].Index;
            var body = html[(heading.Index + heading.Length)..end];
            var top = heading.Value.StartsWith("<h1", StringComparison.Ordinal) ||
                heading.Value.StartsWith("<h2", StringComparison.Ordinal);
            yield return new(id, title, body, top ? Reference : parent);
            if (top) parent = id;
        }
    }

    internal static IEnumerable<object> Search(string query, bool skills)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Pages.Where(p => (!skills || p.Question != null) &&
                words.All(w => p.Title.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                    p.Id.Contains(w, StringComparison.OrdinalIgnoreCase) || p.SearchText.Contains(w, StringComparison.OrdinalIgnoreCase)
                    || p.Question?.Contains(w, StringComparison.OrdinalIgnoreCase) == true))
            .OrderByDescending(p => p.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(skills ? int.MaxValue : 12).Select(p => new { p.Id, p.Title });
    }

    internal static string? Render(string id)
    {
        if (!Topics.Value.TryGetValue(id, out var page)) return null;
        var section = page.Question != null ? Skills : page.Group == id ? id : Reference;
        var index = Array.FindIndex(Contents, item => item.Id == section);
        var menu = new StringBuilder();
        for (var i = 0; i < Contents.Length; i++)
        {
            var item = Topics.Value[Contents[i].Id];
            var group = item.Id switch
            {
                "setup" => "Build a board",
                "templates" => "Factory templates",
                "improvements" => "Improve a flow",
                Skills => "Look up",
                _ => null
            };
            if (group != null) menu.Append($"<small>{group}</small>");
            var active = i == index ? " aria-current=\"location\"" : "";
            menu.Append($"<a href=\"{item.Url}\"{active}><i data-icon=\"{item.Icon}\"></i>{WebUtility.HtmlEncode(item.Title)}</a>");
        }
        var crumbs = new StringBuilder();
        if (id != "intro") crumbs.Append("<a href=\"/guide/wiki/intro\">Handbook</a>");
        if (id != section) crumbs.Append(" / " + Topics.Value[section].Link);
        if (section == Reference && page.Group != Reference) crumbs.Append(" / " + Topics.Value[page.Group].Link);
        var extra = id == Skills ? SkillHandbook.Directory(Pages.Where(p => p.Question != null))
            : id == Reference ? ReferenceIndex() : Related(page, index);
        return DashboardHtml("wiki.html")
            .Replace("{{title}}", WebUtility.HtmlEncode(page.Title))
            .Replace("{{navigation}}", menu.ToString()).Replace("{{path}}", crumbs.ToString())
            .Replace("{{id}}", WebUtility.HtmlEncode(id))
            .Replace("{{content}}", page.Body + extra);
    }

    private static string Related(Topic page, int index)
    {
        if (page.Question != null) return "<a class=\"return\" href=\"/guide/wiki/skill-guides\">← Back to skill guides</a>";
        if (page.Group != page.Id)
        {
            var links = string.Concat(Pages.Where(p => p.Group == page.Id).Select(p => p.Link));
            return links.Length == 0 ? "" : $"<div class=\"links\">{links}</div>";
        }
        if (page.Id == "intro") return "";
        var previous = Topics.Value[Contents[index - 1].Id];
        var next = Topics.Value[Contents[index + 1].Id];
        return $"<footer><span>← {previous.Link}</span><span>{next.Link} →</span></footer>";
    }

    private static string ReferenceIndex()
    {
        var html = new StringBuilder();
        var chapters = Pages.Where(p => p.Group == Reference && p.Id != Reference);
        foreach (var group in chapters.GroupBy(p => p.Id switch
        {
            "how-it-works" or "how-to-guides-and-faq" or "explore-your-own-flow" or "run-and-resume"
                or "read-the-boards-from-an-agent-cli" or "move-a-card-to-another-board" => "Using the dashboard and CLI",
            "open-the-default-board" or "create-or-copy-a-board" or "manage-workspace-triggers"
                or "connections-and-external-trigger-previews" or "board-settings" => "Workspaces and integrations",
            "enterprise-demo" or "default-board-routes" or "how-the-dark-factory-board-is-configured"
                or "add-a-reviewer-to-dark-factory" => "Factories and delivery",
            "board-and-column-fields" or "standalone-agents" or "step-and-agent-fields"
                or "route-and-approval-fields" or "what-do-i-configure-in-yaml" => "Configuration and YAML",
            _ => "Concepts and worked examples"
        }))
        {
            html.Append($"<details><summary>{group.Key}</summary>");
            foreach (var chapter in group)
            {
                html.Append(chapter.Link);
                foreach (var child in Pages.Where(p => p.Group == chapter.Id))
                    html.Append($"<div class=\"subtopic\">{child.Link}</div>");
            }
            html.Append("</details>");
        }
        return $"<div class=\"directory\">{html}</div>";
    }
}
