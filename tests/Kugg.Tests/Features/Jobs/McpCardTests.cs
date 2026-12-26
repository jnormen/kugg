using System.Text.Json;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Cli.Features.Attachments;
using Kugg.Cli.Infrastructure.Client;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Kugg.Tests.Features.CardExecution;
using Kugg.Dashboard.Features.Runners;

namespace Kugg.Tests.Features.Jobs;

/// <summary>A card started from an agent CLI over MCP: the test is the CLI. It creates the card and
/// answers it; the dashboard runs the card's agents itself, here with the test's own agent.</summary>
public sealed class McpCardTests : IDisposable
{
    private const string Key = "sample";
    private readonly string _root = Directory.CreateTempSubdirectory("mcp-cards-").FullName;
    private string Repo => Path.Combine(_root, "repo");

    public void Dispose()
    {
        // The card's store and any worktree live in the factory folder, outside the test's own.
        var state = CardStore.Runtime(Repo, Key);
        foreach (var job in Directory.Exists(state.StateDirectory) ? state.Board.Read().Jobs : [])
            if (job.Worktree is { } worktree) TestWorkspace.DeleteDirectory(worktree);
        TestWorkspace.DeleteDirectory(state.StateDirectory);
        TestWorkspace.DeleteCheckout(_root);
    }

    private WorkspaceInfo? _workspace;
    private string BoardId => $"{_workspace!.Id}/{Key}";

    /// <summary>A repository with a board whose one step has one agent; <paramref name="routes"/> are its routes.</summary>
    private Task RepositoryAsync(string routes) => RepositoryAsync(routes, ["code"]);

    private async Task RepositoryAsync(string routes, string[] agents)
    {
        Directory.CreateDirectory(Repo);
        var git = new GitCli(new ProcessRunner());
        foreach (var command in new[] { "init -q -b main", "config user.name Test", "config user.email test@example.com", "commit -q --allow-empty -m base" })
            Assert.True((await git.RunAsync(Repo, command, TestContext.Current.CancellationToken)).Succeeded, command);
        _workspace = TestWorkspace.Join(Repo);
        var folder = TestWorkspace.CreateEmptyBoard(Repo, _workspace, Key);
        File.WriteAllText(Path.Combine(folder, "board.yaml"),
            $"id: {Key}\nname: Sample\nstart: work\ncolumns:\n  - name: Work\n    steps: [./steps/work.yaml]\n    triggers: [mcp]\n  - name: Finished\n    states: [done, failed, stopped]\n");
        File.WriteAllText(Path.Combine(folder, "steps", "work.yaml"),
            "id: work\nname: Work\nexecution: parallel\nagents:\n"
            + string.Concat(agents.Select(agent => $"  - id: {agent}\n    instructions: ./instructions/work.md\n")) + "routes:\n" + routes);
    }

    private static async Task<JsonElement> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments,
        string? progressToken = null)
    {
        var options = progressToken == null ? null : new ModelContextProtocol.RequestOptions { ProgressToken = new ProgressToken(progressToken) };
        var result = await client.CallToolAsync(tool, arguments, options: options, cancellationToken: TestContext.Current.CancellationToken);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.True(result.IsError != true, text);
        return JsonDocument.Parse(text).RootElement;
    }

    /// <summary>What the owner does to a card on the page: answer it, stop its run, ask an agent for advice.</summary>
    private static async Task OnThePageAsync(McpDashboard dashboard, object reply)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, dashboard.Server.Url + "api/workspace/answer")
        {
            Content = new StringContent(JsonSerializer.Serialize(reply))
        };
        request.Headers.Add("Origin", dashboard.Server.Url.TrimEnd('/'));
        request.Headers.Add("X-Kugg-Dashboard", "workspace");
        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.Accepted, response.StatusCode);
    }

    private Card Stored(string card) =>
        CardStore.Runtime(Repo, Key).Board.Find(card) ?? throw new InvalidOperationException($"No card {card}.");

    /// <summary>The card as it left the line.</summary>
    private async Task<Card> EndedAsync(string card, string? repo = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        var store = CardStore.Runtime(repo ?? Repo, Key);
        while (true)
        {
            var snapshot = store.Board.Find(card) ?? throw new InvalidOperationException($"No card {card}.");
            if (snapshot.Ended != null) return snapshot;
            await Task.Delay(50, limit.Token);
        }
    }

    /// <summary>Where the card stands, as JSON: held for <paramref name="seconds"/> while the card works.</summary>
    private async Task<JsonElement> TurnAsync(McpDashboard dashboard, string card, int seconds = 0)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{dashboard.Server.Url}api/card/wait?board={Uri.EscapeDataString(BoardId)}&card={Uri.EscapeDataString(card)}&seconds={seconds}");
        request.Headers.Accept.Add(new("application/json"));
        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
    }

    /// <summary>The card's turn once it no longer works: it waits for its owner, ended or stands still.</summary>
    private async Task<JsonElement> SettledAsync(McpDashboard dashboard, string card)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        while (true)
        {
            var turn = await TurnAsync(dashboard, card, seconds: 5);
            if (turn.GetProperty("status").GetString() != "working") return turn;
            limit.Token.ThrowIfCancellationRequested();
        }
    }

    /// <summary>The dashboard's agent CLI: each run writes the next report and outcome of its script
    /// (the last one again when the script is used up), once <see cref="Hold"/> lets it.</summary>
    private sealed class TestAgent(params (string Report, string Outcome)[] script) : IAgentRunner
    {
        private readonly List<(string Role, string WorkingDirectory)> _ran = [];
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Tool { get; init; } = "claude";

        /// <summary>The instructions of the latest run.</summary>
        public string Prompt { get; private set; } = "";

        /// <summary>What every run waits for before it writes its report.</summary>
        public Task Hold { get; set; } = Task.CompletedTask;
        public Func<Task>? OnStopping { get; init; }

        /// <summary>Completes when the first run has started.</summary>
        public Task Started => _started.Task;

        public IReadOnlyList<(string Role, string WorkingDirectory)> Ran { get { lock (_ran) return [.. _ran]; } }

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken)
        {
            int index;
            lock (_ran)
            {
                index = Math.Min(_ran.Count, script.Length - 1);
                _ran.Add((options.Role, options.WorkingDirectory));
            }
            Prompt = await File.ReadAllTextAsync(options.PromptFile, cancellationToken);
            _started.TrySetResult();
            try { await Hold.WaitAsync(cancellationToken); }
            catch (OperationCanceledException) when (OnStopping != null)
            {
                await OnStopping();
                throw;
            }
            var file = options.ReportFile ?? throw new InvalidOperationException("No report file.");
            await File.WriteAllTextAsync(file, script[index].Report, cancellationToken);
            await File.WriteAllTextAsync(file + ".outcome", script[index].Outcome, cancellationToken);
            return 0;
        }
    }

    private static readonly (string, string) Completed = ("# Greeting\n\nHello.\n", "completed");
    private static readonly (string, string) Asks = ("Which colour should it be?\n", BoardDefinition.Ask);
    private static readonly (string, string) Passes = ("Blue it is.\n", "PASS");

    [Theory]
    [InlineData(null, "diagnose")]
    [InlineData("repair", "repair")]
    public async Task McpStartsOnTheRequestedBoardWithoutATrigger(string? step, string expected)
    {
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var folder = BoardFolders.DirectoryFor(Repo, Key);
        File.WriteAllText(Path.Combine(folder, "board.yaml"), """
            id: sample
            name: Bug Factory
            start: repair
            columns:
              - name: Waiting
                states: [needs-human]
              - name: Work
                steps: [./steps/work.yaml, ./steps/repair.yaml]
              - name: Finished
                states: [done, failed, stopped]
            """);
        var work = Path.Combine(folder, "steps", "work.yaml");
        var yaml = File.ReadAllText(work);
        File.WriteAllText(work, yaml.Replace("id: code", "id: diagnose"));
        File.WriteAllText(Path.Combine(folder, "steps", "repair.yaml"),
            yaml.Replace("id: work", "id: repair").Replace("id: code", "id: repair"));
        var agent = new TestAgent(Completed);
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent);
        var args = new Dictionary<string, object?> { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Production log error" };
        if (step != null) args["step"] = step;

        var turn = await CallAsync(dashboard.Client, "create_card", args);
        var job = await EndedAsync(turn.GetProperty("card").GetString()!);

        Assert.Equal("done", job.Stage);
        Assert.Equal(expected, Assert.Single(agent.Ran).Role);
        Assert.Equal("work", (await CallAsync(dashboard.Client, "list_boards", new()))[0].GetProperty("start").GetString());
    }

    [Fact]
    public async Task McpProductionAlertEntersEnterpriseBugFactoryAtDiagnoseAndKeepsTheRepositoryQuestion()
    {
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        using var sample = await SampleRepository.FromTemplateAsync("enterprise", "bug-factory");
        await using var dashboard = await McpDashboard.StartAsync(Repo, workspaces: [sample.Workspace]);

        var turn = await CallAsync(dashboard.Client, "create_card", new()
            { ["board"] = sample.BoardId, ["request"] = "Investigate the production log error" });

        Assert.Equal(sample.BoardId, turn.GetProperty("board").GetString());
        var job = Assert.Single(sample.Store.Board.Read().Jobs);
        Assert.Equal("diagnose", job.AwaitingRepositoryAt);
        Assert.Empty(CardStore.Runtime(sample.Home, "orchestrator").Board.Read().Jobs);
    }

    [Fact]
    public async Task McpUsesTheRequestedWorkspaceEvenWithIdenticalBoardIds()
    {
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var root = Directory.CreateDirectory(Path.Combine(_root, "second")).FullName;
        var other = TestWorkspace.Join(root);
        TestWorkspace.CreateEmptyBoard(root, other, Key);
        var agent = new TestAgent(Completed);
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent, workspaces: [other]);
        var args = new Dictionary<string, object?> { ["workspace"] = other.Id, ["board"] = BoardId, ["request"] = "Read logs" };

        var mismatch = await dashboard.Client.CallToolAsync("create_card", args, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(mismatch.IsError);
        args["board"] = $"{other.Id}/{Key}";
        var turn = await CallAsync(dashboard.Client, "create_card", args);
        var card = await EndedAsync(turn.GetProperty("card").GetString()!, root);

        Assert.Equal("done", card.Stage);
        Assert.Equal($"{other.Id}/{Key}", turn.GetProperty("board").GetString());
        Assert.Equal("worker", Assert.Single(agent.Ran).Role);
        Assert.Empty(CardStore.Runtime(Repo, Key).Board.Read().Jobs);
        Assert.Single(CardStore.Runtime(root, Key).Board.Read().Jobs);
    }

    [Fact]
    public async Task McpAsksForWorkspaceBeforeChoosingABoardEvenWithAMatchingRepository()
    {
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var other = TestWorkspace.Join(Directory.CreateDirectory(Path.Combine(_root, "other")).FullName);
        var agent = new TestAgent(Completed);
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent, workspaces: [other]);
        var args = new Dictionary<string, object?> { ["request"] = "Inspect", ["repo"] = Repo };

        var result = await dashboard.Client.CallToolAsync("create_card", args, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        Assert.Contains("workspace", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        Assert.Empty(CardStore.Runtime(Repo, Key).Board.Read().Jobs);
        args["workspace"] = _workspace!.Id;
        args["board"] = Key;
        var turn = await CallAsync(dashboard.Client, "create_card", args);
        Assert.Equal(BoardId, turn.GetProperty("board").GetString());
        Assert.Equal("done", (await EndedAsync(turn.GetProperty("card").GetString()!)).Stage);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public async Task McpUsesTheOnlyBoardOrTheSoleMcpTriggerOtherwiseAsks(bool several, int triggerCount)
    {
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        if (several)
        {
            var second = TestWorkspace.CreateEmptyBoard(Repo, _workspace!, "other");
            if (triggerCount == 2) File.AppendAllText(Path.Combine(second, "columns", "work.yaml"), "\ntriggers: [mcp]\n");
        }
        if (triggerCount == 0)
        {
            var path = Path.Combine(BoardFolders.DirectoryFor(Repo, Key), "board.yaml");
            File.WriteAllText(path, File.ReadAllText(path).Replace("triggers: [mcp]", ""));
        }
        var agent = new TestAgent(Completed);
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent);
        var args = new Dictionary<string, object?> { ["request"] = "Inspect", ["repo"] = Repo };

        if (several && triggerCount != 1)
        {
            var result = await dashboard.Client.CallToolAsync("create_card", args, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(result.IsError);
            Assert.Contains("board", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
            Assert.Empty(CardStore.Runtime(Repo, Key).Board.Read().Jobs);
            Assert.Empty(CardStore.Runtime(Repo, "other").Board.Read().Jobs);
            args["board"] = BoardId;
        }
        var turn = await CallAsync(dashboard.Client, "create_card", args);

        Assert.Equal(BoardId, turn.GetProperty("board").GetString());
        Assert.Equal("done", (await EndedAsync(turn.GetProperty("card").GetString()!)).Stage);
    }

    [Fact]
    public async Task McpDoesNotCreateACardForAnUnknownStep()
    {
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        await using var dashboard = await McpDashboard.StartAsync(Repo);

        var result = await dashboard.Client.CallToolAsync("create_card", new Dictionary<string, object?>
            { ["board"] = BoardId, ["request"] = "Inspect", ["step"] = "absent" },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        Assert.Contains("absent", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        Assert.Empty(CardStore.Runtime(Repo, Key).Board.Read().Jobs);
    }

    [Fact]
    public async Task CreateCard_RunsTheCardToItsEnd_WithoutAnotherCall()
    {
        // Arrange
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var agent = new TestAgent(Completed) { Tool = "codex" };
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent);

        // Act: the CLI creates the card and does nothing more.
        var turn = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Write a greeting", ["cli"] = "codex" });
        var sut = await EndedAsync(turn.GetProperty("card").GetString()!);

        // Assert: the dashboard's own agent ran the card.
        Assert.Equal(("codex", "done", ColumnTrigger.Mcp), (sut.Tool, sut.Stage, sut.Source));
        Assert.Equal("codex", sut.SourceCli);
        Assert.Equal(["code"], agent.Ran.Select(r => r.Role));
        Assert.False(turn.TryGetProperty("work", out _));
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task CreateCard_GivesTheAgentTheFilesTheCliUploaded()
    {
        // Arrange
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var agent = new TestAgent(Completed);
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent);
        using var http = new HttpClient();
        var client = new KuggServerClient(http, dashboard.Server.Url);
        var picture = new FileInfo(Path.Combine(_root, "shot.png"));
        byte[] content = [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3];
        await File.WriteAllBytesAsync(picture.FullName, content, TestContext.Current.CancellationToken);
        var page = new FileInfo(Path.Combine(_root, "page.html"));
        await File.WriteAllTextAsync(page.FullName, "<b>no</b>", TestContext.Current.CancellationToken);

        // Act
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => AttachCommand.UploadAsync(client, [picture, page], TestContext.Current.CancellationToken));
        var uploaded = Assert.Single(await AttachCommand.UploadAsync(client, [picture], TestContext.Current.CancellationToken));
        var arguments = new Dictionary<string, object?> { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Match the picture", ["attachments"] = new[] { uploaded.Id } };
        var turn = await CallAsync(dashboard.Client, "create_card", arguments);
        var sut = await EndedAsync(turn.GetProperty("card").GetString()!);
        var again = await dashboard.Client.CallToolAsync("create_card", arguments, cancellationToken: TestContext.Current.CancellationToken);
        using var shown = await http.GetAsync($"{dashboard.Server.Url}api/attachment?repo={Uri.EscapeDataString(BoardId)}&job={sut.Id}&file=shot.png", TestContext.Current.CancellationToken);

        // Assert
        var folder = CardStore.Runtime(Repo, Key).JobDirectory(sut.Id);
        Assert.Contains("page.html", refused.Message);
        Assert.Equal("done", sut.Stage);
        Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(folder, "attachments", "shot.png"), TestContext.Current.CancellationToken));
        Assert.Contains("/attachments/shot.png", agent.Prompt);
        Assert.True(again.IsError);
        Assert.Equal("image/png", shown.Content.Headers.ContentType?.MediaType);
        Assert.Equal(content, await shown.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CreateCard_ComesBackAtOnce_While_TheCardWorks()
    {
        // Arrange: the agent works until the test lets it finish.
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var hold = new TaskCompletionSource();
        var agent = new TestAgent(Completed) { Hold = hold.Task };
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent);

        // Act
        var turn = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Write a greeting" });
        var card = turn.GetProperty("card").GetString()!;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var held = await TurnAsync(dashboard, card, seconds: 1);
        watch.Stop();
        hold.SetResult();
        var end = await SettledAsync(dashboard, card);

        // Assert: the turn guides the session to wait_card, and an HTTP wait is held while the card works.
        Assert.Equal("working", turn.GetProperty("status").GetString());
        Assert.Contains($"wait_card(board: \"{BoardId}\", card: \"{card}\")", turn.GetProperty("next").GetString());
        Assert.Equal(dashboard.Server.Url, turn.GetProperty("url").GetString());
        Assert.Equal("working", held.GetProperty("status").GetString());
        Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(900), $"Came back after {watch.Elapsed.TotalMilliseconds:0} ms.");
        Assert.Equal(("done", "done"), (end.GetProperty("status").GetString(), end.GetProperty("stage").GetString()));
    }

    [Fact]
    public async Task WaitCardTool_StreamsMcpProgressNotificationsAndReturnsStepSummaryWithCursor()
    {
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var agent = new TestAgent(("# Greeting\n\n## Summary\n\nWrote the friendly greeting.\n", "completed")) { Hold = hold.Task };
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent);
        var created = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Write a greeting" });
        var card = created.GetProperty("card").GetString()!;
        var cancellation = TestContext.Current.CancellationToken;
        await agent.Started.WaitAsync(cancellation);

        // The MCP client dispatches messages concurrently and disposes a per-call
        // handler as soon as the result arrives. Keep listening through both assertions.
        var working = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var summary = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var subscription = dashboard.Client.RegisterNotificationHandler(NotificationMethods.ProgressNotification, (notification, _) =>
        {
            var token = notification.Params?["progressToken"]?.GetValue<string>();
            var line = notification.Params?["message"]?.GetValue<string>();
            if (token == "running" && line?.Contains("▸ Work", StringComparison.OrdinalIgnoreCase) == true) working.TrySetResult();
            if (token == "continuation" && line?.Contains("✓ code") == true) summary.TrySetResult(line);
            return ValueTask.CompletedTask;
        });

        JsonElement workingTurn;
        try
        {
            workingTurn = await CallAsync(dashboard.Client, "wait_card", new()
            {
                ["board"] = BoardId, ["card"] = card, ["seconds"] = 1, ["afterSteps"] = 0, ["afterEvents"] = 0
            }, "running");
            await working.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation);
            Assert.Equal("working", workingTurn.GetProperty("status").GetString());
            Assert.Equal(0, workingTurn.GetProperty("stepCount").GetInt32());
        }
        finally
        {
            hold.TrySetResult();
        }

        // Continue from the cursor. The response and the MCP notification must both carry the summary.
        var doneTurn = await CallAsync(dashboard.Client, "wait_card", new()
        {
            ["board"] = BoardId,
            ["card"] = card,
            ["seconds"] = 10,
            ["afterSteps"] = workingTurn.GetProperty("stepCount").GetInt32(),
            ["afterEvents"] = workingTurn.GetProperty("eventCount").GetInt32(),
            ["stopOnStep"] = false,
        }, "continuation");
        Assert.Equal("done", doneTurn.GetProperty("status").GetString());
        Assert.Equal(1, doneTurn.GetProperty("stepCount").GetInt32());
        const string expected = "completed: Wrote the friendly greeting.";
        var progressLines = doneTurn.GetProperty("progress").EnumerateArray().Select(e => e.GetString()!);
        Assert.Contains(progressLines, line => line.Contains("✓ code") && line.Contains(expected));
        Assert.Contains(expected, await summary.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation));
    }

    [Fact]
    public async Task WaitCardTool_ReturnsCompletedStepsWithoutAProgressToken()
    {
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        await using var dashboard = await McpDashboard.StartAsync(Repo, new TestAgent(Completed));
        var created = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Write a greeting" });
        var card = created.GetProperty("card").GetString()!;

        var turn = await CallAsync(dashboard.Client, "wait_card", new()
        {
            ["board"] = BoardId, ["card"] = card, ["seconds"] = 10, ["stopOnStep"] = false
        });

        Assert.Equal("done", turn.GetProperty("status").GetString());
        Assert.Equal(1, turn.GetProperty("stepCount").GetInt32());
        Assert.Contains(turn.GetProperty("progress").EnumerateArray(), line => line.GetString()!.Contains("✓ code"));
    }

    [Fact]
    public async Task CardWait_StreamsLiveStepProgressAndSummaryBeforeFinalTurn()
    {
        // Arrange: hold the agent so we can prove chunked progress arrives BEFORE the card ends.
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var hold = new TaskCompletionSource();
        var agent = new TestAgent(("# Greeting\n\n## Summary\n\nWrote the friendly greeting.\n", "completed")) { Hold = hold.Task };
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent);

        var turn = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Write a greeting" });
        var card = turn.GetProperty("card").GetString()!;
        await agent.Started.WaitAsync(TestContext.Current.CancellationToken);

        // Act: open streaming plain-text wait and read the first flushed line while the agent is still held.
        using var http = new HttpClient();
        using var response = await http.GetAsync(
            $"{dashboard.Server.Url}api/card/wait?board={Uri.EscapeDataString(BoardId)}&card={Uri.EscapeDataString(card)}&stream=1",
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);

        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
        var firstLine = await reader.ReadLineAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(firstLine);
        Assert.Contains("▸ Work", firstLine, StringComparison.OrdinalIgnoreCase);

        // Release the agent and read the rest of the stream through EOF.
        hold.SetResult();
        var remainder = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);

        // Assert: completed step summary + final CardTurn text both streamed cleanly, and unknown cards still return 404.
        Assert.Contains("✓ code", remainder);
        Assert.Contains("completed: Wrote the friendly greeting.", remainder);
        Assert.Contains($"Card {card} on {BoardId}: done (stage done).", remainder);

        using var missing = await http.GetAsync(
            $"{dashboard.Server.Url}api/card/wait?board={Uri.EscapeDataString(BoardId)}&card=999-missing&stream=1",
            TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task CreateCard_SaysThatTheCardAsked_When_ItAsksAtOnce()
    {
        // Arrange: the first agent asks straight away; the session that made the card may never be woken.
        await RepositoryAsync("  - outcome: PASS\n    when: The colour is chosen.\n    to: done\n");
        await using var dashboard = await McpDashboard.StartAsync(Repo, new TestAgent(Asks), firstLook: 20);

        // Act
        var turn = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Pick a colour" });

        // Assert
        Assert.Equal(("waiting", "Which colour should it be?"), (turn.GetProperty("status").GetString(), turn.GetProperty("question").GetString()!.Trim()));
    }

    [Fact]
    public async Task CreateCard_RejectsAnExecutablePathInsteadOfAToolIdentifier()
    {
        // Arrange
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        await using var dashboard = await McpDashboard.StartAsync(Repo);

        // Act
        var created = await dashboard.Client.CallToolAsync("create_card", new Dictionary<string, object?> { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Write a greeting", ["cli"] = "../cursor" }, cancellationToken: TestContext.Current.CancellationToken);

        // Assert: no card is left on the board.
        Assert.True(created.IsError);
        Assert.Contains("runner tool", Assert.IsType<TextContentBlock>(Assert.Single(created.Content)).Text);
        Assert.Empty(CardStore.Runtime(Repo, Key).Board.Read().Jobs);
    }

    [Fact]
    public async Task CreateCard_RefusesARepositoryTheWorkspaceDoesNotWorkIn()
    {
        // Arrange: the board's repository has a remote; a CLI in another repository names its own.
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var git = new GitCli(new ProcessRunner());
        Assert.True((await git.RunAsync(Repo, "config protocol.https.allow never", TestContext.Current.CancellationToken)).Succeeded);
        Assert.True((await git.RunAsync(Repo, "remote add origin https://github.com/org/greetings.git", TestContext.Current.CancellationToken)).Succeeded);
        await TestWorkspace.RedirectOriginAsync(Repo, "https://github.com/org/greetings.git");
        await using var dashboard = await McpDashboard.StartAsync(Repo, new TestAgent(Completed));
        var turn = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["request"] = "Write a greeting", ["repo"] = "git@github.com:org/greetings.git" });

        // Act
        var created = await dashboard.Client.CallToolAsync("create_card", new Dictionary<string, object?> { ["board"] = BoardId, ["request"] = "Another", ["repo"] = "https://github.com/org/other" }, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var sut = await EndedAsync(turn.GetProperty("card").GetString()!);
        Assert.Equal("github.com/org/greetings", sut.Repo);
        Assert.True(created.IsError);
        Assert.Contains("github.com/org/other is not one of", Assert.IsType<TextContentBlock>(Assert.Single(created.Content)).Text);
        Assert.Single(CardStore.Runtime(Repo, Key).Board.Read().Jobs);
    }

    [Fact]
    public async Task CreateCard_WorksInTheCallersRepository_When_TheWorkspaceHasSeveral()
    {
        // Arrange: the board belongs to a workspace that also works in a second repository.
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var shop = Path.Combine(_root, "shop");
        Directory.CreateDirectory(shop);
        var git = new GitCli(new ProcessRunner());
        foreach (var command in new[] { "init -q -b main", "config user.name Test", "config user.email test@example.com", "commit -q --allow-empty -m base", "config protocol.https.allow never", "remote add origin https://github.com/org/webshop.git" })
            Assert.True((await git.RunAsync(shop, command, TestContext.Current.CancellationToken)).Succeeded, command);
        var workspace = _workspace!;
        await TestWorkspace.RedirectOriginAsync(shop, "https://github.com/org/webshop.git");
        WorkspaceRepos.Add(workspace, shop);
        var hold = new TaskCompletionSource();
        var agent = new TestAgent(Completed) { Hold = hold.Task };
        {
            await using var dashboard = await McpDashboard.StartAsync(Repo, agent);

            // Act
            var turn = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = $"{workspace.Id}/{Key}", ["request"] = "Fix the basket", ["repo"] = "git@github.com:org/webshop.git" });
            await agent.Started.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

            // Assert: the agent works in a worktree of the caller's repository.
            var card = CardStore.Runtime(shop, Key).Board.Find(turn.GetProperty("card").GetString()!);
            Assert.Equal("github.com/org/webshop", card?.Repo);
            Assert.Equal("github.com/org/webshop", RepoAddress.Of(Assert.Single(agent.Ran).WorkingDirectory));
            hold.SetResult();
            Assert.Equal("done", (await EndedAsync(card!.Id, shop)).Stage);
        }
    }

    [Fact]
    public async Task Turn_NamesTheBoardTheCardIsOnNow_When_ARouteSendsTheCardToAnotherBoard()
    {
        // Arrange: the next board receives new cards in Spec, but a card a route sends there starts at its start step.
        await RepositoryAsync("  - outcome: completed\n    to: workspace/next\n");
        BoardInstaller.Create(Repo, "next");
        var next = BoardFolders.DirectoryFor(Repo, "next");
        File.WriteAllText(Path.Combine(next, "columns", "intake.yaml"), File.ReadAllText(Path.Combine(next, "columns", "intake.yaml")).Replace("triggers: [mcp, dashboard]\n", ""));
        File.AppendAllText(Path.Combine(next, "columns", "spec.yaml"), "triggers: [mcp, dashboard]\n");
        // The other board's first agent asks, so the card stands still there.
        var agent = new TestAgent(Completed, Asks);
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent);

        // Act
        var turn = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Write a greeting" });
        var card = turn.GetProperty("card").GetString()!;
        var moved = await SettledAsync(dashboard, card);

        // Assert: the CLI still names the board the card started on, and is told where it is now.
        Assert.Equal(($"{_workspace!.Id}/next", $"{card}~{Key}"), (moved.GetProperty("board").GetString(), moved.GetProperty("card").GetString()));
        var job = Assert.Single(CardStore.Runtime(Repo, Key).Board.Read().Jobs);
        Assert.Equal(("next", ColumnTrigger.Mcp), (job.Workflow!.CurrentWorkspace, job.Source));

        // The card returns home before the client polls again with the last cursor.
        var store = CardStore.Runtime(Repo, Key);
        store.Board.UpdateJob(job.Id, j => j.Progress.CurrentWorkspace = Key);
        var returned = await CallAsync(dashboard.Client, "wait_card", new()
        {
            ["board"] = moved.GetProperty("board").GetString(), ["card"] = moved.GetProperty("card").GetString(),
            ["seconds"] = 1,
        });
        Assert.Equal(BoardId, returned.GetProperty("board").GetString());
        Assert.Equal(job.Id, returned.GetProperty("card").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Card_AsksAndGoesOnWithTheAnswer_When_TheAgentAsks(bool answerOnDashboard)
    {
        // Arrange: the step chooses PASS or asks.
        await RepositoryAsync("  - outcome: PASS\n    when: The colour is chosen.\n    to: done\n");
        var agent = new TestAgent(Asks, Passes);
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent);
        var first = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Pick a colour" });
        var card = first.GetProperty("card").GetString()!;

        // Act: the wait says what the card asks; the answer comes from the page or from the CLI.
        var asked = await SettledAsync(dashboard, card);
        var visit = asked.GetProperty("visit").GetInt32();
        if (answerOnDashboard)
            await OnThePageAsync(dashboard, new { workspace = BoardId, job = card, visit, answer = "Blue." });
        else
        {
            var stale = await dashboard.Client.CallToolAsync("answer_card",
                new Dictionary<string, object?> { ["board"] = BoardId, ["card"] = card, ["answer"] = "Red.", ["visit"] = visit - 1 },
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(stale.IsError);
            await CallAsync(dashboard.Client, "answer_card", new() { ["board"] = BoardId, ["card"] = card, ["answer"] = "Blue.", ["visit"] = visit });
        }
        var sut = await EndedAsync(card);

        // Assert: a new agent run went on with the answer, and no call was needed for it.
        Assert.Equal(("waiting", "Which colour should it be?"), (asked.GetProperty("status").GetString(), asked.GetProperty("question").GetString()!.Trim()));
        Assert.Contains("answer_card", asked.GetProperty("next").GetString());
        Assert.Equal("done", sut.Stage);
        Assert.Equal(2, agent.Ran.Count);
    }

    [Theory]
    [InlineData("released")]
    [InlineData("new-visit")]
    [InlineData("disconnected")]
    public async Task AnswerWaitsForTheQuestionLeaseAndChecksTheVisitAgain(string handoff)
    {
        await RepositoryAsync("  - outcome: PASS\n    when: The colour is chosen.\n    to: done\n");
        var token = TestContext.Current.CancellationToken;
        var agent = new TestAgent(Asks, Passes);
        var id = await Cards.CreateAsync(new(Repo, Key, "Pick a colour") { Tool = "claude", Source = ColumnTrigger.Mcp }, token);
        await Cards.ExecuteAsync(new(Repo, Key, id) { Agents = agent }, TextWriter.Null, Assert.Fail, token);
        var store = CardStore.Runtime(Repo, Key);
        var visit = Stored(id).Progress.Visit;
        Assert.Equal(Stage.NeedsHuman, Stored(id).Stage);
        using var client = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<int> answer;
        using (CardStore.RunnerLease(store.JobDirectory(id)))
        {
            // The question has been published, but the navigator has not yet left RunWorkflowAsync.
            store.Board.UpdateJob(id, job => job.Owner = JobOwner.Current());
            answer = Cards.ExecuteAsync(new(Repo, Key, id) { Agents = agent, Guard = new(visit, null), Answer = "Blue.", AdmissionToken = client.Token },
                TextWriter.Null, Assert.Fail, token);
            Assert.False(answer.IsCompleted);
            if (handoff == "disconnected") await client.CancelAsync();
            store.Board.UpdateJob(id, job =>
            {
                job.StopRuns();
                if (handoff == "new-visit") job.Progress.Visit++;
            });
        }
        if (handoff == "released")
        {
            Assert.Equal(0, await answer);
            Assert.Equal("done", Stored(id).Stage);
            return;
        }
        if (handoff == "disconnected") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer);
        else await Assert.ThrowsAsync<InvalidOperationException>(() => answer);
        Assert.Equal(Stage.NeedsHuman, Stored(id).Stage);
        Assert.Single(agent.Ran);
        Assert.Empty(Directory.GetFiles(store.JobDirectory(id), "response-*.md"));
    }

    [Fact]
    public async Task Wait_AnswersWithTheQuestion_Once_TheCardAsks()
    {
        // Arrange: the agent works until the test lets it ask.
        await RepositoryAsync("  - outcome: PASS\n    when: The colour is chosen.\n    to: done\n");
        var hold = new TaskCompletionSource();
        var agent = new TestAgent(Asks) { Hold = hold.Task };
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent);
        var first = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Pick a colour" });
        var card = first.GetProperty("card").GetString()!;
        using var http = new HttpClient();

        // Act: the request a session's background command makes, with no limit.
        var waiting = http.GetStringAsync($"{dashboard.Server.Url}api/card/wait?board={Uri.EscapeDataString(BoardId)}&card={card}", TestContext.Current.CancellationToken);
        await agent.Started.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        await Task.Delay(700, TestContext.Current.CancellationToken);
        var answeredWhileWorking = waiting.IsCompleted;
        hold.SetResult();
        var sut = await waiting.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        // Assert
        Assert.False(answeredWhileWorking);
        Assert.StartsWith($"Card {card} on {BoardId}: waiting (stage needs-human).", sut);
        Assert.Contains("Which colour should it be?", sut);
        Assert.Contains($"Visit: {Stored(card).Progress.Visit}", sut);
        Assert.Contains("answer_card", sut);
    }

    [Fact]
    public async Task ResumeCard_RunsTheCardAgain_When_TheOwnerStoppedItOnThePage()
    {
        // Arrange: the card works when the owner stops the run on the page.
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var hold = new TaskCompletionSource();
        var agent = new TestAgent(Completed) { Hold = hold.Task };
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent);
        var first = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Write a greeting" });
        var card = first.GetProperty("card").GetString()!;
        await agent.Started.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        await OnThePageAsync(dashboard, new { workspace = BoardId, job = card, visit = Stored(card).Progress.Visit, answer = "", stop = true });
        var stopped = await SettledAsync(dashboard, card);
        var owner = Stored(card).Owner;

        // Act
        hold.SetResult();
        await CallAsync(dashboard.Client, "resume_card", new() { ["board"] = BoardId, ["card"] = card });
        var sut = await EndedAsync(card);

        // Assert: the card stayed stopped until it was asked for.
        Assert.Equal("stopped", stopped.GetProperty("status").GetString());
        Assert.Contains("resume_card", stopped.GetProperty("next").GetString());
        Assert.Null(owner);
        Assert.Equal(("done", false), (sut.Stage, sut.StoppedByOwner));
    }

    [Theory, Trait("Storage", "Regression")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CancelAfterStopWaitsForTheLeaseAndRechecksTheOriginalDecision(bool changed, bool disconnected)
    {
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var token = TestContext.Current.CancellationToken;
        var id = await Cards.CreateAsync(new(Repo, Key, "Write a greeting") { Tool = "claude", Source = ColumnTrigger.Mcp }, token);
        var store = CardStore.Runtime(Repo, Key);
        var runs = new CardRuns(token, TextWriter.Null, _ => { }, _ => { });
        var cards = new McpCards(new BoardIndex(Repo, () => []), runs, "http://localhost/", new(null, new RunnerQueue()));
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<CardTurn> cancel;
        using (CardStore.RunnerLease(store.JobDirectory(id)))
        {
            // get_card can already report live=false while the previous run still owns runner.lock.
            store.Board.UpdateJob(id, job =>
            {
                job.Log($"{Card.StoppedByOwnerText} in {job.Stage}");
                job.StopRuns();
            });
            cancel = cards.StopAsync(BoardId, id, true, request.Token);
            Assert.False(cancel.IsCompleted);
            Assert.Null(Stored(id).Ended);
            if (disconnected)
            {
                await request.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancel);
                Assert.Null(Stored(id).Ended);
                return;
            }
            if (changed) store.Board.UpdateJob(id, job => job.Progress.Visit++);
        }
        if (changed)
        {
            await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() => cancel);
            Assert.Null(Stored(id).Ended);
            return;
        }
        Assert.Equal(Stage.Rejected, (await cancel.WaitAsync(TimeSpan.FromSeconds(10), token)).Stage);
        Assert.Equal("cancelled", Stored(id).Decision);
    }

    [Theory, Trait("Storage", "Regression")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ResumeWaitsForTheClosingNavigatorToReleaseTheCard(bool stoppedByOwner, bool takeOver)
    {
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var token = TestContext.Current.CancellationToken;
        var id = await Cards.CreateAsync(new(Repo, Key, "Write a greeting") { Tool = "claude", Source = ColumnTrigger.Mcp }, token);
        var board = CardStore.Runtime(Repo, Key).Board;
        board.UpdateJob(id, job =>
        {
            if (stoppedByOwner) job.RecordOwnerStop("");
            else
            {
                job.FailedAt = job.Stage;
                job.Stage = Stage.Failed;
            }
            job.Owner = JobOwner.Current();
        });
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var runs = new CardRuns(lifetime.Token, TextWriter.Null, _ => { }, _ => { });
        var cards = new McpCards(new BoardIndex(Repo, () => []), runs, "http://localhost/", new(null, new RunnerQueue())) { FirstLook = 0 };
        try
        {
            var resume = takeOver
                ? cards.TakeOverAsync(BoardId, id, new(new("claude", null, null, false)), token)
                : cards.ResumeAsync(BoardId, id, token);
            if (resume.IsFaulted) await resume;
            Assert.False(resume.IsCompleted);
            board.UpdateJob(id, job => job.StopRuns());
            await resume.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.Equal("work", Stored(id).Stage);
            Assert.NotNull(Stored(id).Owner);
            Assert.False(Stored(id).StoppedByOwner);
            if (takeOver) Assert.Contains(Stored(id).Interactions, i => i.Action == "takeover");
        }
        finally
        {
            await lifetime.CancelAsync();
            await runs.WhenAll();
        }
    }

    [Fact]
    public async Task ResumeCard_RunsAFailedCardFromTheStepThatFailed()
    {
        // Arrange: a card that failed in its step.
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var card = await Cards.CreateAsync(new(Repo, Key, "Write a greeting") { Tool = "claude", Source = ColumnTrigger.Mcp }, TestContext.Current.CancellationToken);
        CardStore.Runtime(Repo, Key).Board.UpdateJob(card, job =>
        {
            job.FailedAt = job.Stage;
            job.Stage = Stage.Failed;
            job.Note = "Tool checks failed (exit 1).";
        });
        await using var dashboard = await McpDashboard.StartAsync(Repo, new TestAgent(Completed));

        // Act
        var failed = await TurnAsync(dashboard, card);
        var stage = Stored(card).Stage;
        await CallAsync(dashboard.Client, "resume_card", new() { ["board"] = BoardId, ["card"] = card });
        var sut = await EndedAsync(card);

        // Assert
        Assert.Equal(("failed", "Tool checks failed (exit 1)."), (failed.GetProperty("status").GetString(), failed.GetProperty("note").GetString()));
        Assert.Contains("resume_card", failed.GetProperty("next").GetString());
        Assert.Equal(Stage.Failed, stage);
        Assert.Equal("done", sut.Stage);
    }

    [Fact]
    public async Task HostedRunnerKeepsCardBusyUntilAgentHasExited()
    {
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var exiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var agent = new TestAgent(Completed)
        {
            Hold = release.Task,
            OnStopping = () => { exiting.SetResult(); return release.Task; }
        };
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent);
        var created = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Hold" });
        var id = created.GetProperty("card").GetString()!;
        var timeout = TimeSpan.FromSeconds(20);
        var token = TestContext.Current.CancellationToken;
        await agent.Started.WaitAsync(timeout, token);
        try
        {
            await CallAsync(dashboard.Client, "stop_card", new() { ["board"] = BoardId, ["card"] = id });
            await exiting.Task.WaitAsync(timeout, token);
            var detail = await CallAsync(dashboard.Client, "get_card", new() { ["board"] = BoardId, ["card"] = id });
            Assert.True(detail.GetProperty("live").GetBoolean());
            Assert.False(detail.GetProperty("canTakeOver").GetBoolean());
        }
        finally { release.TrySetResult(); }
        await SettledAsync(dashboard, id);
        Assert.True(Stored(id).StoppedByOwner);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("fourth-tool")]
    public async Task AnUnspecifiedOrExplicitToolIsSelectedByTheEligibleRunner(string? tool)
    {
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        await using var dashboard = await McpDashboard.StartAsync(Repo, runnerLease: TimeSpan.FromMinutes(1));
        var token = TestContext.Current.CancellationToken;
        var created = await CallAsync(dashboard.Client, "create_card", new()
        {
            ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Use available tool", ["startedBy"] = "Test", ["cli"] = tool
        });
        var id = created.GetProperty("card").GetString()!;
        var poll = new RunnerCall(Clis: ["fourth-tool"], Owners: ["Test"], Repositories: [Repo], CanPublish: true) { ChecksIgnoreFiles = true };
        if (tool != null)
            Assert.Null(await dashboard.Server.Queue.TakeAsync(poll with { Clis = ["other"] }, TimeSpan.Zero, token));
        var grant = await dashboard.Server.Queue.TakeAsync(poll, TimeSpan.FromSeconds(2), token);
        Assert.NotNull(grant);
        Assert.Equal((id, "fourth-tool"), (grant.Card, grant.Cli));
        Assert.Equal(grant.Cli, Stored(id).Tool);
    }

    [Fact]
    public async Task TransferWhileChoosingARepositoryIsAcknowledgedWithoutStartingAnAgent()
    {
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var agent = new TestAgent(Completed);
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent);
        var created = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["request"] = "Choose later" });
        var id = created.GetProperty("card").GetString()!;
        Assert.NotNull(Stored(id).AwaitingRepositoryAt);
        await CallAsync(dashboard.Client, "take_over_card", new() { ["board"] = BoardId, ["card"] = id, ["startedBy"] = "Bo" });
        Assert.Equal("Bo", Stored(id).StartedBy);
        Assert.NotNull(Stored(id).AwaitingRepositoryAt);
        Assert.Empty(agent.Ran);
    }

    [Fact]
    public async Task ACardStartedByAPersonOutsideGitContinuesWithoutARepository()
    {
        // Arrange
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        await using var dashboard = await McpDashboard.StartAsync(Repo, new TestAgent(Completed));
        var created = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["request"] = "Files only", ["startedBy"] = "Test" });
        var id = created.GetProperty("card").GetString()!;
        Assert.NotNull(Stored(id).AwaitingRepositoryAt);

        // Act
        await CallAsync(dashboard.Client, "answer_card", new()
            { ["board"] = BoardId, ["card"] = id, ["answer"] = CardRepository.WithoutRepository, ["visit"] = Stored(id).Progress.Visit });

        // Assert
        var card = await EndedAsync(id);
        Assert.Equal(("done", ""), (card.Stage, card.Branch));
        Assert.EndsWith(Path.Combine(id, "workspace"), card.Worktree);
    }

    [Fact, Trait("Storage", "Regression")]
    public async Task RefusedTakeoverCannotChangeTheWinnerOrLeaveAnInteraction()
    {
        var token = TestContext.Current.CancellationToken;
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var id = await Cards.CreateAsync(new(Repo, Key, "Race")
            { AwaitingTakeover = true, Source = ColumnTrigger.Mcp, Tool = "codex" }, token);
        await using var dashboard = await McpDashboard.StartAsync(Repo, new TestAgent(Completed));
        var before = Stored(id);
        // The winning navigator holds the lease but hasn't recorded its owner yet.
        using (CardStore.RunnerLease(CardStore.Runtime(Repo, Key).JobDirectory(id)))
        {
            var refused = await dashboard.Client.CallToolAsync("take_over_card",
                new Dictionary<string, object?> { ["board"] = BoardId, ["card"] = id, ["startedBy"] = "Bob", ["cli"] = "copilot" },
                cancellationToken: token);
            Assert.True(refused.IsError);
        }
        var after = Stored(id);
        Assert.Equal((before.StartedBy, before.Tool, true), (after.StartedBy, after.Tool, after.AwaitingTakeover));
        Assert.Equal(before.Interactions, after.Interactions);
        await CallAsync(dashboard.Client, "take_over_card", new() { ["board"] = BoardId, ["card"] = id, ["startedBy"] = "Test" });
        Assert.Equal("Test", (await EndedAsync(id)).StartedBy);
    }

    [Fact]
    public async Task TakeoverAcceptsTheFirstRemoteOfTheSameCheckout()
    {
        var token = TestContext.Current.CancellationToken;
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var id = await Cards.CreateAsync(new(Repo, Key, "Write a greeting")
            { AwaitingTakeover = true, Source = ColumnTrigger.Mcp }, token);
        Assert.Equal(Repo, Stored(id).Repo);
        var git = new GitCli(new ProcessRunner());
        var remote = Path.Combine(_root, "origin.git");
        Assert.True((await git.RunAsync(Repo, $"clone --bare . \"{remote}\"", token)).Succeeded);
        Assert.True((await git.RunAsync(Repo, $"remote add origin \"{remote}\"", token)).Succeeded);
        await using var dashboard = await McpDashboard.StartAsync(Repo, new TestAgent(Completed));
        await CallAsync(dashboard.Client, "take_over_card", new()
        {
            ["board"] = BoardId, ["card"] = id, ["repo"] = Repo, ["cli"] = "claude",
        });
        var card = await EndedAsync(id);
        Assert.Equal("done", card.Stage);
        Assert.Equal(RepoAddress.Of(Repo), card.Repo);
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task TakeOverCard_AppliesInstructionsAndDiscardsUnfinishedWork()
    {
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        var hold = new TaskCompletionSource();
        var agent = new TestAgent(Completed) { Hold = hold.Task, Tool = "claude" };
        await using var dashboard = await McpDashboard.StartAsync(Repo, agent);
        var created = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Write a greeting" });
        var card = created.GetProperty("card").GetString()!;
        await agent.Started.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        var worktree = agent.Ran[0].WorkingDirectory;
        var stray = Path.Combine(worktree, "stray.txt");
        await File.WriteAllTextAsync(stray, "dirty", TestContext.Current.CancellationToken);
        await OnThePageAsync(dashboard, new { workspace = BoardId, job = card, visit = Stored(card).Progress.Visit, answer = "", stop = true });
        await SettledAsync(dashboard, card);
        CardStore.Runtime(Repo, Key).Board.UpdateJob(card, j =>
        {
            Assert.True(j.StoppedByOwner);
            j.Log("Cleanup completed");
            Assert.True(j.StoppedByOwner);
            j.Tool = "copilot";
            j.FailedAt = j.Stage;
            j.Stage = Stage.Failed;
            j.Note = "Unfinished work in worktree.";
        });

        hold.SetResult();
        await CallAsync(dashboard.Client, "take_over_card", new()
        {
            ["board"] = BoardId,
            ["card"] = card,
            ["tool"] = "claude",
            ["instructions"] = "Start clean after takeover.",
            ["discardUnfinishedWork"] = true,
        });
        var sut = await EndedAsync(card);

        Assert.Equal("done", sut.Stage);
        Assert.False(File.Exists(stray));
        Assert.False(sut.DiscardUnfinishedWork);
        Assert.Null(sut.SourceCli); // The caller omitted the CLI. A takeover cannot supply it retroactively.
        var instructionFiles = Directory.GetFiles(CardStore.Runtime(Repo, Key).JobDirectory(card), "instructions-*.md");
        Assert.Contains(instructionFiles, f => File.ReadAllText(f).Contains("Start clean after takeover."));
    }

    [Fact]
    public async Task ResumeCard_IsRefused_When_TheCardWaitsForAnAnswer()
    {
        // Arrange
        await RepositoryAsync("  - outcome: PASS\n    when: The colour is chosen.\n    to: done\n");
        await using var dashboard = await McpDashboard.StartAsync(Repo, new TestAgent(Asks));
        var first = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = BoardId, ["repo"] = Repo, ["request"] = "Pick a colour" });
        var card = first.GetProperty("card").GetString()!;
        await SettledAsync(dashboard, card);

        // Act
        var resumed = await dashboard.Client.CallToolAsync("resume_card", new Dictionary<string, object?> { ["board"] = BoardId, ["card"] = card }, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.True(resumed.IsError);
        Assert.Contains("answer_card", Assert.IsType<TextContentBlock>(Assert.Single(resumed.Content)).Text);
    }

    [Theory]
    [InlineData("127.0.0.1", System.Net.HttpStatusCode.OK)]
    [InlineData("evil.example", System.Net.HttpStatusCode.BadRequest)]
    public async Task Server_AnswersToItsLoopbackAddress_And_ToNoOtherName(string host, System.Net.HttpStatusCode expected)
    {
        // Arrange
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        await using var dashboard = await McpDashboard.StartAsync(Repo);
        var port = new Uri(dashboard.Server.Url).Port;
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/api/instance");
        request.Headers.Host = $"{host}:{port}";

        // Act
        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Wait_IsNotFound_When_TheCardDoesNotExist()
    {
        // Arrange
        await RepositoryAsync("  - outcome: completed\n    to: done\n");
        await using var dashboard = await McpDashboard.StartAsync(Repo);
        using var http = new HttpClient();

        // Act
        using var response = await http.GetAsync($"{dashboard.Server.Url}api/card/wait?board={Uri.EscapeDataString(BoardId)}&card=999-nothing", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("No card '999-nothing'", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}
