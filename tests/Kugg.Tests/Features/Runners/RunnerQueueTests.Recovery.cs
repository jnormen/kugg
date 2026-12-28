using System.Net;
using System.Text.Json;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;

namespace Kugg.Tests.Features.Runners;

public sealed partial class RunnerQueueTests
{
    [Fact]
    public async Task StopSignalsAreScopedToOneRunAndDoNotDependOnDeletion()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        var token = TestContext.Current.CancellationToken;
        var folder = sample.Store.StateDirectory;
        Directory.CreateDirectory(folder);
        using var first = new CardRunner.StopRequest(folder, token);
        using var second = new CardRunner.StopRequest(folder, token);
        var marker = CardRunner.StopRequest.PathFor(folder, first.Navigator);
        Assert.True(ConfinedFile.IsReservedCardFile(folder, marker));
        using var locked = File.Create(marker);
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var registration = first.Token.Register(() => observed.TrySetResult());
        await observed.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.True(first.Requested);
        Assert.False(second.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task ReusedServerPidRequiresAnUnlockedCardBeforeRestoringTheGrant()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        var lease = TimeSpan.FromMinutes(2);
        var (id, taken) = await TakeBeforeShutdownAsync(sample, lease);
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

    private static async Task<(string Card, JsonElement Step)> TakeBeforeShutdownAsync(SampleRepository sample, TimeSpan lease)
    {
        await using var first = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease);
        var card = await NewCardAsync(first, sample);
        var taken = await TakeAsync(first, Claude);
        return (card, taken.Body);
    }

    [Fact]
    public async Task FirstReportDuringStartupWaitsForItsSavedLease()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        var lease = TimeSpan.FromMinutes(2);
        var (card, taken) = await TakeBeforeShutdownAsync(sample, lease);

        using var log = new RecordingLogger();
        var bound = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        DashboardServer? starting = null;
        DashboardServer Create(int port) => starting = new(port, sample.Repo)
        {
            RegisteredRepositories = () => [],
            OwnRunner = false,
            RunnerLease = lease,
            ConfigureApp = app => app.Lifetime.ApplicationStarted.Register(() =>
            {
                starting!.Queue.Logger = log;
                bound.TrySetResult(port);
            }),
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
                serving = Task.Run(async () => await (await DashboardTestHost.StartAsync(Create, token)).Serving, token);
                var port = await bound.Task.WaitAsync(token);
                sending = RunnerHttp.PostAsync($"http://localhost:{port}/api/runner/report", content, token);
                while (!sending.IsCompleted && !log.Entries.Any(e => e.Event == 14))
                    await Task.Delay(10, token);
                Assert.Contains(log.Entries, e => e.Event == 14);
                Assert.False(sending.IsCompleted);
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
            var taken = await TakeStepAsync(first);
            Assert.NotNull(taken.State);
            taken.State.Steps.Add(run);
            taken.State.Running.Add(run.Step, run.Started);
            pulse = new(Assignment: taken.Assignment, LeaseId: taken.LeaseId, State: taken.State);
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(first, "pulse", pulse)).Status);
        }
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock);
        await UntilAsync(sample, card, job => job.Owner != null && server.Server.Queue.Snapshot().QueuedSteps.Count == 1);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "pulse", pulse)).Status);
        Assert.False(server.Server.Queue.TryDrain());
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
        using var log = new RecordingLogger();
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
        CheckLostLeaseLog(log, card);
    }

    private static void CheckLostLeaseLog(RecordingLogger log, string card)
    {
        // The server's log names the step that lost its runner, and each call it refused.
        var lostLease = Assert.Single(log.Entries, entry => entry.Event == 4);
        Assert.Contains(card, lostLease.Message);
        Assert.Equal(2, log.Entries.Count(entry => entry.Event == 6));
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
        Assert.Single(sample.Store.Board.Read().ReportReceipts ?? []);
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
        Assert.Equal(second.GetProperty("assignment").GetString(), Assignment(right.Card(id)).Id);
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
        Assert.Null(Assignment(sample.Card(id)).LeaseId);
        if (replacedHost)
            sample.Store.Board.UpdateJob(id, job => job.Owner = new(1, DateTime.UtcNow, "old-container"));

        await using var restarted = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(restarted, "report", report)).Status);
        Assert.False(sample.Card(id).StoppedByOwner, "The server acknowledged the retry but discarded the pending route.");
        var next = (await TakeAsync(restarted, Claude)).Body;
        Assert.Equal("pack", next.GetProperty("step").GetString());
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(restarted, "report", report)).Status);
        Assert.Equal(next.GetProperty("assignment").GetString(), Assignment(sample.Card(id)).Id);
        var receipts = sample.Store.Board.Read().ReportReceipts;
        Assert.NotNull(receipts);
        Assert.Null(receipts[assignment.Assignment].Pending);
        var last = new RunnerCall(Assignment: next.GetProperty("assignment").GetString(), LeaseId: next.GetProperty("leaseId").GetString(),
            Results: [new("weaver", "completed", "Packed")]);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(restarted, "report", last)).Status);
        Assert.Equal("done", (await UntilAsync(sample, id, j => j.Ended != null)).Stage);
    }

    private static async Task SendStalePulsesAsync(McpDashboard server, SampleRepository sample, RunnerCall call, StepRun first)
    {
        var state = call.State;
        Assert.NotNull(state);
        state.Steps = [first];
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "pulse", call)).Status);
        var stale = first.Snapshot();
        stale.Status = StepStatus.Running;
        stale.CostUsd = null;
        state.Steps = [stale];
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "pulse", call)).Status);
        Assert.Equal(0.25m, Assert.Single(sample.Card(state.Id).Steps).CostUsd);
        stale.Status = StepStatus.Error;
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "pulse", call)).Status);
        Assert.Equal(0.25m, Assert.Single(sample.Card(state.Id).Steps).CostUsd);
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
            var taken = await TakeStepAsync(server);
            var state = taken.State;
            Assert.NotNull(state);
            var call = new RunnerCall(Assignment: taken.Assignment, LeaseId: taken.LeaseId, State: state);
            await SendStalePulsesAsync(server, sample, call, first);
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
            var response = await RunnerAsync(server, "take", new RunnerCall(Clis: Claude, Owners: Me, Home: home,
                ProtocolVersion: RunnerLimits.ProtocolVersion, WaitSeconds: 20));
            var taken = ReadStep(response.Body);
            Assert.Equal(shared, taken.SharesCardStore);
            var run = new StepRun { AttemptId = Guid.NewGuid(), Step = "cartographer", Status = StepStatus.Done, CostUsd = 0.25m };
            if (shared) sample.Store.Board.UpdateJob(card, job => job.Steps.Add(run));
            else
            {
                Assert.NotNull(taken.State);
                taken.State.Steps.Add(run);
            }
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
    public async Task AnAnnouncedPushIsSavedOnlyForTheRunnerWithTheLease()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var sut = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(sut, sample);
        var taken = await TakeStepAsync(sut);
        var head = new string('a', 40);
        RunnerCall Announce(string commit, string? repo = null, string? lease = null) =>
            new(Assignment: taken.Assignment, LeaseId: lease ?? taken.LeaseId) { Pushing = new(repo, commit) };

        // Act
        var notACommit = await RunnerAsync(sut, "pulse", Announce("main"));
        var unknownRepository = await RunnerAsync(sut, "pulse", Announce(head, "example.test/team/other"));
        var otherLease = await RunnerAsync(sut, "pulse", Announce(head, lease: "old"));
        var before = sample.Card(card).PushingHead;
        var accepted = await RunnerAsync(sut, "pulse", Announce(head));
        var announced = sample.Card(card);
        var pushed = await RunnerAsync(sut, "pulse", new RunnerCall(Assignment: taken.Assignment, LeaseId: taken.LeaseId, PublishedHead: head));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, notACommit.Status);
        Assert.Equal(HttpStatusCode.BadRequest, unknownRepository.Status);
        Assert.Equal(HttpStatusCode.Conflict, otherLease.Status);
        Assert.Null(before);
        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        Assert.Equal((head, null), (announced.PushingHead, announced.PublishedHead));
        Assert.Equal(HttpStatusCode.OK, pushed.Status);
        Assert.Equal((null, head), (sample.Card(card).PushingHead, sample.Card(card).PublishedHead));
    }

    private static async Task CheckBusyAsync(HttpClient http, string card)
    {
        using var status = JsonDocument.Parse(await http.GetStringAsync("api/runners", TestContext.Current.CancellationToken));
        var runner = Assert.Single(status.RootElement.GetProperty("runners").EnumerateArray());
        Assert.True(runner.GetProperty("online").GetBoolean());
        Assert.Equal(1, runner.GetProperty("active").GetInt32());
        var task = Assert.Single(runner.GetProperty("tasks").EnumerateArray());
        Assert.Equal(card, task.GetProperty("card").GetString());
        Assert.True(task.GetProperty("usesRepository").GetBoolean());
        Assert.Empty(status.RootElement.GetProperty("waiting").EnumerateArray());
    }

    [Fact]
    [Trait("Storage", "Regression")]
    public async Task Runner_HandsInItsStep_When_TheServerRestartedWhileItWorked()
    {
        // Arrange: a runner has the first step when the server stops.
        using var sample = await SampleRepository.CreateAsync(("work", "check"), ("check", "done"));
        var (card, taken) = await TakeBeforeShutdownAsync(sample, TimeSpan.FromMinutes(1));
        var remembered = sample.Card(card).Assignment;

        // Act: a new server starts, and the runner hands in what it did meanwhile.
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        await UntilAsync(sample, card, job => job.Owner != null && dashboard.Server.Queue.Snapshot().QueuedSteps.Count == 1);
        using var http = new HttpClient { BaseAddress = new Uri(dashboard.Server.Url) };
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(dashboard, "pulse", Lease(taken))).Status);
        await CheckBusyAsync(http, card);
        var offeredAgain = await TakeAsync(dashboard, Claude, waitSeconds: 0);
        await CheckBusyAsync(http, card);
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
        using var log = new RecordingLogger();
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
}
