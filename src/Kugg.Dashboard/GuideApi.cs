using System.Collections.Specialized;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Kugg.Boards;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;

using static Kugg.Dashboard.DashboardHttp;
using Kugg.Engine;

namespace Kugg.Dashboard;

/// <summary>The guide: its handbook, the flow map of a board, its source files and the documents a
/// board keeps (skills, agents, memory).</summary>
internal sealed class GuideApi(DashboardContext context)
{
    /// <summary>What a <c>/guide/map</c> request asks for. Without a <see cref="Board"/> it is the
    /// list of boards. Otherwise the first of these that is given decides the answer: a skill (its
    /// file, or with <see cref="References"/> the files it refers to), an agent's file, a remembered
    /// decision, the board's README, and else the flow map. With a <see cref="Card"/>, the answer
    /// comes from that card's snapshot of the board, and the flow map carries the card's history. With
    /// <see cref="Draft"/>, the flow map shows the board editor's draft of the board.</summary>
    internal sealed record GuideQuery(string? Board, string? Skill, string[]? References, string? Memory,
        bool Readme, string? Card, bool StructureOnly, bool Draft, bool Signals = false, bool ListMemory = false)
    {
        public static GuideQuery Parse(NameValueCollection query) => new(
            Board: query["id"],
            Skill: query["skill"],
            References: query["view"] == "references" ? query.GetValues("file") ?? [] : null,
            Memory: query["memory"],
            Readme: query["format"] == "readme",
            Card: query["job"],
            StructureOnly: query["view"] == "structure",
            Draft: query["draft"] == "1",
            Signals: query["view"] == "signals",
            ListMemory: query["view"] == "memory");

        /// <summary>True when the answer needs the board's cards: to find the one asked for, or to list
        /// them next to the flow map. A README without a selected card uses the board configuration.</summary>
        public bool ReadsCards => Card != null || !Readme && !StructureOnly && !Signals && !ListMemory && Skill == null && Memory == null;
    }

    /// <summary>A card and its own snapshot of the board that is shown.</summary>
    private sealed record CardSnapshot(string Reference, Card Job, string Folder, BoardSource Origin, string Home);

    public (int, string, byte[]) GuideMap(GuideQuery query)
    {
        var boards = context.Boards().ToList();
        if (query.Board == null) return BoardList(boards);
        if (boards.Find(b => b.Id == query.Board) is not { } board) return Text(404, "Board not found.");
        var workspaceId = board.BoardKey;
        try
        {
            var cards = query.ReadsCards ? SnapshotsOf(boards, board, workspaceId) : [];
            var card = cards.Find(c => c.Reference == query.Card);
            if (query.Card != null && card == null) return Text(404, "Job snapshot unavailable.");
            var folder = card?.Folder ?? BoardFolders.DirectoryFor(board.Repo.Path, workspaceId);
            if (query.Skill != null)
                return query.References == null ? SkillFile(folder, query.Skill) : ReferencedFiles(folder, query.Skill, query.References);
            if (query.Memory != null) return MemoryFile(folder, query.Memory);
            if (query.ListMemory) return Json(new { Memory = MemoryList(folder) });
            var definition = query.Draft && card == null ? new BoardDraft(board.Repo.Path, workspaceId).DraftDefinition() : BoardDefinition.Load(folder);
            if (query.Signals) return Json(SignalMap(definition));
            return query.Readme ? Readme(definition, board, query) : FlowMap(definition, cards, card == null ? null : History(card, workspaceId));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        { return Text(422, e.Message); }
    }

    internal static object SignalMap(BoardDefinition definition)
    {
        var folder = definition.Folder;
        var includes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        return new
        {
            definition.Board, Steps = StructureSteps(definition, includes: includes), Includes = includes,
            SkillFiles = SkillReferences.Connections(folder, InstalledSkills(folder)),
            ConfigFile = File.Exists(Path.Combine(folder, "config.md")) ? "./config.md" : null,
            PresentationFile = File.Exists(Path.Combine(folder, "presentation.md")) ? "./presentation.md" : null,
            Memory = BoardMemory.Notes(folder).Select(note => new { note.Id, note.Title, note.Step }),
            CardTypes = CardTypeDefinition.LoadAll(definition).Values.Select(type => new
            {
                type.Id, type.Name,
                Fields = type.Fields.Select(field => new { field.FillAt, field.Instructions })
            })
        };
    }

    private (int, string, byte[]) BoardList(IEnumerable<BoardSource> boards)
    {
        var here = RepoRegistry.Describe(context.HomeRepo).Id;
        return Json(boards.OrderByDescending(b => b.Repo.Id == here).Select(b => new { b.Id, Repository = b.Repo.Name, Workspace = b.BoardKey }));
    }

    /// <summary>The cards of the board's repository that have a snapshot of the board: those that
    /// started on it, and those that moved to it from another board.</summary>
    private static List<CardSnapshot> SnapshotsOf(IEnumerable<BoardSource> boards, BoardSource board, string workspaceId)
    {
        var cards = new List<CardSnapshot>();
        foreach (var origin in boards.Where(b => b.Repo.Id == board.Repo.Id))
        {
            var home = origin.BoardKey;
            var store = origin.Open();
            foreach (var job in store.Board.Read().Jobs)
            {
                if (job.Workflow == null || !job.BoardVersions.ContainsKey(workspaceId)) continue;
                var snapshot = CardStore.DefinitionFolder(origin.Repo.Path, job, workspaceId);
                if (Directory.Exists(snapshot))
                    cards.Add(new($"{job.Id}~{home}", job, snapshot, origin, home));
            }
        }
        return cards;
    }

    private static (int, string, byte[]) SkillFile(string folder, string skill) =>
        SkillCatalog.Resolve(skill, folder) is { } entry
            ? (200, "text/plain", File.ReadAllBytes(entry.SkillFile))
            : Text(404, "Unknown skill.");

    private static (int, string, byte[]) ReferencedFiles(string folder, string skill, string[] trail)
    {
        var installed = InstalledSkills(folder);
        return installed.Contains(skill, StringComparer.Ordinal)
            ? Json(SkillReferences.Read(folder, skill, trail, installed.ToHashSet(StringComparer.Ordinal))) : Text(404, "Unknown skill.");
    }

    private static (int, string, byte[]) MemoryFile(string folder, string decision) =>
        BoardDefinition.IsId(decision) ? WorkspaceFile(folder, $"./memory/{decision}.md") : Text(404, "Unknown decision.");

    private static (int, string, byte[]) WorkspaceFile(string folder, string reference) =>
        (200, "text/plain", File.ReadAllBytes(BoardDefinition.Resolve(folder, reference)));

    private (int, string, byte[]) Readme(BoardDefinition definition, BoardSource board, GuideQuery query)
    {
        var version = query.Card != null ? $"&job={Uri.EscapeDataString(query.Card)}" : query.Draft ? "&draft=1" : "";
        var map = $"{context.Url}guide?board={Uri.EscapeDataString(board.Id)}{version}#flow-map";
        return (200, "text/markdown", Encoding.UTF8.GetBytes(BoardReadme.Render(definition, map)));
    }

    /// <summary>The steps of the structure map: each member as it runs, with its primary and supporting skills.</summary>
    internal static object StructureSteps(BoardDefinition definition, bool embedded = false, Dictionary<string, HashSet<string>>? includes = null) =>
        definition.Steps.Values.Select(step => new
        {
            step.Id, step.Name, File = step.SourceFile, step.Marker, step.Execution, step.Disabled, step.WhenDisabled, step.Instructions, step.Models, step.Routes,
            QuestionColumn = step.WaitingColumn(definition.Board), ResumeStep = step.ResumeTarget(definition.Board),
            Agents = step.Agents.Select(agent =>
            {
                var skills = embedded ? [] : StepPrompts.ReferencedSkills(definition, agent, includes);
                return new { agent.Id, agent.Skill, agent.Name, agent.Access, agent.Icon, agent.Instructions, agent.Models,
                    AllowedTools = agent.AllowedTools,
                    Skills = agent.AssignedSkills(), References = skills.Except(agent.AssignedSkills()) };
            }).ToList()
        }).ToList();

    /// <summary>Read the board instructions from the selected configuration or draft.</summary>
    internal static string? Purpose(BoardDefinition definition)
    {
        if (definition.Board.Instructions is not { } path) return null;
        try { return definition.ReadSource(path).Trim(); }
        catch (FileNotFoundException) { return null; }
    }

    private static (int, string, byte[]) FlowMap(BoardDefinition definition, IReadOnlyList<CardSnapshot> cards, object? history)
    {
        SkillCatalog.EnsureGlobalSkills();
        var folder = definition.Folder;
        var steps = StructureSteps(definition);
        var visible = SkillCatalog.VisibleForBoard(folder).Values.OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
        var experts = SkillCatalog.ExpertsForBoard(folder).Select(e => new
        {
            e.Id, e.Name, Title = e.Profile.Name ?? e.Name, e.Profile.Description, e.Profile.Icon, e.Profile.Models, e.Scope
        });
        var columnTexts = definition.Board.Columns.Select(c => c.Instructions).OfType<string>()
            .Distinct(StringComparer.Ordinal).ToDictionary(path => path, definition.ReadSource);
        return Json(new
        {
            definition.Board, ColumnTexts = columnTexts, Purpose = Purpose(definition), Steps = steps,
            Skills = visible.Select(s => s.Id).ToArray(),
            SkillDetails = visible.Select(s => new
            {
                s.Id, s.Folder, s.Name, Title = s.Profile.Name, s.Profile.Description, s.Profile.Icon,
                s.Profile.Access, s.Profile.Models, Tools = s.Profile.AllowedTools, s.Profile.Skills, s.Scope, s.Files
            }),
            Experts = experts,
            Memory = MemoryList(folder), History = history,
            Jobs = cards.OrderByDescending(j => j.Job.Created).Select(j => new { j.Reference, j.Job.Id, j.Job.Title })
        });
    }

    private static IEnumerable<object> MemoryList(string folder) =>
        BoardMemory.Notes(folder).Select(note => new { note.Id, note.Title, note.Card, note.Step, note.Date, note.Asked });

    /// <summary>What a card did on the board <paramref name="workspaceId"/>: its runs and its events there.</summary>
    private static object History(CardSnapshot card, string workspaceId)
    {
        var job = card.Job;
        var trail = new BoardTrail(job.Events);
        var jobDirectory = card.Origin.Open().JobDirectory(job.Id);
        return new
        {
            job.Id, job.Title, job.Stage, job.Decision, job.Ended, job.Note, job.FailedAt,
            CurrentBoard = job.Workflow?.CurrentWorkspace ?? card.Home, Origin = card.Origin.Id,
            Runs = job.Steps.Where(s => s.WorkspaceRun != null && (s.WorkspaceRun.Workspace ?? trail.At(s.Started)) == workspaceId)
                .Select(s =>
                {
                    var report = $"visit-{s.WorkspaceRun?.Visit}/{s.Step}.md";
                    return new { s.Step, s.Status, s.WorkspaceRun, s.Models, s.Tool, s.CostUsd, s.Started,
                        Report = File.Exists(Path.Combine(jobDirectory, report)) ? report : null };
                }),
            Events = trail.EventsOn(workspaceId),
        };
    }

    /// <summary>The skills visible to a board (Board > Workspace > Global), by ID.</summary>
    internal static string[] InstalledSkills(string folder) =>
        [.. SkillCatalog.VisibleForBoard(folder).Keys.Order(StringComparer.Ordinal)];

    private sealed record DocumentEdit(string Workspace, string Name, string Content, string? Original, bool Delete = false);
    private readonly object documentWriteLock = new();

    /// <summary>Save a board-local skill (<c>skills/&lt;id&gt;/SKILL.md</c>) or remembered decision
    /// (<c>memory/&lt;id&gt;.md</c>). A decision is saved only when its header is valid, and can be deleted.</summary>
    public async Task<(int, string, byte[])> SaveDocumentAsync(HttpRequest request, CancellationToken token, string kind)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > 2097152) return Text(413, $"The {kind} is too large to save.");
        try
        {
            var edit = await JsonSerializer.DeserializeAsync<DocumentEdit>(request.Body, BoardJson.Options, token);
            var validId = edit != null && (kind == "skill" ? SkillCatalog.IsSkillId(edit.Name) : BoardDefinition.IsId(edit.Name));
            if (edit == null || !validId || edit.Name.Length > 100 ||
                System.Text.RegularExpressions.Regex.IsMatch(edit.Name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ||
                (string.IsNullOrWhiteSpace(edit.Content) && !edit.Delete)) return Text(400, $"Enter an ID and Markdown text for the {kind}.");
            if (edit.Delete && kind != "memory") return Text(400, "Only a remembered decision can be deleted here.");
            if (kind == "skill") SkillProfile.Parse(edit.Content);
            if (kind == "memory" && !edit.Delete) MemoryNote.Parse(edit.Name, edit.Content);
            var source = context.FindBoard(edit.Workspace);
            if (source == null || source.Id != edit.Workspace) return Text(404, "Board not found.");
            var folder = BoardFolders.DirectoryFor(source.Repo.Path, source.BoardKey);
            var (directory, file) = kind switch
            {
                "memory" => (Path.Combine(folder, "memory"), edit.Name + ".md"),
                _ => (Path.Combine(folder, "skills", edit.Name.Replace('/', Path.DirectorySeparatorChar)), "SKILL.md"),
            };
            var path = Path.Combine(directory, file);
            lock (documentWriteLock)
            {
                BoardFolders.CheckTarget(source.Repo.Path, path);
                var exists = File.Exists(path);
                if (edit.Original == null ? exists : !exists || File.ReadAllText(path) != edit.Original)
                    return Text(409, $"The {kind} already exists or has changed. Keep your draft and reopen the latest version.");
                if (edit.Delete)
                {
                    File.Delete(path);
                    return Text(200, "Deleted.");
                }
                Directory.CreateDirectory(directory);
                var temp = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
                try
                {
                    File.WriteAllText(temp, edit.Content);
                    File.Move(temp, path, overwrite: edit.Original != null);
                }
                finally { File.Delete(temp); }
            }
            return Text(200, "Saved.");
        }
        catch (JsonException) { return Text(400, $"Invalid {kind} request."); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        { return Text(422, ex.Message); }
    }

    internal static readonly Lazy<string> GuidePage = new(() =>
    {
        var markdown = SkillHandbook.LocalLinks(DashboardHtml("workspace.md"))
            .Replace("(screenshots/", "(/guide/screenshots/")
            .Replace($"(http://localhost:{DashboardAddress.DefaultPort}/icons)", "(/icons)")
            .Replace($"(http://localhost:{DashboardAddress.DefaultPort}/#view-editor)", "(/#view-editor)")
            .Replace("(../AGENTS.md)", "(/guide/source/factory-contract.md)")
            .Replace("(architecture.md", "(/guide/source/architecture.md")
            .Replace("(runners.md#", "(/guide/source/runners.md#")
            .Replace("(mcp.md)", "(/guide/source/mcp.md)")
            .Replace("(factory.schema.yaml)", "(/guide/source/step-reference.yaml)")
            .Replace("(../src/Kugg.Core/Boards/Template/step-spec.yaml)", "(/guide/source/steps/spec.yaml)")
            .Replace("(../src/Kugg.Core/Boards/Template/)", "(/guide/source/steps)");
        var pipeline = new MarkdownPipelineBuilder().UsePipeTables()
            .UseAutoIdentifiers(AutoIdentifierOptions.GitHub).DisableHtml().Build();
        // The flow map and the editor frame share this document with the handbook.
        var handbook = Markdown.ToHtml(markdown, pipeline)
            .Replace("<img src=\"/guide/screenshots/", "<img loading=\"lazy\" src=\"/guide/screenshots/");
        return DashboardHtml("guide.html").Replace("<!-- handbook -->", handbook);
    });

    internal static (int, string, byte[]) GuideSource(string path, bool browse, Func<string, (int, string, byte[])> page)
    {
        if (path.StartsWith("skills/", StringComparison.Ordinal))
            return SkillHandbook.Find(path["skills/".Length..]) is { } file
                ? Text(200, Encoding.UTF8.GetString(file.Content)) : Text(404, "");
        if (path is "architecture.md" or "runners.md" or "mcp.md" or "factory-contract.md") return Text(200, DashboardHtml(path));
        var files = BoardTemplate.Files().ToDictionary(file => file.Path, file => file.Text);
        if (path is "columns" or "steps")
        {
            var links = files.Keys.Where(name => name.StartsWith(path + "/", StringComparison.Ordinal)).Order()
                .Select(name => $"<li><a href=\"/guide/source/{WebUtility.HtmlEncode(name)}\">{WebUtility.HtmlEncode(name)}</a></li>");
            return page(SourcePage(path == "steps" ? "Dark Factory step files" : "Dark Factory column files", "<ul>" + string.Concat(links) + "</ul>"));
        }
        if (!files.TryGetValue(path, out var source)) return Text(404, "");
        if (browse && path.EndsWith(".yaml", StringComparison.Ordinal))
            return page(SourcePage(WebUtility.HtmlEncode(path), "<a href=\"?raw=1\">Raw YAML</a><pre><code class=\"language-yaml\">"
                + WebUtility.HtmlEncode(source) + "</code></pre>"));
        return Text(200, source);
    }

    private static string SourcePage(string title, string content) => $"""
        <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <script>const theme = localStorage.getItem('factory.theme') || 'dark'; if(theme !== 'system') document.documentElement.dataset.theme = theme;</script>
        <title>{title} · Workspace handbook</title><link rel="stylesheet" href="/theme.css"><link rel="stylesheet" href="/guide/flow.css">
        <body class="guide-resource"><main><a href="/guide#handbook">← Workspace handbook</a>
        <h1>{title}</h1>{content}</main><script src="/guide/prism-yaml.min.js" defer></script></body></html>
        """;
}
