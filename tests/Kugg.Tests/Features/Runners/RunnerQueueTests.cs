using System.Net;
using System.Text.Json;
using Kugg.Dashboard.Features.Runners;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using Kugg.Tests.Features.CardExecution;

namespace Kugg.Tests.Features.Runners;

/// <summary>A server whose cards' steps wait for a runner: the test is the runner. It asks for work,
/// keeps its lease and reports what the step's members delivered, over HTTP as a runner does.</summary>
public sealed partial class RunnerQueueTests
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

    internal static Task<(HttpStatusCode Status, JsonElement Body, string Text)> TakeAsync(McpDashboard dashboard, string[] clis, int waitSeconds = 20) =>
        RunnerAsync(dashboard, "take", new { protocolVersion = RunnerLimits.ProtocolVersion, clis, waitSeconds, owners = Me });

    private static async Task<StepAssignment> TakeStepAsync(McpDashboard server)
    {
        var response = await TakeAsync(server, Claude);
        Assert.True(response.Status == HttpStatusCode.OK, response.Text);
        return ReadStep(response.Body);
    }

    private static StepAssignment ReadStep(JsonElement body) =>
        body.Deserialize<StepAssignment>(BoardJson.Options) ?? throw new InvalidDataException("Expected a step assignment.");

    private static StepLease Assignment(Card card) =>
        card.Assignment ?? throw new InvalidDataException($"Card {card.Id} has no assignment at stage {card.Stage}.");

    private static object Report(JsonElement assignment, string outcome = "completed") => new
    {
        assignment = assignment.GetProperty("assignment").GetString(),
        leaseId = assignment.GetProperty("leaseId").GetString(),
        results = new[] { new { member = "code", outcome, report = "Hello.\n" } },
    };

    private static object Lease(JsonElement assignment) =>
        new { assignment = assignment.GetProperty("assignment").GetString(), leaseId = assignment.GetProperty("leaseId").GetString() };

    [Fact, Trait("Storage", "Regression")]
    public async Task QueuedTakeoverOnlyWithdrawsTheAssignmentSeenByTheCaller()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2));
        var id = await NewCardAsync(server, sample);
        var token = TestContext.Current.CancellationToken;
        var args = new Dictionary<string, object?> { ["board"] = sample.BoardId, ["card"] = id };
        var queued = await UntilAsync(sample, id, card => card.Assignment != null);
        var detail = await server.Client.CallToolAsync("get_card", args, cancellationToken: token);
        using var json = JsonDocument.Parse(((ModelContextProtocol.Protocol.TextContentBlock)detail.Content.Single()).Text);
        var expected = json.RootElement.GetProperty("queuedAssignment").GetString();
        Assert.Equal(queued.Assignment!.Id, expected);
        args["cli"] = "fourth-cli";
        args["startedBy"] = "Bob";
        var missing = await server.Client.CallToolAsync("take_over_card", args, cancellationToken: token);
        Assert.True(missing.IsError);
        Assert.Equal(queued.Assignment, sample.Card(id).Assignment);
        args["queuedAssignment"] = expected;
        var accepted = await server.Client.CallToolAsync("take_over_card", args, cancellationToken: token);
        Assert.False(accepted.IsError == true);
        var winner = await UntilAsync(sample, id, c => c.Assignment != null && c.Assignment.Id != expected);
        args["startedBy"] = "Carol";
        var stale = await server.Client.CallToolAsync("take_over_card", args, cancellationToken: token);
        Assert.True(stale.IsError);
        Assert.Equal(winner.Assignment, sample.Card(id).Assignment);
        Assert.Equal("Bob", sample.Card(id).StartedBy);
        Assert.Equal(HttpStatusCode.NoContent, (await TakeAsync(server, Claude, 0)).Status);
        var claim = new RunnerCall(ProtocolVersion: RunnerLimits.ProtocolVersion, Clis: ["fourth-cli"], Owners: ["Bob"], WaitSeconds: 0);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "take", claim)).Status);
    }

    internal static Task<string> NewCardAsync(McpDashboard dashboard, SampleRepository sample) =>
        CreateCardAsync(dashboard, sample, team: false);

    internal static async Task<string> CreateCardAsync(McpDashboard dashboard, SampleRepository sample, bool team, string? baseBranch = null,
        string? repository = null)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["board"] = sample.BoardId, ["repo"] = repository ?? sample.Repo, ["request"] = "Write a greeting", ["cli"] = "claude"
        };
        if (team) arguments["team"] = true;
        if (baseBranch != null) arguments["baseBranch"] = baseBranch;
        var result = await dashboard.Client.CallToolAsync("create_card", arguments,
            cancellationToken: TestContext.Current.CancellationToken);
        var text = ((ModelContextProtocol.Protocol.TextContentBlock)result.Content.Single()).Text;
        Assert.True(result.IsError != true, text);
        using var response = JsonDocument.Parse(text);
        return response.RootElement.GetProperty("card").GetString() ?? throw new InvalidDataException("Missing card ID.");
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

    [Theory, Trait("Storage", "Regression")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AdjacentExclusiveStepsKeepTheirTurnUntilAQuestionOrDelay(bool delay)
    {
        using var sample = await SampleRepository.CreateAsync(("weave", "pack"), ("pack", "ship"), ("ship", "done"));
        var folder = BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key);
        foreach (var step in new[] { "weave", "pack", "ship" })
        {
            var path = Path.Combine(folder, "steps", step + ".yaml");
            if (delay && step == "pack") File.AppendAllText(path, "    delaySeconds: 3600\n");
            File.AppendAllText(path, "exclusiveTarget: true\n");
        }
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2));
        var first = await NewCardAsync(server, sample);
        var weave = (await TakeAsync(server, Claude)).Body;
        var waiting = await NewCardAsync(server, sample);
        await UntilAsync(sample, waiting, _ => server.Server.Queue.Snapshot().QueuedSteps.Count == 2);
        var poll = TakeAsync(server, Claude);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", Report(weave))).Status);
        var pack = (await poll).Body;
        Assert.Equal((first, "pack"), (ReadStep(pack).Card, ReadStep(pack).Step));
        var report = Report(pack, delay ? "completed" : "ASK");
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", report)).Status);
        await UntilAsync(sample, first, c => delay ? c.Progress.NotBefore != null : c.Stage == Stage.NeedsHuman);
        var other = await TakeStepAsync(server);
        Assert.Equal((waiting, "weave"), (other.Card, other.Step));
    }

    [Theory, Trait("Storage", "Regression")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExclusiveTargetSurvivesRestartAndLeavesOtherBranchesFree(bool runnerChoosesBase)
    {
        using var sample = await SampleRepository.CreateAsync(("weave", "done"));
        var folder = BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key);
        File.AppendAllText(Path.Combine(folder, "steps", "weave.yaml"), "exclusiveTarget: true\n");
        var repo = runnerChoosesBase ? WorkspaceRepos.AttachRunner(sample.Workspace, "example.org/team/weave").Identity : sample.Repo;
        string first, waiting;
        JsonElement grant;
        await using (var before = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2)))
        {
            first = await CreateCardAsync(before, sample, false, repository: repo);
            grant = (await TakeAsync(before, Claude)).Body;
            Assert.Equal(first, ReadStep(grant).Card);
            if (runnerChoosesBase)
            {
                var assignment = ReadStep(grant);
                var state = sample.Card(first);
                Assert.Empty(state.Base);
                state.Base = "main";
                var pulse = new RunnerCall(Assignment: assignment.Assignment, LeaseId: assignment.LeaseId, State: state);
                Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(before, "pulse", pulse)).Status);
                Assert.Equal("main", sample.Card(first).Base);
            }
            waiting = await CreateCardAsync(before, sample, false, "main", repo);
            await UntilAsync(sample, waiting, c => c.Assignment != null);
            var independent = await CreateCardAsync(before, sample, false, "maintenance", repo);
            var other = (await TakeAsync(before, Claude)).Body;
            Assert.Equal(independent, ReadStep(other).Card);
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(before, "report", Report(other))).Status);
            await UntilAsync(sample, independent, c => c.Ended != null);
        }

        await using var after = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(2));
        await UntilAsync(sample, waiting, c => c.Owner != null && after.Server.Queue.Snapshot().QueuedSteps.Count == 2);
        Assert.Equal(HttpStatusCode.NoContent, (await TakeAsync(after, Claude, 0)).Status);
        Assert.Equal(0, Assignment(sample.Card(waiting)).Attempt);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(after, "report", Report(grant))).Status);
        var next = (await TakeAsync(after, Claude)).Body;
        Assert.Equal(waiting, ReadStep(next).Card);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(after, "report", Report(next))).Status);
        foreach (var id in new[] { first, waiting }) await UntilAsync(sample, id, c => c.Stage == "done");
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
        var grant = Assignment(sample.Card(id));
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
            var waiting = Assignment(sample.Card(first));
            Assert.Equal(0, waiting.Attempt);
            Assert.Null(waiting.LeaseId);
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
    public async Task Take_OffersAnotherBoardsCard_When_OneBoardCannotBeRead()
    {
        // Arrange: the board that waits longest is locked.
        using var locked = await SampleRepository.CreateAsync(("collect", "done"));
        var folder = TestWorkspace.CreateEmptyBoard(locked.Repo, locked.Workspace, "other");
        var source = BoardFolders.DirectoryFor(locked.Repo, SampleRepository.Key);
        File.WriteAllText(Path.Combine(folder, "board.yaml"),
            File.ReadAllText(Path.Combine(source, "board.yaml")).Replace($"id: {SampleRepository.Key}", "id: other"));
        File.Copy(Path.Combine(source, "steps", "collect.yaml"), Path.Combine(folder, "steps", "collect.yaml"));
        var clock = new LeaseClock();
        await using var server = await McpDashboard.StartAsync(locked.Repo, runnerLease: TimeSpan.FromMinutes(2), runnerClock: clock);
        var first = await NewCardAsync(server, locked);
        await UntilAsync(locked, first, card => card.Assignment != null);
        var created = await server.Client.CallToolAsync("create_card", new Dictionary<string, object?>
        {
            ["board"] = $"{locked.Workspace.Id}/other", ["repo"] = locked.Repo, ["request"] = "Write a greeting", ["cli"] = "claude"
        }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(created.IsError != true, ((ModelContextProtocol.Protocol.TextContentBlock)created.Content.Single()).Text);
        var others = CardStore.Runtime(locked.Repo, "other").Board;
        while (others.Read().Jobs.SingleOrDefault()?.Assignment == null) await Task.Delay(25, TestContext.Current.CancellationToken);

        // Act
        (HttpStatusCode Status, JsonElement Body, string Text) next;
        using (File.Open(Path.Combine(locked.Store.StateDirectory, "board.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            next = await TakeAsync(server, Claude, 0);
        clock.Advance(TimeSpan.FromSeconds(15));
        var recovered = await TakeAsync(server, Claude, 0);

        // Assert: the locked board kept its first attempt.
        Assert.True(next.Status == HttpStatusCode.OK, next.Text);
        Assert.Equal("other", next.Body.GetProperty("board").GetString());
        Assert.True(recovered.Status == HttpStatusCode.OK, recovered.Text);
        Assert.Equal(SampleRepository.Key, recovered.Body.GetProperty("board").GetString());
        Assert.Equal(1, recovered.Body.GetProperty("attempt").GetInt32());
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

    // GitHub Factory stopped here: the server took only "completed" from an action, whatever the action declares.
    [Fact]
    public async Task AnActionReportsTheOutcomesItDeclares()
    {
        using var sample = await SampleRepository.CreateAsync(("open", "watch"), ("watch", "done"));
        var steps = Path.Combine(Workspaces.BoardFolder(sample.Workspace, SampleRepository.Key), "steps");
        File.WriteAllText(Path.Combine(steps, "open.yaml"),
            "id: open\nname: Open\nagents:\n  - id: code\n    action: github-open-change\n    output: Change\nroutes:\n  - outcome: completed\n    to: watch\n");
        File.WriteAllText(Path.Combine(steps, "watch.yaml"),
            "id: watch\nname: Watch\nrepository: none\ninputs: [\"result:Change\"]\nagents:\n  - id: code\n    action: github-checks\nroutes:\n" +
            string.Concat(new[] { "PASSED", "PENDING", "FAILED", "UNKNOWN" }.Select(o => $"  - outcome: {o}\n    when: {o}.\n    to: {(o == "PASSED" ? "done" : "watch")}\n")));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(dashboard, sample);
        object ReportAs(JsonElement step, string outcome) => new
        {
            assignment = step.GetProperty("assignment").GetString(), leaseId = step.GetProperty("leaseId").GetString(),
            results = new[] { new { member = "code", outcome, report = "{\"number\":1}" } },
        };
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(dashboard, "report", ReportAs((await TakeAsync(dashboard, Claude)).Body, "completed"))).Status);
        var watch = (await TakeAsync(dashboard, Claude)).Body;

        var undeclared = await RunnerAsync(dashboard, "report", ReportAs(watch, "completed"));
        var declared = await RunnerAsync(dashboard, "report", ReportAs(watch, "PASSED"));

        Assert.Equal(HttpStatusCode.BadRequest, undeclared.Status);
        Assert.Equal(HttpStatusCode.OK, declared.Status);
        Assert.Equal("done", (await UntilAsync(sample, card, c => c.Ended != null)).Stage);
    }

    [Fact]
    public async Task AMergeActionReportsThatItsTargetMovedAndGoesBackForNewWork()
    {
        // Arrange: a board that routes the optional outcome, a runner from before it and a current one.
        using var sample = await SampleRepository.CreateAsync(("open", "deliver"), ("deliver", "done"));
        var steps = Path.Combine(Workspaces.BoardFolder(sample.Workspace, SampleRepository.Key), "steps");
        File.WriteAllText(Path.Combine(steps, "open.yaml"),
            "id: open\nname: Open\nagents:\n  - id: code\n    action: github-open-change\n    output: Change\nroutes:\n  - outcome: completed\n    to: deliver\n");
        File.WriteAllText(Path.Combine(steps, "deliver.yaml"),
            "id: deliver\nname: Deliver\nexclusiveTarget: true\ninputs: [\"result:Change\"]\nagents:\n  - id: code\n    action: github-merge-change\n    output: Merged\nroutes:\n" +
            "  - outcome: completed\n    to: done\n  - outcome: STALE\n    when: The target moved.\n    to: open\n");
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(dashboard, sample);
        await UntilAsync(sample, card, c => c.Assignment != null);
        async Task<HttpStatusCode> FinishAsync(string step, string outcome)
        {
            var taken = (await RunnerAsync(dashboard, "take", new { protocolVersion = RunnerLimits.ProtocolVersion, clis = Claude, waitSeconds = 20, owners = Me, acceptOptionalOutcomes = true })).Body;
            Assert.Equal(step, taken.GetProperty("step").GetString());
            return (await RunnerAsync(dashboard, "report", new
            {
                assignment = taken.GetProperty("assignment").GetString(), leaseId = taken.GetProperty("leaseId").GetString(),
                results = new[] { new { member = "code", outcome, report = "{\"number\":1}" } },
            })).Status;
        }

        // Act
        var old = await TakeAsync(dashboard, Claude, waitSeconds: 0);
        var reason = Assert.Single(dashboard.Server.Queue.Snapshot().QueuedSteps).WaitingFor;
        HttpStatusCode[] reports = [await FinishAsync("open", "completed"), await FinishAsync("deliver", "STALE"),
            await FinishAsync("open", "completed"), await FinishAsync("deliver", "completed")];

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, old.Status);
        Assert.Contains("Update Kugg on", reason);
        Assert.All(reports, status => Assert.Equal(HttpStatusCode.OK, status));
        Assert.Equal("done", (await UntilAsync(sample, card, c => c.Ended != null)).Stage);
    }

    [Fact]
    public async Task ACancelledJobLetsGoOfItsRunnerAndTakesNoLateReport()
    {
        // Arrange: the server stopped while a runner had the step, and nothing runs the card.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        string card;
        JsonElement taken;
        await using (var first = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(10)))
        {
            card = await NewCardAsync(first, sample);
            taken = (await TakeAsync(first, Claude)).Body;
        }
        sample.Store.Board.UpdateJob(card, job => job.Owner = null);
        Assert.NotNull(sample.Card(card).Assignment?.LeaseId);

        // Act
        await CardRunner.CancelAsync(sample.Store, sample.Card(card), new(SampleRepository.Key, SampleRepository.Key, null), TestContext.Current.CancellationToken);
        await using var restarted = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(10));
        var pulse = await RunnerAsync(restarted, "pulse", Lease(taken));
        var report = await RunnerAsync(restarted, "report", Report(taken));

        // Assert
        Assert.False(pulse.Status == HttpStatusCode.OK && !pulse.Text.Contains("true", StringComparison.Ordinal), pulse.Text);
        Assert.NotEqual(HttpStatusCode.OK, report.Status);
        var sut = sample.Card(card);
        Assert.Equal("cancelled", sut.Decision);
        Assert.Null(sut.Assignment);
        CardArchive.Add(sample.Store, card, "Archived by the owner", _ => { });
        Assert.Empty(sample.Store.Board.Read().Jobs);
    }

    [Fact]
    public async Task AJobCancelledByAnEarlierVersionLosesItsRunnerAtStartup()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var grant = new StepLease("grant", "work", 1, 1, "lease");
        sample.Store.Board.Update(board => board.Jobs.AddRange([
            new() { Id = "001-pears", Title = "Pears", Base = "", Branch = "", Stage = "rejected", Decision = "cancelled", Ended = DateTimeOffset.UtcNow, Assignment = grant },
            new() { Id = "002-plums", Title = "Plums", Base = "", Branch = "", Stage = "failed", Assignment = grant }]));

        // Act
        await using var sut = await McpDashboard.StartAsync(sample.Repo);
        var ended = await UntilAsync(sample, "001-pears", card => card.Assignment == null);

        // Assert
        Assert.Equal("cancelled", ended.Decision);
        Assert.Equal(grant, sample.Card("002-plums").Assignment);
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
        // Old queues can also contain a personal pull. It must never become a deletion request.
        var obsolete = Guid.NewGuid();
        File.WriteAllText(Path.Combine(folder, $"{obsolete:N}.json"), JsonSerializer.Serialize(new
        {
            id = obsolete, repository = "repo", branch = "workspace/work", @base = "main", cardId = "one", syncOwner = "Test"
        }));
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
        var outdated = await RunnerAsync(dashboard, "take", new { protocolVersion = RunnerLimits.ProtocolVersion, clis = Claude, owners = Me, waitSeconds = 0, canPublish = true });
        Assert.Equal(HttpStatusCode.NoContent, outdated.Status);
        Assert.Contains("Update Kugg on", Assert.Single(dashboard.Server.Queue.Snapshot().QueuedSteps).WaitingFor);
        var taken = await RunnerAsync(dashboard, "take", new { protocolVersion = RunnerLimits.ProtocolVersion, clis = Claude, owners = Me, waitSeconds = 0, canPublish = true, checksIgnoreFiles = true });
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
    public async Task RemoteOwnerQuestionInterruptsSequentialWorkEvenWithAnExistingAskRoute()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var step = Path.Combine(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key), "steps", "work.yaml");
        File.WriteAllText(step, """
            id: work
            name: Sort
            execution: sequential
            agents:
              - id: first
                instructions: ./instructions/work.md
              - id: second
                instructions: ./instructions/work.md
            routes:
              - outcome: ASK
                when: Check with the next team.
                to: done
            """);
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(dashboard, sample);
        var taken = (await TakeAsync(dashboard, Claude)).Body;

        // Act
        var sut = await RunnerAsync(dashboard, "report", new RunnerCall(Assignment: taken.GetProperty("assignment").GetString(),
            LeaseId: taken.GetProperty("leaseId").GetString(), Results: [new("first", "@ask", "Which region?")]));

        // Assert
        Assert.True(sut.Status == HttpStatusCode.OK, sut.Text);
        var waiting = await UntilAsync(sample, card, job => job.Stage != "work");
        Assert.Equal((Stage.NeedsHuman, "work", "Which region?"), (waiting.Stage, waiting.Progress.Destination, waiting.Note));
    }

    [Fact]
    public async Task Card_AsksItsOwnerForAModel_When_ARemoteRunnerSendsTheQuestion()
    {
        // Arrange: the step has an ASK route of its own, and the runner has its own Kugg folder.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var step = Path.Combine(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key), "steps", "work.yaml");
        File.WriteAllText(step, "id: work\nname: work\nagents:\n  - id: code\n    instructions: ./instructions/work.md\nroutes:\n"
            + "  - outcome: ASK\n    when: Evidence is missing.\n    to: done\n  - outcome: PASS\n    when: No findings.\n    to: done\n");
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(dashboard, sample);
        var taken = (await TakeAsync(dashboard, Claude)).Body;
        var marker = Convert.ToBase64String("code\tclaude\n"u8);

        // Act
        var reported = await RunnerAsync(dashboard, "report", new RunnerCall(Assignment: taken.GetProperty("assignment").GetString(),
            LeaseId: taken.GetProperty("leaseId").GetString(), Files: [new(RunnerFile.Card, "model-question-1", marker)],
            Results: [new("code", "ASK", "Which model should claude use?")]));
        var sut = await UntilAsync(sample, card, job => job.Stage != "work");

        // Assert
        Assert.True(reported.Status == HttpStatusCode.OK, reported.Text);
        Assert.Equal((Stage.NeedsHuman, "Which model should claude use?"), (sut.Stage, sut.Note));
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
    public async Task Take_WaitsForARunnerWithThePinnedHarness_When_AMemberPinsAnAddedOne()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var step = Path.Combine(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key), "steps", "work.yaml");
        File.WriteAllText(step, File.ReadAllText(step).Replace("    instructions:", "    harness: codex\n    instructions:"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        await NewCardAsync(dashboard, sample);

        // Act
        var without = await TakeAsync(dashboard, Claude, waitSeconds: 1);
        var with = await TakeAsync(dashboard, ["claude", "codex"]);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, without.Status);
        var sut = ReadStep(with.Body);
        Assert.Equal("claude", sut.Cli);
        Assert.Contains("codex", sut.Harnesses ?? []);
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
        var activeSnapshot = Assert.IsType<JobOwner>(sample.Card(card).Owner);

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
        await UntilAsync(sample, card, job => job.Owner == null);
        // A dashboard response that read the previous revision must not suddenly expose
        // Cancel for that old timestamp just because the navigator released normally.
        Assert.True(activeSnapshot.IsAlive());
        var grant = ReadStep(taken.Body);
        var poll = new RunnerCall(Repositories: [grant.Repository!], AcceptCleanups: true);
        Assert.DoesNotContain(dashboard.Server.Queue.TakeCleanups(poll), item => item.PendingAssignment != null);
        Assert.Contains(dashboard.Server.Queue.TakeCleanups(poll with { AcceptPendingCleanup = true }),
            item => item.PendingAssignment == Guid.Parse(grant.Assignment));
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
        var card = await CreateCardAsync(dashboard, sample, team: true);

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
