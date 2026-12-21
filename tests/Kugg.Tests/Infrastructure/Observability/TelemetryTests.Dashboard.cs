using System.Text.Json;
using Kugg.Cli.Features.LocalServer;
using Kugg.Dashboard.Features.Agents;
using Kugg.Dashboard.Features.Boards;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;

namespace Kugg.Tests.Infrastructure.Observability;

public sealed partial class TelemetryTests
{
    [Fact]
    public async Task Dashboard_KeepsServingWhileAPageAsks_AndExitsWhenNobodyDoes()
    {
        var (server, running, _) = await DashboardTestHost.StartAsync(port => new(port, _root), TestContext.Current.CancellationToken, idleExit: TimeSpan.FromSeconds(1));
        using var http = new HttpClient();

        // A page polling for longer than the idle limit keeps it alive.
        for (var poll = 0; poll < 8; poll++)
        {
            Assert.True((await http.GetAsync(server.Url, TestContext.Current.CancellationToken)).IsSuccessStatusCode);
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.False(running.IsCompleted);

        // The last tab is closed: it ends by itself.
        await running.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task BackgroundDashboardStopsOnlyAfterItsLastTabCloses()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var (server, running, _) = await DashboardTestHost.StartAsync(port => new(port, _root) { TabGrace = TimeSpan.FromMilliseconds(600) }, stop.Token, TimeSpan.FromMinutes(10));
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };
        using var board = new System.Net.WebSockets.ClientWebSocket();
        using var guide = new System.Net.WebSockets.ClientWebSocket();
        var uri = new UriBuilder(server.Url) { Scheme = "ws", Path = "/api/tab" }.Uri;
        try
        {
            foreach (var page in new[] { "/", "/guide", "/icons", "/demo" })
                Assert.Contains("/dashboard-tab.js", await http.GetStringAsync(page, stop.Token));
            foreach (var tab in new[] { board, guide })
            {
                tab.Options.SetRequestHeader("Origin", server.Url.TrimEnd('/'));
                await tab.ConnectAsync(uri, stop.Token);
            }
            await board.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, null, stop.Token);
            await Task.Delay(TimeSpan.FromSeconds(1.5), stop.Token);
            Assert.False(running.IsCompleted);
            guide.Abort(); // A browser can also disappear without a close frame.
            await running.WaitAsync(TimeSpan.FromSeconds(15), stop.Token);
        }
        finally
        {
            await stop.CancelAsync();
            await running;
        }
    }

    [Fact]
    public async Task WorkspaceDashboard_ServesTheDemoWithTheTemplateLayout()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var (server, serving, _) = await DashboardTestHost.StartAsync(port => new(port, _root) { RegisteredRepositories = () => [] }, stop.Token);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(server.Url) };
            var demo = await http.GetStringAsync("dashboard-demo.js", stop.Token);
            Assert.DoesNotContain("/* template-layout */", demo);
            Assert.Contains("export function demoBoards", demo);
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }
    }

    [Fact]
    public async Task WorkspaceDashboard_ExposesAttentionStatesAndStepRolesAfterRenamingColumns()
    {
        Kugg.Features.Boards.Installation.BoardInstaller.Create(_root, "sample");
        var columnFolder = Path.Combine(Kugg.Infrastructure.Home.BoardFolders.DirectoryFor(_root, "sample"), "columns");
        var waiting = Path.Combine(columnFolder, "needs-you.yaml");
        File.WriteAllText(waiting, File.ReadAllText(waiting).Replace("name: Needs you", "name: Ask the owner"));
        var review = Path.Combine(columnFolder, "review.yaml");
        var column = BoardDefinition.Parse<BoardColumn>(columnFolder, "review.yaml", File.ReadAllText(review));
        column.Name = "Kalle Anka";
        column.Description = "Ask the neighbor";
        column.Icon = "🦆";
        File.WriteAllText(review, BoardYamlWriter.Column(column, column.Steps));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var (server, running, _) = await DashboardTestHost.StartAsync(port => new(port, _root) { RegisteredRepositories = () => [] }, stop.Token);
        try
        {
            using var http = new HttpClient();
            using var json = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync(server.Url + "api/boards", stop.Token));
            var repo = Assert.Single(json.RootElement.GetProperty("repos").EnumerateArray());
            var columns = repo.GetProperty("columns").EnumerateArray()
                .ToDictionary(column => column.GetProperty("name").GetString() ?? throw new InvalidDataException("Missing column name."));
            Assert.Contains(columns["Ask the owner"].GetProperty("states").EnumerateArray(), s => s.GetString() == "needs-human");
            var custom = columns["Kalle Anka"];
            Assert.Equal("Ask the neighbor", custom.GetProperty("description").GetString());
            Assert.Equal("🦆", custom.GetProperty("icon").GetString());
            Assert.True(columns["Ask the owner"].GetProperty("highlight").GetBoolean());
            var steps = custom.GetProperty("steps").EnumerateArray()
                .Select(step => step.GetString() ?? throw new InvalidDataException("Missing step ID."));
            Assert.Equal(["Change review", "Change review decision", "Systems review", "Systems review decision",
                    "Review", "Review decision", "Documentation", "Text change health"],
                steps.Select(s => repo.GetProperty("stepDefinitions").GetProperty(s).GetProperty("name").GetString()));
        }
        finally
        {
            await stop.CancelAsync();
            await running;
        }
    }

    [Fact]
    public void ReadJobFile_KeepsValidUtf8_WhenTheLogWindowStartsInsideAnEmoji()
    {
        BoardInstaller.Create(_root, "sample");
        var context = new DashboardContext("http://localhost/", _root, new BoardIndex(_root, () => []));
        var board = Assert.Single(context.Boards());
        var logs = Directory.CreateDirectory(Path.Combine(board.Open().JobDirectory("001-test"), "logs"));
        var suffix = new string('a', 512 * 1024 - 1);
        File.WriteAllText(Path.Combine(logs.FullName, "work.log"), "🚀" + suffix);

        var (status, _, body) = new CardFilesApi(context).ReadJobFile(board.Id, "001-test/logs/work.log");

        Assert.Equal(200, status);
        Assert.Equal("[earlier output left out]\n" + suffix, new System.Text.UTF8Encoding(false, true).GetString(body));
    }

    private sealed class SnapshotClock : TimeProvider
    {
        public long Timestamp { get; set; }
        public override long GetTimestamp() => Timestamp;
    }

    [Fact]
    public async Task RepositoryChangesAreVisibleBeforeTheFileWatcherAndCacheExpiry()
    {
        using var sample = await SampleRepository.CreateAsync(("fold", "done"));
        var index = new BoardIndex(sample.Repo, () => [], () => [sample.Workspace]);
        using var boards = new BoardsApi(new DashboardContext("http://localhost/", sample.Repo, index), runners: true, clock: new SnapshotClock());
        using var changes = new BoardChanges(null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<BoardChanges>.Instance);
        async Task<string[]> Repositories()
        {
            var snapshot = await boards.SnapshotAsync(changes.Revision, changes, TestContext.Current.CancellationToken);
            using var json = JsonDocument.Parse(snapshot.Item3);
            var board = Assert.Single(json.RootElement.GetProperty("repos").EnumerateArray());
            return board.GetProperty("repositories").EnumerateArray().Select(r => r.GetProperty("identity").GetString()!).ToArray();
        }

        var original = Assert.Single(await Repositories());
        var path = Directory.CreateDirectory(Path.Combine(sample.Root, "second")).FullName;
        var linked = WorkspaceRepos.Add(sample.Workspace, path);
        Assert.Contains(linked.Identity, await Repositories());
        WorkspaceRepos.Remove(sample.Workspace, path);
        Assert.Equal(original, Assert.Single(await Repositories()));
        var remote = WorkspaceRepos.AttachRunner(sample.Workspace, "example.org/team/project");
        Assert.Contains(remote.Identity, await Repositories());
        WorkspaceRepos.DetachRunner(sample.Workspace, remote.Identity);
        Assert.Equal(original, Assert.Single(await Repositories()));
    }

    [Fact]
    public async Task LargeBoardBroadcastReconnectAndOldRevisionUseTheLatestScopeSnapshot()
    {
        BoardInstaller.Create(_root, "sample");
        var storage = CardStore.Runtime(_root, "sample");
        storage.Board.Update(board => board.Jobs.Add(new Card
        {
            Id = "001", Title = new string('a', 5 * 1024 * 1024), Base = "main", Branch = "work"
        }));
        var clock = new SnapshotClock();
        using var boards = new BoardsApi(new DashboardContext("http://localhost/", _root, new BoardIndex(_root, () => [])), clock: clock);
        using var changes = new BoardChanges(null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<BoardChanges>.Instance, localVersion: () => 0);
        var token = TestContext.Current.CancellationToken;
        var first = (await boards.SnapshotAsync(changes.Revision, changes, token)).Item3;
        Assert.True(first.Length > 4 * 1024 * 1024);
        Assert.Same(first, (await boards.SnapshotAsync(changes.Revision, changes, token)).Item3);
        Assert.Same(first, (await boards.SnapshotAsync(null, changes, token)).Item3);
        Assert.Same(first, (await boards.SnapshotAsync(changes.Revision - 1, changes, token)).Item3);
        storage.Board.UpdateJob("001", card => card.Title = "Changed");
        changes.Invalidate();
        var latest = (await boards.SnapshotAsync(changes.Revision - 1, changes, token)).Item3;
        Assert.Contains("Changed", System.Text.Encoding.UTF8.GetString(latest));
        Assert.Same(latest, (await boards.SnapshotAsync(null, changes, token)).Item3);
        clock.Timestamp += clock.TimestampFrequency;
        Assert.NotSame(latest, (await boards.SnapshotAsync(null, changes, token)).Item3);
    }

    [Fact]
    public void BoardsPoll_ListsAReportWhileItsWriterHoldsItOpen()
    {
        const string id = "001-review";
        BoardInstaller.Create(_root, "sample");
        var storage = CardStore.Runtime(_root, "sample");
        var visit = Directory.CreateDirectory(Path.Combine(storage.JobDirectory(id), "visit-1"));
        var report = Path.Combine(visit.FullName, "review.md");
        File.WriteAllText(report, "VERDICT: CHANGES\n");
        storage.Board.Update(board => board.Jobs.Add(new Card { Id = id, Title = "Review", Base = "main", Branch = "review" }));
        using var boards = new BoardsApi(new DashboardContext("http://localhost/", _root, new BoardIndex(_root, () => [])));

        string? PollTone()
        {
            var (status, _, body) = boards.BoardsJson();
            Assert.Equal(200, status);
            using var json = System.Text.Json.JsonDocument.Parse(body);
            var file = Assert.Single(json.RootElement.GetProperty("repos")[0].GetProperty("jobs")[0].GetProperty("files").EnumerateArray());
            Assert.Equal("visit-1/review.md", file.GetProperty("path").GetString());
            return file.TryGetProperty("tone", out var tone) ? tone.GetString() : null;
        }

        using (File.Open(report, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            var tone = PollTone();
            if (OperatingSystem.IsWindows()) Assert.Null(tone);
        }
        using (File.Open(report, FileMode.Open, FileAccess.Write, FileShare.Read))
            Assert.Equal("warn", PollTone());
    }

    private static void AddJob(BoardRuntime state, string jobId)
    {
        Directory.CreateDirectory(state.JobDirectory(jobId));
        File.WriteAllText(Path.Combine(state.JobDirectory(jobId), "feature.md"), state.StateDirectory);
        state.Board.Update(b => b.Jobs.Add(new Card { Id = jobId, Base = "main", Branch = "feature/same", Title = state.StateDirectory }));
    }

    private static async Task CheckIndependentCardsAsync(HttpClient http, JsonElement snapshot, string jobId, CancellationToken token)
    {
        var boards = snapshot.GetProperty("repos").EnumerateArray().ToArray();
        Assert.Equal(2, boards.Length);
        Assert.Equal(2, boards.Select(b => b.GetProperty("repositoryId").GetString()).Distinct().Count());
        Assert.Equal(2, boards.Select(b => b.GetProperty("id").GetString()).Distinct().Count());
        foreach (var board in boards)
        {
            var job = Assert.Single(board.GetProperty("jobs").EnumerateArray()).GetProperty("job");
            var boardId = board.GetProperty("id").GetString();
            var path = board.GetProperty("path").GetString();
            Assert.NotNull(boardId);
            Assert.NotNull(path);
            var id = Uri.EscapeDataString(boardId);
            Assert.Equal(job.GetProperty("title").GetString(), await http.GetStringAsync($"api/file?repo={id}&path={jobId}/feature.md", token));
            Assert.Equal(new DirectoryInfo(path).Name, board.GetProperty("name").GetString());
        }
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task WorkspaceDashboard_DiscoversReposOnPollAndKeepsIdenticalJobIdsSeparate()
    {
        var another = Directory.CreateDirectory(Path.Combine(_root, "another")).FullName;
        const string jobId = "001-same";
        TestWorkspace.Join(another);
        Kugg.Features.Boards.Installation.BoardInstaller.Create(_root, "sample");
        Kugg.Features.Boards.Installation.BoardInstaller.Create(another, "sample");
        var first = Kugg.Infrastructure.Storage.CardStore.Runtime(_root, "sample");
        var second = Kugg.Infrastructure.Storage.CardStore.Runtime(another, "sample");
        RegisteredRepo[] registered = [];
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var (server, serving, _) = await DashboardTestHost.StartAsync(port => new(port, _root) { RegisteredRepositories = () => registered }, stop.Token);
        try
        {
            AddJob(first, jobId);
            AddJob(second, jobId);
            using var http = new HttpClient { BaseAddress = new Uri(server.Url) };
            async Task<JsonElement> Poll() =>
                JsonSerializer.Deserialize<JsonElement>(await http.GetStringAsync("api/boards", stop.Token));
            var before = await Poll();
            Assert.Single(before.GetProperty("repos").EnumerateArray());
            registered = [RepoRegistry.Describe(another)];
            // Changing the in-memory registry sends no watcher event. Check the first fresh snapshot.
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var after = await Poll();
            while (after.GetProperty("now").GetString() == before.GetProperty("now").GetString()
                   && elapsed.Elapsed < TimeSpan.FromSeconds(3))
            {
                await Task.Delay(50, stop.Token);
                after = await Poll();
            }
            await CheckIndependentCardsAsync(http, after, jobId, stop.Token);
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
            foreach (var state in new[] { first, second })
                if (Directory.Exists(state.StateDirectory)) Directory.Delete(state.StateDirectory, true);
        }
    }

    [Fact]
    public async Task Dashboard_RejectsWrongMethodsAndCrossOriginLiveConnections()
    {
        // Arrange
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var (sut, serving, _) = await DashboardTestHost.StartAsync(port => new(port, _root), stop.Token);
        using var http = new HttpClient { BaseAddress = new Uri(sut.Url) };
        try
        {
            // Act
            using var write = await http.PostAsync("api/boards", null, stop.Token);
            using var read = await http.GetAsync("api/workspace/run", stop.Token);
            http.DefaultRequestHeaders.Add("Origin", "https://another.example");
            using var negotiate = await http.PostAsync("live/boards/negotiate?negotiateVersion=1", null, stop.Token);

            // Assert
            Assert.Equal(System.Net.HttpStatusCode.MethodNotAllowed, write.StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.MethodNotAllowed, read.StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, negotiate.StatusCode);
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }
    }

    [Fact]
    public async Task Dashboard_StopsOnALocalStopRequest_ButNotOnOneWithoutTheHeader()
    {
        var (server, running, _) = await DashboardTestHost.StartAsync(port => new(port, _root), TestContext.Current.CancellationToken);
        using var http = new HttpClient();

        var refused = await http.PostAsync(server.Url + "api/stop", null, TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.False(running.IsCompleted);

        using var stop = new HttpRequestMessage(HttpMethod.Post, server.Url + "api/stop");
        stop.Headers.Add(DashboardServer.StopHeader, "stop");
        await http.SendAsync(stop, TestContext.Current.CancellationToken);
        await running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("", "frame-ancestors 'self'")]
    [InlineData("no-such-page", "frame-ancestors 'self'")]
    [Trait("Category", "Smoke")]
    public async Task StartAsync_ForbidsFramingByOtherSitesAndTypeSniffing_When_AnyPathIsAsked(string path, string policy)
    {
        // Arrange
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var (sut, serving, _) = await DashboardTestHost.StartAsync(port => new(port, _root), stop.Token);
        using var http = new HttpClient();
        try
        {
            // Act
            using var response = await http.GetAsync(sut.Url + path, stop.Token);

            // Assert
            Assert.Equal([policy], response.Headers.GetValues("Content-Security-Policy"));
            Assert.Equal(["nosniff"], response.Headers.GetValues("X-Content-Type-Options"));
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }
    }

    [Fact]
    public async Task RunAsync_Answers400_When_AReplyNamesNoCard()
    {
        BoardInstaller.Create(_root, "sample");
        await ExpectBadRequestAsync(url =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url + "api/workspace/answer")
            {
                Content = new StringContent($$"""{"workspace":"{{TestWorkspace.BoardId(_root, "sample")}}","answer":"yes"}"""),
            };
            request.Headers.Add(DashboardServer.StopHeader, "workspace");
            request.Headers.Add("Origin", url.TrimEnd('/'));
            return request;
        });
    }

    [Fact]
    public async Task RunAsync_Answers400_When_TheRequestNamesAnotherHost()
    {
        await ExpectBadRequestAsync(url =>
        {
            // Connect to the same loopback socket with the Host header of a rebinding page.
            var request = new HttpRequestMessage(HttpMethod.Get, url.Replace("localhost", "127.0.0.1") + "api/boards");
            request.Headers.Host = "boards.example:" + new Uri(url).Port;
            return request;
        });
    }

    private async Task ExpectBadRequestAsync(Func<string, HttpRequestMessage> createRequest)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var (sut, serving, _) = await DashboardTestHost.StartAsync(port => new(port, _root) { RegisteredRepositories = () => [] }, stop.Token);
        try
        {
            using var http = new HttpClient();
            using var request = createRequest(sut.Url);
            using var response = await http.SendAsync(request, stop.Token);
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }
    }

    [Fact]
    public async Task StartAsync_AnswersAnErrorNobodyExpectedWithoutItsText_And_ReportsIt()
    {
        // Arrange: a server whose list of repositories cannot be read.
        // Even with an agent library present, scheduling must not read the checkout registry.
        Directory.CreateDirectory(AgentStore.Root);
        var reported = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var (sut, serving, _) = await DashboardTestHost.StartAsync(port => new(port, _root)
        {
            RegisteredRepositories = () => throw new NotSupportedException(@"C:\Users\someone\registry.json is broken"),
            ReportFailure = reported.Enqueue,
        }, stop.Token);
        using var http = new HttpClient();
        try
        {
            // Act
            using var answer = await http.GetAsync(sut.Url + "api/boards", TestContext.Current.CancellationToken);
            var text = await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

            // Assert: the page is told that it failed, the log why.
            Assert.Equal(System.Net.HttpStatusCode.InternalServerError, answer.StatusCode);
            Assert.Equal("The server could not answer this request. Its log says why.", text);
            var failure = Assert.Single(reported);
            Assert.StartsWith("GET /api/boards failed: System.NotSupportedException", failure);
            Assert.Contains("registry.json is broken", failure);
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }
    }

    [Fact]
    public async Task TestHostRetriesWhenTheFirstCandidateIsTakenBeforeBinding()
    {
        using var taken = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        taken.Start();
        var occupied = ((System.Net.IPEndPoint)taken.LocalEndpoint).Port;
        var first = true;
        DashboardServer Create(int port)
        {
            var candidate = first ? occupied : port;
            first = false;
            return new DashboardServer(candidate, _root) { RegisteredRepositories = () => [] };
        }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var (server, serving, bound) = await DashboardTestHost.StartAsync(Create, stop.Token);
        try
        {
            Assert.NotEqual(occupied, bound);
            Assert.Equal(bound, new Uri(server.Url).Port);
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }
    }

    [Fact]
    public async Task StartAsync_Throws_When_ThePortIsTaken()
    {
        // Arrange
        var taken = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        taken.Start();
        try
        {
            var sut = new DashboardServer(((System.Net.IPEndPoint)taken.LocalEndpoint).Port, _root);

            // Act
            var error = await Record.ExceptionAsync(() => sut.StartAsync(TestContext.Current.CancellationToken));

            // Assert
            Assert.IsType<DashboardListenException>(error);
        }
        finally
        {
            taken.Stop();
        }
    }
}
