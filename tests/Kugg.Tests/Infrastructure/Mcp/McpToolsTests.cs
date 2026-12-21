using System.Text.Json;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Features.WorkspaceFolders;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Memory;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Kugg.Tests.Features.CardExecution;
using Kugg.Features.Boards.Definitions;

namespace Kugg.Tests.Infrastructure.Mcp;

/// <summary>MCP tools for workspaces, runner diagnostics, card files/diffs, stopping/cancelling cards
/// and board insights — tested against custom non-template boards over HTTP.</summary>
public sealed class McpToolsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mcp-tools-").FullName;
    private string Repo => Path.Combine(_root, "repo");
    private string ExtraRepo => Path.Combine(_root, "extra");

    public void Dispose()
    {
        foreach (var key in new[] { "custom", "second" })
        {
            var state = CardStore.Runtime(Repo, key);
            if (!Directory.Exists(state.StateDirectory)) continue;
            foreach (var job in state.Board.Read().Jobs)
                if (job.Worktree is { } worktree) TestWorkspace.DeleteDirectory(worktree);
            TestWorkspace.DeleteDirectory(state.StateDirectory);
        }
        TestWorkspace.DeleteCheckout(_root);
    }

    [Fact]
    public async Task DecideValidatesTheCurrentModelsChoiceWithoutChangingTheBoard()
    {
        await SetupCustomBoardAsync();
        await using var dashboard = await McpDashboard.StartAsync(Repo, ownRunner: false);
        var sut = dashboard.Client;
        var args = new Dictionary<string, object?>
        {
            ["question"] = "Which bin?", ["input"] = "Glass bottle", ["choice"] = "glass",
            ["choices"] = new[] { new { id = "glass", description = "Glass" }, new { id = "paper", description = "Paper" } }
        };

        var result = await CallAsync(sut, "kugg_decide", args);
        Assert.Equal("glass", result.GetProperty("choice").GetString());
        Assert.False(result.GetProperty("needsClarification").GetBoolean());
        args.Remove("choice");
        Assert.True((await CallAsync(sut, "kugg_decide", args)).GetProperty("needsClarification").GetBoolean());
        args["choice"] = "metal";
        Assert.True((await sut.CallToolAsync("kugg_decide", args, cancellationToken: TestContext.Current.CancellationToken)).IsError);
        Assert.Empty(CardStore.Runtime(Repo, "custom").Board.Read().Jobs);
    }

    [Fact]
    public async Task HandbookListsEveryRegisteredTool()
    {
        await SetupCustomBoardAsync();
        await using var dashboard = await McpDashboard.StartAsync(Repo, ownRunner: false);
        var tools = await dashboard.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(Assert.Single(tools, tool => tool.Name == "kugg_decide").ProtocolTool.Annotations?.ReadOnlyHint);
        foreach (var name in new[] { "stop_card", "resume_card", "take_over_card", "save_memory", "detach_repository" })
            Assert.True(Assert.Single(tools, tool => tool.Name == name).ProtocolTool.Annotations?.DestructiveHint);
        Assert.False(Assert.Single(tools, tool => tool.Name == "create_card").ProtocolTool.Annotations?.DestructiveHint);
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Kugg.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var documented = File.ReadLines(Path.Combine(root.FullName, "docs/mcp.md"))
            .Where(line => line.StartsWith("| `", StringComparison.Ordinal))
            .Select(line => line.Split('`')[1]).Order().ToList();
        Assert.Equal(tools.Select(tool => tool.Name).Order(), documented);
    }

    private WorkspaceInfo? _workspace;

    private async Task InitGitAsync(string path, string? remote = null)
    {
        Directory.CreateDirectory(path);
        var git = new GitCli(new ProcessRunner());
        foreach (var cmd in new[] { "init -q -b main", "config user.name Test", "config user.email test@example.com", "commit -q --allow-empty -m base" })
            Assert.True((await git.RunAsync(path, cmd, TestContext.Current.CancellationToken)).Succeeded, cmd);
        if (remote != null)
        {
            Assert.True((await git.RunAsync(path, $"remote add origin {remote}", TestContext.Current.CancellationToken)).Succeeded);
            await TestWorkspace.RedirectOriginAsync(path, remote);
        }
    }

    private async Task<string> SetupCustomBoardAsync(string key = "custom", string routes = "  - outcome: OK\n    when: Analysis is done.\n    to: done\n")
    {
        await InitGitAsync(Repo, "https://example.org/team/main-app.git");
        _workspace = TestWorkspace.Join(Repo);
        var folder = TestWorkspace.CreateEmptyBoard(Repo, _workspace, key);
        File.WriteAllText(Path.Combine(folder, "board.yaml"),
            $"id: {key}\nname: Custom\nstart: analyze\ncolumns:\n  - name: Analyze\n    steps: [./steps/analyze.yaml]\n    triggers: [mcp, dashboard]\n  - name: Done\n    states: [done, failed, stopped, rejected]\n");
        File.WriteAllText(Path.Combine(folder, "steps", "analyze.yaml"),
            "id: analyze\nname: Analyze\nexecution: parallel\nagents:\n  - id: analyst\n    instructions: ./instructions/analyze.md\nroutes:\n" + routes);
        Directory.CreateDirectory(Path.Combine(folder, "instructions"));
        File.WriteAllText(Path.Combine(folder, "instructions", "analyze.md"), "Analyze the request.\n");
        return $"{_workspace.Id}/{key}";
    }

    private static async Task<JsonElement> CallAsync(McpClient client, string tool, Dictionary<string, object?>? args = null)
    {
        var result = await client.CallToolAsync(tool, args ?? [], cancellationToken: TestContext.Current.CancellationToken);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.True(result.IsError != true, text);
        return JsonDocument.Parse(text).RootElement;
    }

    [Fact]
    public async Task DetachRejectsAmbiguousRepositoryNamesWithoutRemovingEitherLink()
    {
        await SetupCustomBoardAsync();
        WorkspaceRepos.AttachRunner(_workspace!, "example.org/other/main-app");
        await using var dashboard = await McpDashboard.StartAsync(Repo);
        var denied = await dashboard.Client.CallToolAsync("detach_repository",
            new Dictionary<string, object?> { ["workspace"] = _workspace!.Id, ["repository"] = "main-app" },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(denied.IsError);
        Assert.Equal(2, WorkspaceRepos.Of(_workspace).Count);
        await CallAsync(dashboard.Client, "detach_repository", new() { ["workspace"] = _workspace.Id, ["repository"] = "example.org/other/main-app" });
        Assert.Equal("example.org/team/main-app", Assert.Single(WorkspaceRepos.Of(_workspace)).Identity);
    }

    [Fact]
    public async Task WorkspaceTools_ListAttachAndDetachRepositories()
    {
        await SetupCustomBoardAsync();
        await InitGitAsync(ExtraRepo, "https://example.org/team/extra-service.git");
        var nested = Path.Combine(ExtraRepo, "src");
        Directory.CreateDirectory(nested);

        await using var dashboard = await McpDashboard.StartAsync(Repo);

        var workspaces = await CallAsync(dashboard.Client, "list_workspaces");
        var ws = Assert.Single(workspaces.EnumerateArray());
        Assert.Equal(_workspace!.Id, ws.GetProperty("id").GetString());
        Assert.Contains("custom", ws.GetProperty("boards").EnumerateArray().Select(b => b.GetString()));
        Assert.Single(ws.GetProperty("repositories").EnumerateArray());

        var refused = await dashboard.Client.CallToolAsync("attach_repository",
            new Dictionary<string, object?> { ["workspace"] = _workspace.Id, ["path"] = nested },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(refused.IsError);
        Assert.Null(WorkspaceRepos.WorkspaceOf(ExtraRepo));

        // Attach from a nested subfolder: resolves to the repository root.
        var attached = await CallAsync(dashboard.Client, "attach_repository", new() { ["workspace"] = _workspace.Id, ["path"] = nested, ["confirmed"] = true });
        Assert.Equal("example.org/team/extra-service", attached.GetProperty("identity").GetString());

        var afterAttach = Assert.Single((await CallAsync(dashboard.Client, "list_workspaces")).EnumerateArray());
        Assert.Equal(2, afterAttach.GetProperty("repositories").GetArrayLength());

        // Detach by remote identity.
        var detached = await CallAsync(dashboard.Client, "detach_repository", new() { ["workspace"] = _workspace.Id, ["repository"] = "example.org/team/extra-service" });
        Assert.Equal("example.org/team/extra-service", detached.GetProperty("identity").GetString());

        var afterDetach = Assert.Single((await CallAsync(dashboard.Client, "list_workspaces")).EnumerateArray());
        Assert.Single(afterDetach.GetProperty("repositories").EnumerateArray());

        // Missing folder returns an MCP error.
        var missing = await dashboard.Client.CallToolAsync("attach_repository",
            new Dictionary<string, object?> { ["workspace"] = _workspace.Id, ["confirmed"] = true, ["path"] = Path.Combine(_root, "does-not-exist") },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(missing.IsError);
    }

    [Fact]
    public async Task WorkspaceChoiceDoesNotMoveAnExistingCheckout()
    {
        await SetupCustomBoardAsync();
        await InitGitAsync(ExtraRepo);
        var other = TestWorkspace.Join(ExtraRepo);
        var tools = new WorkspaceTools(new BoardIndex(Repo, () => [], () => [_workspace!, other]), new RunnerQueue());
        Assert.Equal(2, tools.ListWorkspaces().Count);
        await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() =>
            tools.AttachRepository(_workspace!.Id, confirmed: true, path: ExtraRepo, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(other.Id, WorkspaceRepos.WorkspaceOf(ExtraRepo)?.Id);
        Assert.Single(WorkspaceRepos.Of(_workspace!));
        var scoped = new WorkspaceTools(new BoardIndex(Repo, () => [], () => [_workspace!, other])
        {
            Visibility = () => new HashSet<string> { other.Id },
        }, new RunnerQueue());
        Assert.Equal(other.Id, Assert.Single(scoped.ListWorkspaces()).Id);
        await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() =>
            scoped.AttachRepository(other.Id, confirmed: true, path: Repo, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("example.org/team/project")]
    [InlineData(@"C:\Code\MyProject")]
    [InlineData("/Users/test/Code/MyProject")]
    public async Task RunnerAvailabilityDoesNotGrantWorkspaceMembership(string identity)
    {
        var board = await SetupCustomBoardAsync();
        await using var dashboard = await McpDashboard.StartAsync(Repo, ownRunner: false);
        var token = TestContext.Current.CancellationToken;
        using var http = new HttpClient();
        using var response = await http.PostAsync(dashboard.Server.Url + "api/runner/take",
            new StringContent(JsonSerializer.Serialize(new
            {
                home = "worker", clis = new[] { "codex" }, repositories = new[] { identity },
                protocolVersion = RunnerLimits.ProtocolVersion, waitSeconds = 0,
            }), System.Text.Encoding.UTF8, "application/json"), token);
        response.EnsureSuccessStatusCode();
        var args = new Dictionary<string, object?> { ["board"] = board, ["repo"] = identity, ["request"] = "Analyze" };
        var refused = await dashboard.Client.CallToolAsync("create_card", args, cancellationToken: token);
        Assert.True(refused.IsError);
        Assert.Empty(CardStore.Runtime(Repo, "custom").Board.Read().Jobs);

        var link = new Dictionary<string, object?> { ["workspace"] = _workspace!.Id, ["runnerRepository"] = identity, ["confirmed"] = false };
        Assert.True((await dashboard.Client.CallToolAsync("attach_repository", link, cancellationToken: token)).IsError);
        link["confirmed"] = true;
        link["runnerRepository"] = "example.org/team/unknown";
        Assert.True((await dashboard.Client.CallToolAsync("attach_repository", link, cancellationToken: token)).IsError);
        link["runnerRepository"] = identity;
        await CallAsync(dashboard.Client, "attach_repository", link);
        await CallAsync(dashboard.Client, "attach_repository", link);
        var workspace = Assert.Single((await CallAsync(dashboard.Client, "list_workspaces")).EnumerateArray());
        var entry = Assert.Single(workspace.GetProperty("repositories").EnumerateArray(), r => r.GetProperty("identity").GetString() == identity);
        Assert.False(entry.GetProperty("present").GetBoolean());
        Assert.Null(WorkspaceRepos.CheckoutOf(_workspace, identity));
        await CallAsync(dashboard.Client, "create_card", args);
        Assert.Equal(identity, Assert.Single(CardStore.Runtime(Repo, "custom").Board.Read().Jobs).Repo);
        await CallAsync(dashboard.Client, "detach_repository", new() { ["workspace"] = _workspace.Id, ["repository"] = identity });
        Assert.True((await dashboard.Client.CallToolAsync("create_card", args, cancellationToken: token)).IsError);
        Assert.Single(WorkspaceRepos.Of(_workspace));
    }

    [Fact]
    public async Task RunnerStatus_ReportsOnlineRunnersAndUnmatchedQueuedSteps()
    {
        var boardId = await SetupCustomBoardAsync();
        await using var dashboard = await McpDashboard.StartAsync(Repo, ownRunner: false);

        // Start a card targeting an attached repo no runner holds.
        WorkspaceRepos.AttachRunner(_workspace!, "example.org/team/missing-repo");
        await CallAsync(dashboard.Client, "create_card", new()
        {
            ["board"] = boardId,
            ["request"] = "Check runner mismatch",
            ["cli"] = "copilot",
            ["repo"] = "https://example.org/team/missing-repo.git",
            ["startedBy"] = "Test",
        });

        // Poll /api/runner/take in the background with a runner that only has a different repo.
        using var pollStop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var http = new HttpClient();
        var pollTask = http.PostAsync(dashboard.Server.Url + "api/runner/take",
            new StringContent(JsonSerializer.Serialize(new
            {
                home = "test-runner-home",
                clis = new[] { "copilot" },
                owners = new[] { "Test" },
                repositories = new[] { "example.org/team/other-repo" },
                canPublish = true,
                protocolVersion = RunnerLimits.ProtocolVersion, waitSeconds = 5,
            }), System.Text.Encoding.UTF8, "application/json"),
            pollStop.Token);

        JsonElement status = default;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!deadline.IsCancellationRequested)
        {
            status = await CallAsync(dashboard.Client, "runner_status");
            if (status.GetProperty("runners").GetArrayLength() > 0 && status.GetProperty("queuedSteps").GetArrayLength() > 0)
                break;
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.True(status.GetProperty("externalRunnersOnly").GetBoolean());
        var runner = Assert.Single(status.GetProperty("runners").EnumerateArray());
        Assert.Equal("test-runner-home", runner.GetProperty("runner").GetString());
        Assert.True(runner.GetProperty("online").GetBoolean());
        Assert.Contains("example.org/team/other-repo", runner.GetProperty("repositories").EnumerateArray().Select(r => r.GetString()));

        var queued = Assert.Single(status.GetProperty("queuedSteps").EnumerateArray());
        Assert.Equal("analyze", queued.GetProperty("step").GetString());
        Assert.False(queued.GetProperty("leased").GetBoolean());
        Assert.Equal(0, queued.GetProperty("matchingOnlineRunners").GetInt32());
        Assert.Contains("example.org/team/missing-repo", queued.GetProperty("waitingFor").GetString()!);

        await pollStop.CancelAsync();
        try { await pollTask; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task ReadCardFileAndDiff_ReadsConfinedFilesAndSavedChanges()
    {
        var boardId = await SetupCustomBoardAsync();
        var runtime = CardStore.Runtime(Repo, "custom");
        runtime.Board.Update(b => b.Jobs.Add(new Card
        {
            Id = "001-check-files",
            Title = "Check files",
            Branch = "workspace/custom/001-check-files",
            Base = "main",
            Repo = "example.org/team/main-app",
            Stage = "analyze",
            Workflow = new() { Workspace = "custom" },
        }));
        var dir = runtime.JobDirectory("001-check-files");
        Directory.CreateDirectory(Path.Combine(dir, "visit-1"));
        File.WriteAllText(Path.Combine(dir, "feature.md"), "# Feature request\nDetails here.\n");
        File.WriteAllText(Path.Combine(dir, "visit-1", "analyze.md"), "## Findings\nAll good.\n");
        File.WriteAllText(Path.Combine(dir, "secret.txt"), "not markdown");
        File.WriteAllText(Path.Combine(dir, CardChanges.FileName),
            JsonSerializer.Serialize(new CardChanges("main...workspace/custom/001-check-files", "diff --git a/a.cs b/a.cs\n+hello\n", false, "https://example.org/pr/7"), BoardJson.Options));

        await using var dashboard = await McpDashboard.StartAsync(Repo);

        var file = await CallAsync(dashboard.Client, "read_card_file", new() { ["board"] = boardId, ["card"] = "001-check-files", ["path"] = "visit-1/analyze.md" });
        Assert.Contains("All good.", file.GetProperty("content").GetString());
        Assert.False(file.GetProperty("truncated").GetBoolean());

        // Path traversal and non-markdown files are refused.
        var traversal = await dashboard.Client.CallToolAsync("read_card_file",
            new Dictionary<string, object?> { ["board"] = boardId, ["card"] = "001-check-files", ["path"] = "../board.json" },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(traversal.IsError);

        var nonMarkdown = await dashboard.Client.CallToolAsync("read_card_file",
            new Dictionary<string, object?> { ["board"] = boardId, ["card"] = "001-check-files", ["path"] = "secret.txt" },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(nonMarkdown.IsError);

        var diff = await CallAsync(dashboard.Client, "get_card_diff", new() { ["board"] = boardId, ["card"] = "001-check-files" });
        Assert.Contains("+hello", diff.GetProperty("patch").GetString());
        Assert.Equal("https://example.org/pr/7", diff.GetProperty("url").GetString());
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task StopCard_StopsRunningCardAndCancelsWaitingCard()
    {
        var boardId = await SetupCustomBoardAsync(routes: "  - outcome: OK\n    when: Analysis is done.\n    to: done\n");
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var agent = new BlockingAgent(started, hold);
        await using var dashboard = await McpDashboard.StartAsync(Repo, agents: agent);

        var created = await CallAsync(dashboard.Client, "create_card", new() { ["board"] = boardId, ["request"] = "Hold me", ["repo"] = Repo });
        var cardId = created.GetProperty("card").GetString()!;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        // Stop the running card.
        var stopping = await CallAsync(dashboard.Client, "stop_card", new() { ["board"] = boardId, ["card"] = cardId, ["cancel"] = false });
        Assert.Equal("stopping", stopping.GetProperty("status").GetString());

        // Wait until the card finishes stopping.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!deadline.IsCancellationRequested)
        {
            var detail = await CallAsync(dashboard.Client, "get_card", new() { ["board"] = boardId, ["card"] = cardId });
            if (!detail.GetProperty("live").GetBoolean()) break;
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        // Now permanently cancel the stopped card.
        var cancelled = await CallAsync(dashboard.Client, "stop_card", new() { ["board"] = boardId, ["card"] = cardId, ["cancel"] = true });
        Assert.Equal("done", cancelled.GetProperty("status").GetString());
        Assert.Equal(Stage.Rejected, cancelled.GetProperty("stage").GetString());
    }

    [Fact]
    public async Task PullRequestInsightsDeduplicateReworkAndLearningIncludesFailuresAndUnknowns()
    {
        var boardId = await SetupCustomBoardAsync();
        var runtime = CardStore.Runtime(Repo, "custom");
        var at = DateTimeOffset.UtcNow.AddHours(-2);
        const string first = "https://example.invalid/org/a/pull/7";
        const string second = "https://example.invalid/org/b/pull/7";
        const string other = "https://example.invalid/org/c/pull/7";
        Card Example(string id) => new()
        {
            Id = id, Title = "Run", Base = "", Branch = "", Stage = "done", Created = at, Ended = at.AddHours(1),
            Workflow = new() { Workspace = "custom", Visit = 3 }
        };
        var job = Example("001-run");
        job.Stage = Stage.Failed;
        job.FailedAt = "inspect";
        job.Steps.Add(new() { Step = "analyst", Status = "error", Started = at, Ended = at.AddMinutes(2) });
        job.Milestones = [new("pr.created", first, at, 1), new("pr.changes", first, null, 2),
            new("pr.automatic", first, null, 3), new("pr.merged", first, at.AddMinutes(50), 3)];
        var retry = Example("002-run");
        retry.Milestones = [new("pr.created", first.ToUpperInvariant(), at, 1), new("pr.human", first, null, 2),
            new("pr.created", second, at, 1), new("pr.automatic", second, null, 1),
            new("pr.merged", second, at.AddMinutes(2), 2), new("pr.linked", other, null, 2)];
        var legacy = Example("003-run");
        legacy.PullRequest = new(9, "https://example.invalid/org/c/pull/9", "head", "active");
        runtime.Board.Update(b => b.Jobs.AddRange([job, retry, legacy, Example("004-local")]));
        await using var dashboard = await McpDashboard.StartAsync(Repo);
        var insights = await CallAsync(dashboard.Client, "get_insights", new() { ["board"] = boardId });
        var prs = insights.GetProperty("pullRequests");
        Assert.Equal(4, prs.GetProperty("total").GetInt32());
        Assert.Equal(2, prs.GetProperty("created").GetInt32());
        Assert.Equal(1, prs.GetProperty("humanReview").GetInt32());
        Assert.Equal(1, prs.GetProperty("automatic").GetInt32());
        Assert.Equal(2, prs.GetProperty("reviewUnknown").GetInt32());
        Assert.Equal(2, prs.GetProperty("timed").GetInt32());
        Assert.Equal(26 * 60000, prs.GetProperty("medianElapsedMs").GetInt64());
        Assert.Equal(50 * 60000, prs.GetProperty("medianHumanElapsedMs").GetInt64());
        Assert.Equal(2 * 60000, prs.GetProperty("medianAutomaticElapsedMs").GetInt64());

        var detail = await CallAsync(dashboard.Client, "get_card", new() { ["board"] = boardId, ["card"] = job.Id });
        var learning = detail.GetProperty("learning");
        Assert.Equal("inspect", learning.GetProperty("failedAt").GetString());
        Assert.Equal(1, learning.GetProperty("stoppedOrFailedRuns").GetInt32());
        Assert.Equal(1, learning.GetProperty("unpricedAgentRuns").GetInt32());
        using var http = new HttpClient();
        using var report = JsonDocument.Parse(await http.GetStringAsync(
            $"{dashboard.Server.Url}api/learning?repo={Uri.EscapeDataString(boardId)}&job={job.Id}", TestContext.Current.CancellationToken));
        Assert.Equal("human", report.RootElement.GetProperty("pullRequests")[0].GetProperty("review").GetString());
    }

    [Fact]
    [Trait("Storage", "Regression")]
    public async Task GetInsights_AggregatesCostTokensReworkAndBreakdowns()
    {
        var boardId = await SetupCustomBoardAsync();
        var runtime = CardStore.Runtime(Repo, "custom");
        var t0 = DateTimeOffset.UtcNow.AddHours(-2);
        var t1 = t0.AddMinutes(10);
        var t2 = t0.AddMinutes(25);
        runtime.Board.Update(b =>
        {
            b.Jobs.Add(new Card
            {
                Id = "001-recent",
                Title = "Recent card",
                Branch = "workspace/custom/001-recent",
                Base = "main",
                Stage = "shipped", // custom non-template terminal stage
                Created = t0,
                Updated = t2,
                Ended = t2,
                Workflow = new() { Workspace = "custom", Visit = 3 },
                Events =
                [
                    new(t0.AddMinutes(5), "Waiting for a response: Pick one"),
                    new(t1, "Human answered: Option A"),
                    new(t1.AddMinutes(1), "Entered verify", "custom", "verify", "CHANGES"),
                    new(t1.AddMinutes(2), "Entered analyze", "custom", "analyze"),
                ],
                Steps =
                [
                    new StepRun
                    {
                        Step = "analyze", Agent = "analyst", Tool = "claude", Status = StepStatus.Done,
                        Models = ["claude-sonnet-4"], TokensReported = true,
                        InputTokens = 1000, OutputTokens = 500, CacheReadTokens = 3000, CacheWriteTokens = 0, TokenDetails = new(true, true, false),
                        CostUsd = 0.25m, DurationMs = 60_000, Outcome = "OK", Started = t0, Ended = t0.AddMinutes(1),
                        WorkspaceRun = new(1, "analyze", "Analyze", null, false, "custom"),
                    },
                    new StepRun
                    {
                        Step = "verify", Agent = "verifier", Tool = "copilot", Status = StepStatus.Done,
                        Models = ["gpt-5"], TokensReported = true,
                        InputTokens = 500, OutputTokens = 200, CacheReadTokens = 500, CacheWriteTokens = 0, TokenDetails = new(true, true, false),
                        Credits = 10m, CostNote = "2 premium requests", DurationMs = 30_000, Outcome = "CHANGES",
                        Started = t1, Ended = t1.AddSeconds(30),
                        WorkspaceRun = new(2, "verify", "Verify", null, false, "custom"),
                    },
                ],
            });
            b.Jobs.Add(new Card
            {
                Id = "002-old",
                Title = "Old card",
                Branch = "workspace/custom/002-old",
                Base = "main",
                Stage = "done",
                Created = DateTimeOffset.UtcNow.AddDays(-40),
                Updated = DateTimeOffset.UtcNow.AddDays(-40),
                Ended = DateTimeOffset.UtcNow.AddDays(-40),
                Workflow = new() { Workspace = "custom", Visit = 1 },
                Steps = [new StepRun { Step = "analyze", Tool = "claude", CostUsd = 9.00m, Status = StepStatus.Done }],
            });
        });

        await using var dashboard = await McpDashboard.StartAsync(Repo);

        // Filtered to last 7 days: excludes 002-old ($9.00).
        var insights = await CallAsync(dashboard.Client, "get_insights", new() { ["board"] = boardId, ["days"] = 7 });
        var scope = insights.GetProperty("scope");
        Assert.Equal(1, scope.GetProperty("cardCount").GetInt32());
        Assert.Equal(1, scope.GetProperty("deliveredCards").GetInt32());
        Assert.Equal(100.0, scope.GetProperty("deliveredRatePercent").GetDouble());

        var cost = insights.GetProperty("cost");
        Assert.Equal(0.35m, cost.GetProperty("totalUsd").GetDecimal()); // 0.25 + 10*0.01
        Assert.Equal(10m, cost.GetProperty("totalCredits").GetDecimal());
        Assert.Equal(2m, cost.GetProperty("totalPremiumRequests").GetDecimal());

        var tokens = insights.GetProperty("tokens");
        var coverage = insights.GetProperty("coverage");
        Assert.Equal(2, coverage.GetProperty("attempts").GetInt32());
        Assert.Equal(2, coverage.GetProperty("tokens").GetInt32());
        Assert.Equal(0, coverage.GetProperty("toolAttempts").GetInt32());
        Assert.True(!coverage.TryGetProperty("calls", out var calls) || calls.ValueKind == JsonValueKind.Null);
        Assert.Equal(5700, tokens.GetProperty("total").GetInt64()); // 1500 in + 3500 cache + 700 out
        Assert.Equal(70.0, tokens.GetProperty("cacheHitRatePercent").GetDouble()); // 3500 / 5000

        var flow = insights.GetProperty("flow");
        Assert.Equal(1, flow.GetProperty("humanWaitCount").GetInt32());
        Assert.Equal(300_000, flow.GetProperty("medianHumanWaitMs").GetInt64()); // 5 min
        Assert.Equal(1, flow.GetProperty("totalStepReturns").GetInt32());
        Assert.Equal(1, flow.GetProperty("changeRequests").GetInt32());

        Assert.Equal(2, insights.GetProperty("byModel").GetArrayLength());
        Assert.Equal(2, insights.GetProperty("byAgent").GetArrayLength());
        Assert.Single(insights.GetProperty("topCardsByCost").EnumerateArray());
    }

    [Fact]
    [Trait("Storage", "Regression")]
    public async Task TakeOverCard_ClaimsUnclaimedDashboardCardAndRunsToCompletion()
    {
        var boardId = await SetupCustomBoardAsync(routes: "  - outcome: OK\n    when: Analysis is done.\n    to: done\n");
        var agent = new CompletingAgent("copilot", "OK");
        await using var dashboard = await McpDashboard.StartAsync(Repo, agents: agent);

        // Create an unclaimed card via the dashboard API (no CLI, no model).
        using var http = new HttpClient { BaseAddress = new Uri(dashboard.Server.Url) };
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/workspace/run")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { workspace = boardId, request = "Audit custom pipeline" }),
                System.Text.Encoding.UTF8, "application/json")
        };
        req.Headers.Add("X-Kugg-Dashboard", "workspace");
        req.Headers.Add("Origin", dashboard.Server.Url.TrimEnd('/'));
        using var response = await http.SendAsync(req, TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.Accepted, response.StatusCode);
        var cardId = (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Trim();

        // Card stays in its trigger step (analyze) awaiting takeover, with only Cancel available.
        var list = await CallAsync(dashboard.Client, "list_cards", new() { ["board"] = boardId });
        var summary = Assert.Single(list.EnumerateArray());
        Assert.Equal(cardId, summary.GetProperty("id").GetString());
        Assert.Equal("analyze", summary.GetProperty("stage").GetString());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("cli").ValueKind);
        Assert.True(summary.GetProperty("awaitingTakeover").GetBoolean());
        Assert.True(summary.GetProperty("canTakeOver").GetBoolean());
        Assert.False(summary.GetProperty("live").GetBoolean());

        var detail = await CallAsync(dashboard.Client, "get_card", new() { ["board"] = boardId, ["card"] = cardId });
        Assert.Equal(["cancel"], detail.GetProperty("actions").EnumerateArray().Select(e => e.GetString()).ToArray());

        // resume_card refuses unclaimed cards and points to take_over_card.
        var refusedResume = await dashboard.Client.CallToolAsync("resume_card",
            new Dictionary<string, object?> { ["board"] = boardId, ["card"] = cardId },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(refusedResume.IsError);

        // take_over_card claims the card with CLI + owner and runs it to completion.
        var taken = await CallAsync(dashboard.Client, "take_over_card", new()
        {
            ["board"] = boardId,
            ["card"] = cardId,
            ["cli"] = "copilot",
            ["repo"] = Repo,
            ["startedBy"] = "Test",
        });
        Assert.Contains(taken.GetProperty("status").GetString(), new[] { "working", "done" });

        var after = await WaitForStageAsync(dashboard.Client, boardId, cardId, "done");
        Assert.Equal("done", after.GetProperty("stage").GetString());
        Assert.Equal("copilot", after.GetProperty("cli").GetString());
        Assert.Equal("Test", after.GetProperty("startedBy").GetString());
        Assert.False(after.GetProperty("awaitingTakeover").GetBoolean());
        Assert.False(after.GetProperty("canTakeOver").GetBoolean());

        // Ended card cannot be taken over again.
        var refusedTakeOver = await dashboard.Client.CallToolAsync("take_over_card",
            new Dictionary<string, object?> { ["board"] = boardId, ["card"] = cardId, ["cli"] = "claude" },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(refusedTakeOver.IsError);
    }

    [Fact]
    public async Task TakeOverCard_CanClaimStoppedCardWithNewCliAndOwner()
    {
        var boardId = await SetupCustomBoardAsync(routes: "  - outcome: OK\n    when: Analysis is done.\n    to: done\n");
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocking = new BlockingAgent(started, hold);
        var git = new GitCli(new ProcessRunner());
        Assert.True((await git.RunAsync(Repo, "config user.name Robin", TestContext.Current.CancellationToken)).Succeeded);
        string cardId;
        await using (var dashboard = await McpDashboard.StartAsync(Repo, agents: blocking))
        {
            var created = await CallAsync(dashboard.Client, "create_card", new()
            {
                ["board"] = boardId, ["request"] = "Switch owner", ["startedBy"] = "Robin", ["repo"] = Repo, ["cli"] = "claude"
            });
            cardId = created.GetProperty("card").GetString()!;
            await started.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

            await CallAsync(dashboard.Client, "stop_card", new() { ["board"] = boardId, ["card"] = cardId, ["cancel"] = false });
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!deadline.IsCancellationRequested)
            {
                var detail = await CallAsync(dashboard.Client, "get_card", new() { ["board"] = boardId, ["card"] = cardId });
                if (!detail.GetProperty("live").GetBoolean()) break;
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            // Stopped card is marked canTakeOver=true (but awaitingTakeover=false since it already ran once).
            var stopped = await CallAsync(dashboard.Client, "get_card", new() { ["board"] = boardId, ["card"] = cardId });
            Assert.False(stopped.GetProperty("awaitingTakeover").GetBoolean());
            Assert.True(stopped.GetProperty("canTakeOver").GetBoolean());
            hold.TrySetResult();
        }

        // The new runner must advertise the new owner's name.
        Assert.True((await git.RunAsync(Repo, "config user.name Test", TestContext.Current.CancellationToken)).Succeeded);
        await using var dashboard2 = await McpDashboard.StartAsync(Repo, agents: new CompletingAgent("copilot", "OK"));
        var taken = await CallAsync(dashboard2.Client, "take_over_card", new()
        {
            ["board"] = boardId, ["card"] = cardId, ["cli"] = "copilot", ["startedBy"] = "Test"
        });
        Assert.Contains(taken.GetProperty("status").GetString(), new[] { "working", "done" });
        var after = await WaitForStageAsync(dashboard2.Client, boardId, cardId, "done");
        Assert.Equal("done", after.GetProperty("stage").GetString());
        Assert.Equal("copilot", after.GetProperty("cli").GetString());
        Assert.Equal("Test", after.GetProperty("startedBy").GetString());
        Assert.Equal("Robin", after.GetProperty("createdBy").GetString());
        var actions = CardStore.Runtime(Repo, "custom").Board.Find(cardId)!.Interactions;
        Assert.Equal(["created", "takeover"], actions.Select(a => a.Action));
        Assert.Equal(["Robin", "Test"], actions.Select(a => a.Actor));
    }

    [Fact]
    public async Task MemoryTools_ListAndSaveNotesOnCustomBoard()
    {
        var boardId = await SetupCustomBoardAsync();
        await using var dashboard = await McpDashboard.StartAsync(Repo);

        var initial = await CallAsync(dashboard.Client, "list_memory", new() { ["board"] = boardId });
        Assert.Empty(initial.EnumerateArray());

        var saved = await CallAsync(dashboard.Client, "save_memory", new()
        {
            ["board"] = boardId,
            ["id"] = "prefer-real-fixtures",
            ["title"] = "Prefer real fixtures over mocks",
            ["body"] = "Use disposable Git repositories instead of mocking GitCli.",
            ["card"] = "retrospective",
            ["step"] = "review",
        });
        Assert.Equal("prefer-real-fixtures", saved.GetProperty("id").GetString());
        Assert.Equal("Prefer real fixtures over mocks", saved.GetProperty("title").GetString());

        var listed = await CallAsync(dashboard.Client, "list_memory", new() { ["board"] = boardId });
        var note = Assert.Single(listed.EnumerateArray());
        Assert.Equal("prefer-real-fixtures", note.GetProperty("id").GetString());
        Assert.Contains("disposable Git repositories", note.GetProperty("body").GetString());

        // Saved note reaches future agent prompts automatically.
        var forAgents = BoardMemory.ForAgents(Repo, "custom");
        Assert.Contains("disposable Git repositories", forAgents);

        // Reserved Windows device names and path traversal IDs are rejected.
        var bad = await dashboard.Client.CallToolAsync("save_memory",
            new Dictionary<string, object?> { ["board"] = boardId, ["id"] = "CON", ["title"] = "Bad", ["body"] = "Nope" },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(bad.IsError);
    }

    private static async Task<JsonElement> WaitForStageAsync(McpClient client, string boardId, string cardId, string expectedStage)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!deadline.IsCancellationRequested)
        {
            var detail = await CallAsync(client, "get_card", new() { ["board"] = boardId, ["card"] = cardId });
            if (detail.GetProperty("stage").GetString() == expectedStage && !detail.GetProperty("live").GetBoolean())
                return detail;
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        return await CallAsync(client, "get_card", new() { ["board"] = boardId, ["card"] = cardId });
    }

    private sealed class CompletingAgent(string tool, string outcome) : IAgentRunner
    {
        public string Tool => tool;

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken)
        {
            var file = options.ReportFile ?? throw new InvalidOperationException("No report file.");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, $"Completed {options.Role}.", cancellationToken);
            await File.WriteAllTextAsync(file + ".outcome", outcome, cancellationToken);
            return 0;
        }
    }

    private sealed class BlockingAgent(TaskCompletionSource started, TaskCompletionSource hold) : IAgentRunner
    {
        public string Tool => "claude";

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken)
        {
            started.TrySetResult();
            await hold.Task.WaitAsync(cancellationToken);
            return 0;
        }
    }
}
