using System.Text;
using Kugg.Dashboard.Features.Access;
using Kugg.Dashboard.Features.Agents;
using Kugg.Dashboard.Features.Improvements;
using Kugg.Dashboard.Features.Attachments;
using Kugg.Dashboard.Features.Boards;
using Kugg.Dashboard.Features.Connections;
using Kugg.Dashboard.Features.Guide;
using Kugg.Dashboard.Features.Harnesses;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Features.Skills;
using Kugg.Dashboard.Features.WorkspaceFolders;
using Kugg.Domain.Cards;
using Kugg.Features.Actions;
using Kugg.Features.Harnesses;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Infrastructure.Hosting;

public sealed partial class DashboardServer
{
    /// <summary>The scripts and style sheets that are served exactly as they are embedded.</summary>
    private static readonly Dictionary<string, (string Resource, string ContentType)> StaticAssets = new()
    {
        ["/guide/mermaid.min.js"] = ("mermaid.min.js", "text/javascript"),
        ["/guide/mermaid-diagrams.js"] = ("mermaid-diagrams.js", "text/javascript"),
        ["/guide/wiki.js"] = ("wiki.js", "text/javascript"),
        ["/guide/wiki.css"] = ("wiki.css", "text/css"),
        ["/guide/guide.js"] = ("guide.js", "text/javascript"),
        ["/guide/prism-yaml.min.js"] = ("prism-yaml.min.js", "text/javascript"),
        ["/theme.css"] = ("theme.css", "text/css"),
        ["/theme.js"] = ("theme.js", "text/javascript"),
        ["/kugg-mark.svg"] = ("kugg-mark.svg", "image/svg+xml"),
        ["/guide/flow.css"] = ("flow.css", "text/css"),
        ["/guide/flow.js"] = ("flow.js", "text/javascript"),
        ["/dashboard.css"] = ("dashboard.css", "text/css"),
        ["/improvements.css"] = ("improvements.css", "text/css"),
        ["/agents.css"] = ("agents.css", "text/css"),
        ["/attachments.css"] = ("attachments.css", "text/css"),
        ["/dashboard-attachments.js"] = ("dashboard-attachments.js", "text/javascript"),
        ["/card-files.css"] = ("card-files.css", "text/css"),
        ["/dashboard-files.js"] = ("dashboard-files.js", "text/javascript"),
        ["/library.css"] = ("library.css", "text/css"),
        ["/workspaces.css"] = ("workspaces.css", "text/css"),
        ["/dashboard-agents.js"] = ("dashboard-agents.js", "text/javascript"),
        ["/dashboard-connections.js"] = ("dashboard-connections.js", "text/javascript"),
        ["/dashboard-triggers.js"] = ("dashboard-triggers.js", "text/javascript"),
        ["/dashboard-health.js"] = ("dashboard-health.js", "text/javascript"),
        ["/health.css"] = ("health.css", "text/css"),
        ["/dashboard-runners.js"] = ("dashboard-runners.js", "text/javascript"),
        ["/dashboard-harnesses.js"] = ("dashboard-harnesses.js", "text/javascript"),
        ["/harnesses.css"] = ("harnesses.css", "text/css"),
        ["/connections.css"] = ("connections.css", "text/css"),
        ["/dashboard-library.js"] = ("dashboard-library.js", "text/javascript"),
        ["/workspace-guide.js"] = ("workspace-guide.js", "text/javascript"),
        ["/dashboard-workspaces.js"] = ("dashboard-workspaces.js", "text/javascript"),
        ["/signalr.min.js"] = ("signalr.min.js", "text/javascript"),
        ["/dashboard.js"] = ("dashboard.js", "text/javascript"),
        ["/dashboard-cards.js"] = ("dashboard-cards.js", "text/javascript"),
        ["/dashboard-drawer.js"] = ("dashboard-drawer.js", "text/javascript"),
        ["/dashboard-reports.js"] = ("dashboard-reports.js", "text/javascript"),
        ["/dashboard-review.js"] = ("dashboard-review.js", "text/javascript"),
        ["/dashboard-timeline.js"] = ("dashboard-timeline.js", "text/javascript"),
        ["/dashboard-reply.js"] = ("dashboard-reply.js", "text/javascript"),
        ["/dashboard-conversation.js"] = ("dashboard-conversation.js", "text/javascript"),
        ["/dashboard-markdown.js"] = ("dashboard-markdown.js", "text/javascript"),
        ["/dashboard-start.js"] = ("dashboard-start.js", "text/javascript"),
        ["/dashboard-arcade.js"] = ("dashboard-arcade.js", "text/javascript"),
        ["/dashboard-icons.js"] = ("dashboard-icons.js", "text/javascript"),
        ["/dashboard-board.js"] = ("dashboard-board.js", "text/javascript"),
        ["/dashboard-monitor.js"] = ("dashboard-monitor.js", "text/javascript"),
        ["/dashboard-diff.js"] = ("dashboard-diff.js", "text/javascript"),
        ["/dashboard-improvements.js"] = ("dashboard-improvements.js", "text/javascript"),
        ["/dashboard-evaluations.js"] = ("dashboard-evaluations.js", "text/javascript"),
        ["/dashboard-signals.js"] = ("dashboard-signals.js", "text/javascript"),
        ["/route-simulation.js"] = ("route-simulation.js", "text/javascript"),
        ["/step-agents.css"] = ("step-agents.css", "text/css"),
        ["/step-agents.js"] = ("step-agents.js", "text/javascript"),
        ["/board-editor.js"] = ("board-editor.js", "text/javascript"),
        ["/dashboard-tab.js"] = ("dashboard-tab.js", "text/javascript"),
    };

    private void MapDashboard(WebApplication app, CancellationTokenSource stopping, bool background)
    {
        var token = stopping.Token;
        MapPagesAndGuide(app, background, token);
        var api = app.MapGroup("/api");
        MapCoreApi(api, stopping, token);
        MapWorkspaceAndEditorApi(api, token);
        var connections = new ConnectionsApi(Context, OwnRunner && !AnyAddress, Credentials,
            (TriggerPolling?)app.Services.GetService(typeof(TriggerPolling)), OpenedWithKey, Connections);
        api.MapPost("/connections/{action}", async (HttpRequest request, string action) =>
            Result(await connections.ActionAsync(request, action, request.HttpContext.RequestAborted)));
        var agents = new AgentsApi(Context, _scheduler!, RunnerClock, OwnRunner, Queue);
        api.MapGet("/agents", async (HttpContext http, string? workspace, bool? setup, CancellationToken aborted) =>
            Result(await agents.ListAsync(workspace, setup == true, SharedIdentity.Starter(http), aborted)));
        api.MapPost("/agents/{action}", async (HttpRequest request, string action) =>
            Result(await agents.ActionAsync(request, action, token)));
        var improvements = new ImprovementsApi(Context, RunnerClock);
        api.MapGet("/improvements", async (string? workspace, CancellationToken aborted) => Result(await improvements.ListAsync(workspace, aborted)));
        api.MapPost("/improvements/{action}", async (HttpRequest request, string action) => Result(await improvements.ActionAsync(request, action, token)));
        var harnesses = new HarnessesApi(Context, HarnessSettings.DefaultFile, Queue);
        api.MapGet("/harnesses", () => Result(harnesses.List()));
        api.MapPost("/harnesses/{action}", async (HttpRequest request, string action) =>
            Result(await harnesses.ActionAsync(request, action, token)));
        MapRunnerApi(api, token);
    }

    private void MapPagesAndGuide(WebApplication app, bool background, CancellationToken token)
    {
        (int, string, byte[]) Page(string html) => BuildPage(html, background);

        foreach (var (path, asset) in StaticAssets)
            app.MapGet(path, () => TypedResults.Stream(EmbeddedResource(asset.Resource), asset.ContentType + "; charset=utf-8"));
        // Register only the handbook screenshots shipped in this build.
        const string screenshotPrefix = "Kugg.Dashboard.screenshots/";
        foreach (var resource in typeof(DashboardServer).Assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith(screenshotPrefix, StringComparison.Ordinal)) continue;
            var file = resource[screenshotPrefix.Length..];
            app.MapGet("/guide/screenshots/" + file, () => TypedResults.Stream(EmbeddedResource("screenshots/" + file), "image/png"));
        }
        foreach (var path in new[] { "/", "/index.html", "/demo" })
            app.MapGet(path, () => Result(Page(DashboardHtml())));
        app.MapGet("/guide", () => Result(Page(DashboardHtml("guide.html"))));
        app.MapGet("/guide/wiki/{**id}", (string? id) =>
            Result(Handbook.Render(id ?? "intro") is { } html ? Page(html) : Text(404, "Unknown handbook page.")));
        app.MapGet("/guide/search", (HttpRequest request) =>
        {
            var query = request.Query["q"].ToString().Trim();
            return Result(query.Length is 0 or > 100 ? Text(400, "Enter 1 to 100 characters.")
                : Json(Handbook.Search(query, request.Query.ContainsKey("skills"))));
        });
        app.MapGet("/icons", () => Result(Page(DashboardHtml("icons.html"))));
        app.MapGet("/dashboard-demo.js", () => TypedResults.Text(DemoScript(), "text/javascript"));
        app.MapGet("/guide/map", (HttpRequest request) => Result(GuideApi.GuideMap(Kugg.Dashboard.Features.Guide.GuideApi.GuideQuery.Parse(Query(request)))));
        app.MapGet("/guide/source/{**path}", (HttpRequest request, string path) =>
            Result(Kugg.Dashboard.Features.Guide.GuideApi.GuideSource(path, !request.Query.ContainsKey("raw") && AcceptsHtml(request), Page)));
        if (background) MapTabWebSocket(app, token);
    }

    private static (int, string, byte[]) BuildPage(string html, bool background)
    {
        if (background)
            html = html.Replace("<title>", "<script defer src=\"/dashboard-tab.js\"></script><title>");
        return (StatusCodes.Status200OK, "text/html", Encoding.UTF8.GetBytes(html));
    }

    private void MapTabWebSocket(WebApplication app, CancellationToken token)
    {
        app.MapGet("/api/tab", async (HttpContext context) =>
        {
            if (context.WebSockets.IsWebSocketRequest && Context.SameOrigin(context.Request)) await TrackTabAsync(context, token);
            else context.Response.StatusCode = StatusCodes.Status404NotFound;
        });
    }

    private void MapCoreApi(RouteGroupBuilder api, CancellationTokenSource stopping, CancellationToken token)
    {
        api.MapPost("/local-drain", (HttpContext context) =>
        {
            if (IngressHost != null || LocalSession == null || LocalKey == null ||
                !context.Request.Headers.ContainsKey(Kugg.Features.Runners.LocalAccess.Header)) return Results.NotFound();
            return _runnerReady.Task.IsCompletedSuccessfully && !(_scheduler?.Running ?? false) && Queue.TryDrain()
                ? Results.NoContent() : Results.Conflict();
        });
        api.MapPost("/stop", (HttpContext context) =>
        {
            if (IngressHost != null || !context.Request.Headers.ContainsKey(StopHeader)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            context.Response.OnCompleted(() => stopping.CancelAsync());
            return Results.NoContent();
        });
        api.MapGet("/instance", () => Result(Json(new
        {
            Dashboard = "kugg", Version, DashboardBuild, CliManaged, HomeDirectory = IngressHost == null ? KuggHome.Directory : null,
            OwnRunner, Container = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") is "true" or "1",
            LocalSession = IngressHost == null ? LocalSession : null
        })));
        api.MapGet("/runners", (string? board, string? job, string? workspace) => Result(CardsApi.Runners(board, job, workspace)));
        // Without archived=count the archived jobs come along, as the CLI and pages opened before an update expect.
        api.MapGet("/boards", async (long? revision, string? archived, BoardsApi boards, BoardChanges changes, CancellationToken aborted) =>
            Result(await boards.SnapshotAsync(revision, changes, aborted, countArchived: archived == "count")));
        api.MapGet("/archived-jobs", async (BoardsApi boards, BoardChanges changes, CancellationToken aborted) =>
            Result(await boards.ArchivedAsync(changes, aborted)));
        api.MapGet("/card/wait", (HttpContext context) => CardWaitEndpoint.ServeWaitAsync(context, AgentCards, token));
        api.MapGet("/learning", (string? repo, string? job) => Result(FilesApi.Learning(repo, job)));
        api.MapGet("/evaluations", () => Result(CardsApi.EvaluationSummaries()));
        api.MapGet("/evaluation", (string? repo, string? job) => Result(CardsApi.PreviewEvaluation(repo, job)));
        api.MapPost("/evaluation", async (HttpRequest request) => Result(await CardsApi.EditEvaluationAsync(request, token)));
        api.MapGet("/card-preview", (string? repo, string? job, string? file) => Result(FilesApi.ReadPreview(repo, job, file)));
        api.MapGet("/attachment", (string? repo, string? job, string? file) => Result(new AttachmentsApi(Context).Read(repo, job, file)));
        api.MapGet("/file", (string? repo, string? path) => Result(FilesApi.ReadJobFile(repo, path)));
        api.MapGet("/diff", async (string? repo, string? job) => Result(await FilesApi.ReadJobDiffAsync(repo, job, token)));
    }

    private void MapWorkspaceAndEditorApi(RouteGroupBuilder api, CancellationToken token)
    {
        var workspaces = api.MapGroup("/workspaces");
        workspaces.MapGet("", async (CancellationToken aborted) => Result(await WorkspacesApi.ListAsync(aborted)));
        workspaces.MapGet("/{id}/setup", (HttpContext http, string id) => Result(WorkspacesApi.Setup(id, SharedIdentity.Starter(http))));
        workspaces.MapGet("/templates/{template}/handoffs", (string template) => Result(Features.WorkspaceFolders.WorkspacesApi.TemplateHandoffs(template)));
        workspaces.MapPost("/create", async (HttpRequest request) => Result(await WorkspacesApi.CreateAsync(request, token)));
        workspaces.MapPost("/move", async (HttpRequest request) => Result(await WorkspacesApi.MoveAsync(request, token)));
        workspaces.MapPost("/{id}/delete", async (HttpRequest request, string id) => Result(await WorkspacesApi.DeleteAsync(request, id, token)));
        workspaces.MapPost("/rename", async (HttpRequest request) => Result(await WorkspacesApi.RenameAsync(request, token)));
        workspaces.MapPost("/repository", async (HttpRequest request) => Result(await WorkspacesApi.RepositoryAsync(request, token)));
        workspaces.MapPost("/ignore-file", async (HttpRequest request) => Result(await WorkspacesApi.IgnoreFileAsync(request, token)));

        var workspace = api.MapGroup("/workspace");
        workspace.MapPost("/run", async (HttpRequest request) => Result(await CardsApi.StartCardAsync(request, token)));
        workspace.MapPost("/attachment", async (HttpRequest request, string? name) => Result(await new AttachmentsApi(Context).UploadAsync(request, name, token)));
        workspace.MapPost("/attachment/delete", (HttpRequest request, string? id) => Result(new AttachmentsApi(Context).Discard(request, id)));
        workspace.MapPost("/answer", async (HttpRequest request) => Result(await CardsApi.AnswerAsync(request, token)));
        workspace.MapPost("/old-work", async (HttpRequest request) => Result(await CardsApi.SettleOldWorkAsync(request, AgentCards, token)));
        workspace.MapPost("/delete-card", async (HttpRequest request) => Result(await CardsApi.DeleteAsync(request, token)));
        workspace.MapPost("/memory", async (HttpRequest request) => Result(await GuideApi.SaveMemoryAsync(request, token)));

        var skills = api.MapGroup("/skills");
        skills.MapGet("", (string? workspace, string? board) => Result(SkillsApi.List(workspace, board)));
        skills.MapGet("/file", (string? scope, string? workspace, string? board, string? id, string? file) =>
            Result(SkillsApi.ReadFile(scope, workspace, board, id, file)));
        skills.MapPost("/scan", async (HttpRequest request) => Result(await SkillsApi.ScanAsync(request, token)));
        skills.MapPost("/save", async (HttpRequest request) => Result(await SkillsApi.SaveAsync(request, token)));
        skills.MapPost("/upload", async (HttpRequest request) => Result(await SkillsApi.UploadAsync(request, token)));
        skills.MapPost("/delete", async (HttpRequest request) => Result(await SkillsApi.DeleteAsync(request, token)));

        var editor = api.MapGroup("/board-editor");
        editor.MapGet("", (string? id) => Result(EditorApi.OpenBoardEditor(id)));
        editor.MapPost("/create", async (HttpRequest request) => Result(await EditorApi.CreateAsync(request, token)));
        editor.MapPost("/delete", async (HttpRequest request) => Result(await EditorApi.DeleteAsync(request, token)));
        editor.MapPost("/text", async (HttpRequest request) => Result(await EditorApi.TextAsync(request, token)));
        editor.MapPost("/save", async (HttpRequest request) => Result(await EditorApi.SaveAsync(request, token)));
        editor.MapPost("/displaced", async (HttpRequest request) => Result(await EditorApi.DisplacedAsync(request, token)));
        editor.MapPost("/publish", async (HttpRequest request) => Result(await EditorApi.PublishAsync(request, token)));
        editor.MapPost("/discard", async (HttpRequest request) => Result(await EditorApi.DiscardAsync(request, token)));
    }

    private void MapRunnerApi(RouteGroupBuilder api, CancellationToken token)
    {
        var runner = new RunnerApi(Queue);
        var runners = api.MapGroup("/runner");
        runners.MapPost("/take", async (HttpRequest request) => Result(await runner.TakeAsync(request, token)));
        runners.MapPost("/pulse", async (HttpRequest request) => Result(await runner.PulseAsync(request, token)));
        runners.MapPost("/recovery", async (HttpRequest request) => Result(await runner.RecoveryAsync(request, token)));
        runners.MapPost("/prepare", async (HttpRequest request) => Result(await runner.PrepareAsync(request, token)));
        runners.MapPost("/report", async (HttpRequest request) => Result(await runner.ReportAsync(request, token)));
        runners.MapPost("/ignore-file", async (HttpRequest request) => Result(await runner.IgnoreFileAsync(request, token)));
        runners.MapPost("/cleanup", async (HttpRequest request) => Result(await runner.CleanupAsync(request, token)));
    }

    private static IResult Result((int Status, string Type, byte[] Body) reply) =>
        new DashboardReply(reply.Status, reply.Type, reply.Body);

    private sealed record DashboardReply(int Status, string Type, byte[] Body) : IResult
    {
        public Task ExecuteAsync(HttpContext context)
        {
            context.Response.StatusCode = Status;
            if (Status == StatusCodes.Status204NoContent) return Task.CompletedTask;
            context.Response.ContentType = Type + "; charset=utf-8";
            context.Response.ContentLength = Body.Length;
            return context.Response.Body.WriteAsync(Body, context.RequestAborted).AsTask();
        }
    }
}
