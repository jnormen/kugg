using System.Net;
using System.Text.Json;
using Kugg.Dashboard.Features.Insights;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using Kugg.Tests.Features.CardExecution;

namespace Kugg.Tests.Features.Runners;

public sealed partial class RunnerQueueTests
{
    private static string RequiredPath(JsonElement file) =>
        file.GetProperty("path").GetString() ?? throw new InvalidDataException("Missing runner file path.");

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
        var workspace = next.GetProperty("files").EnumerateArray()
            .Where(file => RequiredPath(file).StartsWith("workspace/", StringComparison.Ordinal));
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
        Assert.Equal("Local edit", new BoardStore(scratch).Find(id)?.Title);
        Assert.Equal("Write a greeting", new BoardStore(state).Find(id)?.Title);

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
        var taken = await TakeStepAsync(server);
        RunnerCall Survey(string text) => new(Assignment: taken.Assignment, LeaseId: taken.LeaseId,
            Results: [new("code", "completed", text)],
            Files: [new(RunnerFile.Card, "result.md", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text)))]);
        string[] directions = ["north", "south"];
        var reports = directions.Select(Survey).ToArray();
        var replies = await Task.WhenAll(RunnerAsync(server, "report", reports[0]), RunnerAsync(server, "report", reports[1]));
        Assert.Single(replies, reply => reply.Status == HttpStatusCode.OK);
        Assert.Single(replies, reply => reply.Status == HttpStatusCode.Conflict);
        var winner = Array.FindIndex(replies, reply => reply.Status == HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", reports[winner])).Status);
        var saved = await UntilAsync(sample, card, job => job.Ended != null);
        Assert.Equal("done", saved.Stage);
        Assert.Equal(directions[winner], File.ReadAllText(Path.Combine(sample.Store.JobDirectory(card), "result.md")));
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
            var taken = await TakeStepAsync(server);
            var (report, blocked) = await InterruptDeliveryAsync(server, taken, log, sample.Store.JobDirectory(card));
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
            Assert.Contains("saved delivery", Assert.Single(server.Server.Queue.Snapshot().QueuedSteps).WaitingFor);
            Assert.Contains(sample.Card(card).Events, e => e.Text.Contains("delivery", StringComparison.OrdinalIgnoreCase)
                && e.Text.Contains("storage", StringComparison.OrdinalIgnoreCase));
            CheckAndUnblockDelivery(log, taken.Assignment, blocked);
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

    [Fact, Trait("Storage", "Regression")]
    public async Task StoppingDuringDeliveryKeepsTheJournalForResume()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        using var log = new RecordingLogger();
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2));
        var card = await NewCardAsync(server, sample);
        var step = await TakeStepAsync(server);
        var (report, blocked) = await InterruptDeliveryAsync(server, step, log, sample.Store.JobDirectory(card));
        var args = new Dictionary<string, object?> { ["board"] = sample.BoardId, ["card"] = card };
        var token = TestContext.Current.CancellationToken;
        var stopped = await server.Client.CallToolAsync("stop_card", args, cancellationToken: token);
        Assert.False(stopped.IsError == true);
        var saved = await UntilAsync(sample, card, job => job.Owner == null && job.StoppedByOwner);
        Assert.Equal(step.Assignment, saved.Assignment?.Id);
        Assert.Single(Directory.GetFiles(sample.Store.StateDirectory, "delivery-*.json"));
        File.Delete(Path.Combine(blocked, "keep"));
        Directory.Delete(blocked);
        var resumed = await server.Client.CallToolAsync("resume_card", args, cancellationToken: token);
        Assert.False(resumed.IsError == true);
        Assert.Equal("done", (await UntilAsync(sample, card, job => job.Ended != null)).Stage);
        Assert.Equal("2", File.ReadAllText(blocked));
        Assert.Empty(Directory.GetFiles(sample.Store.StateDirectory, "delivery-*.json"));
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", report)).Status);
    }

    [Fact]
    public async Task PublishedFilesCanBeReplayedFromTheJournalWithoutAnotherCopyOfThePreparation()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2));
        var card = await NewCardAsync(server, sample);
        var step = await TakeStepAsync(server);
        var token = TestContext.Current.CancellationToken;
        var report = new RunnerCall(Assignment: step.Assignment, LeaseId: step.LeaseId, PublishedHead: new string('a', 40),
            Results: [new("code", "completed", "Surveyed")], Files: [new(RunnerFile.Card, "result.md", "MQ==")]);
        var queue = server.Server.Queue;
        await queue.PrepareAsync(step.Assignment, step.LeaseId, report, token);
        var path = Path.Combine(sample.Store.JobDirectory(card), "result.md");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "keep"), "in use");
        var confirmation = report with { Results = [], Files = null };
        Task Confirm() => queue.ReportAsync(step.Assignment, step.LeaseId, confirmation, token);
        await Assert.ThrowsAnyAsync<IOException>(Confirm);
        File.Delete(Path.Combine(path, "keep"));
        Directory.Delete(path);
        File.Delete(Path.Combine(sample.Store.StateDirectory, $"publish-{step.Assignment}.json"));
        await Confirm();
        await Confirm();
        Assert.Equal("1", File.ReadAllText(path));
        Assert.Equal(report.PublishedHead, (await UntilAsync(sample, card, job => job.Ended != null)).PublishedHead);
    }

    private static async Task<(RunnerCall Report, string Blocked)> InterruptDeliveryAsync(McpDashboard server, StepAssignment taken,
        RecordingLogger log, string folder)
    {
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
        return (report, blocked);
    }

    private static void CheckAndUnblockDelivery(RecordingLogger log, string assignment, string blocked)
    {
        var deferred = Assert.Single(log.Entries, entry => entry.Event == 9);
        Assert.Contains(assignment, deferred.Message);
        Assert.DoesNotContain(blocked, deferred.Message);
        Assert.Null(deferred.Error);
        Assert.Equal("in use", File.ReadAllText(Path.Combine(blocked, "keep")));
        File.Delete(Path.Combine(blocked, "keep"));
        Directory.Delete(blocked);
    }

    [Fact]
    public async Task MalformedHistoryCannotBreakInsightsOrTheNextRunnerSnapshot()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2));
        var card = await NewCardAsync(server, sample);
        var grant = (await TakeAsync(server, Claude)).Body;
        var state = System.Text.Json.Nodes.JsonNode.Parse(grant.GetProperty("state").GetRawText());
        Assert.NotNull(state);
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
        var taken = await TakeStepAsync(server);
        var expires = Assignment(sample.Card(card)).Expires;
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
        Assert.Equal(expires, Assignment(sample.Card(card)).Expires);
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
        var taken = await TakeStepAsync(server);
        var expires = Assignment(sample.Card(card)).Expires;
        clock.Advance(TimeSpan.FromSeconds(90));
        Assert.NotNull(taken.State);
        taken.State.Stage = "different";
        var pulse = new RunnerCall(Assignment: taken.Assignment, LeaseId: taken.LeaseId, State: taken.State);
        Assert.Equal(HttpStatusCode.BadRequest, (await RunnerAsync(server, "pulse", pulse)).Status);
        Assert.Equal(expires, Assignment(sample.Card(card)).Expires);
        // A persisted reassignment takes precedence even if this process still knows the old lease.
        var saved = Assignment(sample.Card(card));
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
        var taken = await TakeStepAsync(server);
        var state = taken.State;
        Assert.NotNull(state);
        sample.Store.Board.UpdateJob(card, job =>
        {
            job.Progress.CostLimit = 12m;
            job.Log("Owner updated the limit");
        });
        state.Title = "Survey";
        state.Log("Runner reached the ridge");
        state.Steps.Add(new StepRun { Step = "code", AttemptId = Guid.NewGuid(), Phases = ["Survey", "Check"], PhaseStartedMs = [20, 850] });
        var report = new RunnerCall(Assignment: taken.Assignment, LeaseId: taken.LeaseId,
            State: state, Results: [new("code", "completed", "Surveyed")]);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "pulse", report)).Status);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", report)).Status);
        var saved = await UntilAsync(sample, card, job => job.Ended != null);
        Assert.Equal(12m, saved.Progress.CostLimit);
        Assert.Equal("Survey", saved.Title);
        Assert.Equal(new long?[] {20, 850}, Assert.Single(saved.Steps).PhaseStartedMs);
        Assert.Single(saved.Events, entry => entry.Text == "Owner updated the limit");
        Assert.Single(saved.Events, entry => entry.Text == "Runner reached the ridge");
    }

    [Fact]
    public async Task PrepareRejectsAnUnusableDeliveryBeforePublication()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2));
        var card = await NewCardAsync(server, sample);
        var taken = await TakeStepAsync(server);
        var report = new RunnerCall(Assignment: taken.Assignment, LeaseId: taken.LeaseId,
            PublishedHead: new string('a', 40), Results: [new("code", "completed", "Surveyed")]);
        var broken = report with { Files = [new(RunnerFile.Card, "map.md", "invalid base64")] };
        Assert.Equal(HttpStatusCode.BadRequest, (await RunnerAsync(server, "prepare", broken)).Status);
        Assert.NotNull(taken.State);
        taken.State.Progress.Visit++;
        Assert.Equal(HttpStatusCode.BadRequest, (await RunnerAsync(server, "prepare", report with { State = taken.State })).Status);
        Assert.Empty(Directory.GetFiles(sample.Store.StateDirectory, "publish-*.json"));
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "prepare", report)).Status);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", report with { Results = [] })).Status);
        Assert.Equal(report.PublishedHead, (await UntilAsync(sample, card, job => job.Ended != null)).PublishedHead);
    }
}
