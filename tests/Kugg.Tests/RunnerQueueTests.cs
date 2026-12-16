using System.Net;
using System.Text.Json;
using Kugg.Boards;
using Kugg.Dashboard;
using Kugg.Engine;
using Kugg.Cli.Mcp;

namespace Kugg.Tests;

/// <summary>A server whose cards' steps wait for a runner: the test is the runner. It asks for work,
/// keeps its lease and reports what the step's members delivered, over HTTP as a runner does.</summary>
public sealed class RunnerQueueTests
{
    // Lease expiry is wall time. HTTP and cancellation timers still run normally.
    internal sealed class LeaseClock : TimeProvider
    {
        private long ticks = DateTimeOffset.UnixEpoch.Ticks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
        public void Advance(TimeSpan elapsed) => Interlocked.Add(ref ticks, elapsed.Ticks);
    }

    private static readonly HttpClient RunnerHttp = new();
    private static readonly string[] Claude = ["claude"];

    /// <summary>The name the sample repository commits under: who starts its cards.</summary>
    private static readonly string[] Me = ["Test"];

    internal static async Task<(HttpStatusCode Status, JsonElement Body, string Text)> RunnerAsync(McpDashboard dashboard, string action, object call, string? origin = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{dashboard.Server.Url}api/runner/{action}");
        request.Content = new StringContent(JsonSerializer.Serialize(call, BoardJson.Options), System.Text.Encoding.UTF8, "application/json");
        if (origin != null) request.Headers.Add("Origin", origin);
        using var response = await RunnerHttp.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.StartsWith('{') ? JsonSerializer.Deserialize<JsonElement>(text) : default, text);
    }

    private static Task<(HttpStatusCode Status, JsonElement Body, string Text)> TakeAsync(McpDashboard dashboard, string[] clis, int waitSeconds = 20) =>
        RunnerAsync(dashboard, "take", new { protocolVersion = RunnerLimits.ProtocolVersion, clis, waitSeconds, owners = Me });

    private static object Report(JsonElement assignment, string outcome = "completed") => new
    {
        assignment = assignment.GetProperty("assignment").GetString(),
        leaseId = assignment.GetProperty("leaseId").GetString(),
        results = new[] { new { member = "code", outcome, report = "Hello.\n" } },
    };

    private static object Lease(JsonElement assignment) =>
        new { assignment = assignment.GetProperty("assignment").GetString(), leaseId = assignment.GetProperty("leaseId").GetString() };

    internal static async Task<string> NewCardAsync(McpDashboard dashboard, SampleRepository sample)
    {
        var result = await dashboard.Client.CallToolAsync("create_card",
            new Dictionary<string, object?> { ["board"] = sample.BoardId, ["repo"] = sample.Repo, ["request"] = "Write a greeting", ["cli"] = "claude" },
            cancellationToken: TestContext.Current.CancellationToken);
        var text = ((ModelContextProtocol.Protocol.TextContentBlock)result.Content.Single()).Text;
        Assert.True(result.IsError != true, text);
        using var response = JsonDocument.Parse(text);
        return response.RootElement.GetProperty("card").GetString()!;
    }

    internal static async Task<Card> UntilAsync(SampleRepository sample, string card, Func<Card, bool> reached, int seconds = 60)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        while (true)
        {
            var snapshot = sample.Card(card);
            if (reached(snapshot)) return snapshot;
            await Task.Delay(50, limit.Token);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(999)]
    public async Task IncompatibleRunnerCannotSpendAnAttempt(int? protocolVersion)
    {
        using var sample = await SampleRepository.CreateAsync(("collect", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2));
        var id = await NewCardAsync(server, sample);
        await UntilAsync(sample, id, card => card.Assignment != null);
        var refused = await RunnerAsync(server, "take", new { clis = Claude, owners = Me, waitSeconds = 0, protocolVersion });
        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Contains("protocol", refused.Text);
        var grant = sample.Store.Board.Find(id)!.Assignment!;
        Assert.Equal(0, grant.Attempt);
        Assert.Null(grant.LeaseId);
        var valid = await TakeAsync(server, Claude, 0);
        Assert.Equal(1, valid.Body.GetProperty("attempt").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", Report(valid.Body))).Status);
        await UntilAsync(sample, id, card => card.Stage == "done");
    }

    [Fact]
    public void StepWriterOmitsOnlyTheDefaultCheckoutMode()
    {
        Assert.DoesNotContain("repository:", BoardYamlWriter.Step(new()));
        foreach (var mode in new[] { "none", "optional" })
            Assert.Contains($"repository: {mode}", BoardYamlWriter.Step(new() { Repository = mode }));
    }

    [Fact, Trait("Storage", "Regression")]
    public async Task MissingVersionDoesNotBlockAnotherCard()
    {
        using var sample = await SampleRepository.CreateAsync(("collect", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2));
        var first = await NewCardAsync(server, sample);
        await UntilAsync(sample, first, card => card.Assignment != null);
        var second = await NewCardAsync(server, sample);
        await UntilAsync(sample, second, card => card.Assignment != null);
        sample.Store.Board.UpdateJob(first, job => job.BoardVersions.Clear());
        var next = await TakeAsync(server, Claude, 0);
        Assert.Equal(HttpStatusCode.OK, next.Status);
        Assert.Equal(second, next.Body.GetProperty("card").GetString());
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", Report(next.Body))).Status);
        await UntilAsync(sample, second, card => card.Stage == "done");
        var failed = await UntilAsync(sample, first, card => card.Stage == Stage.Failed);
        Assert.Contains("version", failed.Note);
    }

    [Fact, Trait("Storage", "Regression")]
    public async Task LockedInputLetsAnotherCardRunAndDoesNotSpendALease()
    {
        using var sample = await SampleRepository.CreateAsync(("collect", "done"));
        var clock = new LeaseClock();
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2), runnerClock: clock);
        var first = await NewCardAsync(server, sample);
        await UntilAsync(sample, first, card => card.Assignment != null);
        var second = await NewCardAsync(server, sample);
        await UntilAsync(sample, second, card => card.Assignment != null);

        var path = Path.Combine(sample.Store.JobDirectory(first), "evidence.md");
        using (File.Open(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var next = await TakeAsync(server, Claude, 0);
            Assert.Equal(HttpStatusCode.OK, next.Status);
            Assert.Equal(second, next.Body.GetProperty("card").GetString());
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", Report(next.Body))).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await TakeAsync(server, Claude, 0)).Status);
            Assert.Equal(0, sample.Card(first).Assignment!.Attempt);
            Assert.Null(sample.Card(first).Assignment!.LeaseId);
            clock.Advance(TimeSpan.FromSeconds(15));
            Assert.Equal(HttpStatusCode.NoContent, (await TakeAsync(server, Claude, 0)).Status);
            Assert.Single(sample.Card(first).Events, e => e.Text.Contains("cannot read the step input"));
        }

        clock.Advance(TimeSpan.FromSeconds(15));
        var recovered = await TakeAsync(server, Claude, 0);
        Assert.Equal(HttpStatusCode.OK, recovered.Status);
        Assert.Equal(first, recovered.Body.GetProperty("card").GetString());
        Assert.Equal(1, recovered.Body.GetProperty("attempt").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", Report(recovered.Body))).Status);
        foreach (var id in new[] { first, second })
            await UntilAsync(sample, id, card => card.Stage == "done");
    }

    [Fact]
    [Trait("Storage", "Regression")]
    public async Task DelayedRouteHoldsNoAssignmentAndResumesAfterHostReplacement()
    {
        using var sample = await SampleRepository.CreateAsync(("weave", "pack"), ("pack", "done"));
        var folder = BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key);
        File.AppendAllText(Path.Combine(folder, "steps", "weave.yaml"), "    delaySeconds: 3600\n");
        string card;
        await using (var first = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1)))
        {
            card = await NewCardAsync(first, sample);
            var assignment = (await TakeAsync(first, Claude)).Body;
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(first, "report", Report(assignment))).Status);
            var pending = await UntilAsync(sample, card, c => c.Stage == "pack" && c.Workflow?.NotBefore != null);
            Assert.Null(pending.Assignment);
            Assert.True(pending.Progress.NotBefore > DateTimeOffset.UtcNow.AddMinutes(59));
            Assert.Equal(HttpStatusCode.NoContent, (await TakeAsync(first, Claude, waitSeconds: 0)).Status);
        }

        sample.Store.Board.UpdateJob(card, job =>
        {
            job.Progress.NotBefore = DateTimeOffset.UtcNow.AddSeconds(-1);
            job.Owner = new(1, DateTime.UtcNow, "old-container");
        });
        await using var restarted = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var next = (await TakeAsync(restarted, Claude)).Body;
        Assert.Equal("pack", next.GetProperty("step").GetString());
        Assert.Null(sample.Card(card).Progress.NotBefore);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(restarted, "report", Report(next))).Status);
        Assert.Null((await UntilAsync(sample, card, c => c.Stage == "done")).Progress.NotBefore);
    }

    [Fact]
    public async Task ResumeHereBindsOneRetryToTheCallingBridgeAndRejectsStaleOrForeignCommands()
    {
        const string address = "example.invalid/orchard";
        using var sample = await SampleRepository.CreateAsync("code", "https://" + address + ".git", ("plant", "gather"), ("gather", "done"));
        var token = TestContext.Current.CancellationToken;
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(10));
        var card = await NewCardAsync(server, sample);
        var home = Path.GetFullPath("other-home");
        var desk = new RunnerCall(Clis: Claude, Repositories: [address], ProtocolVersion: RunnerLimits.ProtocolVersion, WaitSeconds: 0, Owners: Me,
            Home: RunnerLimits.HomeOf(home), CanPublish: true);
        var other = desk with { Home = "laptop:/private/repos" };
        var first = await RunnerAsync(server, "take", other with { WaitSeconds = 10 });
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", new RunnerCall(
            Assignment: first.Body.GetProperty("assignment").GetString(), LeaseId: first.Body.GetProperty("leaseId").GetString(),
            Error: "Interrupted"))).Status);
        var job = await UntilAsync(sample, card, c => c.Stage == "failed" && c.Owner == null && c.Assignment == null);
        var url = server.Server.Url;
        string? selected = null;
        using var http = new HttpClient();
        var bridge = new McpStdioBridge(() => url, (_, _) => Task.FromResult(true), http, personalHome: _ => selected);
        async Task<bool> RefusedAsync(string origin, DateTimeOffset interruption)
        {
            var rpc = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0", id = 5, method = "tools/call",
                @params = new { name = "resume_card_here", arguments = new { board = sample.BoardId, card, server = origin, interruptedAt = interruption } }
            });
            var messages = await bridge.ForwardMessageAsync(rpc, TextWriter.Null, token);
            using var response = JsonDocument.Parse(Assert.Single(messages));
            var result = response.RootElement.GetProperty("result");
            return result.TryGetProperty("isError", out var error) && error.GetBoolean();
        }

        Assert.True(await RefusedAsync(url, job.Updated)); // no personal runner
        selected = home;
        Assert.True(await RefusedAsync(url, job.Updated)); // no matching poll yet
        Assert.Equal(HttpStatusCode.NoContent, (await RunnerAsync(server, "take", desk)).Status);
        Assert.True(await RefusedAsync("https://elsewhere.invalid", job.Updated));
        Assert.True(await RefusedAsync(url, job.Updated.AddMinutes(-1)));
        Assert.Equal(job.Updated, sample.Card(card).Updated);
        Assert.False(await RefusedAsync(url.TrimEnd('/'), job.Updated));
        await UntilAsync(sample, card, c => c.Assignment?.RunnerId == RunnerLimits.RoutingId(desk.Home!));
        Assert.True(await RefusedAsync(url, job.Updated));
        Assert.Equal(HttpStatusCode.NoContent, (await RunnerAsync(server, "take", other)).Status);
        var retry = await RunnerAsync(server, "take", desk);
        Assert.Equal("plant", retry.Body.GetProperty("step").GetString());
        var resumed = sample.Card(card);
        Assert.Equal((job.StartedBy, job.Tool, job.Repo, job.Branch), (resumed.StartedBy, resumed.Tool, resumed.Repo, resumed.Branch));
        await RunnerAsync(server, "report", Report(retry.Body));
        var next = await RunnerAsync(server, "take", other with { WaitSeconds = 10 });
        Assert.Equal("gather", next.Body.GetProperty("step").GetString());
        await RunnerAsync(server, "report", Report(next.Body));
        Assert.Equal("done", (await UntilAsync(sample, card, c => c.Ended != null)).Stage);
    }

    [Fact]
    public async Task DashboardResumeQueuesFailedStepUntilThePersonalRunnerReturns()
    {
        const string address = "example.invalid/orchard";
        using var sample = await SampleRepository.CreateAsync("code", "https://" + address + ".git", ("plant", "done"));
        var clock = new LeaseClock();
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(10), runnerClock: clock);
        var card = await NewCardAsync(server, sample);
        var runner = new RunnerCall(Clis: Claude, Repositories: [address], ProtocolVersion: RunnerLimits.ProtocolVersion, WaitSeconds: 10, Owners: Me,
            Home: "desk:/private/repos", CanPublish: true);
        var first = await RunnerAsync(server, "take", runner);
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", new RunnerCall(
            Assignment: first.Body.GetProperty("assignment").GetString(), LeaseId: first.Body.GetProperty("leaseId").GetString(),
            Error: "Agent CLI could not start"))).Status);
        var failed = await UntilAsync(sample, card, job => job.Stage == "failed" && job.Owner == null && job.Assignment == null);
        clock.Advance(TimeSpan.FromMinutes(3));

        using var http = new HttpClient { BaseAddress = new Uri(server.Server.Url) };
        var token = TestContext.Current.CancellationToken;
        using var options = JsonDocument.Parse(await http.GetStringAsync($"api/runners?board={sample.BoardId}&job={card}", token));
        Assert.Empty(options.RootElement.GetProperty("targets").EnumerateArray());
        http.DefaultRequestHeaders.Add("Origin", server.Server.Url.TrimEnd('/'));
        http.DefaultRequestHeaders.Add("X-Kugg-Dashboard", "workspace");
        using var body = new StringContent(JsonSerializer.Serialize(new
        {
            workspace = sample.BoardId, job = card, visit = failed.Progress.Visit, answer = "", interruptedAt = failed.Updated
        }));
        using var response = await http.PostAsync("api/workspace/answer", body, token);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var queued = await UntilAsync(sample, card, job => job.Assignment != null);
        Assert.Null(queued.Assignment!.LeaseId);
        Assert.Equal("plant", queued.Stage);

        var retry = await RunnerAsync(server, "take", runner with { WaitSeconds = 0 });
        Assert.Equal(HttpStatusCode.OK, retry.Status);
        Assert.Equal(card, retry.Body.GetProperty("card").GetString());
        Assert.Equal("plant", retry.Body.GetProperty("step").GetString());
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", Report(retry.Body))).Status);
        Assert.Equal("done", (await UntilAsync(sample, card, job => job.Ended != null)).Stage);
    }

    [Fact]
    [Trait("Storage", "Regression")]
    public async Task DashboardResumeSelectsOneEligibleRunnerThroughRestartAndOnlyForOneAttempt()
    {
        const string address = "example.invalid/orchard";
        using var sample = await SampleRepository.CreateAsync("code", "https://" + address + ".git", ("plant", "gather"), ("gather", "done"));
        var token = TestContext.Current.CancellationToken;
        var clock = new LeaseClock();
        var lease = TimeSpan.FromMinutes(10);
        var laptop = new RunnerCall(Clis: Claude, Repositories: [address], ProtocolVersion: RunnerLimits.ProtocolVersion, WaitSeconds: 0, Owners: Me,
            Home: "laptop:/private/repos", CanPublish: true);
        var desk = laptop with { Home = "desk:/private/repos" };
        string card, target;
        await using (var before = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock))
        {
            using var http = new HttpClient { BaseAddress = new Uri(before.Server.Url) };
            card = await NewCardAsync(before, sample);
            var active = await RunnerAsync(before, "take", laptop with { WaitSeconds = 10 });
            Assert.True(active.Status == HttpStatusCode.OK, active.Text);
            Assert.StartsWith("laptop", sample.Card(card).Assignment!.RunnerName);
            clock.Advance(TimeSpan.FromSeconds(15));
            await RunnerAsync(before, "pulse", Lease(active.Body));
            Assert.Equal(clock.GetUtcNow(), sample.Card(card).Assignment!.LastContact);
            var status = await http.GetStringAsync("api/runners", token);
            Assert.DoesNotContain("/private", status);
            Assert.DoesNotContain(address, status);
            Assert.DoesNotContain("leaseId", status);
            Assert.Equal(1, JsonDocument.Parse(status).RootElement.GetProperty("runners")[0].GetProperty("active").GetInt32());

            async Task<HttpStatusCode> ReplyAsync(Card job, string? runner = null, bool stop = false)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "api/workspace/answer")
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { workspace = sample.BoardId, job = card,
                        visit = job.Progress.Visit, answer = "", stop, runner, interruptedAt = stop ? (DateTimeOffset?)null : job.Updated }))
                };
                request.Headers.Add("Origin", before.Server.Url.TrimEnd('/'));
                request.Headers.Add("X-Kugg-Dashboard", "workspace");
                using var response = await http.SendAsync(request, token);
                return response.StatusCode;
            }
            var url = $"api/runners?board={sample.BoardId}&job={card}";
            Assert.Empty(JsonDocument.Parse(await http.GetStringAsync(url, token)).RootElement.GetProperty("targets").EnumerateArray());
            Assert.Equal(HttpStatusCode.Accepted, await ReplyAsync(sample.Card(card), stop: true));
            var stopped = await UntilAsync(sample, card, job => job.StoppedByOwner && job.Owner == null && job.Assignment == null);
            Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(before, "report", Report(active.Body))).Status);
            clock.Advance(TimeSpan.FromMinutes(3));
            foreach (var call in new[] { desk, desk with { Home = "team:/tmp", Team = true },
                desk with { Home = "other:/tmp", Owners = ["Someone"] }, desk with { Home = "missing:/tmp", Repositories = [] },
                desk with { Home = "old:/tmp", Repositories = null }, desk with { Home = "wrong:/tmp", Clis = ["codex"] } })
                Assert.Equal(HttpStatusCode.NoContent, (await RunnerAsync(before, "take", call)).Status);
            var option = Assert.Single(JsonDocument.Parse(await http.GetStringAsync(url, token)).RootElement.GetProperty("targets").EnumerateArray());
            Assert.StartsWith("desk", option.GetProperty("name").GetString());
            target = option.GetProperty("id").GetString()!;
            Assert.Equal(HttpStatusCode.Conflict, await ReplyAsync(stopped, "unknown"));
            clock.Advance(TimeSpan.FromMinutes(3));
            Assert.Equal(HttpStatusCode.Conflict, await ReplyAsync(stopped, target));
            await RunnerAsync(before, "take", desk);
            Assert.Equal(HttpStatusCode.Accepted, await ReplyAsync(stopped, target));
            await UntilAsync(sample, card, job => job.Assignment?.RunnerId == target);
            Assert.Equal(HttpStatusCode.Conflict, await ReplyAsync(stopped, target));
        }

        await using var after = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock);
        await UntilAsync(sample, card, job => job.Owner != null && job.Assignment?.RunnerId == target);
        foreach (var wrong in new[] { laptop, desk with { Owners = ["Other"] }, desk with { Repositories = null }, desk with { Clis = [] } })
            Assert.Equal(HttpStatusCode.NoContent, (await RunnerAsync(after, "take", wrong)).Status);
        var first = await RunnerAsync(after, "take", desk with { WaitSeconds = 10 });
        Assert.True(first.Status == HttpStatusCode.OK, first.Text);
        Assert.Equal(target, sample.Card(card).Assignment!.RunnerId);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(after, "report", Report(first.Body))).Status);
        var second = await RunnerAsync(after, "take", laptop with { WaitSeconds = 10 });
        Assert.Equal("gather", second.Body.GetProperty("step").GetString());
        await RunnerAsync(after, "report", Report(second.Body));
        Assert.Equal("done", (await UntilAsync(sample, card, job => job.Ended != null)).Stage);
    }

    [Fact]
    public async Task NextAssignmentSeesRenamedFilesAndCanReplaceAnOldDirectoryWithAFile()
    {
        using var sample = await SampleRepository.CreateAsync(("draft", "check"), ("check", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(dashboard, sample);
        var root = sample.Store.JobDirectory(card);
        var old = Directory.CreateDirectory(Path.Combine(root, "workspace", "draft", "nested"));
        File.WriteAllText(Path.Combine(old.FullName, "old.md"), "old");
        var first = (await TakeAsync(dashboard, Claude)).Body;
        var files = new[] {
            new RunnerFile(RunnerFile.Card, "workspace/draft/nested/old.md", "", Deleted: true),
            new RunnerFile(RunnerFile.Card, "workspace/draft", Convert.ToBase64String("final"u8)),
        };
        var accepted = await RunnerAsync(dashboard, "report", new RunnerCall(
            Assignment: first.GetProperty("assignment").GetString(), LeaseId: first.GetProperty("leaseId").GetString(),
            Files: [.. files], Results: [new MemberResult("code", "completed", "Done")]));
        Assert.True(accepted.Status == HttpStatusCode.OK, accepted.Text);
        var next = (await TakeAsync(dashboard, Claude)).Body;
        var workspace = next.GetProperty("files").EnumerateArray().Where(f => f.GetProperty("path").GetString()!.StartsWith("workspace/"));
        var result = Assert.Single(workspace);
        Assert.Equal("workspace/draft", result.GetProperty("path").GetString());
        Assert.Equal("final"u8.ToArray(), result.GetProperty("content").GetBytesFromBase64());
        await RunnerAsync(dashboard, "report", Report(next));
    }

    [Fact]
    [Trait("Storage", "Regression")]
    public async Task ServerStateAndRunnerScratchWithTheSameFolderNameStaySeparate()
    {
        Assert.Null(Environment.GetEnvironmentVariable("KUGG_TEST_POSTGRES"));
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2));
        var id = await NewCardAsync(server, sample);
        var step = (await TakeAsync(server, Claude)).Body;
        var state = sample.Store.StateDirectory;
        Assert.Equal(HomeLayout.Cards, Path.GetDirectoryName(state));
        var boardFile = Path.Combine(state, "board.json");
        if (TestHome.Postgres == null) Assert.True(File.Exists(boardFile));
        else Assert.False(File.Exists(boardFile));
        Assert.True(File.Exists(Path.Combine(sample.Store.JobDirectory(id), "feature.md")));

        // A separate runner can use the same folder and card names in its own home.
        var scratch = Path.Combine(sample.Root, "worker", "cards", Path.GetFileName(state));
        var copy = sample.Card(id);
        copy.Title = "Local edit";
        new BoardStore(scratch).Update(board => board.Jobs.Add(copy));
        Assert.True(File.Exists(Path.Combine(scratch, "board.json")));
        Assert.Equal("Local edit", new BoardStore(scratch).Find(id)!.Title);
        Assert.Equal("Write a greeting", new BoardStore(state).Find(id)!.Title);

        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", Report(step))).Status);
        Assert.Equal("done", (await UntilAsync(sample, id, card => card.Ended != null)).Stage);
    }

    [Fact]
    [Trait("Storage", "Regression")]
    public async Task ConcurrentReportsAcceptOneResultAndOnlyItsRetries()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2));
        var card = await NewCardAsync(server, sample);
        var taken = (await TakeAsync(server, Claude)).Body.Deserialize<StepAssignment>(BoardJson.Options)!;
        RunnerCall Survey(string text) => new(Assignment: taken.Assignment, LeaseId: taken.LeaseId,
            Results: [new("code", "completed", text)],
            Files: [new(RunnerFile.Card, "result.md", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text)))]);
        var reports = new[] { Survey("north"), Survey("south") };
        var replies = await Task.WhenAll(RunnerAsync(server, "report", reports[0]), RunnerAsync(server, "report", reports[1]));
        Assert.Single(replies, reply => reply.Status == HttpStatusCode.OK);
        Assert.Single(replies, reply => reply.Status == HttpStatusCode.Conflict);
        var winner = Array.FindIndex(replies, reply => reply.Status == HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", reports[winner])).Status);
        var saved = await UntilAsync(sample, card, job => job.Ended != null);
        Assert.Equal("done", saved.Stage);
        Assert.Equal(reports[winner].Results![0].Report, File.ReadAllText(Path.Combine(sample.Store.JobDirectory(card), "result.md")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExpiredLeaseKeepsAnInterruptedDeliveryUntilStorageRecovers(bool restartWhileBlocked)
    {
        var clock = new LeaseClock();
        using var log = new RecordingLogger();
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        var lease = TimeSpan.FromMinutes(2);
        Task<McpDashboard> Start() => McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock);
        var server = await Start();
        try
        {
            var card = await NewCardAsync(server, sample);
            var taken = (await TakeAsync(server, Claude)).Body.Deserialize<StepAssignment>(BoardJson.Options)!;
            var folder = sample.Store.JobDirectory(card);
            var blocked = Path.Combine(folder, "second.md");
            Directory.CreateDirectory(blocked);
            File.WriteAllText(Path.Combine(blocked, "keep"), "in use");
            var report = new RunnerCall(Assignment: taken.Assignment, LeaseId: taken.LeaseId,
                Results: [new("code", "completed", "Surveyed")],
                Files: [new(RunnerFile.Card, "first.md", "MQ=="), new(RunnerFile.Card, "second.md", "Mg==")]);
            await Assert.ThrowsAnyAsync<IOException>(() => server.Server.Queue.ReportAsync(taken.Assignment, taken.LeaseId, report, TestContext.Current.CancellationToken));
            Assert.Equal("1", File.ReadAllText(Path.Combine(folder, "first.md")));
            server.Server.Queue.Logger = log;
            var retry = await RunnerAsync(server, "report", report);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, retry.Status);
            Assert.DoesNotContain(blocked, retry.Text);
            var interrupted = Assert.Single(log.Entries, entry => entry.Event == 11);
            Assert.Contains(taken.Assignment, interrupted.Message);
            Assert.Null(interrupted.Error);
            clock.Advance(lease);
            if (restartWhileBlocked)
            {
                await server.DisposeAsync();
                server = null;
                server = await Start();
            }
            await UntilAsync(sample, card, job => job.Owner != null && server.Server.Queue.Snapshot().QueuedSteps.Count == 1);
            server.Server.Queue.Logger = log;
            clock.Advance(lease);
            Assert.Equal(HttpStatusCode.NoContent, (await TakeAsync(server, Claude, 0)).Status);
            Assert.Equal(taken.Assignment, sample.Card(card).Assignment?.Id);
            var deferred = Assert.Single(log.Entries, entry => entry.Event == 9);
            Assert.Contains(taken.Assignment, deferred.Message);
            Assert.DoesNotContain(blocked, deferred.Message);
            Assert.Null(deferred.Error);
            Assert.Equal("in use", File.ReadAllText(Path.Combine(blocked, "keep")));
            File.Delete(Path.Combine(blocked, "keep"));
            Directory.Delete(blocked);
            clock.Advance(lease);
            Assert.Equal(HttpStatusCode.NoContent, (await TakeAsync(server, Claude, 0)).Status);
            var saved = await UntilAsync(sample, card, job => job.Ended != null || job.Stage == "failed");
            Assert.Equal("done", saved.Stage);
            Assert.Equal("2", File.ReadAllText(blocked));
            Assert.Single(log.Entries, entry => entry.Event == 10 && entry.Message.Contains(taken.Assignment));
            Assert.Empty(Directory.GetFiles(sample.Store.StateDirectory, "delivery-*.json"));
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", report)).Status);
        }
        finally
        {
            if (server != null) await server.DisposeAsync();
        }
    }

    [Fact]
    public async Task MalformedHistoryCannotBreakInsightsOrTheNextRunnerSnapshot()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2));
        var card = await NewCardAsync(server, sample);
        var grant = (await TakeAsync(server, Claude)).Body;
        var state = System.Text.Json.Nodes.JsonNode.Parse(grant.GetProperty("state").GetRawText())!;
        var pulse = new { assignment = grant.GetProperty("assignment"), leaseId = grant.GetProperty("leaseId"), state };
        state["events"] = System.Text.Json.Nodes.JsonNode.Parse("""[{"text":null}]""");
        Assert.Equal(HttpStatusCode.BadRequest, (await RunnerAsync(server, "pulse", pulse)).Status);
        state["events"] = new System.Text.Json.Nodes.JsonArray();
        state["steps"] = System.Text.Json.Nodes.JsonNode.Parse("""[{"step":"code","models":null}]""");
        Assert.Equal(HttpStatusCode.BadRequest, (await RunnerAsync(server, "pulse", pulse)).Status);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", Report(grant))).Status);
        var saved = await UntilAsync(sample, card, job => job.Ended != null);
        Assert.Empty(InsightsTools.Learning(saved, DateTimeOffset.UtcNow).Runs);
    }

    [Fact]
    public async Task BusyBoardDoesNotBlockPulseCancellationOrExtendAnExpiredLease()
    {
        var clock = new LeaseClock();
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        var lease = TimeSpan.FromMinutes(2);
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock);
        var card = await NewCardAsync(server, sample);
        var taken = (await TakeAsync(server, Claude)).Body.Deserialize<StepAssignment>(BoardJson.Options)!;
        var expires = sample.Card(card).Assignment!.Expires;
        using (sample.Store.Board.AcquireLock())
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var pulse = server.Server.Queue.PulseAsync(taken.Assignment, taken.LeaseId, token: cancel.Token).AsTask();
            Assert.False(pulse.IsCompleted);
            var report = new RunnerCall(Assignment: taken.Assignment, LeaseId: taken.LeaseId, Results: [new("code", "completed", "done")]);
            var delivery = server.Server.Queue.ReportAsync(taken.Assignment, taken.LeaseId, report, cancel.Token);
            Assert.False(delivery.IsCompleted);
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pulse);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => delivery);
        }
        Assert.Equal(expires, sample.Card(card).Assignment!.Expires);
        clock.Advance(lease);
        var next = (await TakeAsync(server, Claude)).Body;
        Assert.NotEqual(taken.LeaseId, next.GetProperty("leaseId").GetString());
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", Report(next))).Status);
    }

    [Fact]
    public async Task RejectedPulseDoesNotExtendTheLeaseInMemory()
    {
        var clock = new LeaseClock();
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2), runnerClock: clock);
        var card = await NewCardAsync(server, sample);
        var taken = (await TakeAsync(server, Claude)).Body.Deserialize<StepAssignment>(BoardJson.Options)!;
        var expires = sample.Card(card).Assignment!.Expires;
        clock.Advance(TimeSpan.FromSeconds(90));
        taken.State!.Stage = "different";
        var pulse = new RunnerCall(Assignment: taken.Assignment, LeaseId: taken.LeaseId, State: taken.State);
        Assert.Equal(HttpStatusCode.BadRequest, (await RunnerAsync(server, "pulse", pulse)).Status);
        Assert.Equal(expires, sample.Card(card).Assignment!.Expires);
        // A persisted reassignment takes precedence even if this process still knows the old lease.
        var saved = sample.Card(card).Assignment!;
        sample.Store.Board.UpdateJob(card, job => job.Assignment = saved with { RunnerId = "changed" });
        Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(server, "pulse", pulse with { State = null })).Status);
        sample.Store.Board.UpdateJob(card, job => job.Assignment = saved);
        clock.Advance(TimeSpan.FromSeconds(31));
        var next = await TakeAsync(server, Claude, 0);
        Assert.Equal(HttpStatusCode.OK, next.Status);
        Assert.NotEqual(taken.LeaseId, next.Body.GetProperty("leaseId").GetString());
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", Report(next.Body))).Status);
    }

    [Fact]
    public async Task RunnerProgressPreservesTheOwnersSettingsAndLaterEvents()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2));
        var card = await NewCardAsync(server, sample);
        var taken = (await TakeAsync(server, Claude)).Body.Deserialize<StepAssignment>(BoardJson.Options)!;
        var state = taken.State!;
        sample.Store.Board.UpdateJob(card, job =>
        {
            job.Progress.CostLimit = 12m;
            job.Log("Owner updated the limit");
        });
        state.Title = "Survey";
        state.Log("Runner reached the ridge");
        var report = new RunnerCall(Assignment: taken.Assignment, LeaseId: taken.LeaseId,
            State: state, Results: [new("code", "completed", "Surveyed")]);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "pulse", report)).Status);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", report)).Status);
        var saved = await UntilAsync(sample, card, job => job.Ended != null);
        Assert.Equal(12m, saved.Progress.CostLimit);
        Assert.Equal("Survey", saved.Title);
        Assert.Single(saved.Events, entry => entry.Text == "Owner updated the limit");
        Assert.Single(saved.Events, entry => entry.Text == "Runner reached the ridge");
    }

    [Fact]
    public async Task PrepareRejectsAnUnusableDeliveryBeforePublication()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2));
        var card = await NewCardAsync(server, sample);
        var taken = (await TakeAsync(server, Claude)).Body.Deserialize<StepAssignment>(BoardJson.Options)!;
        var report = new RunnerCall(Assignment: taken.Assignment, LeaseId: taken.LeaseId,
            PublishedHead: new string('a', 40), Results: [new("code", "completed", "Surveyed")]);
        var broken = report with { Files = [new(RunnerFile.Card, "map.md", "invalid base64")] };
        Assert.Equal(HttpStatusCode.BadRequest, (await RunnerAsync(server, "prepare", broken)).Status);
        taken.State!.Progress.Visit++;
        Assert.Equal(HttpStatusCode.BadRequest, (await RunnerAsync(server, "prepare", report with { State = taken.State })).Status);
        Assert.Empty(Directory.GetFiles(sample.Store.StateDirectory, "publish-*.json"));
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "prepare", report)).Status);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", report with { Results = [] })).Status);
        Assert.Equal(report.PublishedHead, (await UntilAsync(sample, card, job => job.Ended != null)).PublishedHead);
    }

    [Fact]
    public async Task BusyRunnerStaysOnlineWhilePulsing()
    {
        var clock = new LeaseClock();
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2), runnerClock: clock);
        await NewCardAsync(dashboard, sample);
        var taken = await TakeAsync(dashboard, Claude);
        Assert.Equal(1, dashboard.Server.Queue.Online());
        Assert.Equal(0, dashboard.Server.Queue.Oldest());
        for (var minute = 0; minute < 12; minute++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(dashboard, "pulse", Lease(taken.Body))).Status);
        }
        var status = dashboard.Server.Queue.Snapshot();
        Assert.Equal(1, dashboard.Server.Queue.Online());
        Assert.True(Assert.Single(status.Runners).Online);
        Assert.Equal(1, Assert.Single(status.QueuedSteps).MatchingOnlineRunners);
        await RunnerAsync(dashboard, "report", Report(taken.Body));
    }

    [Fact]
    public async Task UnwritableCleanupFolderLeavesTheCardEndedWithAReason()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        sample.ForgetCheckout();
        var store = sample.Store;
        var card = new Card { Id = "123", Title = "Done", Stage = "done", Ended = DateTimeOffset.UtcNow,
            Repo = "example.test/repo", Branch = "workspace/work", Base = "main" };
        store.Board.Update(board => board.Jobs.Add(card));
        var blocked = Path.Combine(sample.Root, "cleanup");
        File.WriteAllText(blocked, "occupied");
        var queue = new RunnerQueue(cleanupDirectory: blocked);
        var released = await new CardWorktrees(store, new GitCli(new ProcessRunner())).ReleaseAsync(card, true, queue);
        Assert.Equal((card.Stage, card.Ended), (released.Stage, released.Ended));
        Assert.Contains(released.Events, entry => entry.Text.Contains("Could not queue cleanup of workspace/work"));
    }

    [Fact]
    public async Task PersonalSyncWaitsForItsOwnerAcrossRestartAndIsIndependentOfCleanup()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var folder = Path.Combine(sample.Root, "cleanup");
        var queue = new RunnerQueue(cleanupDirectory: folder);
        var cleanup = new BranchCleanup("repo", "workspace/work", "main", "one", null);
        var sync = cleanup with { Id = Guid.NewGuid(), SyncOwner = "Test", CardDirectory = sample.Store.StateDirectory };
        queue.RequestCleanup(cleanup);
        queue.RequestCleanup(sync);
        queue.RequestCleanup(sync with { Id = Guid.NewGuid() });
        var legacy = new RunnerCall(Repositories: ["repo"], Owners: ["Test"], AcceptCleanups: true);
        Assert.Equal(cleanup, Assert.Single(queue.TakeCleanups(legacy)));
        await queue.CompleteCleanupAsync(cleanup.Id);
        var personal = legacy with { CheckoutOwners = new Dictionary<string, string> { ["repo"] = "Test" } };
        Assert.False(queue.HasCleanupFor(legacy));
        Assert.Empty(queue.TakeCleanups(personal with { Team = true }));
        Assert.Empty(queue.TakeCleanups(personal with { CheckoutOwners = new Dictionary<string, string> { ["repo"] = "Other", ["elsewhere"] = "Test" } }));
        Assert.Empty(queue.TakeCleanups(personal with { Repositories = ["elsewhere"] }));
        Assert.True(queue.HasCleanupFor(personal));
        Assert.Equal(sync with { CardDirectory = null }, Assert.Single(queue.TakeCleanups(personal)));
        var restarted = new RunnerQueue(cleanupDirectory: folder);
        Assert.Equal(sync.Id, Assert.Single(restarted.TakeCleanups(personal)).Id);
        await restarted.CompleteCleanupAsync(sync.Id, CheckoutResult.Current);
        Assert.False(new RunnerQueue(cleanupDirectory: folder).HasCleanupFor(personal));
    }

    [Fact]
    public async Task CleanupSurvivesALostResponseAndServerRestartUntilAcknowledged()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var folder = Path.Combine(sample.Root, "cleanup");
        var queue = new RunnerQueue(cleanupDirectory: folder);
        var cleanup = new BranchCleanup("repo", "workspace/work", "main", "one", new string('a', 40));
        queue.RequestCleanup(cleanup);
        var runner = new RunnerCall(Repositories: ["repo"]);
        Assert.Equal(cleanup, Assert.Single(queue.TakeCleanups(runner)));
        Assert.Empty(queue.TakeCleanups(runner));
        var restarted = new RunnerQueue(cleanupDirectory: folder);
        Assert.Equal(cleanup, Assert.Single(restarted.TakeCleanups(runner)));
        await restarted.CompleteCleanupAsync(cleanup.Id);
        await restarted.CompleteCleanupAsync(cleanup.Id);
        Assert.Empty(new RunnerQueue(cleanupDirectory: folder).TakeCleanups(runner));
    }

    [Fact]
    public async Task PublishedCardRequiresACapableRunnerAndACommitBeforeAdvancing()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(dashboard, sample);
        // Wait for this assignment, then set the server-owned checkpoint as a preceding step would.
        await UntilAsync(sample, card, job => job.Assignment != null);
        sample.Store.Board.UpdateJob(card, job => job.PublishedHead = new string('a', 40));
        var old = await TakeAsync(dashboard, Claude, 0);
        Assert.Equal(HttpStatusCode.NoContent, old.Status);
        var taken = await RunnerAsync(dashboard, "take", new { protocolVersion = RunnerLimits.ProtocolVersion, clis = Claude, owners = Me, waitSeconds = 0, canPublish = true });
        Assert.Equal(HttpStatusCode.OK, taken.Status);
        var refused = await RunnerAsync(dashboard, "report", Report(taken.Body));
        Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
        Assert.Equal("work", sample.Card(card).Stage);
    }
    [Fact]
    public async Task RemoteOperationCanConfirmAValidActiveLease()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        await NewCardAsync(dashboard, sample);
        var taken = await TakeAsync(dashboard, Claude);
        var authorization = new RunnerAuthorization(dashboard.Server.Url, new(
            Assignment: taken.Body.GetProperty("assignment").GetString(), LeaseId: taken.Body.GetProperty("leaseId").GetString()));
        File.WriteAllText(Path.Combine(sample.Root, RunnerAuthorization.FileName),
            JsonSerializer.Serialize(authorization, BoardJson.Options));
        await RunnerAuthorization.DemandAsync(sample.Root, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Report_RejectsInvalidMembersAndOutcomesBeforeAcceptingAValidRetry()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(dashboard, sample);
        var taken = (await TakeAsync(dashboard, Claude)).Body;
        var valid = new MemberResult("code", "completed", "Done");
        async Task<HttpStatusCode> Send(params MemberResult[] results) =>
            (await RunnerAsync(dashboard, "report", new RunnerCall(Assignment: taken.GetProperty("assignment").GetString(),
                LeaseId: taken.GetProperty("leaseId").GetString(), Results: results))).Status;
        Assert.Equal(HttpStatusCode.BadRequest, await Send(valid with { Outcome = "FAIL" }));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(valid with { Member = "other", Outcome = "ASK" }));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(valid, valid));
        Assert.Equal(HttpStatusCode.OK, await Send(valid));
        Assert.Equal("done", (await UntilAsync(sample, card, job => job.Ended != null)).Stage);
    }

    [Fact]
    public async Task Card_GoesThroughItsSteps_When_ARunnerTakesAndReportsEach()
    {
        // Arrange: the server has no agent of its own; a board of two steps.
        using var sample = await SampleRepository.CreateAsync(("work", "check"), ("check", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(dashboard, sample);

        // Act
        var first = await TakeAsync(dashboard, Claude);
        var whileHeld = await TakeAsync(dashboard, Claude, waitSeconds: 0);
        var reported = await RunnerAsync(dashboard, "report", Report(first.Body));
        var second = await TakeAsync(dashboard, Claude);
        await RunnerAsync(dashboard, "report", Report(second.Body));
        var sut = await UntilAsync(sample, card, job => job.Ended != null);

        // Assert: one runner has a step at a time, and the server follows the board's routes between them.
        Assert.Equal((card, "work", 1, "claude"), (first.Body.GetProperty("card").GetString(), first.Body.GetProperty("step").GetString(),
            first.Body.GetProperty("attempt").GetInt32(), first.Body.GetProperty("cli").GetString()));
        Assert.Equal(["code"], first.Body.GetProperty("members").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(HttpStatusCode.NoContent, whileHeld.Status);
        Assert.Equal(HttpStatusCode.OK, reported.Status);
        Assert.Equal("check", second.Body.GetProperty("step").GetString());
        Assert.NotEqual(first.Body.GetProperty("assignment").GetString(), second.Body.GetProperty("assignment").GetString());
        Assert.Equal("done", sut.Stage);
    }

    [Fact]
    public async Task Take_GivesNothing_When_TheRunnerLacksTheCardsAgentCli()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        await NewCardAsync(dashboard, sample);

        // Act
        var other = await TakeAsync(dashboard, ["codex"], waitSeconds: 1);
        var right = await TakeAsync(dashboard, ["codex", "claude"]);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, other.Status);
        Assert.Equal("work", right.Body.GetProperty("step").GetString());
    }

    [Fact]
    public async Task ReusedServerPidRequiresAnUnlockedCardBeforeRestoringTheGrant()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        var lease = TimeSpan.FromMinutes(2);
        string id;
        JsonElement taken;
        await using (var first = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease))
        {
            id = await NewCardAsync(first, sample);
            taken = (await TakeAsync(first, Claude)).Body;
        }
        var samePid = JobOwner.Current();
        var previous = samePid with { StartedUtc = samePid.StartedUtc.AddSeconds(-1) };
        Assert.True(previous.IsAlive());
        var observed = sample.Store.Board.UpdateJob(id, job => job.Owner = previous);
        using (CardStore.RunnerLease(sample.Store.JobDirectory(id)))
        {
            Assert.False(CardStore.ReleaseOrphan(sample.Store, observed));
            Assert.Equal(previous, sample.Card(id).Owner);
        }
        await using var restarted = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(restarted, "report", Report(taken))).Status);
        Assert.Equal("done", (await UntilAsync(sample, id, job => job.Ended != null)).Stage);
    }

    [Fact]
    public async Task FirstReportDuringStartupWaitsForItsSavedLease()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        var lease = TimeSpan.FromMinutes(2);
        string card;
        JsonElement taken;
        await using (var first = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease))
        {
            card = await NewCardAsync(first, sample);
            taken = (await TakeAsync(first, Claude)).Body;
        }

        var bound = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new DashboardServer(McpDashboard.FreePort(), sample.Repo)
        {
            RegisteredRepositories = () => [],
            OwnRunner = false,
            RunnerLease = lease,
            ConfigureApp = app => app.Lifetime.ApplicationStarted.Register(() => bound.TrySetResult()),
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(15));
        var token = stop.Token;
        using var content = new StringContent(JsonSerializer.Serialize(Report(taken), BoardJson.Options),
            System.Text.Encoding.UTF8, "application/json");
        // Kestrel is already listening, but the navigator cannot claim the card yet.
        Task? serving = null;
        try
        {
            Task<HttpResponseMessage> sending;
            using (sample.Store.Board.AcquireLock())
            {
                serving = Task.Run(() => server.StartAsync(token), token).Unwrap();
                await bound.Task.WaitAsync(token);
                sending = RunnerHttp.PostAsync(server.Url + "api/runner/report", content, token);
                await Task.WhenAny(sending, Task.Delay(400, token));
            }
            using var response = await sending;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("done", (await UntilAsync(sample, card, job => job.Ended != null)).Stage);
        }
        finally
        {
            await stop.CancelAsync();
            if (serving != null) await serving;
        }
    }

    [Fact]
    public async Task RestartKeepsAnAttemptRunningOnlyUntilItsLeaseIsReplaced()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        var clock = new LeaseClock();
        var lease = TimeSpan.FromMinutes(2);
        string card;
        RunnerCall pulse;
        var run = new StepRun { Step = "code", AttemptId = Guid.NewGuid(), CostUsd = 0.25m };
        await using (var first = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock))
        {
            card = await NewCardAsync(first, sample);
            var taken = (await TakeAsync(first, Claude)).Body.Deserialize<StepAssignment>(BoardJson.Options)!;
            taken.State!.Steps.Add(run);
            taken.State.Running.Add(run.Step, run.Started);
            pulse = new(Assignment: taken.Assignment, LeaseId: taken.LeaseId, State: taken.State);
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(first, "pulse", pulse)).Status);
        }
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock);
        await UntilAsync(sample, card, job => job.Owner != null && server.Server.Queue.Snapshot().QueuedSteps.Count == 1);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "pulse", pulse)).Status);
        var active = Assert.Single(sample.Card(card).Steps);
        Assert.Equal(StepStatus.Running, active.Status);
        Assert.Null(active.Ended);

        clock.Advance(lease);
        var replacement = (await TakeAsync(server, Claude)).Body;
        var interrupted = Assert.Single(sample.Card(card).Steps);
        Assert.Equal(StepStatus.Stopped, interrupted.Status);
        Assert.NotNull(interrupted.Ended);
        Assert.Empty(sample.Card(card).Running);
        Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(server, "pulse", pulse)).Status);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", Report(replacement))).Status);
        var finished = await UntilAsync(sample, card, job => job.Ended != null);
        Assert.Equal(0.25m, Assert.Single(finished.Steps).CostUsd);
    }

    [Fact]
    public async Task Restart_DoesNotReviveAnExpiredLease()
    {
        using var sample = await SampleRepository.CreateAsync(("collect", "done"));
        var clock = new LeaseClock();
        var lease = TimeSpan.FromMinutes(2);
        JsonElement old;
        string card;
        await using (var first = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock))
        {
            card = await NewCardAsync(first, sample);
            old = (await TakeAsync(first, Claude)).Body;
        }
        clock.Advance(lease + TimeSpan.FromSeconds(1));
        await using var restarted = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock);
        await UntilAsync(sample, card, job => job.Owner != null);
        Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(restarted, "pulse", Lease(old))).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(restarted, "report", Report(old))).Status);
        var fresh = (await TakeAsync(restarted, Claude)).Body;
        Assert.NotEqual(old.GetProperty("leaseId").GetString(), fresh.GetProperty("leaseId").GetString());
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(restarted, "report", Report(fresh))).Status);
        Assert.Equal("done", (await UntilAsync(sample, card, job => job.Ended != null)).Stage);
    }

    [Fact]
    public async Task Step_IsOfferedAgain_When_ItsLeaseRunsOut()
    {
        // Arrange: a runner takes the step and is never heard from again.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var clock = new LeaseClock();
        var lease = TimeSpan.FromMinutes(10);
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock);
        var log = new RecordingLogger();
        dashboard.Server.Queue.Logger = log;
        var card = await NewCardAsync(dashboard, sample);
        var lost = await TakeAsync(dashboard, Claude);

        // Act: another runner gets the step, and the first one wakes up late.
        clock.Advance(lease + TimeSpan.FromSeconds(1));
        var again = await TakeAsync(dashboard, Claude);
        var late = await RunnerAsync(dashboard, "report", Report(lost.Body));
        var latePulse = await RunnerAsync(dashboard, "pulse", Lease(lost.Body));
        var pulse = await RunnerAsync(dashboard, "pulse", Lease(again.Body));
        var accepted = await RunnerAsync(dashboard, "report", Report(again.Body));
        var sentTwice = await RunnerAsync(dashboard, "report", Report(again.Body));
        // The same work, a new attempt and lease; only the runner that holds it may report, and may do so twice.
        Assert.Equal(lost.Body.GetProperty("assignment").GetString(), again.Body.GetProperty("assignment").GetString());
        Assert.Equal((1, 2), (lost.Body.GetProperty("attempt").GetInt32(), again.Body.GetProperty("attempt").GetInt32()));
        Assert.NotEqual(lost.Body.GetProperty("leaseId").GetString(), again.Body.GetProperty("leaseId").GetString());
        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict), (late.Status, latePulse.Status));
        Assert.Contains("lease", late.Text);
        Assert.False(pulse.Body.GetProperty("stop").GetBoolean());
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (accepted.Status, sentTwice.Status));
        var sut = await UntilAsync(sample, card, job => job.Ended != null);
        Assert.Equal("done", sut.Stage);
        // The server's log names the step that lost its runner, and each call it refused.
        var lostLease = Assert.Single(log.Entries, entry => entry.Event == 4);
        Assert.Contains(card, lostLease.Message);
        Assert.Equal(2, log.Entries.Count(entry => entry.Event == 6));
    }

    [Fact]
    public async Task Take_CarriesNoTrace_When_NothingListensToTheServersTelemetry()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        await NewCardAsync(dashboard, sample);

        // Act
        var sut = await TakeAsync(dashboard, Claude);

        // Assert: tests beside this one may listen, and then the trace is a well-formed one.
        var carried = sut.Body.TryGetProperty("traceParent", out var value) ? value.GetString() : null;
        Assert.True(carried == null || System.Diagnostics.ActivityContext.TryParse(carried, null, out _), carried);
    }

    [Fact]
    public async Task Queue_ForgetsAReportedStep_When_ItsRunnerCanNoLongerAskAboutIt()
    {
        // Arrange: a card whose one step is reported; the queue remembers it so the same report is taken twice.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var clock = new LeaseClock();
        var lease = TimeSpan.FromMinutes(10);
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock);
        var sut = dashboard.Server.Queue;
        var first = await NewCardAsync(dashboard, sample);
        var taken = await TakeAsync(dashboard, Claude);
        await RunnerAsync(dashboard, "report", Report(taken.Body));
        await UntilAsync(sample, first, job => job.Ended != null);
        var remembered = sut.Remembered;

        // Act: long after that lease could last, another card goes through the queue.
        clock.Advance(lease * 2.5);
        var second = await NewCardAsync(dashboard, sample);
        await RunnerAsync(dashboard, "report", Report((await TakeAsync(dashboard, Claude)).Body));
        await UntilAsync(sample, second, job => job.Ended != null);

        // Assert: only the second step is remembered. A long-lived server does not keep every step it ever handed out.
        Assert.Equal(1, remembered);
        Assert.Equal(1, sut.Remembered);
        Assert.Single(sample.Store.Board.Read().ReportReceipts!);
        Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(dashboard, "report", Report(taken.Body))).Status);
    }

    [Fact]
    [Trait("Storage", "Regression")]
    public async Task SameBoardKeyAndCardNumberInAnotherWorkspaceDoNotShareReceipts()
    {
        using var left = await SampleRepository.CreateAsync(("map", "done"));
        using var right = await SampleRepository.CreateAsync(("map", "done"));
        var lease = TimeSpan.FromMinutes(1);
        JsonElement taken;
        string id;
        await using (var server = await McpDashboard.StartAsync(left.Repo, runnerLease: lease))
        {
            id = await NewCardAsync(server, left);
            taken = (await TakeAsync(server, Claude)).Body;
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", Report(taken))).Status);
            await UntilAsync(left, id, card => card.Ended != null);
        }
        await using var other = await McpDashboard.StartAsync(right.Repo, runnerLease: lease);
        Assert.Equal(id, await NewCardAsync(other, right));
        var second = (await TakeAsync(other, Claude)).Body;
        Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(other, "report", Report(taken))).Status);
        Assert.Equal(second.GetProperty("assignment").GetString(), right.Card(id).Assignment!.Id);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(other, "report", Report(second))).Status);
        await UntilAsync(right, id, card => card.Ended != null);
        await using var restarted = await McpDashboard.StartAsync(left.Repo, runnerLease: lease);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(restarted, "report", Report(taken))).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(restarted, "report", Report(second))).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Storage", "Regression")]
    public async Task StartupConsumesAcceptedResultsBeforeOfferingNewWork(bool replacedHost)
    {
        using var sample = await SampleRepository.CreateAsync("weaver", null, ("weave", "pack"), ("pack", "done"));
        var token = TestContext.Current.CancellationToken;
        var id = await Cards.CreateAsync(new(sample.Repo, SampleRepository.Key, "Weave") { Tool = "claude",
            Source = ColumnTrigger.Mcp }, token);
        var card = sample.Card(id);
        var definition = BoardDefinition.Load(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key));
        // Stop at the boundary between the executor returning and the navigator recording its route.
        var queue = new RunnerQueue();
        var result = queue.RunAsync(new(definition, card, definition.Steps["weave"], sample.Store, SampleRepository.Key), token);
        // The queue offers work only after the asynchronous database commit has completed.
        var assignment = Assert.IsType<StepAssignment>(await queue.TakeAsync(new(Clis: Claude, Owners: Me), TimeSpan.FromSeconds(5), token));
        var report = new RunnerCall(Assignment: assignment.Assignment, LeaseId: assignment.LeaseId,
            Results: [new("weaver", "completed", "Woven")]);
        await queue.ReportAsync(assignment.Assignment, assignment.LeaseId, report, token);
        Assert.Equal("Woven", Assert.Single(await result).Text);
        Assert.Equal("weave", sample.Card(id).Stage);
        Assert.Null(sample.Card(id).Assignment!.LeaseId);
        if (replacedHost)
            sample.Store.Board.UpdateJob(id, job => job.Owner = new(1, DateTime.UtcNow, "old-container"));

        await using var restarted = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(restarted, "report", report)).Status);
        Assert.False(sample.Card(id).StoppedByOwner, "The server acknowledged the retry but discarded the pending route.");
        var next = (await TakeAsync(restarted, Claude)).Body;
        Assert.Equal("pack", next.GetProperty("step").GetString());
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(restarted, "report", report)).Status);
        Assert.Equal(next.GetProperty("assignment").GetString(), sample.Card(id).Assignment!.Id);
        Assert.Null(sample.Store.Board.Read().ReportReceipts![assignment.Assignment].Pending);
        var last = new RunnerCall(Assignment: next.GetProperty("assignment").GetString(), LeaseId: next.GetProperty("leaseId").GetString(),
            Results: [new("weaver", "completed", "Packed")]);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(restarted, "report", last)).Status);
        Assert.Equal("done", (await UntilAsync(sample, id, j => j.Ended != null)).Stage);
    }

    [Fact]
    [Trait("Storage", "Regression")]
    public async Task LatePulseCannotReopenAPricedAttemptAndRetriesWithTheSameTimestampCountSeparately()
    {
        using var sample = await SampleRepository.CreateAsync(("measure", "done"));
        var lease = TimeSpan.FromMinutes(1);
        string card;
        var start = DateTimeOffset.UtcNow;
        var first = new StepRun { AttemptId = Guid.NewGuid(), Step = "code", Started = start, Models = ["alpha"],
            Status = StepStatus.Error, CostUsd = 0.25m };
        await using (var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease))
        {
            card = await NewCardAsync(server, sample);
            var taken = (await TakeAsync(server, Claude)).Body.Deserialize<StepAssignment>(BoardJson.Options)!;
            var state = taken.State!;
            var call = new RunnerCall(Assignment: taken.Assignment, LeaseId: taken.LeaseId, State: state);
            state.Steps = [first];
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "pulse", call)).Status);
            var stale = first.Snapshot();
            stale.Status = StepStatus.Running;
            stale.CostUsd = null;
            state.Steps = [stale];
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "pulse", call)).Status);
            Assert.Equal(0.25m, Assert.Single(sample.Card(card).Steps).CostUsd);
            stale.Status = StepStatus.Error;
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "pulse", call)).Status);
            Assert.Equal(0.25m, Assert.Single(sample.Card(card).Steps).CostUsd);
            state.Steps = [new() { Step = "code", Started = start, AttemptId = Guid.NewGuid(), Models = ["beta"],
                Status = StepStatus.Done, CostUsd = 0.10m }, new() { Step = "code", Started = start, Status = StepStatus.Done }];
            var report = call with { Results = [new("code", "completed", "Measured")] };
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", report)).Status);
            Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(server, "report", report with { Files = [] })).Status);
            await UntilAsync(sample, card, j => j.Ended != null);
        }
        await using var after = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease);
        var runs = sample.Card(card).Steps;
        Assert.Equal(3, runs.Count);
        Assert.Equal(first.AttemptId, runs[0].AttemptId);
        Assert.Null(runs[2].AttemptId);
        var insights = await after.Client.CallToolAsync("get_insights", new Dictionary<string, object?> { ["board"] = sample.BoardId },
            cancellationToken: TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(insights.Content)).Text);
        var cost = doc.RootElement.GetProperty("cost");
        Assert.Equal(0.35m, cost.GetProperty("totalUsd").GetDecimal());
        Assert.Equal(2, cost.GetProperty("pricedAgentRuns").GetInt32());
        Assert.Equal(1, cost.GetProperty("unpricedAgentRuns").GetInt32());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Storage", "Regression")]
    public async Task LostReportReplySurvivesRestartWithoutRunningTheRouteTwice(bool shared)
    {
        using var sample = await SampleRepository.CreateAsync("cartographer", null, ("survey", "done"));
        var lease = TimeSpan.FromMinutes(2);
        string card;
        RunnerCall report;
        await using (var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease))
        {
            card = await NewCardAsync(server, sample);
            var home = shared ? RunnerLimits.HomeOf(KuggHome.Directory) : "remote:/test";
            var taken = (await RunnerAsync(server, "take", new RunnerCall(Clis: Claude, Owners: Me, Home: home, ProtocolVersion: RunnerLimits.ProtocolVersion, WaitSeconds: 20)))
                .Body.Deserialize<StepAssignment>(BoardJson.Options)!;
            Assert.Equal(shared, taken.SharesCardStore);
            var run = new StepRun { AttemptId = Guid.NewGuid(), Step = "cartographer", Status = StepStatus.Done, CostUsd = 0.25m };
            if (shared) sample.Store.Board.UpdateJob(card, job => job.Steps.Add(run));
            else taken.State!.Steps.Add(run);
            report = new(Assignment: taken.Assignment, LeaseId: taken.LeaseId, Home: home, State: shared ? null : taken.State,
                Results: [new("cartographer", "completed", "Surveyed")]);
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", report)).Status);
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", report)).Status);
            await UntilAsync(sample, card, job => job.Ended != null && job.Owner == null);
        }

        await using var restarted = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease);
        var saved = sample.Card(card);
        Assert.Equal("done", saved.Stage);
        Assert.Equal(0.25m, Assert.Single(saved.Steps).CostUsd);
        var retry = await RunnerAsync(restarted, "report", report);
        Assert.Equal(HttpStatusCode.OK, retry.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(restarted, "report", report with { LeaseId = "old" })).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(restarted, "report", report with
            { Results = [new("cartographer", "completed", "Changed")] })).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(restarted, "pulse", report)).Status);
        Assert.Equal(saved.Updated, sample.Card(card).Updated);
        Assert.Equal(saved.Events, sample.Card(card).Events);
        Assert.Empty(restarted.Server.Queue.Snapshot().QueuedSteps);
    }

    [Fact]
    [Trait("Storage", "Regression")]
    public async Task Runner_HandsInItsStep_When_TheServerRestartedWhileItWorked()
    {
        // Arrange: a runner has the first step when the server stops.
        using var sample = await SampleRepository.CreateAsync(("work", "check"), ("check", "done"));
        string card;
        JsonElement taken;
        await using (var before = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1)))
        {
            card = await NewCardAsync(before, sample);
            taken = (await TakeAsync(before, Claude)).Body;
        }
        var remembered = sample.Card(card).Assignment;

        // Act: a new server starts, and the runner hands in what it did meanwhile.
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        await UntilAsync(sample, card, job => job.Owner != null && dashboard.Server.Queue.Snapshot().QueuedSteps.Count == 1);
        var offeredAgain = await TakeAsync(dashboard, Claude, waitSeconds: 0);
        using var http = new HttpClient { BaseAddress = new Uri(dashboard.Server.Url) };
        using var status = JsonDocument.Parse(await http.GetStringAsync("api/runners", TestContext.Current.CancellationToken));
        Assert.Equal(1, status.RootElement.GetProperty("runners")[0].GetProperty("active").GetInt32());
        var reported = await RunnerAsync(dashboard, "report", Report(taken));
        var next = await TakeAsync(dashboard, Claude);
        await RunnerAsync(dashboard, "report", Report(next.Body));
        var sut = await UntilAsync(sample, card, job => job.Ended != null);

        // Assert: the card kept its step and the runner's lease through the restart, and nobody did the work twice.
        Assert.Equal((taken.GetProperty("assignment").GetString(), "work", 1, taken.GetProperty("leaseId").GetString()),
            (remembered?.Id, remembered?.Step, remembered?.Attempt, remembered?.LeaseId));
        Assert.Equal(HttpStatusCode.NoContent, offeredAgain.Status);
        Assert.Equal(HttpStatusCode.OK, reported.Status);
        Assert.Equal("check", next.Body.GetProperty("step").GetString());
        Assert.Equal(("done", null), (sut.Stage, sut.Assignment));
    }

    [Fact]
    public async Task Card_Fails_When_ThreeRunnersLoseTheirLeaseOnTheSameStep()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var clock = new LeaseClock();
        var lease = TimeSpan.FromMinutes(10);
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock);
        var log = new RecordingLogger();
        dashboard.Server.Queue.Logger = log;
        var card = await NewCardAsync(dashboard, sample);

        // Act: three runners take the step and none reports; a fourth asks.
        var attempts = new List<int>();
        for (var runner = 0; runner < 3; runner++)
        {
            attempts.Add((await TakeAsync(dashboard, Claude)).Body.GetProperty("attempt").GetInt32());
            clock.Advance(lease + TimeSpan.FromSeconds(1));
        }
        var fourth = await TakeAsync(dashboard, Claude, waitSeconds: 0);
        var sut = await UntilAsync(sample, card, job => job.Stage == Stage.Failed);

        // Assert: the card says why, and can be resumed.
        Assert.Equal([1, 2, 3], attempts);
        Assert.Equal(HttpStatusCode.NoContent, fourth.Status);
        Assert.Contains("3 runners in a row", sut.Note);
        Assert.Equal("work", sut.FailedAt);
        var abandoned = Assert.Single(log.Entries, entry => entry.Event == 5);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Error, abandoned.Level);
        Assert.Contains(card, abandoned.Message);
    }

    [Fact]
    public async Task Pulse_SaysStop_When_TheOwnerStopsTheCardOnThePage()
    {
        // Arrange: a runner works on the step.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(dashboard, sample);
        var taken = await TakeAsync(dashboard, Claude);
        var before = await RunnerAsync(dashboard, "pulse", Lease(taken.Body));

        // Act: the owner stops the run on the page.
        using (var http = new HttpClient())
        using (var stop = new HttpRequestMessage(HttpMethod.Post, dashboard.Server.Url + "api/workspace/answer")
            { Content = new StringContent(JsonSerializer.Serialize(new { workspace = sample.BoardId, job = card, visit = sample.Card(card).Progress.Visit, answer = "", stop = true })) })
        {
            stop.Headers.Add("Origin", dashboard.Server.Url.TrimEnd('/'));
            stop.Headers.Add("X-Kugg-Dashboard", "workspace");
            using var response = await http.SendAsync(stop, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        }
        await UntilAsync(sample, card, job => job.StoppedByOwner);
        var after = await RunnerAsync(dashboard, "pulse", Lease(taken.Body));
        var late = await RunnerAsync(dashboard, "report", Report(taken.Body));

        // Assert: the runner hears it in its next pulse, and its report is no longer taken.
        Assert.False(before.Body.GetProperty("stop").GetBoolean());
        Assert.True(after.Body.GetProperty("stop").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, late.Status);
        Assert.Null(sample.Card(card).Ended);
    }

    [Theory]
    [InlineData("Test", false, false, true)]    // my own card, my runner
    [InlineData("Someone", false, false, false)] // my own card, a colleague's runner
    [InlineData(null, false, false, false)]      // my own card, a runner that says nobody's name
    [InlineData("Test", true, false, false)]     // my own card, the team's runner
    [InlineData(null, true, true, true)]         // a card handed to the team, the team's runner
    [InlineData("Test", false, true, false)]     // a card handed to the team, my runner
    public void MayTake_FollowsWhoTheCardIsFor(string? owner, bool teamRunner, bool teamCard, bool expected)
    {
        // Arrange
        var card = new Card { Id = "001-x", Title = "x", Branch = "workspace/sample/001-x", Base = "main", Tool = "claude", Repo = "github.com/org/greetings", StartedBy = "Test", TeamRuns = teamCard };
        var runner = new RunnerCall(Clis: Claude, Repositories: ["github.com/org/greetings"], Owners: owner == null ? null : [owner], Team: teamRunner);

        // Act
        var sut = RunnerMatching.MayTake(runner, card);

        // Assert
        Assert.Equal(expected, sut);
    }

    [Fact]
    public void MayTake_IsFalse_When_TheRunnerLacksTheCardsRepository()
    {
        // Arrange
        var card = new Card { Id = "001-x", Title = "x", Branch = "workspace/sample/001-x", Base = "main", Tool = "claude", Repo = "github.com/org/greetings", StartedBy = "Test" };

        // Act
        var sut = RunnerMatching.MayTake(new RunnerCall(Clis: Claude, Repositories: ["github.com/org/other"], Owners: Me), card);

        // Assert
        Assert.False(sut);
    }

    [Fact]
    public async Task TeamCard_WaitsForTheTeamsRunner_And_SaysSoOnTheCard()
    {
        // Arrange: a card handed to the team.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var created = await dashboard.Client.CallToolAsync("create_card",
            new Dictionary<string, object?> { ["board"] = sample.BoardId, ["repo"] = sample.Repo, ["request"] = "Write a greeting", ["cli"] = "claude", ["team"] = true },
            cancellationToken: TestContext.Current.CancellationToken);
        var card = JsonDocument.Parse(((ModelContextProtocol.Protocol.TextContentBlock)created.Content.Single()).Text).RootElement.GetProperty("card").GetString()!;

        // Act
        var mine = await TakeAsync(dashboard, Claude, waitSeconds: 1);
        var teams = await RunnerAsync(dashboard, "take", new { protocolVersion = RunnerLimits.ProtocolVersion, clis = Claude, waitSeconds = 20, team = true });
        await RunnerAsync(dashboard, "report", Report(teams.Body));
        var sut = await UntilAsync(sample, card, job => job.Ended != null);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, mine.Status);
        Assert.Equal(card, teams.Body.GetProperty("card").GetString());
        Assert.Contains(sut.Events, e => e.Text.StartsWith("Step 'work' waits for a runner: the team's, with claude", StringComparison.Ordinal));
        Assert.Contains(sut.Events, e => e.Text == "A runner took step 'work'");
    }

    [Fact]
    public async Task Runner_IsRefused_When_ItIsAPage_And_AcceptedOnDefaultServer()
    {
        // Arrange: every server accepts runners; only browser pages (with an Origin header) are refused.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var withRunners = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        await using var defaultServer = await McpDashboard.StartAsync(sample.Repo);

        // Act
        var page = await RunnerAsync(withRunners, "take", new { protocolVersion = RunnerLimits.ProtocolVersion, clis = Claude, waitSeconds = 0 }, origin: withRunners.Server.Url.TrimEnd('/'));
        var local = await RunnerAsync(defaultServer, "take", new { protocolVersion = RunnerLimits.ProtocolVersion, clis = Claude, waitSeconds = 0 });

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, page.Status);
        Assert.Equal(HttpStatusCode.NoContent, local.Status);
    }
}
