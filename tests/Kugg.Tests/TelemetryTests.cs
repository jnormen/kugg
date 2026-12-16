using Kugg.Boards;
using Kugg.Dashboard;
using Kugg.Engine;

namespace Kugg.Tests;

/// <summary>
/// The stream readers, the intake header, the security scans' parsers and code health, fed with
/// output captured from the real tools (claude 2.1.284, codex-cli 0.169.0, copilot 1.0.115),
/// trimmed to the events that matter.
/// </summary>
public sealed class TelemetryTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("factory-telemetry-");

    public void Dispose() => TestWorkspace.DeleteCheckout(_root);

    [Fact]
    public void ClaudeStream_CountsUsageOncePerMessage_AndTakesCostFromTheResult()
    {
        string[] lines =
        [
            """{"type":"system","subtype":"init","session_id":"a93ab6cb","model":"claude-haiku-4-5-20251001"}""",
            """{"type":"system","subtype":"thinking_tokens","estimated_tokens":50}""",
            """{"type":"assistant","message":{"id":"msg_1","model":"claude-haiku-4-5-20251001","content":[{"type":"thinking","thinking":"…"}],"usage":{"input_tokens":10,"cache_creation_input_tokens":11227,"cache_read_input_tokens":14848,"output_tokens":3}}}""",
            """{"type":"assistant","message":{"id":"msg_1","model":"claude-haiku-4-5-20251001","content":[{"type":"text","text":"Hi!"}],"usage":{"input_tokens":10,"cache_creation_input_tokens":11227,"cache_read_input_tokens":14848,"output_tokens":3}}}""",
            """{"type":"assistant","message":{"id":"msg_2","model":"claude-haiku-4-5-20251001","content":[{"type":"tool_use","name":"Bash","input":{"command":"dotnet test Demo.slnx","description":"Run the tests"}}],"usage":{"input_tokens":5,"output_tokens":20}}}""",
            "not json at all",
            """{"type":"result","subtype":"success","is_error":false,"total_cost_usd":0.0250388,"duration_ms":2986,"num_turns":1,"session_id":"a93ab6cb","modelUsage":{"claude-haiku-4-5-20251001":{"inputTokens":10,"outputTokens":218,"cacheReadInputTokens":14848,"cacheCreationInputTokens":11227,"thinkingTokens":189,"costUSD":0.0250388}}}""",
        ];
        var run = new StepRun { Step = "builder" };
        var stream = new ClaudeStream();

        // Before the result: running sums, one count per message id.
        foreach (var line in lines[..5])
            stream.Accept(line, run);
        Assert.Equal(15, run.InputTokens);
        Assert.Equal(23, run.OutputTokens);
        Assert.Null(run.CostUsd);
        Assert.Equal("▶ Bash: Run the tests", run.Recent[^1]);

        foreach (var line in lines[5..])
            stream.Accept(line, run);

        Assert.Equal(0.0250388m, run.CostUsd);
        Assert.Equal(10, run.InputTokens);
        Assert.Equal(218, run.OutputTokens);
        Assert.Equal(14848, run.CacheReadTokens);
        Assert.Equal(11227, run.CacheWriteTokens);
        Assert.Equal(189, run.ThinkingTokens);
        Assert.Equal(2986, run.DurationMs);
        Assert.Equal(1, run.Turns);
        Assert.Equal("a93ab6cb", run.SessionId);
        Assert.Equal(["claude-haiku-4-5-20251001"], run.Models);
        Assert.True(run.TokensReported);
        Assert.NotNull(run.LastEventAt);
    }

    [Fact]
    public void Signals_KeepExplicitToolAndFileEventsAcrossPolls()
    {
        var run = new StepRun { Step = "custom-review" };
        new ClaudeStream().Accept("""{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Read","input":{"file_path":"spec.md"}},{"type":"tool_use","name":"Bash","input":{"command":"cat other.md"}}]}}""", run);
        var earlier = run.Snapshot();
        new CopilotStream("unused").Accept("""{"type":"tool.execution_start","data":{"toolName":"view","arguments":{"path":"memory/decision.md"}}}""", run);
        var codex = new CodexStream();
        codex.Accept("""{"type":"item.completed","item":{"type":"file_change","changes":[{"path":"src/a.cs"},{"path":"src/b.cs"}]}}""", run);
        Assert.Equal(["spec.md", null], earlier.Signals.Select(s => s.Path));
        Assert.Equal(["Read", "Bash", "view", "file change", "file change"], run.Signals.Select(s => s.Tool));
        Assert.Equal(["spec.md", null, "memory/decision.md", "src/a.cs", "src/b.cs"], run.Signals.Select(s => s.Path));
        for (var i = 0; i < 70; i++)
            codex.Accept("""{"type":"item.started","item":{"type":"command_execution","command":"dotnet test"}}""", run);
        Assert.Equal(64, run.Signals.Count);
        Assert.Equal(75, run.Signals[^1].Sequence);
    }

    [Theory]
    [InlineData("/workspace/definition/skills/review/SKILL.md", "skills/review/SKILL.md", true)]
    [InlineData("/workspace/definition-copy/skills/review/SKILL.md", "/workspace/definition-copy/skills/review/SKILL.md", false)]
    public void Signals_IdentifyFilesInTheActualBoardSnapshot(string file, string expected, bool boardFile)
    {
        var run = new StepRun { Step = "custom-review", DefinitionRoot = "/workspace/definition" };
        new ClaudeStream().Accept($$$"""{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Read","input":{"file_path":"{{{file}}}"}}]}}""", run);
        var signal = Assert.Single(run.Signals);
        Assert.Equal(expected, signal.Path);
        Assert.Equal(boardFile, signal.BoardFile);
    }

    [Fact]
    public void ClaudeStream_HeartbeatsAreNotActivity_SoAHungCommandShowsAsQuiet()
    {
        var run = new StepRun { Step = "builder" };
        var stream = new ClaudeStream();
        stream.Accept("""{"type":"assistant","message":{"id":"m1","content":[{"type":"tool_use","name":"Bash","input":{"command":"timeout 900 dotnet run --project tests/Api.E2E.Tests/Api.E2E.Tests.csproj"}}]}}""", run);
        Assert.NotNull(run.LastEventAt);
        var started = DateTimeOffset.UtcNow.AddMinutes(-21);
        run.LastEventAt = started;

        for (var beat = 1; beat <= 3; beat++)
            stream.Accept($$"""{"type":"tool_progress","tool_name":"Bash","elapsed_time_seconds":{{beat * 30}},"heartbeat":true}""", run);

        Assert.Equal(started, run.LastEventAt);
        Assert.False(AgentCli.IsStalled(run, TimeSpan.FromMinutes(20), started.AddMinutes(19)));
        Assert.True(AgentCli.IsStalled(run, TimeSpan.FromMinutes(20), started.AddMinutes(21)));
    }

    [Theory]
    [InlineData(true, 1, "error")]
    [InlineData(false, 0, "done")]
    public async Task AgentCli_UsesTheLastResultWhenTheProcessExitsZero(bool lastFailed, int expected, string status)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        var windows = OperatingSystem.IsWindows();
        var script = Path.Combine(bin, windows ? "claude.cmd" : "claude");
        string Emit(bool error)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new { type = "result", is_error = error });
            return windows ? $"echo {json}\r\n" : $"echo '{json}'\n";
        }
        File.WriteAllText(script, (windows ? "@echo off\r\n" : "#!/bin/sh\n") + Emit(!lastFailed) + Emit(lastFailed));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var run = new StepRun { Step = "weave" };
        var exit = await new AgentCli("claude", ProcessRunner.WithFirstOnPath(bin)).RunAsync(new()
        {
            Role = "weaver", PromptFile = Path.Combine(_root, "task.md"), WorkingDirectory = _root,
            LogBase = Path.Combine(_root, "logs", "weave"), Timeout = TimeSpan.FromMinutes(1), QuietLimit = TimeSpan.FromMinutes(1),
        }, run, _ => { }, TestContext.Current.CancellationToken);
        Assert.Equal(expected, exit);
        Assert.Equal(status, run.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AgentCli_TemporaryProgressWriteFailureDoesNotAbortTheAgent(bool failAtEnd)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        var script = Path.Combine(bin, OperatingSystem.IsWindows() ? "claude.cmd" : "claude");
        File.WriteAllText(script, OperatingSystem.IsWindows()
            ? "@echo off\r\necho {\"type\":\"result\",\"is_error\":false}\r\n"
            : "#!/bin/sh\necho '{\"type\":\"result\",\"is_error\":false}'\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var run = new StepRun { Step = "weave" };
        StepRun? saved = null;
        void Save(StepRun snapshot)
        {
            if (failAtEnd && snapshot.Ended != null) throw new UnauthorizedAccessException("Final save denied");
            if (!failAtEnd && snapshot.Ended == null) throw new IOException("Board is locked");
            saved = snapshot;
        }
        var log = Path.Combine(_root, "logs", "weave");
        var exit = await new AgentCli("claude", ProcessRunner.WithFirstOnPath(bin)).RunAsync(new()
        {
            Role = "weaver", PromptFile = Path.Combine(_root, "task.md"), WorkingDirectory = _root,
            LogBase = log, Timeout = TimeSpan.FromMinutes(1), QuietLimit = TimeSpan.FromMinutes(1),
        }, run, Save, TestContext.Current.CancellationToken);
        Assert.Equal(0, exit);
        Assert.Equal(StepStatus.Done, run.Status);
        Assert.NotNull(run.Ended);
        Assert.Equal(failAtEnd ? StepStatus.Running : StepStatus.Done, saved?.Status);
        Assert.Contains("Progress save delayed", File.ReadAllText(log + ".log"));
    }

    [Fact]
    public async Task AgentCli_StopsAStepThatGoesQuiet_AsStalled()
    {
        // "claude" here is a script that prints one event and then hangs, like a hung test run.
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        if (OperatingSystem.IsWindows())
            File.WriteAllText(Path.Combine(bin, "claude.cmd"),
                "@echo off\r\necho {\"type\":\"assistant\",\"message\":{\"id\":\"m1\",\"content\":[{\"type\":\"tool_use\",\"name\":\"Bash\",\"input\":{\"command\":\"dotnet test\"}}]}}\r\nping -n 60 127.0.0.1 >nul\r\n");
        else
        {
            var script = Path.Combine(bin, "claude");
            File.WriteAllText(script, "#!/bin/sh\necho '{\"type\":\"assistant\",\"message\":{\"id\":\"m1\",\"content\":[{\"type\":\"tool_use\",\"name\":\"Bash\",\"input\":{\"command\":\"dotnet test\"}}]}}'\nsleep 60\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var run = new StepRun { Step = "builder" };
        var logBase = Path.Combine(_root, "logs", "builder-r1");
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var exit = await new AgentCli("claude", ProcessRunner.WithFirstOnPath(bin)).RunAsync(new()
        {
            Role = "builder", PromptFile = Path.Combine(_root, "prompt.md"), WorkingDirectory = _root, LogBase = logBase,
            Timeout = TimeSpan.FromMinutes(5), QuietLimit = TimeSpan.FromSeconds(2),
        }, run, _ => { }, TestContext.Current.CancellationToken);

        Assert.Equal(-1, exit);
        Assert.Equal("stalled", run.Status);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"took {clock.Elapsed}");
        Assert.Contains("did nothing for", File.ReadAllText(logBase + ".log"));
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public async Task Dashboard_KeepsServingWhileAPageAsks_AndExitsWhenNobodyDoes()
    {
        var server = new DashboardServer(FreePort(), _root);
        var running = await server.StartAsync(TestContext.Current.CancellationToken, idleExit: TimeSpan.FromSeconds(1));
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
        var server = new DashboardServer(FreePort(), _root) { TabGrace = TimeSpan.FromMilliseconds(600) };
        var running = await server.StartAsync(stop.Token, TimeSpan.FromMinutes(10));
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
        var server = new DashboardServer(FreePort(), _root) { RegisteredRepositories = () => [] };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var serving = await server.StartAsync(stop.Token);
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
        Kugg.Boards.BoardInstaller.Create(_root, "sample");
        var columnFolder = Path.Combine(Kugg.Boards.BoardFolders.DirectoryFor(_root, "sample"), "columns");
        var waiting = Path.Combine(columnFolder, "needs-you.yaml");
        File.WriteAllText(waiting, File.ReadAllText(waiting).Replace("name: Needs you", "name: Ask the owner"));
        var review = Path.Combine(columnFolder, "review.yaml");
        File.WriteAllText(review, File.ReadAllText(review).Replace("name: Review", "name: Kalle Anka")
            .Replace("Reviewers read the change · docs brought up to date", "Ask the neighbor")
            .Replace("icon: review", "icon: 🦆"));
        var server = new DashboardServer(FreePort(), _root) { RegisteredRepositories = () => [] };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var running = await server.StartAsync(stop.Token);
        try
        {
            using var http = new HttpClient();
            using var json = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync(server.Url + "api/boards", stop.Token));
            var repo = Assert.Single(json.RootElement.GetProperty("repos").EnumerateArray());
            var columns = repo.GetProperty("columns").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!);
            Assert.Contains(columns["Ask the owner"].GetProperty("states").EnumerateArray(), s => s.GetString() == "needs-human");
            var custom = columns["Kalle Anka"];
            Assert.Equal("Ask the neighbor", custom.GetProperty("description").GetString());
            Assert.Equal("🦆", custom.GetProperty("icon").GetString());
            Assert.True(columns["Ask the owner"].GetProperty("highlight").GetBoolean());
            var steps = custom.GetProperty("steps").EnumerateArray().Select(s => s.GetString()!).ToList();
            Assert.Equal(["Change review", "Systems review", "Review", "Documentation"],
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
        using var changes = new BoardChanges(null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<BoardChanges>.Instance);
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

    [Fact]
    public async Task WorkspaceDashboard_DiscoversReposOnPollAndKeepsIdenticalJobIdsSeparate()
    {
        var another = Directory.CreateDirectory(Path.Combine(_root, "another")).FullName;
        const string jobId = "001-same";
        TestWorkspace.Join(another);
        Kugg.Boards.BoardInstaller.Create(_root, "sample");
        Kugg.Boards.BoardInstaller.Create(another, "sample");
        var first = Kugg.Engine.CardStore.Runtime(_root, "sample");
        var second = Kugg.Engine.CardStore.Runtime(another, "sample");
        RegisteredRepo[] registered = [];
        var server = new DashboardServer(FreePort(), _root) { RegisteredRepositories = () => registered };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var serving = await server.StartAsync(stop.Token);
        try
        {
            foreach (var state in new[] { first, second })
            {
                Directory.CreateDirectory(state.JobDirectory(jobId));
                File.WriteAllText(Path.Combine(state.JobDirectory(jobId), "feature.md"), state.StateDirectory);
                state.Board.Update(b => b.Jobs.Add(new Card { Id = jobId, Base = "main", Branch = "feature/same", Title = state.StateDirectory }));
            }
            using var http = new HttpClient { BaseAddress = new Uri(server.Url) };
            async Task<System.Text.Json.JsonElement> Poll()
            {
                using var json = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync("api/boards", stop.Token));
                return json.RootElement.Clone();
            }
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
            var boards = after.GetProperty("repos").EnumerateArray().ToArray();
            Assert.Equal(2, boards.Length);
            Assert.Equal(2, boards.Select(b => b.GetProperty("repositoryId").GetString()).Distinct().Count());
            Assert.Equal(2, boards.Select(b => b.GetProperty("id").GetString()).Distinct().Count());
            foreach (var board in boards)
            {
                var job = Assert.Single(board.GetProperty("jobs").EnumerateArray()).GetProperty("job");
                var id = Uri.EscapeDataString(board.GetProperty("id").GetString()!);
                Assert.Equal(job.GetProperty("title").GetString(), await http.GetStringAsync($"api/file?repo={id}&path={jobId}/feature.md", stop.Token));
                Assert.Equal(new DirectoryInfo(board.GetProperty("path").GetString()!).Name, board.GetProperty("name").GetString());
            }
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
        var sut = new DashboardServer(FreePort(), _root);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var serving = await sut.StartAsync(stop.Token);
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
        var server = new DashboardServer(FreePort(), _root);
        var running = await server.StartAsync(TestContext.Current.CancellationToken);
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
    public async Task StartAsync_ForbidsFramingByOtherSitesAndTypeSniffing_When_AnyPathIsAsked(string path, string policy)
    {
        // Arrange
        var sut = new DashboardServer(FreePort(), _root);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var serving = await sut.StartAsync(stop.Token);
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
        // Arrange
        Kugg.Boards.BoardInstaller.Create(_root, "sample");
        var sut = new DashboardServer(FreePort(), _root) { RegisteredRepositories = () => [] };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var serving = await sut.StartAsync(stop.Token);
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, sut.Url + "api/workspace/answer")
        {
            Content = new StringContent($$"""{"workspace":"{{TestWorkspace.BoardId(_root, "sample")}}","answer":"yes"}"""),
        };
        request.Headers.Add(DashboardServer.StopHeader, "workspace");
        request.Headers.Add("Origin", sut.Url.TrimEnd('/'));
        try
        {
            // Act
            using var response = await http.SendAsync(request, stop.Token);

            // Assert
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }
    }

    [Fact]
    public async Task RunAsync_Answers400_When_TheRequestNamesAnotherHost()
    {
        // Arrange
        var sut = new DashboardServer(FreePort(), _root) { RegisteredRepositories = () => [] };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var serving = await sut.StartAsync(stop.Token);
        using var http = new HttpClient();
        try
        {
            // Act: the same socket, but the name a rebinding page would send.
            // The loopback addresses are this machine's own; any other name is refused, however the request got here.
            using var request = new HttpRequestMessage(HttpMethod.Get, sut.Url.Replace("localhost", "127.0.0.1") + "api/boards");
            request.Headers.Host = "boards.example:" + new Uri(sut.Url).Port;
            using var response = await http.SendAsync(request, stop.Token);

            // Assert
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
        var sut = new DashboardServer(FreePort(), _root)
        {
            RegisteredRepositories = () => throw new NotSupportedException(@"C:\Users\someone\registry.json is broken"),
            ReportFailure = reported.Enqueue,
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var serving = await sut.StartAsync(stop.Token);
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

    [Fact]
    public void ToolLists_AreTranslatedWithoutWeakeningExplicitLean()
    {
        string[] tools = ["Read", "Grep", "Glob"];
        Assert.Empty(AgentCli.ToolArguments("codex", null, tools, true, false));
        Assert.Throws<InvalidOperationException>(() => AgentCli.ToolArguments("codex", null, tools, true, true));
        Assert.Throws<InvalidOperationException>(() => AgentCli.ToolArguments("claude", null, tools, true, true));
        Assert.Throws<InvalidOperationException>(() => AgentCli.ToolArguments("claude", "--tools", tools, true, true));
        Assert.Equal("--strict-mcp-config --tools Read,Grep,Glob,Write",
            AgentCli.ToolArguments("claude", "--strict-mcp-config --tools", tools, true, false));
        Assert.Equal("--disable-builtin-mcps --available-tools view grep glob create",
            AgentCli.ToolArguments("copilot", "--disable-builtin-mcps --available-tools", tools, true, false));
    }

    [Fact]
    public async Task RunAsync_RefusesUnrestrictedLaunch_When_TheCliHelpNamesNone()
    {
        // Arrange: "claude" here is a script that answers everything, --help too, with one result event.
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        if (OperatingSystem.IsWindows())
            File.WriteAllText(Path.Combine(bin, "claude.cmd"), "@echo off\r\necho {\"type\":\"result\",\"subtype\":\"success\"}\r\n");
        else
        {
            var script = Path.Combine(bin, "claude");
            File.WriteAllText(script, "#!/bin/sh\necho '{\"type\":\"result\",\"subtype\":\"success\"}'\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var logBase = Path.Combine(_root, "logs", "builder-r1");
        var sut = new AgentCli("claude", ProcessRunner.WithFirstOnPath(bin));
        // Act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.RunAsync(new()
        {
            Role = "builder", PromptFile = Path.Combine(_root, "prompt.md"), WorkingDirectory = _root, LogBase = logBase,
            Timeout = TimeSpan.FromMinutes(1), QuietLimit = TimeSpan.FromMinutes(1), Lean = true,
        }, new StepRun { Step = "builder" }, _ => { }, TestContext.Current.CancellationToken));

        Assert.Contains("cannot enforce", error.Message);
        Assert.False(File.Exists(logBase + ".log"));
    }

    [Fact]
    public void CodexStream_SumsTurns_SplitsCachedInput_AndReportsNoCost()
    {
        string[] lines =
        [
            """{"type":"thread.started","thread_id":"01a211f0-a80b"}""",
            """{"type":"turn.started"}""",
            """{"type":"item.started","item":{"id":"item_1","type":"command_execution","command":"pwsh -Command 'echo hello'","aggregated_output":"","exit_code":null,"status":"in_progress"}}""",
            """{"type":"item.completed","item":{"id":"item_2","type":"agent_message","text":"done"}}""",
            """{"type":"turn.completed","usage":{"input_tokens":51099,"cached_input_tokens":39296,"cache_write_input_tokens":0,"output_tokens":53,"reasoning_output_tokens":7}}""",
        ];
        var run = new StepRun { Step = "code" };
        var stream = new CodexStream();

        foreach (var line in lines)
            stream.Accept(line, run);

        Assert.Equal("01a211f0-a80b", run.SessionId);
        Assert.Equal(51099 - 39296, run.InputTokens);
        Assert.Equal(39296, run.CacheReadTokens);
        Assert.Equal(53, run.OutputTokens);
        Assert.Equal(7, run.ThinkingTokens);
        Assert.Null(run.CostUsd);
        Assert.Equal("codex reports no cost", run.CostNote);
        Assert.Contains("▶ shell: pwsh -Command 'echo hello'", run.Recent);
        Assert.Equal("💬 done", run.Recent[^1]);
    }

    [Fact]
    public void CopilotStream_ReadsActivityLive_AndTokensAndPremiumRequestsFromTheUsageFile()
    {
        var usage = Path.Combine(_root, "usage.json");
        File.WriteAllText(usage, """
            { "totalPremiumRequestCost": 1, "totalApiDurationMs": 983,
              "modelMetrics": { "claude-sonnet-5.5": { "usage": { "inputTokens": 32448, "outputTokens": 13, "cacheReadTokens": 0, "cacheWriteTokens": 32444, "reasoningTokens": 0 } } } }
            """);
        string[] lines =
        [
            """{"type":"session.start","data":{"sessionId":"e0801057"}}""",
            """{"type":"session.model_change","data":{"newModel":"claude-sonnet-5.5"}}""",
            """{"type":"tool.execution_start","data":{"toolName":"powershell","arguments":{"command":"echo hello","description":"Echo hello"}}}""",
            """{"type":"assistant.message","data":{"model":"claude-sonnet-5.5","content":"Hi! How can I help you today?","toolRequests":[]}}""",
            """{"type":"assistant.turn_end","data":{"turnId":"0"}}""",
            """{"type":"result"}""",
        ];
        var run = new StepRun { Step = "test" };
        var stream = new CopilotStream(usage);

        foreach (var line in lines)
            stream.Accept(line, run);
        Assert.False(run.TokensReported);
        stream.Finish(run);

        Assert.Equal("e0801057", run.SessionId);
        Assert.Equal(["claude-sonnet-5.5"], run.Models);
        Assert.Equal(4, run.InputTokens);
        Assert.Equal(13, run.OutputTokens);
        Assert.Equal(32444, run.CacheWriteTokens);
        Assert.Equal(983, run.DurationMs);
        Assert.Equal(1, run.Turns);
        Assert.Null(run.CostUsd);
        Assert.Equal("1 premium request", run.CostNote);
        Assert.Equal(["▶ powershell: Echo hello", "💬 Hi! How can I help you today?"], run.Recent);
    }

    [Fact]
    public void CopilotStream_TakesGitHubAiCredits_When_TheUsageFileReportsThem()
    {
        // Arrange: trimmed from a real copilot 1.0.116 usage file, which reports both units.
        var usage = Path.Combine(_root, "usage.json");
        File.WriteAllText(usage, """
            { "totalPremiumRequestCost": 1, "totalNanoAiu": 15638240000, "aiCreditsStatus": "complete", "totalApiDurationMs": 31302,
              "modelMetrics": { "claude-sonnet-5.5": { "usage": { "inputTokens": 484314, "outputTokens": 3882, "cacheReadTokens": 455504, "cacheWriteTokens": 28784, "reasoningTokens": 553 } } } }
            """);
        var run = new StepRun { Step = "builder" };
        var sut = new CopilotStream(usage);

        // Act
        sut.Finish(run);

        // Assert
        Assert.Equal(15.63824m, run.Credits);
        Assert.Null(run.CostNote);
        Assert.Null(run.CostUsd);
        Assert.Equal(26, run.InputTokens);
    }

    [Fact]
    public void Recent_KeepsOnlyTheLastFewLines()
    {
        var run = new StepRun { Step = "builder" };
        var stream = new ClaudeStream();
        for (var i = 0; i < 10; i++)
            stream.Accept($$$"""{"type":"assistant","message":{"id":"m{{{i}}}","content":[{"type":"text","text":"line {{{i}}}"}]}}""", run);

        Assert.Equal(AgentStream.RecentLines, run.Recent.Count);
        Assert.Equal("💬 line 9", run.Recent[^1]);
    }

    [Fact]
    public void ClaudeStream_AddsUpTurnsAndTime_When_TheSessionEndsItsTurnMoreThanOnce()
    {
        // Arrange: a builder that waited for a background test run sends a result per turn end.
        // Cost and tokens in each cover the whole session; turns and duration only that part.
        string[] lines =
        [
            """{"type":"result","subtype":"success","is_error":false,"total_cost_usd":5.3162,"duration_ms":884896,"num_turns":73,"modelUsage":{"claude-opus-5-5":{"inputTokens":118,"outputTokens":87471,"cacheReadInputTokens":9182899,"cacheCreationInputTokens":216214}}}""",
            """{"type":"result","subtype":"success","is_error":false,"total_cost_usd":5.7304,"duration_ms":64779,"num_turns":4,"modelUsage":{"claude-opus-5-5":{"inputTokens":128,"outputTokens":94674,"cacheReadInputTokens":10113858,"cacheCreationInputTokens":226701}}}""",
        ];
        var run = new StepRun { Step = "builder" };
        var sut = new ClaudeStream();

        // Act
        foreach (var line in lines)
            sut.Accept(line, run);

        // Assert
        Assert.Equal(77, run.Turns);
        Assert.Equal(884896 + 64779, run.DurationMs);
        Assert.Equal(5.7304m, run.CostUsd);
        Assert.Equal(94674, run.OutputTokens);
        Assert.Equal(10113858, run.CacheReadTokens);
    }

    [Theory]
    [InlineData("""{"type":"assistant"}""")]
    [InlineData("""{"type":"assistant","message":"text"}""")]
    [InlineData("""{"type":"assistant","message":{"id":"m1","usage":7,"content":{}}}""")]
    public void Accept_ReadsNothing_When_AnAssistantEventHasAnUnknownShape(string line)
    {
        // Arrange
        var run = new StepRun { Step = "builder" };
        var sut = new ClaudeStream();

        // Act
        var readable = sut.Accept(line, run);

        // Assert
        Assert.Null(readable);
        Assert.Empty(run.Recent);
        Assert.Equal(0, run.InputTokens);
    }

    [Fact]
    public void Accept_CutsTheFraction_When_AResultReportsTimeAndTurnsAsFractions()
    {
        // Arrange
        var run = new StepRun { Step = "builder" };
        var sut = new ClaudeStream();

        // Act
        sut.Accept("""{"type":"result","subtype":"success","total_cost_usd":0.25,"duration_ms":2986.7,"num_turns":3.0}""", run);

        // Assert
        Assert.Equal(2986, run.DurationMs);
        Assert.Equal(3, run.Turns);
        Assert.Equal(0.25m, run.CostUsd);
    }

    [Theory]
    [InlineData("[1, 2]")]
    [InlineData("\"usage\"")]
    [InlineData("{ \"modelMetrics\": ")]
    public void Finish_NotesAnUnreadableUsageFile_When_ItIsNotAUsageObject(string content)
    {
        // Arrange
        var usage = Path.Combine(_root, "usage.json");
        File.WriteAllText(usage, content);
        var run = new StepRun { Step = "builder" };
        var sut = new CopilotStream(usage);

        // Act
        sut.Finish(run);

        // Assert
        Assert.Equal("copilot usage file unreadable", run.CostNote);
        Assert.False(run.TokensReported);
    }

    [Fact]
    public void Finish_CutsTheFraction_When_TheUsageFileReportsTimeAsAFraction()
    {
        // Arrange
        var usage = Path.Combine(_root, "usage.json");
        File.WriteAllText(usage, """{ "totalApiDurationMs": 983.5, "totalPremiumRequestCost": 2 }""");
        var run = new StepRun { Step = "builder" };
        var sut = new CopilotStream(usage);

        // Act
        sut.Finish(run);

        // Assert
        Assert.Equal(983, run.DurationMs);
        Assert.Equal("2 premium requests", run.CostNote);
    }

    [Theory]
    [InlineData("claude-code_2-1-332_agent", null, "claude")]
    [InlineData("github-copilot-cli", null, "copilot")]
    [InlineData("codex", null, "codex")]
    [InlineData(null, "1", "claude")]
    [InlineData("cursor-agent", null, null)]
    [InlineData(null, null, null)]
    public void Calling_NamesTheCliThisProcessWasStartedFrom(string? aiAgent, string? claudeCode, string? expected)
    {
        // Arrange
        var environment = new Dictionary<string, string?> { ["AI_AGENT"] = aiAgent, ["CLAUDECODE"] = claudeCode };

        // Act
        var tool = AgentCli.Calling(name => environment.GetValueOrDefault(name));

        // Assert
        Assert.Equal(expected, tool);
    }

    [Fact]
    public void Render_WritesEverySettingWithItsDefault_SoItCanBeChanged()
    {
        // Arrange
        var config = RepoConfig.BoardDefaults.ReplaceLineEndings("\n");

        // Assert
        Assert.Contains($"- stallWarningSeconds: {RepoConfig.DefaultStallWarningSeconds}\n", config);
        Assert.Contains($"- stallTimeoutMinutes: {RepoConfig.DefaultStallTimeoutMinutes}\n", config);
        Assert.Contains($"- repeatLimit: {RepoConfig.DefaultRepeatLimit}\n", config);
        Assert.Contains("- agentTools: all\n", config);
    }

    [Theory]
    [InlineData(false, false, nameof(AgentCli.StopReason.Timeout))]
    [InlineData(false, true, nameof(AgentCli.StopReason.Stalled))]
    [InlineData(true, false, nameof(AgentCli.StopReason.Looping))]
    [InlineData(true, true, nameof(AgentCli.StopReason.Looping))]
    public void WhyStopped_PutsLoopingBeforeStalledBeforeTimeout_When_SeveralApply(bool looping, bool wentQuiet, string expected)
    {
        // Act
        var sut = AgentCli.WhyStopped(looping, wentQuiet);

        // Assert
        Assert.Equal(Enum.Parse<AgentCli.StopReason>(expected), sut);
    }

    [Theory]
    [InlineData("copilot", "automatic", " --model auto")]
    [InlineData("copilot", "Auto", " --model auto")]
    [InlineData("claude", "automatic", null)]
    [InlineData("codex", "automatic", null)]
    [InlineData("claude", "opus", " --model opus")]
    [InlineData("copilot", "claude-opus-5.5", " --model claude-opus-5.5")]
    public void Arguments_LeavesTheChoiceToTheCli_When_TheModelIsAutomatic(string tool, string model, string? expected)
    {
        // Act
        var sut = AgentCli.Arguments(tool, "do it", "usage.json", "", model);

        // Assert
        if (expected is null) Assert.DoesNotContain("--model", sut);
        else Assert.Contains(expected, sut);
    }

    [Theory]
    [InlineData("automatic", true)]
    [InlineData("AUTO", true)]
    [InlineData("opus", false)]
    [InlineData(null, false)]
    public void IsAutomaticModel_KnowsBothNames(string? model, bool expected)
    {
        // Act
        var sut = BoardDefinition.IsAutomaticModel(model);

        // Assert
        Assert.Equal(expected, sut);
    }

    [Theory]
    [InlineData(nameof(AgentCli.StopReason.Timeout), "timeout")]
    [InlineData(nameof(AgentCli.StopReason.Stalled), "stalled")]
    [InlineData(nameof(AgentCli.StopReason.Looping), "looping")]
    public void Status_IsTheStringTheEngineReads_When_ARunWasStopped(string reason, string expected)
    {
        // Act
        var sut = AgentCli.Status(Enum.Parse<AgentCli.StopReason>(reason));

        // Assert
        Assert.Equal(expected, sut);
    }

    [Theory]
    [InlineData(nameof(AgentCli.StopReason.Looping), "Bash: dotnet test", "[factory] builder made the same call 12 times in a row and was stopped. Last: Bash: dotnet test")]
    [InlineData(nameof(AgentCli.StopReason.Stalled), "Bash: dotnet test", "[factory] builder did nothing for 20 min and was stopped. Last: Bash: dotnet test")]
    [InlineData(nameof(AgentCli.StopReason.Stalled), null, "[factory] builder did nothing for 20 min and was stopped. Last: nothing yet")]
    [InlineData(nameof(AgentCli.StopReason.Timeout), "Bash: dotnet test", "[factory] builder timed out after 60 min and was stopped.")]
    public void StopNote_SaysWhatStoppedTheRun_When_TheRunnerStoppedIt(string reason, string? lastAction, string expected)
    {
        // Arrange
        var options = new AgentRunOptions
        {
            Role = "builder", PromptFile = "prompt.txt", WorkingDirectory = _root, LogBase = Path.Combine(_root, "log"),
            Timeout = TimeSpan.FromMinutes(60), QuietLimit = TimeSpan.FromMinutes(20), RepeatLimit = 12,
        };

        // Act
        var sut = AgentCli.StopNote(Enum.Parse<AgentCli.StopReason>(reason), options, lastAction);

        // Assert
        Assert.Equal(expected, sut);
    }
}
