using System.Net;
using System.Text;
using System.Text.Json;
using Kugg.Cli.Features.Checkouts;
using Kugg.Cli.Features.Jobs;
using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Features.Mcp;
using Kugg.Cli.Infrastructure.Client;
using Kugg.Cli.Infrastructure.Ui;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Spectre.Console;
using Kugg.Tests.Features.CardExecution;

namespace Kugg.Tests.Features.Jobs;

public sealed class CliCardTests : CliTestHome
{
    [Fact]
    public async Task CardSelectionRejectsAmbiguousPrefixesAndDuplicateIdsAcrossBoards()
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Interactive = InteractionSupport.No, Out = new AnsiConsoleOutput(new StringWriter()) });
        BoardSnapshot Board(string key, params string[] ids) => new($"team/{key}", "", key, key, "team", "Team", key,
            null, null, null, ids.Select(id => new CardSnapshot(new Card { Id = id, Title = id, Branch = "", Base = "" }, false, [], [])).ToList());
        var snapshot = new BoardsSnapshot(DateTimeOffset.Now, [Board("a", "001", "001x"), Board("b", "001", "001xy")], true, true);
        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(snapshot, BoardJson.Options), Encoding.UTF8, "application/json")
        }));
        var client = new KuggServerClient(http, "https://example.test");
        Task<(BoardSnapshot? Board, CardSnapshot? Card)> Select(string? id) =>
            CardSelection.ResolveCardAsync(client, console, new(id), TestContext.Current.CancellationToken);
        Assert.Null((await Select("0")).Card);
        Assert.Null((await Select("001")).Card);
        Assert.Null((await Select(null)).Card);
        Assert.Equal("team/b", (await Select("team/b:001")).Board?.Id);
        Assert.Equal("001x", (await Select("001x")).Card?.Job.Id);
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task CheckoutUsesGitRootWithoutOriginAndRegistersOnlyForTheApprovedRunner()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateDirectory(Path.Combine(Home, "Demo project", "subfolder")).FullName;
        var empty = await CheckoutCommand.ReadAsync(folder, new(), Home, false, token);
        Assert.Null(empty.Repo);
        Assert.False(empty.CanRegister);
        Assert.False(Directory.Exists(Path.Combine(folder, ".git")));

        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var nested = Directory.CreateDirectory(Path.Combine(sample.Repo, "inner")).FullName;
        var root = (await KuggServerClient.DetectGitContextAsync(nested, token)).Root;
        Assert.NotNull(root);
        const string server = "https://team.example/";
        var remote = new KuggConfig(server);
        var unpaired = await CheckoutCommand.ReadAsync(nested, remote, Home, false, token);
        Assert.Equal(root, unpaired.Repo);
        Assert.False(unpaired.CanRegister);
        await Assert.ThrowsAsync<InvalidOperationException>(() => CheckoutCommand.ReadAsync(nested, remote, Home, true, token));
        var selected = remote.WithRunner(true);
        var found = await CheckoutCommand.ReadAsync(nested, selected, Home, true, token);
        Assert.Equal(root, found.Repo);
        Assert.NotNull(found.BaseBranch);
        Assert.NotEmpty(found.BaseBranch);
        var registry = Path.Combine(PersonalRunner.RemoteHome(server, Home), "repos.json");
        Assert.Equal(found.Repo, Assert.Single(RepoRegistry.All(registry)).Identity);
        Assert.False(File.Exists(Path.Combine(Home, "repos.json")));

        var git = new Kugg.Infrastructure.Processes.ProcessRunner();
        Assert.True((await git.CaptureAsync("git", "remote add origin https://user:secret@example.invalid/team/project.git", root, token)).Succeeded);
        var local = await CheckoutCommand.ReadAsync(nested, new(), Home, true, token);
        Assert.Equal("example.invalid/team/project", local.Repo);
        Assert.DoesNotContain("secret", local.PushProblem);
        Assert.Equal(local.Repo, Assert.Single(RepoRegistry.All(Path.Combine(Home, "repos.json"))).Identity);
    }

    [Fact]
    public void UnrelatedCheckoutDoesNotBindACardOrSupplyItsBranch()
    {
        var board = new BoardSnapshot("team/desk", "", "Desk", "desk", "team", "Team", "Desk", null, null, null, []);
        var git = new GitContext("/elsewhere", "https://example.com/other.git", "topic", "Pat");
        var request = RunCommand.BuildCreateRequest(board, "Observe", new RunSettings { Cli = "codex" }, git);
        Assert.Null(request.Repo);
        Assert.Null(request.BaseBranch);
        Assert.Equal("Pat", request.StartedBy);
    }

    [Fact]
    public void CardCarriesOnlyTheSelectedRepositoryAndItsBranch()
    {
        var board = new BoardSnapshot("team/desk", "", "Desk", "desk", "team", "Team", "Desk", null, null, null, [])
            { Repositories = [new("example.com/team/project")] };
        var settings = new RunSettings { Cli = "codex" };
        var git = new GitContext("/repo", "https://user:secret@example.com/team/project.git", "topic", "Pat");
        var here = RunCommand.BuildCreateRequest(board, "Observe", settings, git);
        Assert.Equal(("example.com/team/project", "topic"), (here.Repo, here.BaseBranch));
        var elsewhere = RunCommand.BuildCreateRequest(board, "Observe", new RunSettings { Cli = "codex", Repo = "example.com/team/other" }, git);
        Assert.Equal(("example.com/team/other", null), (elsewhere.Repo, elsewhere.BaseBranch));
        var outside = RunCommand.BuildCreateRequest(board, "Observe", settings, new(null, null, null, null));
        Assert.Null(outside.Repo);
        Assert.Null(outside.BaseBranch);
    }

    [Fact]
    public void RunOffersOnlyBoardsThatReceiveMcpCards()
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Interactive = InteractionSupport.No, Out = new AnsiConsoleOutput(output) });
        var snapshot = JsonSerializer.Deserialize<BoardsSnapshot>("""
            {"repos":[
                {"id":"sample/archive","name":"sample","columns":[{"triggers":[]}]},
                {"id":"sample/desk","name":"sample","columns":[{"triggers":[{"source":"dashboard"}]}]},
                {"id":"sample/mail","name":"sample","columns":[{},{"triggers":[{"source":"mcp"}]}]}
            ]}
            """, BoardJson.Options);
        Assert.NotNull(snapshot);
        Assert.Equal("sample/mail", BoardSelection.ResolveBoard(snapshot, console, null)?.Id);
        Assert.Equal("sample/mail", BoardSelection.ResolveBoard(snapshot, console, "sample")?.Id);
        Assert.Null(BoardSelection.ResolveBoard(snapshot, console, "sample/desk"));
        Assert.Contains("mcp trigger", output.ToString());
        var closed = snapshot with { Repos = [snapshot.SafeRepos[0]] };
        Assert.Null(BoardSelection.ResolveBoard(closed, console, null));
        var legacy = snapshot with { Repos = [snapshot.SafeRepos[0] with { Columns = null }] };
        Assert.Equal("sample/archive", BoardSelection.ResolveBoard(legacy, console, null)?.Id);
    }

    [Fact]
    public void ResumeHereRequiresTheSelectedPersonalRunner()
    {
        const string server = "https://kugg.example.internal/";
        var local = new KuggConfig();
        var remote = local.WithTarget(server);
        Assert.Equal(KuggHome.Directory, McpStdioBridge.SelectedHome(local.ResolveServerUrl(), null, local));
        Assert.Null(McpStdioBridge.SelectedHome(server, null, remote));
        var approved = remote.WithRunner(true);
        Assert.Equal(PersonalRunner.RemoteHome(server), McpStdioBridge.SelectedHome(server, null, approved));
        Assert.Null(McpStdioBridge.SelectedHome(server, server, approved));
        Assert.Null(McpStdioBridge.SelectedHome(server, null, local));
        Assert.Null(McpStdioBridge.SelectedHome(local.ResolveServerUrl(), null, remote));
    }

    [Fact]
    public async Task WatchRetriesOnlyTransientReadsAndUsesTheBroadcastRevision()
    {
        var attempts = 0;
        using var http = new HttpClient(new StubHttpHandler(request =>
        {
            Assert.Equal(attempts == 1 ? "/api/boards" : "/api/boards?revision=12", request.RequestUri!.PathAndQuery);
            return ++attempts switch
            {
                1 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                2 => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"repos":[]}""") },
                _ => new HttpResponseMessage(HttpStatusCode.Unauthorized),
            };
        }));
        var watch = new LiveCardWatcher(new(http, "https://kugg.example"), AnsiConsole.Console);
        Assert.Empty((await watch.ReadBoardsAsync(12, TestContext.Current.CancellationToken)).SafeRepos);
        await Assert.ThrowsAsync<HttpRequestException>(() => watch.ReadBoardsAsync(12, TestContext.Current.CancellationToken));
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task WatchSurvivesAServiceRestartAndAllowsDetachingDuringBackoff()
    {
        var attempts = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var http = new HttpClient(new StubHttpHandler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            if (++attempts <= 4) throw new HttpRequestException("Server unavailable");
            if (attempts == 5)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"repos":[]}""") };
            if (attempts == 6) throw new HttpRequestException(HttpRequestError.UserAuthenticationError, "Bad credentials");
            stop.CancelAfter(TimeSpan.FromMilliseconds(50));
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }));
        var watcher = new LiveCardWatcher(new(http, "https://kugg.example"), AnsiConsole.Console);
        Assert.Empty((await watcher.ReadBoardsAsync(null, stop.Token)).SafeRepos);
        await Assert.ThrowsAsync<HttpRequestException>(() => watcher.ReadBoardsAsync(null, stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watcher.ReadBoardsAsync(null, stop.Token));
        Assert.Equal(7, attempts);
    }

    [Fact]
    public void WatchFollowsTheOriginCardAcrossBoardsWithCollidingIds()
    {
        BoardSnapshot Board(string team, string key, params string[] ids) => new($"{team}/{key}", "", key, key, team, team, key,
            null, null, null, ids.Select(id => new CardSnapshot(new Card { Id = id, Title = id, Branch = "", Base = "" }, false, [], [])).ToList());
        var snapshot = new BoardsSnapshot(DateTimeOffset.Now,
            [Board("other", "start", "001"), Board("team", "start"), Board("team", "finish", "001", "001~start")], true, true);
        var moved = LiveCardWatcher.FindTrackedCard(snapshot, "team", "start", "001");
        Assert.Equal("team/finish", moved.Board?.Id);
        Assert.Equal("001~start", moved.Card?.Job.Id);
        var returned = snapshot with { Repos = [Board("team", "finish", "001"), Board("team", "start", "001")] };
        Assert.Equal("team/start", LiveCardWatcher.FindTrackedCard(returned, "team", "start", "001").Board?.Id);
    }

    [Fact]
    public async Task Boards_client_deserializes_real_Card_steps_workflow_visit_and_custom_end_states()
    {
        var payload = BoardPayload();
        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        }));
        var client = new KuggServerClient(http, "http://127.0.0.1:5171");
        var snap = await client.GetBoardsAsync(cancellationToken: TestContext.Current.CancellationToken);

        var board = Assert.Single(snap.SafeRepos);
        Assert.Equal(3, board.SafeJobs.Count);

        var active = board.SafeJobs[0].Job;
        Assert.True(CardInspection.IsActive(active));
        Assert.Equal(3, CardInspection.CurrentVisit(active));
        Assert.Equal(1500, CardInspection.TotalTokens(active));
        Assert.Equal(0.04m, CardInspection.TotalCostUsd(active));
        Assert.Equal("Write: spec.md", CardInspection.LatestActivity(active));
        Assert.Equal("claude-sonnet-4", CardInspection.LatestModel(active.Steps[0]));
        Assert.Equal(KuggTheme.WarnHex, KuggTheme.StageColor(active));

        // Board-agnostic terminal detection: custom end state with Ended != null & Stage.Rejected
        Assert.True(CardInspection.IsTerminal(board.SafeJobs[1].Job));
        Assert.Equal(KuggTheme.GoodHex, KuggTheme.StageColor(board.SafeJobs[1].Job));
        Assert.True(CardInspection.IsTerminal(board.SafeJobs[2].Job));
        Assert.True(CardInspection.IsCancelled(board.SafeJobs[2].Job));
        Assert.Equal(KuggTheme.MutedHex, KuggTheme.StageColor(board.SafeJobs[2].Job));

        // Escaping prevents Spectre Markup crash when card stage/title contains [brackets]
        var choice = CardSelection.FormatCardChoice((board, board.SafeJobs[0]));
        _ = new Markup(choice);
    }

    private static Card ActiveCard() => new()
    {
        Id = "007-fix-auth",
        Title = "Fix [auth] middleware",
        Branch = "kugg/007-fix-auth",
        Base = "main",
        Stage = Stage.NeedsHuman,
        Note = "Confirm token lifetime?",
        Workflow = new WorkflowProgress { Workspace = "default", StepName = "Clarify", Visit = 3 },
        Steps =
        [
            new StepRun
            {
                Step = "spec",
                Agent = "analyst",
                Status = StepStatus.Done,
                Models = ["claude-sonnet-4"],
                InputTokens = 1200,
                OutputTokens = 300,
                CostUsd = 0.04m,
                Ended = DateTimeOffset.UtcNow,
                Recent = ["Read: Program.cs", "Write: spec.md"],
            },
        ],
    };

    private static string BoardPayload()
    {
        var customFinishedCard = new Card
        {
            Id = "008-published",
            Title = "Publish release notes",
            Branch = "kugg/008-published",
            Base = "main",
            Stage = "shipped-to-prod",
            Ended = DateTimeOffset.UtcNow,
        };
        var cancelledCard = new Card
        {
            Id = "009-aborted",
            Title = "Old idea",
            Branch = "kugg/009-aborted",
            Base = "main",
            Stage = Stage.Rejected,
        };

        return JsonSerializer.Serialize(new
        {
            Now = DateTimeOffset.UtcNow,
            Workspaces = true,
            Runners = false,
            Repos = new[]
            {
                new
                {
                    Id = "ws-1",
                    RepositoryId = "repo-1",
                    Name = "Custom Board",
                    WorkspaceId = "custom",
                    TeamId = "team-1",
                    TeamName = "Team",
                    WorkspaceName = "Custom",
                    Color = "#19222e",
                    Purpose = "Custom workflow",
                    ConfigurationError = (string?)null,
                    Jobs = new object[]
                    {
                        new { Job = ActiveCard(), Live = true, Files = Array.Empty<object>(), Actions = Array.Empty<object>() },
                        new { Job = customFinishedCard, Live = false, Files = Array.Empty<object>(), Actions = Array.Empty<object>() },
                        new { Job = cancelledCard, Live = false, Files = Array.Empty<object>(), Actions = Array.Empty<object>() },
                    },
                },
            },
        }, BoardJson.Options);
    }
}
