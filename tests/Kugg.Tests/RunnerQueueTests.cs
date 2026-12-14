using System.Net;
using System.Text.Json;
using Kugg.Engine;
using Kugg.Cli.Mcp;
using Kugg.Cli.Server;

namespace Kugg.Tests;

/// <summary>A server whose cards' steps wait for a runner: the test is the runner. It asks for work,
/// keeps its lease and reports what the step's members delivered, over HTTP as a runner does.</summary>
public sealed class RunnerQueueTests
{
    // Lease expiry is wall time. HTTP and cancellation timers still run normally.
    private sealed class LeaseClock : TimeProvider
    {
        private long ticks = DateTimeOffset.UnixEpoch.Ticks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
        public void Advance(TimeSpan elapsed) => Interlocked.Add(ref ticks, elapsed.Ticks);
    }

    private static readonly string[] Claude = ["claude"];

    /// <summary>The name the sample repository commits under: who starts its cards.</summary>
    private static readonly string[] Me = ["Test"];

    private static async Task<(HttpStatusCode Status, JsonElement Body, string Text)> RunnerAsync(McpDashboard dashboard, string action, object call, string? origin = null)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{dashboard.Server.Url}api/runner/{action}") { Content = new StringContent(JsonSerializer.Serialize(call, Kugg.Boards.BoardJson.Options), System.Text.Encoding.UTF8, "application/json") };
        if (origin != null) request.Headers.Add("Origin", origin);
        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.StartsWith('{') ? JsonDocument.Parse(text).RootElement : default, text);
    }

    private static Task<(HttpStatusCode Status, JsonElement Body, string Text)> TakeAsync(McpDashboard dashboard, string[] clis, int waitSeconds = 20) =>
        RunnerAsync(dashboard, "take", new { clis, waitSeconds, owners = Me });

    private static object Report(JsonElement assignment, string outcome = "completed") => new
    {
        assignment = assignment.GetProperty("assignment").GetString(),
        leaseId = assignment.GetProperty("leaseId").GetString(),
        results = new[] { new { member = "code", outcome, report = "Hello.\n" } },
    };

    private static object Lease(JsonElement assignment) =>
        new { assignment = assignment.GetProperty("assignment").GetString(), leaseId = assignment.GetProperty("leaseId").GetString() };

    private static async Task<string> NewCardAsync(McpDashboard dashboard, SampleRepository sample)
    {
        var result = await dashboard.Client.CallToolAsync("create_card",
            new Dictionary<string, object?> { ["board"] = sample.BoardId, ["request"] = "Write a greeting", ["cli"] = "claude" },
            cancellationToken: TestContext.Current.CancellationToken);
        var text = ((ModelContextProtocol.Protocol.TextContentBlock)result.Content.Single()).Text;
        Assert.True(result.IsError != true, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("card").GetString()!;
    }

    private static async Task<Card> UntilAsync(SampleRepository sample, string card, Func<Card, bool> reached)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        while (!reached(sample.Card(card))) await Task.Delay(50, limit.Token);
        return sample.Card(card);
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
        var desk = new RunnerCall(Clis: Claude, Repositories: [address], WaitSeconds: 0, Owners: Me,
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
    public async Task DashboardResumeSelectsOneEligibleRunnerThroughRestartAndOnlyForOneAttempt()
    {
        const string address = "example.invalid/orchard";
        using var sample = await SampleRepository.CreateAsync("code", "https://" + address + ".git", ("plant", "gather"), ("gather", "done"));
        var token = TestContext.Current.CancellationToken;
        var clock = new LeaseClock();
        var lease = TimeSpan.FromMinutes(10);
        var laptop = new RunnerCall(Clis: Claude, Repositories: [address], WaitSeconds: 0, Owners: Me,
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
        var queue = new Kugg.Dashboard.RunnerQueue(cleanupDirectory: blocked);
        var released = await new CardWorktrees(store, new GitCli(new ProcessRunner())).ReleaseAsync(card, true, queue);
        Assert.Equal((card.Stage, card.Ended), (released.Stage, released.Ended));
        Assert.Contains(released.Events, entry => entry.Text.Contains("Could not queue cleanup of workspace/work"));
    }

    [Fact]
    public async Task PersonalSyncWaitsForItsOwnerAcrossRestartAndIsIndependentOfCleanup()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var folder = Path.Combine(sample.Root, "cleanup");
        var queue = new Kugg.Dashboard.RunnerQueue(cleanupDirectory: folder);
        var cleanup = new BranchCleanup("repo", "workspace/work", "main", "one", null);
        var sync = cleanup with { Id = Guid.NewGuid(), SyncOwner = "Test", CardDirectory = sample.Store.StateDirectory };
        queue.RequestCleanup(cleanup);
        queue.RequestCleanup(sync);
        queue.RequestCleanup(sync with { Id = Guid.NewGuid() });
        var legacy = new RunnerCall(Repositories: ["repo"], Owners: ["Test"], AcceptCleanups: true);
        Assert.Equal(cleanup, Assert.Single(queue.TakeCleanups(legacy)));
        queue.CompleteCleanup(cleanup.Id);
        var personal = legacy with { CheckoutOwners = new Dictionary<string, string> { ["repo"] = "Test" } };
        Assert.False(queue.HasCleanupFor(legacy));
        Assert.Empty(queue.TakeCleanups(personal with { Team = true }));
        Assert.Empty(queue.TakeCleanups(personal with { CheckoutOwners = new Dictionary<string, string> { ["repo"] = "Other", ["elsewhere"] = "Test" } }));
        Assert.Empty(queue.TakeCleanups(personal with { Repositories = ["elsewhere"] }));
        Assert.True(queue.HasCleanupFor(personal));
        Assert.Equal(sync with { CardDirectory = null }, Assert.Single(queue.TakeCleanups(personal)));
        var restarted = new Kugg.Dashboard.RunnerQueue(cleanupDirectory: folder);
        Assert.Equal(sync.Id, Assert.Single(restarted.TakeCleanups(personal)).Id);
        restarted.CompleteCleanup(sync.Id, CheckoutResult.Current);
        Assert.False(new Kugg.Dashboard.RunnerQueue(cleanupDirectory: folder).HasCleanupFor(personal));
    }

    [Fact]
    public async Task CleanupSurvivesALostResponseAndServerRestartUntilAcknowledged()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var folder = Path.Combine(sample.Root, "cleanup");
        var queue = new Kugg.Dashboard.RunnerQueue(cleanupDirectory: folder);
        var cleanup = new BranchCleanup("repo", "workspace/work", "main", "one", new string('a', 40));
        queue.RequestCleanup(cleanup);
        var runner = new RunnerCall(Repositories: ["repo"]);
        Assert.Equal(cleanup, Assert.Single(queue.TakeCleanups(runner)));
        Assert.Empty(queue.TakeCleanups(runner));
        var restarted = new Kugg.Dashboard.RunnerQueue(cleanupDirectory: folder);
        Assert.Equal(cleanup, Assert.Single(restarted.TakeCleanups(runner)));
        restarted.CompleteCleanup(cleanup.Id);
        restarted.CompleteCleanup(cleanup.Id);
        Assert.Empty(new Kugg.Dashboard.RunnerQueue(cleanupDirectory: folder).TakeCleanups(runner));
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
        var taken = await RunnerAsync(dashboard, "take", new { clis = Claude, owners = Me, waitSeconds = 0, canPublish = true });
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
            JsonSerializer.Serialize(authorization, Kugg.Boards.BoardJson.Options));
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
        dashboard.Server.Queue!.Logger = log;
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
        var sut = dashboard.Server.Queue!;
        var first = await NewCardAsync(dashboard, sample);
        await RunnerAsync(dashboard, "report", Report((await TakeAsync(dashboard, Claude)).Body));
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
    }

    [Fact]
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
        await UntilAsync(sample, card, job => job.Owner != null && dashboard.Server.Queue!.Snapshot().QueuedSteps.Count == 1);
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
        dashboard.Server.Queue!.Logger = log;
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
        var sut = Kugg.Dashboard.RunnerMatching.MayTake(runner, card);

        // Assert
        Assert.Equal(expected, sut);
    }

    [Fact]
    public void MayTake_IsFalse_When_TheRunnerLacksTheCardsRepository()
    {
        // Arrange
        var card = new Card { Id = "001-x", Title = "x", Branch = "workspace/sample/001-x", Base = "main", Tool = "claude", Repo = "github.com/org/greetings", StartedBy = "Test" };

        // Act
        var sut = Kugg.Dashboard.RunnerMatching.MayTake(new RunnerCall(Clis: Claude, Repositories: ["github.com/org/other"], Owners: Me), card);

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
            new Dictionary<string, object?> { ["board"] = sample.BoardId, ["request"] = "Write a greeting", ["cli"] = "claude", ["team"] = true },
            cancellationToken: TestContext.Current.CancellationToken);
        var card = JsonDocument.Parse(((ModelContextProtocol.Protocol.TextContentBlock)created.Content.Single()).Text).RootElement.GetProperty("card").GetString()!;

        // Act
        var mine = await TakeAsync(dashboard, Claude, waitSeconds: 1);
        var teams = await RunnerAsync(dashboard, "take", new { clis = Claude, waitSeconds = 20, team = true });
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
        var page = await RunnerAsync(withRunners, "take", new { clis = Claude, waitSeconds = 0 }, origin: withRunners.Server.Url.TrimEnd('/'));
        var local = await RunnerAsync(defaultServer, "take", new { clis = Claude, waitSeconds = 0 });

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, page.Status);
        Assert.Equal(HttpStatusCode.NoContent, local.Status);
    }
}
