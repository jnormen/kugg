using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Tests.Features.CardExecution;
using static Kugg.Tests.Features.Runners.RepositoryTeam;

namespace Kugg.Tests.Features.Runners;

/// <summary>A push changes origin before the server can hear of it. Whatever happens in between, the job continues.</summary>
public sealed class RunnerPushTests
{
    private static readonly GitCli Git = new(new ProcessRunner());

    /// <summary>Acts on the requests a runner sends, before the server has them.</summary>
    private sealed class Wire(Func<string, JsonElement, CancellationToken, Task> before) : DelegatingHandler(new HttpClientHandler())
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Content != null)
            {
                using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
                await before(request.RequestUri!.Segments[^1], body.RootElement, token);
            }
            return await base.SendAsync(request, token);
        }
    }

    private static HttpClient Connection(Func<string, JsonElement, CancellationToken, Task> before) =>
        new(new Wire(before)) { Timeout = Timeout.InfiniteTimeSpan };

    private static bool Has(JsonElement call, string name) =>
        call.TryGetProperty(name, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);

    // The pulse that says a branch was pushed, in any of the job's repositories.
    private static bool SaysPushed(string action, JsonElement call) =>
        action == "pulse" && !Has(call, "state") && (Has(call, "publishedHead") || Has(call, "otherRepositories"));

    // Build, share the branch, then a last step whose commits go to the shared branch at once.
    private static async Task<RepositoryTeam> SharedEarlyAsync(int leaseSeconds, bool other = false)
    {
        var team = await RepositoryTeam.StartAsync(leaseSeconds);
        var steps = Path.Combine(Workspaces.BoardFolder(team.Sample.Workspace, SampleRepository.Key), "steps");
        File.WriteAllText(Path.Combine(steps, "build.yaml"),
            "id: build\nname: build\nagents:\n  - id: code\n    instructions: ./instructions/work.md\nroutes:\n  - outcome: completed\n    to: share\n");
        File.WriteAllText(Path.Combine(steps, "share.yaml"),
            "id: share\nname: share\nagents:\n  - id: code\n    skill: share\nroutes:\n  - outcome: completed\n    to: check\n");
        File.WriteAllText(Path.Combine(steps, "check.yaml"),
            "id: check\nname: check\nagents:\n  - id: code\n    instructions: ./instructions/work.md\nroutes:\n  - outcome: completed\n    to: done\n");
        if (other) await team.ConnectOtherAsync();
        return team;
    }

    // Commits built.txt in the first step and checked.txt in the last, once in each repository.
    private static RecordingAgent Agent() => new(async (run, ct) =>
    {
        var file = Path.GetFileName(run.Environment!["KUGG_VISIT_DIR"]) switch { "visit-1" => "built.txt", "visit-2" => null, _ => "checked.txt" };
        if (file == null) return "completed";
        foreach (var tree in Worktrees(run).Values)
            if (!File.Exists(Path.Combine(tree, file))) await CommitAsync(tree, file, ct);
        return "completed";
    });

    private static async Task<string> SharedJobAsync(RepositoryTeam team, RemoteRunner sut, bool other = false)
    {
        var id = await team.Sample.CreateCardAsync(team.Dashboard, team.Address,
            more: other ? new() { ["otherRepositories"] = new[] { team.OtherAddress } } : null);
        for (var step = 0; step < 2; step++) Assert.True(await sut.RunOnceAsync(5, TestContext.Current.CancellationToken));
        await team.Sample.CardWhenAsync(id, card => card is { Stage: "check", Assignment: not null });
        return id;
    }

    private static async Task CallAsync(RepositoryTeam team, string tool, string id)
    {
        var result = await team.Dashboard.Client.CallToolAsync(tool,
            new Dictionary<string, object?> { ["board"] = team.Sample.BoardId, ["card"] = id }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.IsError == true, string.Join(' ', result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(block => block.Text)));
    }

    // A replacement asks until the lost runner's lease has run out.
    private static async Task<Card> ContinueAsync(RepositoryTeam team, RemoteRunner runner, string id)
    {
        for (var poll = 0; poll < 4 && !await runner.RunOnceAsync(5, TestContext.Current.CancellationToken); poll++) { }
        return await team.Sample.CardWhenAsync(id, card => card.Ended != null || card.Stage == Stage.Failed);
    }

    private static async Task AssertFinishedAsync(RepositoryTeam team, Card job, params string[] files)
    {
        Assert.True(job.Stage == "done", $"{job.Stage}: {job.Note}");
        Assert.Contains($"{job.Branch} {job.PublishedHead}", await team.OriginRefsAsync());
        Assert.Equal(string.Join('\n', files), (await Git.RunAsync(team.Origin, $"ls-tree --name-only {job.Branch}", TestContext.Current.CancellationToken)).Output.Trim());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AJobContinues_When_TheReportOfItsPushIsLostOnce(bool other)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var team = await SharedEarlyAsync(60, other);
        var armed = false;
        var losses = 0;
        using var http = Connection((action, call, _) =>
        {
            if (!armed || !SaysPushed(action, call) || other && !Has(call, "otherRepositories") || losses++ > 0) return Task.CompletedTask;
            throw new HttpRequestException("Connection reset after the push.");
        });
        var sut = await team.ComputerAsync("one", Agent(), http: http);
        var id = await SharedJobAsync(team, sut, other);
        armed = true;

        // Act
        Assert.True(await sut.RunOnceAsync(5, token));
        var job = await team.Sample.CardWhenAsync(id, card => card.Ended != null || card.Stage == Stage.Failed);

        // Assert
        Assert.NotEqual(0, losses);
        await AssertFinishedAsync(team, job, "built.txt", "checked.txt");
        if (other) Assert.Contains($"{job.Branch} {job.OtherRepositories!.Single().PublishedHead}", await team.OriginRefsAsync(team.OtherOrigin));
    }

    public enum Then { Nothing, ServerRestarts }

    [Theory]
    [InlineData(Then.Nothing, false)]
    [InlineData(Then.ServerRestarts, false)]
    [InlineData(Then.Nothing, true)]
    public async Task AnotherComputerContinues_When_TheRunnerDiesBetweenItsPushAndTheReport(Then then, bool other)
    {
        // Arrange
        await using var team = await SharedEarlyAsync(3, other);
        using var alive = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var armed = false;
        using var http = Connection(async (action, call, token) =>
        {
            if (!armed || !SaysPushed(action, call) || other && !Has(call, "otherRepositories")) return;
            await alive.CancelAsync();
            token.ThrowIfCancellationRequested();
        });
        var sut = await team.ComputerAsync("one", Agent(), http: http);
        var id = await SharedJobAsync(team, sut, other);
        armed = true;

        // Act
        await Record.ExceptionAsync(() => sut.RunOnceAsync(5, alive.Token));
        Assert.True(alive.IsCancellationRequested);
        if (then == Then.ServerRestarts) await team.RestartServerAsync();
        var job = await ContinueAsync(team, await team.ComputerAsync("two", Agent()), id);

        // Assert: the pushed commit was kept, not made a second time.
        await AssertFinishedAsync(team, job, "built.txt", "checked.txt");
        var commits = (await Git.RunAsync(other ? team.OtherOrigin : team.Origin, $"log --format=%s {job.Branch}", TestContext.Current.CancellationToken)).Output;
        Assert.Single(commits.Split('\n'), line => line.Trim() == "checked.txt");
    }

    [Fact]
    public async Task AJobResumes_When_ItWasStoppedBetweenThePushAndTheReport()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var team = await SharedEarlyAsync(60);
        string? stopping = null;
        using var http = Connection(async (action, call, _) =>
        {
            if (stopping is not { } card || !SaysPushed(action, call)) return;
            stopping = null;
            await CallAsync(team, "stop_card", card);
            await team.Sample.CardWhenAsync(card, job => job is { StoppedByOwner: true, Owner: null });
        });
        var sut = await team.ComputerAsync("one", Agent(), http: http);
        var id = await SharedJobAsync(team, sut);
        stopping = id;

        // Act
        await sut.RunOnceAsync(5, token);
        Assert.Null(stopping);
        await CallAsync(team, "resume_card", id);
        var job = await ContinueAsync(team, sut, id);

        // Assert
        await AssertFinishedAsync(team, job, "built.txt", "checked.txt");
    }

    [Fact]
    public async Task AnotherComputerContinues_When_TheFirstPushOfAJobWasNeverReported()
    {
        // Arrange: a board whose only step shares what it made.
        await using var team = await RepositoryTeam.StartAsync(3);
        File.WriteAllText(Path.Combine(Workspaces.BoardFolder(team.Sample.Workspace, SampleRepository.Key), "steps", "build.yaml"),
            "id: build\nname: build\nagents:\n  - id: code\n    skill: share\nroutes:\n  - outcome: completed\n    to: done\n");
        using var alive = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var http = Connection(async (action, call, token) =>
        {
            if (!SaysPushed(action, call)) return;
            await alive.CancelAsync();
            token.ThrowIfCancellationRequested();
        });
        var sut = await team.ComputerAsync("one", Agent(), http: http);
        var id = await team.Sample.CreateCardAsync(team.Dashboard, team.Address);

        // Act
        await Record.ExceptionAsync(() => sut.RunOnceAsync(5, alive.Token));
        Assert.True(alive.IsCancellationRequested);
        var job = await ContinueAsync(team, await team.ComputerAsync("two", Agent()), id);

        // Assert
        await AssertFinishedAsync(team, job, "built.txt");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABranchSomeoneElseMovedIsRefused_When_ThePushWasNeverReported(bool onTop)
    {
        // Arrange: the runner dies after its push, and a person then moves the branch.
        var token = TestContext.Current.CancellationToken;
        await using var team = await SharedEarlyAsync(3);
        using var alive = CancellationTokenSource.CreateLinkedTokenSource(token);
        var armed = false;
        using var http = Connection(async (action, call, ct) =>
        {
            if (!armed || !SaysPushed(action, call)) return;
            await alive.CancelAsync();
            ct.ThrowIfCancellationRequested();
        });
        var sut = await team.ComputerAsync("one", Agent(), http: http);
        var id = await SharedJobAsync(team, sut);
        armed = true;
        await Record.ExceptionAsync(() => sut.RunOnceAsync(5, alive.Token));
        var branch = team.Sample.Card(id).Branch;
        var parent = onTop ? $"refs/heads/{branch}" : "refs/heads/main";
        var theirs = (await Git.RunAsync(team.Sample.Repo, $"-c user.name=Test -c user.email=test@example.com --git-dir=\"{team.Origin}\" commit-tree {parent}^{{tree}} -p {parent} -m theirs", token)).Output.Trim();
        Assert.True((await Git.RunAsync(team.Origin, $"update-ref refs/heads/{branch} {theirs}", token)).Succeeded);

        // Act
        var job = await ContinueAsync(team, await team.ComputerAsync("two", Agent()), id);

        // Assert
        Assert.Equal(Stage.Failed, job.Stage);
        Assert.Contains("differs from the card's accepted commit", job.Note);
        Assert.Contains($"{branch} {theirs}", await team.OriginRefsAsync());
    }

    [Fact]
    public async Task AJobFinishes_When_TheRunnerOrTheServerDoesNotKnowOfAnnouncedPushes()
    {
        // Arrange: without the announcement, the server gets what an older runner sends, or reads what an older server does.
        var token = TestContext.Current.CancellationToken;
        await using var team = await SharedEarlyAsync(60, other: true);
        using var http = new HttpClient(new WithoutAnnouncements()) { Timeout = Timeout.InfiniteTimeSpan };
        var sut = await team.ComputerAsync("one", Agent(), http: http);
        var id = await SharedJobAsync(team, sut, other: true);

        // Act
        Assert.True(await sut.RunOnceAsync(5, token));
        var job = await team.Sample.CardWhenAsync(id, card => card.Ended != null || card.Stage == Stage.Failed);

        // Assert
        await AssertFinishedAsync(team, job, "built.txt", "checked.txt");
        Assert.Null(job.PushingHead);
    }

    [Fact]
    public async Task AJobStuckSinceAnOlderVersionContinues_When_ItsBranchIsMovedBack()
    {
        // Arrange: the push of an older runner reached origin and nobody recorded it.
        var token = TestContext.Current.CancellationToken;
        await using var team = await SharedEarlyAsync(3);
        using var alive = CancellationTokenSource.CreateLinkedTokenSource(token);
        var armed = false;
        using var old = new HttpClient(new WithoutAnnouncements(new Wire(async (action, call, ct) =>
        {
            if (!armed || !SaysPushed(action, call)) return;
            await alive.CancelAsync();
            ct.ThrowIfCancellationRequested();
        }))) { Timeout = Timeout.InfiniteTimeSpan };
        var agent = Agent();
        var before = await team.ComputerAsync("one", agent, http: old);
        var id = await SharedJobAsync(team, before);
        armed = true;
        await Record.ExceptionAsync(() => before.RunOnceAsync(5, alive.Token));
        var sut = new RemoteRunner(team.Http, team.Dashboard.Server.Url, new ProcessRunner(), team.Log)
        {
            Agents = _ => agent, Clis = ["claude"], Home = "one", Checkouts = before.Checkouts, RegistryPath = before.RegistryPath,
        };
        var stuck = await ContinueAsync(team, sut, id);
        var tip = (await Git.RunAsync(team.Origin, $"rev-parse {stuck.Branch}", token)).Output.Trim();

        // Act: the way out that docs/runners.md describes.
        var moved = await Git.RunAsync(Path.Combine(team.Sample.Root, "one"),
            $"push --force-with-lease=refs/heads/{stuck.Branch}:{tip} origin {stuck.PublishedHead}:refs/heads/{stuck.Branch}", token);
        await CallAsync(team, "resume_card", id);
        await team.Sample.CardWhenAsync(id, card => card.Stage != Stage.Failed);
        var job = await ContinueAsync(team, sut, id);

        // Assert: the commit was still in the job's worktree and is pushed again.
        Assert.Equal(Stage.Failed, stuck.Stage);
        Assert.True(moved.Succeeded, moved.Combined);
        await AssertFinishedAsync(team, job, "built.txt", "checked.txt");
        Assert.Equal(tip, job.PublishedHead);
    }

    private sealed class WithoutAnnouncements(HttpMessageHandler? next = null) : DelegatingHandler(next ?? new HttpClientHandler())
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Content != null)
            {
                var body = System.Text.Json.Nodes.JsonNode.Parse(await request.Content.ReadAsStringAsync(token))!.AsObject();
                if (body.Remove("pushing")) request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
            }
            return await base.SendAsync(request, token);
        }
    }

    [Fact]
    public async Task ASavedDraftDoesNotBlockTheJob_When_ThePushThatHoldsItWasRecorded()
    {
        // Arrange: the last step saves a draft, commits it and pushes. The runner then dies before the step's report.
        await using var team = await SharedEarlyAsync(3);
        var key = RecoveryKey.Generate();
        using var alive = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var id = "";
        var last = false;
        using var http = Connection(async (action, _, token) =>
        {
            if (!last || action != "report") return;
            await alive.CancelAsync();
            token.ThrowIfCancellationRequested();
        });
        var sut = await team.ComputerAsync("one", new RecordingAgent(async (run, ct) =>
        {
            if (!last) return await CommitOnceAsync(run.WorkingDirectory, "built.txt", ct);
            await File.WriteAllTextAsync(Path.Combine(run.WorkingDirectory, "checked.txt"), "draft", ct);
            await team.Sample.CardWhenAsync(id, card => card.Recovery != null);
            await CommitAsync(run.WorkingDirectory, "checked.txt", ct);
            return "completed";
        }), http: http, key: key);
        id = await SharedJobAsync(team, sut);
        last = true;

        // Act
        await Record.ExceptionAsync(() => sut.RunOnceAsync(5, alive.Token));
        Assert.True(alive.IsCancellationRequested);
        var job = await ContinueAsync(team, await team.ComputerAsync("two", Agent(), key: key), id);

        // Assert
        await AssertFinishedAsync(team, job, "built.txt", "checked.txt");
        Assert.Null(job.Recovery);

        static async Task<string> CommitOnceAsync(string tree, string file, CancellationToken ct)
        {
            if (!File.Exists(Path.Combine(tree, file))) await CommitAsync(tree, file, ct);
            return "completed";
        }
    }
}
