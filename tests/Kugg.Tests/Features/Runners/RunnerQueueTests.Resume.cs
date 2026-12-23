using System.Net;
using System.Text.Json;
using Kugg.Cli.Features.Mcp;
using Kugg.Dashboard.Features.Runners;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;
using Kugg.Tests.Features.CardExecution;

namespace Kugg.Tests.Features.Runners;

public sealed partial class RunnerQueueTests
{
    private const string Orchard = "example.invalid/orchard";

    private static RunnerCall OrchardRunner(string home, int waitSeconds = 0) =>
        new(Clis: Claude, Repositories: [Orchard], ProtocolVersion: RunnerLimits.ProtocolVersion,
            WaitSeconds: waitSeconds, Owners: Me, Home: home, CanPublish: true) { ChecksIgnoreFiles = true };

    private static async Task<Card> FailFirstAttemptAsync(McpDashboard server, SampleRepository sample, RunnerCall runner, string reason)
    {
        var card = await NewCardAsync(server, sample);
        var first = await RunnerAsync(server, "take", runner);
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", new RunnerCall(
            Assignment: first.Body.GetProperty("assignment").GetString(), LeaseId: first.Body.GetProperty("leaseId").GetString(),
            Error: reason))).Status);
        return await UntilAsync(sample, card, job => job.Stage == "failed" && job.Owner == null && job.Assignment == null);
    }

    [Fact]
    public async Task ResumeHereBindsOneRetryToTheCallingBridgeAndRejectsStaleOrForeignCommands()
    {
        using var sample = await SampleRepository.CreateAsync("code", "https://" + Orchard + ".git", ("plant", "gather"), ("gather", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(10));
        var home = Path.GetFullPath("other-home");
        var desk = OrchardRunner(RunnerLimits.HomeOf(home));
        var other = OrchardRunner("laptop:/private/repos");
        var job = await FailFirstAttemptAsync(server, sample, other with { WaitSeconds = 10 }, "Interrupted");
        var card = job.Id;
        var url = server.Server.Url;
        string? selected = null;
        using var http = new HttpClient();
        var bridge = new McpStdioBridge(() => url, (_, _) => Task.FromResult(true), http, personalHome: _ => selected);
        Task<bool> RefusedAsync(string origin, DateTimeOffset interruption) =>
            ResumeRefusedAsync(bridge, new { board = sample.BoardId, card, server = origin, interruptedAt = interruption });

        Assert.True(await RefusedAsync(url, job.Updated)); // no personal runner
        selected = home;
        Assert.True(await RefusedAsync(url, job.Updated)); // no matching poll yet
        Assert.Equal(HttpStatusCode.NoContent, (await RunnerAsync(server, "take", desk)).Status);
        Assert.True(await RefusedAsync("https://elsewhere.invalid", job.Updated));
        Assert.True(await RefusedAsync(url, job.Updated.AddMinutes(-1)));
        Assert.Equal(job.Updated, sample.Card(card).Updated);
        Assert.False(await RefusedAsync(url.TrimEnd('/'), job.Updated));
        var target = RunnerLimits.RoutingId(RunnerLimits.HomeOf(home));
        await UntilAsync(sample, card, c => c.Assignment?.RunnerId == target);
        Assert.True(await RefusedAsync(url, job.Updated));
        Assert.Equal(HttpStatusCode.NoContent, (await RunnerAsync(server, "take", other)).Status);
        var retry = await RunnerAsync(server, "take", desk);
        Assert.Equal("plant", retry.Body.GetProperty("step").GetString());
        var resumed = sample.Card(card);
        Assert.Equal((job.StartedBy, job.Tool, job.Repo, job.Branch), (resumed.StartedBy, resumed.Tool, resumed.Repo, resumed.Branch));
        await RunnerAsync(server, "report", Report(retry.Body));
        await FinishGatherAsync(server, sample, card, other);
    }

    [Fact]
    public async Task TheChosenComputerClonesTheRepository_When_AnotherOneHasItButMayNotTakeTheStep()
    {
        // Arrange: the laptop has the repository. The person chose the desk, which has to clone it.
        var token = TestContext.Current.CancellationToken;
        using var sample = await SampleRepository.CreateAsync("code", "https://" + Orchard + ".git", ("plant", "done"));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var sut = new RunnerQueue(cleanupDirectory: Path.Combine(sample.Root, "cleanup"));
        var laptop = OrchardRunner("laptop:/private/repos");
        var desk = OrchardRunner("desk:/private/repos") with { Repositories = [], AcceptClone = true };
        var id = await Cards.CreateAsync(new(sample.Repo, SampleRepository.Key, "Plant") { Tool = "claude", Source = ColumnTrigger.Mcp }, token);
        var card = sample.Store.Board.UpdateJob(id, job => { job.Repo = Orchard; job.StartedBy = Me[0]; });
        var definition = BoardDefinition.Load(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key));
        var work = new StepWork(definition, card, definition.Steps[card.Stage], sample.Store, SampleRepository.Key);
        Assert.Null(await sut.TakeAsync(laptop, TimeSpan.Zero, token));
        var run = sut.ResumeOn(RunnerQueue.Target(desk)).RunAsync(work, lifetime.Token);
        await UntilAsync(sample, id, _ => sut.Snapshot().QueuedSteps.Count == 1);

        // Act
        var other = await sut.TakeAsync(laptop, TimeSpan.Zero, token);
        var chosen = await sut.TakeAsync(desk, TimeSpan.Zero, token);

        // Assert
        await lifetime.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Null(other);
        Assert.Equal(id, chosen?.Card);
    }

    private static async Task FinishGatherAsync(McpDashboard server, SampleRepository sample, string card, RunnerCall runner)
    {
        var next = await RunnerAsync(server, "take", runner with { WaitSeconds = 10 });
        Assert.Equal("gather", next.Body.GetProperty("step").GetString());
        await RunnerAsync(server, "report", Report(next.Body));
        Assert.Equal("done", (await UntilAsync(sample, card, job => job.Ended != null)).Stage);
    }

    private static async Task<bool> ResumeRefusedAsync(McpStdioBridge bridge, object arguments)
    {
        var rpc = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", id = 5, method = "tools/call",
            @params = new { name = "resume_card_here", arguments }
        });
        var messages = await bridge.ForwardMessageAsync(rpc, TextWriter.Null, TestContext.Current.CancellationToken);
        using var response = JsonDocument.Parse(Assert.Single(messages));
        var result = response.RootElement.GetProperty("result");
        return result.TryGetProperty("isError", out var error) && error.GetBoolean();
    }

    [Fact]
    public async Task DashboardResumeQueuesFailedStepUntilThePersonalRunnerReturns()
    {
        using var sample = await SampleRepository.CreateAsync("code", "https://" + Orchard + ".git", ("plant", "done"));
        var clock = new LeaseClock();
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(10), runnerClock: clock);
        var runner = OrchardRunner("desk:/private/repos", waitSeconds: 10);
        var failed = await FailFirstAttemptAsync(server, sample, runner, "Agent CLI could not start");
        var card = failed.Id;
        clock.Advance(TimeSpan.FromMinutes(3));

        using var http = new HttpClient { BaseAddress = new Uri(server.Server.Url) };
        var token = TestContext.Current.CancellationToken;
        using var options = JsonDocument.Parse(await http.GetStringAsync($"api/runners?board={sample.BoardId}&job={card}", token));
        Assert.Empty(options.RootElement.GetProperty("targets").EnumerateArray());
        var resume = new { workspace = sample.BoardId, job = card, visit = failed.Progress.Visit, answer = "", interruptedAt = failed.Updated };
        Assert.Equal(HttpStatusCode.Accepted, await ReplyAsync(http, resume));
        var queued = await UntilAsync(sample, card, job => job.Assignment != null);
        Assert.Null(Assignment(queued).LeaseId);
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
        using var sample = await SampleRepository.CreateAsync("code", "https://" + Orchard + ".git", ("plant", "gather"), ("gather", "done"));
        var clock = new LeaseClock();
        var lease = TimeSpan.FromMinutes(10);
        var laptop = OrchardRunner("laptop:/private/repos");
        var desk = OrchardRunner("desk:/private/repos");
        string card, target;
        await using (var before = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock))
        {
            var stopped = await StopActiveCardAsync(before, sample, clock, laptop);
            card = stopped.Id;
            target = await SelectEligibleRunnerAsync(before, sample, clock, stopped);
        }

        await using var after = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock);
        await UntilAsync(sample, card, job => job.Owner != null && job.Assignment?.RunnerId == target);
        await ExpectNoWorkAsync(after, laptop, "previous runner");
        await ExpectNoWorkAsync(after, desk with { Owners = ["Other"] }, "different owner");
        await ExpectNoWorkAsync(after, desk with { Repositories = null }, "unknown checkouts");
        await ExpectNoWorkAsync(after, desk with { Clis = [] }, "missing CLI");

        var first = await RunnerAsync(after, "take", desk with { WaitSeconds = 10 });
        Assert.True(first.Status == HttpStatusCode.OK, first.Text);
        Assert.Equal(target, Assignment(sample.Card(card)).RunnerId);
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(after, "report", Report(first.Body))).Status);
        await FinishGatherAsync(after, sample, card, laptop);
    }

    private static async Task<Card> StopActiveCardAsync(McpDashboard before, SampleRepository sample, LeaseClock clock, RunnerCall laptop)
    {
        var token = TestContext.Current.CancellationToken;
        using var http = new HttpClient { BaseAddress = new Uri(before.Server.Url) };
        var card = await NewCardAsync(before, sample);
        var active = await RunnerAsync(before, "take", laptop with { WaitSeconds = 10 });
        Assert.True(active.Status == HttpStatusCode.OK, active.Text);
        Assert.StartsWith("laptop", Assignment(sample.Card(card)).RunnerName);
        clock.Advance(TimeSpan.FromSeconds(15));
        await RunnerAsync(before, "pulse", Lease(active.Body));
        Assert.Equal(clock.GetUtcNow(), Assignment(sample.Card(card)).LastContact);
        var status = await http.GetStringAsync("api/runners", token);
        Assert.DoesNotContain("/private", status);
        Assert.DoesNotContain(Orchard, status);
        Assert.DoesNotContain("leaseId", status);
        Assert.Equal(1, JsonSerializer.Deserialize<JsonElement>(status).GetProperty("runners")[0].GetProperty("active").GetInt32());
        var url = $"api/runners?board={sample.BoardId}&job={card}";
        Assert.Empty(JsonSerializer.Deserialize<JsonElement>(await http.GetStringAsync(url, token)).GetProperty("targets").EnumerateArray());
        var stop = new { workspace = sample.BoardId, job = card, visit = sample.Card(card).Progress.Visit,
            answer = "", stop = true, runner = (string?)null, interruptedAt = (DateTimeOffset?)null };
        Assert.Equal(HttpStatusCode.Accepted, await ReplyAsync(http, stop));
        var stopped = await UntilAsync(sample, card, job => job.StoppedByOwner && job.Owner == null && job.Assignment == null);
        Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(before, "report", Report(active.Body))).Status);
        return stopped;
    }

    private static async Task<string> SelectEligibleRunnerAsync(McpDashboard before, SampleRepository sample, LeaseClock clock, Card stopped)
    {
        var card = stopped.Id;
        var desk = OrchardRunner("desk:/private/repos");
        clock.Advance(TimeSpan.FromMinutes(3));
        await ExpectNoWorkAsync(before, desk, "eligible runner before resume");
        await ExpectNoWorkAsync(before, desk with { Home = "team:/tmp", Team = true }, "team runner");
        await ExpectNoWorkAsync(before, desk with { Home = "other:/tmp", Owners = ["Someone"] }, "different owner");
        await ExpectNoWorkAsync(before, desk with { Home = "missing:/tmp", Repositories = [] }, "missing checkout");
        await ExpectNoWorkAsync(before, desk with { Home = "old:/tmp", Repositories = null }, "unknown checkouts");
        await ExpectNoWorkAsync(before, desk with { Home = "wrong:/tmp", Clis = ["codex"] }, "wrong CLI");

        using var http = new HttpClient { BaseAddress = new Uri(before.Server.Url) };
        var url = $"api/runners?board={sample.BoardId}&job={card}";
        using var options = JsonDocument.Parse(await http.GetStringAsync(url, TestContext.Current.CancellationToken));
        var option = Assert.Single(options.RootElement.GetProperty("targets").EnumerateArray());
        Assert.StartsWith("desk", option.GetProperty("name").GetString());
        var target = option.GetProperty("id").GetString();
        Assert.NotNull(target);

        Task<HttpStatusCode> ResumeAsync(string runner) => ReplyAsync(http, new
        {
            workspace = sample.BoardId, job = card, visit = stopped.Progress.Visit, answer = "",
            stop = false, runner, interruptedAt = stopped.Updated
        });
        Assert.Equal(HttpStatusCode.Conflict, await ResumeAsync("unknown"));
        clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(HttpStatusCode.Conflict, await ResumeAsync(target));
        await RunnerAsync(before, "take", desk);
        Assert.Equal(HttpStatusCode.Accepted, await ResumeAsync(target));
        await UntilAsync(sample, card, job => job.Assignment?.RunnerId == target);
        Assert.Equal(HttpStatusCode.Conflict, await ResumeAsync(target));
        return target;
    }

    private static async Task ExpectNoWorkAsync(McpDashboard server, RunnerCall runner, string reason)
    {
        var response = await RunnerAsync(server, "take", runner);
        Assert.True(response.Status == HttpStatusCode.NoContent, $"{reason}: {response.Status} {response.Text}");
    }

    private static async Task<HttpStatusCode> ReplyAsync(HttpClient http, object answer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/workspace/answer")
        {
            Content = new StringContent(JsonSerializer.Serialize(answer))
        };
        request.Headers.Add("Origin", http.BaseAddress?.GetLeftPart(UriPartial.Authority));
        request.Headers.Add("X-Kugg-Dashboard", "workspace");
        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }
}
