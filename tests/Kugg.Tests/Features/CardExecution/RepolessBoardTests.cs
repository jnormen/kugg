using System.Net;
using System.Text.Json;
using Kugg.Cli.Features.Jobs;
using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Infrastructure.Client;
using Kugg.Dashboard.Features.Connections;
using Kugg.Dashboard.Features.Guide;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Connections;
using Kugg.Features.Insights;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using Xunit;

namespace Kugg.Tests.Features.CardExecution;

/// <summary>Custom steps that work without a Git repository (<c>repository: none</c>),
/// handoff into a repository-backed board, read-only no-push rules, and remote branch cleanup.</summary>
public sealed class RepolessBoardTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "kugg-repoless-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
    }

    private sealed class WorkspaceAgent(Func<AgentRunOptions, CancellationToken, Task<(string Report, string Outcome)>> run) : IAgentRunner
    {
        public string Tool => "claude";
        public List<string> WorkingDirectories { get; } = [];

        public async Task<int> RunAsync(AgentRunOptions options, StepRun step, Action<StepRun> flush, CancellationToken token)
        {
            lock (WorkingDirectories) WorkingDirectories.Add(options.WorkingDirectory);
            var (report, outcome) = await run(options, token);
            var file = options.ReportFile ?? throw new InvalidOperationException("No report file.");
            await File.WriteAllTextAsync(file, report, token);
            await File.WriteAllTextAsync(file + ".outcome", outcome, token);
            return 0;
        }
    }

    private static string WriteCustomBoard(WorkspaceInfo workspace, string key, string repositoryMode, params (string Step, string To)[] steps)
    {
        var boardDir = BoardFolders.DirectoryFor(workspace.Folder, key);
        Directory.CreateDirectory(Path.Combine(boardDir, "steps"));
        Directory.CreateDirectory(Path.Combine(boardDir, "skills", "worker"));
        File.WriteAllText(Path.Combine(boardDir, "skills", "worker", "SKILL.md"), "---\nname: worker\ndescription: Custom worker\n---\nDo the work.\n");
        var repoLine = repositoryMode == StepDefinition.RepositoryRequired ? "" : $"repository: {repositoryMode}\n";
        var stepRefs = string.Join(", ", steps.Select(s => $"./steps/{s.Step}.yaml"));
        File.WriteAllText(Path.Combine(boardDir, "board.yaml"),
            $"id: {key}\nname: {key}\nstart: {steps[0].Step}\ncolumns:\n  - name: Work\n    steps: [{stepRefs}]\n    triggers: [dashboard, mcp]\n  - name: Done\n    states: [done, needs-human, failed, stopped, rejected]\n");
        foreach (var (step, to) in steps)
        {
            File.WriteAllText(Path.Combine(boardDir, "steps", $"{step}.yaml"),
                $"id: {step}\nname: {step}\n{repoLine}agents:\n  - skill: worker\nroutes:\n  - outcome: completed\n    to: {to}\n");
        }
        Workspaces.AddBoard(workspace, key);
        return boardDir;
    }

    [Fact]
    public async Task ReceiveRechecksTheBindingAndDeduplicatesOnDiskBeforeTakeover()
    {
        var ws = Workspaces.Create("Orchard " + Guid.NewGuid().ToString("N"));
        var token = TestContext.Current.CancellationToken;
        try
        {
            var root = WriteCustomBoard(ws, "farm", "none", ("count", "pack"), ("pack", "done"));
            ConnectionStore.Read(ws).Save(new("Connection", "farm", new("Harvest", "azure-devops", "Work", Organization: "farm")), null);
            ConnectionStore.Read(ws).SaveTrigger(new("Trigger", "delivery", new("Delivery", "issue-matched", "farm", "5m")), null);
            var file = Path.Combine(root, "board.yaml");
            var before = File.ReadAllText(file);
            File.WriteAllText(file, before.Replace("./steps/count.yaml, ./steps/pack.yaml", "./steps/count.yaml")
                .Replace("  - name: Done", "  - name: Other\n    steps: [./steps/pack.yaml]\n    triggers: [{trigger: delivery}]\n  - name: Done"));
            var input = new ReceiveSettings { Workspace = ws.Id, Board = "farm", Trigger = "delivery", Method = "pat" };
            var read = new Kugg.Dashboard.Features.Connections.ConnectionPreview(new HttpClient(new ReceivedItems()));
            Task<string[]> Run() => ReceiveCommand.ReadAsync(input, "fake-secret", read, DateTimeOffset.UtcNow, token);
            var state = CardStore.Runtime(ws.Folder, "farm").Board;
            Assert.Single(await Run());
            Assert.Empty(state.Read().Jobs);
            input.Accept = true;
            await Task.WhenAll(Run(), Run());
            await Run();
            var job = Assert.Single(state.Read().Jobs);
            Assert.Equal("pack", job.Stage);
            Assert.True(job.AwaitingTakeover);
            Assert.Equal("#42", job.Reference);
            Assert.DoesNotContain("fake-secret", JsonSerializer.Serialize(job));
            File.WriteAllText(file, before);
            await Assert.ThrowsAsync<InvalidDataException>(Run);
            Assert.Single(state.Read().Jobs);

            input = new ReceiveSettings { Workspace = ws.Id, Board = "farm", Schedule = "fruit", Request = "Count pears", Accept = true };
            var today = DateTimeOffset.UtcNow;
            foreach (var date in new[] { today, today, today.AddDays(1) })
                await ReceiveCommand.ReadAsync(input, "", read, date, token);
            Assert.Equal(3, state.Read().Jobs.Count);
            input = new ReceiveSettings { Workspace = ws.Id, Board = "farm", Event = "evt-442", Request = "Read labels", Accept = true };
            Assert.Equal(await Run(), await Run());
            input.Request = "Different instructions";
            await Assert.ThrowsAsync<InvalidDataException>(Run);
            Assert.Equal(4, state.Read().Jobs.Count);
            input.Board = "../elsewhere";
            await Assert.ThrowsAsync<InvalidDataException>(Run);
            input = new ReceiveSettings { Workspace = ws.Id, Board = "farm", GitHub = "org/repo", Accept = true };
            await Run();
            await Run();
            Assert.Equal("https://github.com/org/repo/issues/42", Assert.Single(state.Read().Jobs, j => j.Reference?.StartsWith("https") == true).Reference);
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Theory]
    [InlineData("github", "/repos/org/repo/issues/42/comments", "lost")]
    [InlineData("github", "/repos/org/repo/issues/42/comments")]
    [InlineData("github", "/repos/org/repo/issues/42/comments", "wrong")]
    [InlineData("azure-devops", "/farm/Work/_apis/wit/workItems/42/comments", "wrong")]
    [InlineData("jira", "/rest/api/3/issue/WORK-42/comment", "wrong")]
    [InlineData("azure-devops", "/farm/Work/_apis/wit/workItems/42/comments")]
    [InlineData("jira", "/rest/api/3/issue/WORK-42/comment")]
    public async Task FeedbackIsBoundToIntakeAndNeverBlindlyRepeated(string provider, string suffix, string reply = "ok")
    {
        var ws = Workspaces.Create("Receipts " + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = WriteCustomBoard(ws, "farm", "none", ("count", "pack"), ("pack", "done"));
            var input = new ReceiveSettings { Workspace = ws.Id, Board = "farm", Accept = true };
            if (provider == "github") input.GitHub = "org/repo";
            else
            {
                var spec = provider == "jira" ? new ConnectionSpec("Work", provider, "WORK", Guid.NewGuid().ToString())
                    : new ConnectionSpec("Work", provider, "Work", Organization: "farm");
                ConnectionStore.Read(ws).Save(new("Connection", "farm", spec), null);
                ConnectionStore.Read(ws).SaveTrigger(new("Trigger", "delivery", new("Delivery", "issue-matched", "farm", "5m")), null);
                var file = Path.Combine(dir, "board.yaml");
                File.WriteAllText(file, File.ReadAllText(file).Replace("./steps/count.yaml, ./steps/pack.yaml", "./steps/count.yaml")
                    .Replace("  - name: Done", "  - name: Other\n    steps: [./steps/pack.yaml]\n    triggers: [{trigger: delivery}]\n  - name: Done"));
                input.Trigger = "delivery";
            }
            var providerApi = new IssueApi(suffix);
            using var client = new HttpClient(providerApi);
            var reader = new Kugg.Dashboard.Features.Connections.ConnectionPreview(client);
            Task<string[]> Run() => ReceiveCommand.ReadAsync(input, "fake-secret", reader, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
            await Run();
            var card = Assert.Single(CardStore.Runtime(ws.Folder, "farm").Board.Read().Jobs);
            input.Accept = false;
            input.Feedback = card.Id;
            Assert.Contains("preview", Assert.Single(await Run()));
            Assert.Equal(0, providerApi.Writes);
            input.Send = true;
            providerApi.Wrong = true;
            await Assert.ThrowsAsync<InvalidDataException>(Run);
            Assert.Equal(0, providerApi.Writes);
            providerApi.Wrong = false;
            if (provider == "github")
            {
                input.GitHub = "org/other";
                await Assert.ThrowsAsync<InvalidDataException>(Run);
                input.GitHub = "org/repo";
            }
            providerApi.Reply = reply;
            if (reply != "ok")
            {
                if (reply == "lost") await Assert.ThrowsAsync<HttpRequestException>(Run);
                else await Assert.ThrowsAsync<InvalidDataException>(Run);
                await Assert.ThrowsAsync<InvalidDataException>(Run);
            }
            else
            {
                var response = Assert.Single(await Run());
                Assert.Contains("sent", response);
                Assert.Equal("751", JsonElement.Parse(response).GetProperty("commentId").GetString());
                Assert.Equal(response, Assert.Single(await Run()));
            }
            Assert.Equal(1, providerApi.Writes);
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    private sealed class IssueApi(string suffix) : HttpMessageHandler
    {
        public int Writes;
        public bool Wrong;
        public string Reply = "ok";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            Assert.Equal("fake-secret", request.Headers.Authorization?.Parameter);
            var result = """{"key":"WORK-42","fields":{"project":{"key":"WORK"},"System.TeamProject":"Work"},"id":42,"html_url":"https://github.com/org/repo/issues/42"}""";
            if (path.EndsWith(suffix, StringComparison.Ordinal))
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Contains("Kugg", await request.Content!.ReadAsStringAsync(token));
                Writes++;
                if (Reply == "lost") throw new HttpRequestException();
                var id = Reply == "wrong" ? 99 : 42;
                result = suffix.EndsWith("/comment", StringComparison.Ordinal)
                    ? JsonSerializer.Serialize(new { id = "751", self = $"https://acme.atlassian.net/rest/api/3/issue/{id}/comment/751" })
                    : suffix.StartsWith("/repos", StringComparison.Ordinal)
                        ? JsonSerializer.Serialize(new { id = 751, issue_url = $"https://api.github.com/repos/org/repo/issues/{id}" })
                        : JsonSerializer.Serialize(new { commentId = 751, workItemId = id });
            }
            else if (path.EndsWith("/issues", StringComparison.Ordinal)) result = """[{"number":42}]""";
            else if (path.EndsWith("/wiql", StringComparison.Ordinal)) result = """{"workItems":[{"id":42}]}""";
            else if (path.EndsWith("/jql", StringComparison.Ordinal)) result = """{"issues":[{"key":"WORK-42"}]}""";
            else if (Wrong) result = result.Replace("42", "99").Replace("Work", "Elsewhere");
            return new(HttpStatusCode.OK) { Content = new StringContent(result) };
        }
    }

    private sealed class ReceivedItems : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(request.RequestUri!.Host == "api.github.com"
                    ? """[{"number":42},{"number":11,"pull_request":{}}]""" : """{"workItems":[{"id":42},{"id":42}]}""")
            });
    }

    private static void WriteDisposableBoard(WorkspaceInfo workspace, string key, string repositoryMode, params (string Step, string To)[] steps)
    {
        var folder = WriteCustomBoard(workspace, key, repositoryMode, steps);
        foreach (var (step, _) in steps)
            File.AppendAllText(Path.Combine(folder, "steps", $"{step}.yaml"), "retainBranch: false\n");
    }

    [Fact]
    public void WorkspaceTriggerCanBeLinkedAfterCreationButOnlyPublishedOnceAndRecovered()
    {
        var ws = Workspaces.Create("Dispatch " + Guid.NewGuid().ToString("N"));
        WorkspaceInfo? copy = null;
        try
        {
            foreach (var board in new[] { "market", "farm" })
            {
                WriteCustomBoard(ws, board, StepDefinition.RepositoryNone, ("pack", "sort"), ("sort", "done"));
                WorkspaceDocuments.Export(ws, board);
            }
            var market = new BoardDraft(ws.Folder, "market");
            var farm = new BoardDraft(ws.Folder, "farm");
            var initial = market.Open();
            initial.Model.Columns[0].Triggers.Add(new() { Source = ColumnTrigger.Reference, Settings = "delivery" });
            var marketDraft = market.Save(initial.Base, initial.Model);
            Assert.Contains("Unknown workspace trigger", marketDraft.Problem);
            Assert.Throws<InvalidDataException>(() => market.Publish(marketDraft.Base));
            ConnectionStore.Read(ws).Save(new("Connection", "farm", new("Harvest", "azure-devops", "Work", Organization: "farm")), null);
            ConnectionStore.Read(ws).SaveTrigger(new("Trigger", "delivery", new("Delivery", "issue-matched", "farm", "5m")), null);
            Assert.Null(market.Open().Problem);
            var other = farm.Open();
            other.Model.Columns[0].Triggers.Add(new() { Source = ColumnTrigger.Reference, Settings = "delivery" });
            var farmDraft = farm.Save(other.Base, other.Model);
            Assert.Null(farmDraft.Problem);
            market.Publish(marketDraft.Base);
            Assert.Contains("receiving column", farm.Open().Problem);
            Assert.Throws<InvalidDataException>(() => farm.Publish(farmDraft.Base));
            var store = ConnectionStore.Read(ws);
            Assert.Throws<InvalidOperationException>(() => store.DeleteTrigger(Assert.Single(store.Triggers)));
            var linked = market.Open();
            linked.Model.Columns[0].Triggers.RemoveAll(t => t.Source == ColumnTrigger.Reference);
            var detached = market.Save(linked.Base, linked.Model);
            market.Publish(detached.Base);
            Assert.Null(farm.Open().Problem);
            farm.Publish(farmDraft.Base);
            WorkspaceDocuments.LoadLocal(ws);
            copy = WorkspaceSetup.Create("Copied " + Guid.NewGuid().ToString("N"), ws);
            var cloned = BoardDefinition.Load(Workspaces.BoardFolder(copy, "farm"));
            Assert.Equal("delivery", Assert.Single(TriggerDefinition.References(cloned.Board.Columns)));
            Assert.Equal("delivery", Assert.Single(ConnectionStore.Read(copy).Triggers).Definition.Id);
            Assert.Equal("pack", cloned.EntryStep("dashboard"));
            Assert.DoesNotContain(ColumnTrigger.Reference, ColumnTrigger.Active);
        }
        finally
        {
            if (copy != null) TestWorkspace.DeleteDirectory(copy.Folder);
            TestWorkspace.DeleteDirectory(ws.Folder);
        }
    }

    [Fact]
    public void PreviewRulesRoundTripOnCustomBoardAndRecoverAfterMissingConnection()
    {
        var ws = Workspaces.Create("Orchard " + Guid.NewGuid().ToString("N"));
        WorkspaceInfo? copy = null;
        try
        {
            var dir = WriteCustomBoard(ws, "orchard", StepDefinition.RepositoryNone, ("pack", "sort"), ("sort", "done"));
            WorkspaceDocuments.Export(ws, "orchard");
            var editor = new BoardDraft(ws.Folder, "orchard");
            var opened = editor.Open();
            var column = opened.Model.Columns[0];
            column.Triggers.Add(new() { Source = "azure-devops", Settings = "connection: farm\nstatus: Active" });
            var draft = editor.Save(opened.Base, opened.Model);
            Assert.Contains("connection", draft.Problem);
            Assert.Throws<InvalidDataException>(() => editor.Publish(draft.Base));
            ConnectionStore.Read(ws).Save(new("Connection", "farm", new("Harvest", "azure-devops", "Work", Organization: "farm")), null);
            Assert.Null(editor.Open().Problem);
            editor.Publish(draft.Base);
            WorkspaceDocuments.LoadLocal(ws);
            Assert.Equal("pack", BoardDefinition.Load(dir).EntryStep("dashboard"));
            copy = WorkspaceSetup.Create("Copy " + Guid.NewGuid().ToString("N"), ws);
            Assert.Equal("farm", Assert.Single(ConnectionStore.Read(copy).Items).Definition.Id);
            var cloned = BoardDefinition.Load(Workspaces.BoardFolder(copy, "orchard"));
            var rule = ConnectionRule.Read(cloned.Board.Columns[0].Triggers.Last());
            Assert.Equal("farm", rule?.Connection);
            Assert.Equal("Active", rule?.Status);
            Assert.DoesNotContain("azure-devops", ColumnTrigger.Active);
        }
        finally
        {
            if (copy != null) TestWorkspace.DeleteDirectory(copy.Folder);
            TestWorkspace.DeleteDirectory(ws.Folder);
        }
    }

    [Fact]
    public void RepositoryBelongsOnlyToStepsAndRoundTripsThroughDraft()
    {
        var workspace = Workspaces.Create("Schema Check");
        var dir = WriteCustomBoard(workspace, "discovery", "required", ("research", "done"));
        var path = Path.Combine(dir, "steps", "research.yaml");
        var original = File.ReadAllText(path);
        Assert.Equal("required", BoardDefinition.Load(dir).Steps["research"].Repository);
        File.AppendAllText(path, "repository: maybe\n");
        Assert.Contains("repository", Assert.Throws<InvalidDataException>(() => BoardDefinition.Load(dir)).Message);
        File.WriteAllText(path, original + "repository: none\n");
        var draft = new BoardDraft(workspace.Folder, "discovery");
        var state = draft.Open();
        var step = Assert.Single(state.Model.Steps).Step;
        Assert.Equal("none", step.Repository);
        step.Repository = "optional";
        var saved = draft.Save(state.Base, state.Model);
        Assert.DoesNotContain("repository:", saved.Files.Single(f => f.Path == "./board.yaml").Text);
        Assert.Contains("repository: optional", saved.Files.Single(f => f.Path.EndsWith("research.yaml", StringComparison.Ordinal)).Text);

        File.AppendAllText(Path.Combine(dir, "board.yaml"), "repository: none\n");
        Assert.Contains("repository", Assert.Throws<InvalidDataException>(() => BoardDefinition.Load(dir)).Message);
    }

    [Theory]
    [InlineData(9, 1, null, null, 9)]
    [InlineData(1, 9, null, null, 9)]
    [InlineData(3, 1, 2, null, 2)]
    [InlineData(1, 5, 1, 3, 3)]
    [InlineData(2, 5, null, 3, 3)]
    public async Task RunnerSharesAgentCapacityAcrossParallelSteps(int cards, int members, int? steps, int? agents, int expected)
    {
        // Arrange
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(30));
        var token = stop.Token;
        var workspace = Workspaces.Create("Harvest " + Guid.NewGuid().ToString("N"));
        try
        {
            var folder = WriteCustomBoard(workspace, "garden", StepDefinition.RepositoryNone, ("pack", "done"));
            var workers = string.Concat(Enumerable.Range(1, members).Select(i => $"  - id: worker{i}\n    skill: worker\n"));
            File.WriteAllText(Path.Combine(folder, "steps", "pack.yaml"),
                $"id: pack\nname: Pack\nrepository: none\nexecution: parallel\nagents:\n{workers}routes:\n  - outcome: completed\n    to: done\n");
            await using var dashboard = await McpDashboard.StartAsync(workspace.Folder, ownRunner: false, runnerLease: TimeSpan.FromMinutes(1));
            using var http = new HttpClient { BaseAddress = new Uri(dashboard.Server.Url) };
            for (var i = 0; i < cards; i++)
            {
                using var start = new HttpRequestMessage(HttpMethod.Post, "api/workspace/run")
                {
                    Headers = { { "Origin", dashboard.Server.Url.TrimEnd('/') }, { "X-Kugg-Dashboard", "workspace" } },
                    Content = new StringContent(JsonSerializer.Serialize(new { workspace = workspace.Id + "/garden",
                        request = $"Pick fruit {i}", tool = "claude" }), System.Text.Encoding.UTF8, "application/json"),
                };
                using var response = await http.SendAsync(start, token);
                Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(token));
            }
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var running = 0;
            var peak = 0;
            var agent = new WorkspaceAgent(async (_, ct) =>
            {
                lock (ready)
                {
                    peak = Math.Max(peak, ++running);
                    if (running == expected) ready.TrySetResult();
                }
                await release.Task.WaitAsync(ct);
                lock (ready) running--;
                return ("Basket", "completed");
            });
            var sut = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
            {
                Agents = _ => agent, Clis = ["claude"], RegistryPath = null,
                MaxConcurrentSteps = steps, MaxConcurrentAgents = agents,
            };

            // Act
            var work = sut.RunAsync(token);
            try
            {
                await ready.Task.WaitAsync(token);
                while (dashboard.Server.Queue.Snapshot().QueuedSteps.Count(s => s.Leased) < Math.Min(cards, steps ?? cards))
                    await Task.Delay(20, token);
                using var status = JsonDocument.Parse(await http.GetStringAsync("api/runners", token));
                var machine = Assert.Single(status.RootElement.GetProperty("runners").EnumerateArray());
                Assert.Equal(steps ?? 0, machine.GetProperty("capacity").GetInt32());
                Assert.Equal(Math.Min(cards, steps ?? cards), machine.GetProperty("active").GetInt32());
                release.SetResult();
                var store = CardStore.Runtime(workspace.Folder, "garden");
                while (store.Board.Read().Jobs.Count(j => j.Ended != null) < cards)
                    await Task.Delay(20, token);

                // Assert
                Assert.All(store.Board.Read().Jobs, job => Assert.Equal("done", job.Stage));
                Assert.Equal(cards * members, agent.WorkingDirectories.Count);
                Assert.Equal(expected, peak);
            }
            finally
            {
                await stop.CancelAsync();
                await work;
            }
        }
        finally { TestWorkspace.DeleteWorkspace(workspace); }
    }

    private sealed class Regrant(StepAssignment original, string? change, StepAssignment? other) : HttpMessageHandler
    {
        private int _takes;
        internal List<RunnerCall> Reports { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/take", StringComparison.Ordinal))
            {
                if (_takes == 1 && other != null && Reports.Count == 1)
                    return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(other, BoardJson.Options)) };
                var step = original with { Attempt = ++_takes, LeaseId = $"lease-{_takes}" };
                if (_takes == 2 && change == "reference") step.State!.Reference = "New owner input";
                if (_takes == 2 && change == "file") step = step with { Files = [.. step.Files.Where(f => f.Root != RunnerFile.Card || f.Path != "feature.md"),
                    new RunnerFile(RunnerFile.Card, "feature.md", Convert.ToBase64String("Changed"u8))] };
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(step, BoardJson.Options)) };
            }
            Assert.EndsWith("/report", request.RequestUri.AbsolutePath);
            Reports.Add(JsonSerializer.Deserialize<RunnerCall>(await request.Content!.ReadAsStringAsync(token), BoardJson.Options)!);
            return new(Reports.Count == 1 ? HttpStatusCode.Conflict : HttpStatusCode.OK);
        }
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("file", 2)]
    [InlineData("reference", 2)]
    [InlineData("other-slot", 2)]
    [InlineData("unlimited", 2)]
    public async Task FreshLease_ReusesCompleteReportOnlyWithIdenticalInputs(string? change, int expectedCalls)
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("New grant");
        var definition = BoardDefinition.Load(WriteCustomBoard(workspace, "garden", StepDefinition.RepositoryNone, ("pack", "done")));
        var id = await Cards.CreateAsync(new(workspace.Folder, "garden", "Pick fruit") { Tool = "claude", Source = ColumnTrigger.Dashboard }, token);
        var store = CardStore.Runtime(workspace.Folder, "garden");
        var job = store.Board.Find(id)!;
        var files = Kugg.Dashboard.Features.Runners.RunnerStepFiles.Bundle(new(definition, job, definition.Steps["pack"], store, "garden"), job.BoardVersions["garden"]);
        var assignment = new StepAssignment("same-work", workspace.Id, workspace.Name, "garden", "garden",
            job.BoardVersions["garden"], id, "pack", job.Progress.Visit, ["worker"], 1, "lease-1", 600, "claude", null)
            { State = job, UsesRepository = false, Files = files };
        var agent = new WorkspaceAgent((_, _) => Task.FromResult(("Basket", "completed")));
        StepAssignment? other = null;
        if (change is "other-slot" or "unlimited")
        {
            var second = await Cards.CreateAsync(new(workspace.Folder, "garden", "Pick apples") { Tool = "claude", Source = ColumnTrigger.Dashboard }, token);
            var card = store.Board.Find(second)!;
            other = assignment with
            {
                Assignment = "another-work", Card = second, LeaseId = "other", State = card,
                Files = Kugg.Dashboard.Features.Runners.RunnerStepFiles.Bundle(new(definition, card, definition.Steps["pack"], store, "garden"), card.BoardVersions["garden"]),
            };
        }
        using var server = new Regrant(assignment, change, other);
        using var http = new HttpClient(server);
        var runner = new RemoteRunner(http, "http://localhost/", new ProcessRunner(), NullLogger.Instance)
        {
            MaxConcurrentSteps = change == "unlimited" ? null : 2,
            Agents = _ => agent, Clis = ["claude"], Team = true, RegistryPath = null, PulseEvery = TimeSpan.FromMinutes(1),
        };
        Assert.True(await runner.RunOnceAsync(0, token));
        Assert.True(await runner.RunOnceAsync(0, token));
        if (other != null) Assert.True(await runner.RunOnceAsync(0, token));
        string[] leases = other == null ? ["lease-1", "lease-2"] : ["lease-1", "other", "lease-2"];
        Assert.Equal(leases, server.Reports.Select(r => r.LeaseId));
        Assert.All(server.Reports, report => Assert.Null(report.Error));
        Assert.Equal(expectedCalls, agent.WorkingDirectories.Count);
    }

    [Fact]
    public async Task SeparateRunner_GivesTheAgentTheOwnersFiles()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        byte[] picture = [137, 80, 78, 71, 13, 10, 26, 10, 0, 255, 7];
        var workspace = Workspaces.Create("Files " + Guid.NewGuid().ToString("N"));
        var definition = BoardDefinition.Load(WriteCustomBoard(workspace, "garden", StepDefinition.RepositoryNone, ("pack", "done")));
        var upload = Kugg.Features.Attachments.JobAttachments.Save("shelf.png", picture);
        var id = await Cards.CreateAsync(new(workspace.Folder, "garden", "Pack like the picture") { Tool = "claude", Source = ColumnTrigger.Dashboard, Attachments = [upload.Id] }, token);
        var store = CardStore.Runtime(workspace.Folder, "garden");
        var job = store.Board.Find(id)!;
        var assignment = new StepAssignment("with-files", workspace.Id, workspace.Name, "garden", "garden",
            job.BoardVersions["garden"], id, "pack", job.Progress.Visit, ["worker"], 1, "lease-1", 600, "claude", null)
        {
            State = job, UsesRepository = false,
            Files = Kugg.Dashboard.Features.Runners.RunnerStepFiles.Bundle(new(definition, job, definition.Steps["pack"], store, "garden"), job.BoardVersions["garden"]),
        };
        string? path = null;
        byte[] seen = [];
        var agent = new WorkspaceAgent(async (options, stop) =>
        {
            var line = (await File.ReadAllLinesAsync(options.PromptFile, stop)).Single(l => l.EndsWith("/attachments/shelf.png", StringComparison.Ordinal));
            path = line[2..];
            seen = await File.ReadAllBytesAsync(path, stop);
            return ("Packed", "completed");
        });
        using var server = new Regrant(assignment, null, null);
        using var http = new HttpClient(server);
        var sut = new RemoteRunner(http, "http://localhost/", new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => agent, Clis = ["claude"], Team = true, RegistryPath = null, PulseEvery = TimeSpan.FromMinutes(1),
        };

        // Act
        await sut.RunOnceAsync(0, token);

        // Assert: the runner's own copy, not the server's file.
        Assert.Equal(picture, seen);
        Assert.False(path!.StartsWith(store.JobDirectory(id).Replace('\\', '/'), StringComparison.Ordinal));
        Assert.Null(Assert.Single(server.Reports).Error);
    }

    [Theory]
    [InlineData(null, "security, Pears", new[] { "Security", "Pears" })]
    [InlineData(null, null, null)]
    [InlineData("Payments", "Pears", new[] { "Payments" })]
    public async Task FirstStep_TagsTheCard_UnlessThePersonDid(string? own, string? written, string[]? expected)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Fruit " + Guid.NewGuid().ToString("N"));
        try
        {
            WriteCustomBoard(workspace, "garden", StepDefinition.RepositoryNone, ("pack", "done"));
            await Cards.CreateAsync(new(workspace.Folder, "garden", "Lock the shed")
                { Tool = "claude", Source = ColumnTrigger.Mcp, Tags = ["Security"] }, token);
            var id = await Cards.CreateAsync(new(workspace.Folder, "garden", "Fill basket")
                { Tool = "claude", Source = ColumnTrigger.Mcp, Tags = own == null ? [] : [own] }, token);
            var prompt = "";
            var agent = new WorkspaceAgent(async (options, stop) =>
            {
                prompt = await File.ReadAllTextAsync(options.PromptFile, stop);
                if (written != null) await File.WriteAllTextAsync(options.ReportFile + ".tags", written, stop);
                return ("Packed", "completed");
            });

            // Act
            var exit = await Cards.ExecuteAsync(new CardRequest(workspace.Folder, "garden", id) { Agents = agent }, TextWriter.Null, _ => { }, token);

            // Assert
            var sut = CardStore.Runtime(workspace.Folder, "garden").Board.Find(id)!;
            Assert.Equal(0, exit);
            Assert.Equal(expected, sut.Tags);
            Assert.Equal(own == null, prompt.Contains("The board already uses: Security.", StringComparison.Ordinal));
        }
        finally { TestWorkspace.DeleteDirectory(workspace.Folder); }
    }

    [Theory]
    [InlineData("CRATE", false, 1)]
    [InlineData("bulk", false, 2)]
    [InlineData("parcel\nbulk", false, 2)]
    [InlineData("bulk", true, 1)]
    [InlineData("ASK", false, 2)]
    public async Task CardTypeDecisionUsesOnlyOfferedTypesAndKeepsTheOwnersChoice(string answer, bool assigned, int expectedCalls)
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Fruit " + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = WriteCustomBoard(workspace, "garden", StepDefinition.RepositoryNone, ("pack", "done"));
            File.WriteAllText(Path.Combine(dir, "skills", "worker", "SKILL.md"),
                "---\nname: worker\ndescription: Pack fruit\naccess: read-only\ntools: Read, kugg_decide(card-type)\n---\nChoose packaging.\n");
            var folder = Directory.CreateDirectory(Path.Combine(dir, "card-types")).FullName;
            var file = Path.Combine(folder, "parcel.yaml");
            File.WriteAllText(file, """
                id: parcel
                name: Shipment
                aliases: [crate]
                fields:
                  - id: fruit
                    label: Contents
                    type: text
                    description: Which fruit is included?
                    fillAt: pack
                    writer: worker
                """);
            File.WriteAllText(Path.Combine(folder, "bulk.yaml"), "id: bulk\nname: Bulk\nfields: []\n");
            var text = assigned ? "crate: Fill basket" : "Fill basket";
            var id = await Cards.CreateAsync(new(workspace.Folder, "garden", text)
                { Tool = "claude", Model = "owner-model", Source = ColumnTrigger.Mcp }, token);
            var store = CardStore.Runtime(workspace.Folder, "garden");
            var calls = 0;
            var agent = new WorkspaceAgent(async (options, ct) =>
            {
                Assert.Equal("owner-model", options.Model);
                var prompt = await File.ReadAllTextAsync(options.PromptFile, ct);
                Assert.Equal(!assigned, prompt.Contains(options.ReportFile!.Replace('\\', '/') + ".type", StringComparison.Ordinal));
                var first = ++calls == 1;
                var ask = first && answer == "ASK";
                var selection = ask ? "bulk" : first ? answer : "parcel";
                await File.WriteAllTextAsync(options.ReportFile + ".type", selection, ct);
                return ask ? ("Which fruit?", "ASK") : ("## Contents\nPears", "completed");
            });
            var sut = new CardRequest(workspace.Folder, "garden", id) { Agents = agent };

            if (answer == "ASK")
            {
                Assert.Equal(2, await Cards.ExecuteAsync(sut, TextWriter.Null, _ => { }, token));
                var paused = store.Board.Find(id)!;
                Assert.Null(paused.Type);
                File.Delete(file);
                sut = sut with { Answer = "Pears", Guard = new(paused.Progress.Visit, null) };
            }
            Assert.Equal(0, await Cards.ExecuteAsync(sut, TextWriter.Null, _ => { }, token));

            Assert.Equal(expectedCalls, calls);
            var done = store.Board.Find(id)!;
            Assert.Equal("parcel", done.Type);
            Assert.Equal("Pears", Assert.Single(done.CardFields!).Text);
        }
        finally { TestWorkspace.DeleteDirectory(workspace.Folder); }
    }

    [Theory]
    [InlineData("feature", true, "feature")]
    [InlineData("parcel", true, "Crate")]
    [InlineData("preserved-fruit-shipment", false, "CRATE")]
    [Trait("Storage", "Regression")]
    public async Task CustomTypeFromPrefixOrMemberUsesTheSavedBoardAfterResuming(string type, bool prefix, string input)
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Fruit " + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = WriteCustomBoard(workspace, "garden", StepDefinition.RepositoryNone, ("pack", "done"));
            var step = Path.Combine(dir, "steps", "pack.yaml");
            File.AppendAllText(step, "retainBranch: true\ninstructions: ./instructions/packing.md\n");
            Directory.CreateDirectory(Path.Combine(dir, "instructions"));
            File.WriteAllText(Path.Combine(dir, "instructions", "packing.md"), "Choose the contents and pack the basket together.");
            var folder = Directory.CreateDirectory(Path.Combine(dir, "card-types")).FullName;
            var file = Path.Combine(folder, type + ".yaml");
            File.WriteAllText(file, $$"""
                id: {{type}}
                name: Shipment
                aliases: [crate]
                fields:
                  - id: fruit
                    label: Contents
                    type: text
                    description: Which fruit is included?
                    fillAt: pack
                    writer: worker
                """);
            var definition = BoardDefinition.Load(dir);
            Assert.Null(JobType.Parse("bug", definition));
            Assert.Null(JobType.Parse("unknown", definition));
            var text = prefix ? input + ": Fill basket" : "Fill basket";
            var id = await Cards.CreateAsync(new(workspace.Folder, "garden", text) { Tool = "claude", Source = ColumnTrigger.Mcp }, token);
            var store = CardStore.Runtime(workspace.Folder, "garden");
            var started = store.Board.Find(id)!;
            Assert.Equal("Fill basket", started.Title);
            Assert.Equal(prefix ? type : null, started.Type);
            var calls = 0;
            var agent = new WorkspaceAgent(async (options, ct) =>
            {
                Assert.False(store.Board.Find(id)!.AllowBranchDeletion);
                if (++calls == 1 && !prefix) return ("Which fruit?", "ASK");
                if (!prefix) await File.WriteAllTextAsync(options.ReportFile + ".type", input, ct);
                return ("## Contents\nPears", "completed");
            });
            var request = new CardRequest(workspace.Folder, "garden", id) { Agents = agent };
            if (!prefix)
            {
                Assert.Equal(2, await Cards.ExecuteAsync(request, TextWriter.Null, _ => { }, token));
                var paused = store.Board.Find(id)!;
                File.Delete(file);
                request = request with { Answer = "Pears", Guard = new(paused.Progress.Visit, null) };
            }
            Assert.Equal(0, await Cards.ExecuteAsync(request, TextWriter.Null, _ => { }, token));
            var done = store.Board.Find(id)!;
            Assert.Equal(type, done.Type);
            Assert.Equal("Pears", Assert.Single(done.CardFields!).Text);
            Assert.True(done.KeepPublishedBranch);
        }
        finally { TestWorkspace.DeleteDirectory(workspace.Folder); }
    }

    [Fact]
    public async Task OlderBoardWithUnpricedWorkPreservesAnswersAndRejectsStaleReplies()
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Fruit selection");
        var dir = WriteCustomBoard(workspace, "garden", StepDefinition.RepositoryNone, ("pick", "sort"), ("sort", "done"));
        File.AppendAllText(Path.Combine(dir, "board.yaml"), "maxCostUsd: 4\nmaxVisits: 12\n");
        var id = await Cards.CreateAsync(new(workspace.Folder, "garden", "Pick fruit") { Tool = "codex", Source = ColumnTrigger.Dashboard }, token);
        var store = CardStore.Runtime(workspace.Folder, "garden");
        var calls = 0;
        var agent = new WorkspaceAgent((_, _) => Task.FromResult(++calls switch
        {
            1 => ("Which fruit?", "ASK"),
            2 => ("Which size?", "ASK"),
            _ => ("Picked pears", "completed")
        }));
        var request = new CardRequest(workspace.Folder, "garden", id) { Agents = agent };
        Assert.Equal(2, await Cards.ExecuteAsync(request, TextWriter.Null, _ => { }, token));
        var first = store.Board.Find(id)!;
        var answer = request with { Answer = "Pears", AnsweredBy = "Eva", Guard = new(first.Progress.Visit, null) };
        Assert.Equal(2, await Cards.ExecuteAsync(answer, TextWriter.Null, _ => { }, token));
        var second = store.Board.Find(id)!;
        Assert.Contains("Which size?", second.Note);
        Assert.False(answer.Guard!.Matches(second));
        var reply = request with { Answer = "Large", Guard = new(second.Progress.Visit, null) };
        Assert.Equal(0, await Cards.ExecuteAsync(reply, TextWriter.Null, _ => { }, token));
        string FileText(string kind, Card card) => File.ReadAllText(Path.Combine(store.JobDirectory(id), $"{kind}-{card.Progress.Visit}.md"));
        Assert.Equal("Pears", FileText("response", first));
        Assert.Contains("Which size?", FileText("question", second));
        Assert.Equal("Large", FileText("response", second));
        var done = CardStore.Runtime(workspace.Folder, "garden").Board.Find(id)!;
        Assert.Equal("done", done.Stage);
        Assert.Equal(12, done.Progress.VisitLimit);
        var interactions = done.Interactions;
        Assert.Equal(["created", "answered", "answered"], interactions.Select(a => a.Action));
        Assert.Equal("Eva", interactions[1].Actor);
        Assert.Equal(first.Progress.Visit, interactions[1].Visit);
        Assert.Null(interactions[2].Actor);
        Assert.Equal(second.Progress.Visit, interactions[2].Visit);
        Assert.Equal(4, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASuggestedRejection_IsLookedAtAgainOnAnAnswerAndClosesOnCancel(bool cancel)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Fruit requests");
        var dir = WriteCustomBoard(workspace, "stall", StepDefinition.RepositoryNone, ("sort", "done"));
        var step = Path.Combine(dir, "steps", "sort.yaml");
        File.WriteAllText(step, File.ReadAllText(step).Replace("outcome: completed", "outcome: SORTED\n    when: It belongs here.")
            + "  - outcome: REJECT\n    when: It does not belong here.\n    to: rejected\n    approval:\n      mode: always\n      question: Answer to have it looked at again, or archive it.\n      onRework: sort\n");
        var id = await Cards.CreateAsync(new(workspace.Folder, "stall", "Sort pears") { Tool = "codex", Source = ColumnTrigger.Dashboard }, token);
        var store = CardStore.Runtime(workspace.Folder, "stall");
        var calls = 0;
        var prompt = "";
        var agent = new WorkspaceAgent((options, _) =>
        {
            prompt = File.ReadAllText(options.PromptFile);
            return Task.FromResult(++calls == 1 ? ("Out of scope", "REJECT") : ("Sorted", "SORTED"));
        });
        var request = new CardRequest(workspace.Folder, "stall", id) { Agents = agent };
        Assert.Equal(2, await Cards.ExecuteAsync(request, TextWriter.Null, _ => { }, token));
        var waiting = store.Board.Find(id)!;
        Assert.Equal(Stage.Rejected, waiting.Progress.Destination);
        var sut = request with { Guard = new(waiting.Progress.Visit, null) };

        // Act: a terminal and an MCP client answer without choosing rework.
        await Cards.ExecuteAsync(cancel ? sut with { Cancel = true } : sut with { Answer = "Pears belong here." }, TextWriter.Null, _ => { }, token);

        // Assert
        var card = store.Board.Find(id)!;
        Assert.Equal(cancel ? (Stage.Rejected, 1) : ("done", 2), (card.Stage, calls));
        Assert.NotNull(card.Ended);
        if (!cancel) Assert.Contains($"response-{waiting.Progress.Visit}.md", prompt);
    }

    [Fact]
    public async Task NamedResults_TransferOneTypedValueFromCombinedWorkAndRetryInvalidJson()
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Studio");
        var dir = WriteCustomBoard(workspace, "design", "none", ("explore", "assess"), ("assess", "done"));
        var source = Path.Combine(dir, "steps", "explore.yaml");
        File.WriteAllText(source, File.ReadAllText(source).Replace("  - skill: worker",
            "  - id: notes\n    skill: worker\n    output: Notes\n  - id: author\n    skill: worker\n    output: Design brief\n    format: object"));
        File.AppendAllText(Path.Combine(dir, "steps", "assess.yaml"), "inputs: ['result:Design brief']\n");
        var id = await Cards.CreateAsync(new(workspace.Folder, "design", "Check variants") { Tool = "claude", Source = ColumnTrigger.Dashboard }, token);
        var attempts = 0;
        var consumer = "";
        var agent = new WorkspaceAgent((opts, _) =>
        {
            if (Path.GetFileName(opts.ReportFile) == "author.md")
                return Task.FromResult((++attempts == 1 ? "[42]" : "{\"count\":42}", "completed"));
            if (Path.GetFileName(opts.ReportFile) == "notes.md") return Task.FromResult(("Not for review", "completed"));
            consumer = File.ReadAllText(opts.PromptFile);
            return Task.FromResult(("Checked", "completed"));
        });
        var request = new CardRequest(workspace.Folder, "design", id) { Agents = agent };
        Assert.Equal(0, await Cards.ExecuteAsync(request, TextWriter.Null, _ => { }, token));
        Assert.Equal(2, attempts);
        Assert.Contains("Design brief", consumer);
        Assert.Contains("worker.inputs.json", consumer);
        Assert.DoesNotContain("notes.receipt", consumer);
        var root = CardStore.Runtime(workspace.Folder, "design").JobDirectory(id);
        var values = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root, "visit-2", "worker.inputs.json")));
        Assert.Single(values.EnumerateObject());
        Assert.Equal(42, values.GetProperty("Design brief").GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task NamedResults_GuideExportAndMcpDescribeAnActionWithoutAnInheritedModel()
    {
        var workspace = Workspaces.Create("Field notes");
        var dir = WriteCustomBoard(workspace, "garden", "none", ("sort", "gather"), ("gather", "done"));
        var file = Path.Combine(dir, "steps", "gather.yaml");
        File.WriteAllText(file, File.ReadAllText(file).Replace("skill: worker", "id: notes\n    action: collect-reports\n    output: Findings") + "inputs: [sort]\n");
        var board = BoardDefinition.Load(dir);
        var markdown = BoardReadme.Render(board, "https://example.test/guide").Split("### gather").Last();
        Assert.Contains("collect-reports", markdown);
        Assert.Contains("Findings", markdown);
        Assert.DoesNotContain("inherited from the job", markdown);
        var map = JsonSerializer.SerializeToElement(Kugg.Dashboard.Features.Guide.GuideApi.StructureSteps(board), JsonSerializerOptions.Web);
        var step = map.EnumerateArray().Single(s => s.GetProperty("id").GetString() == "gather");
        Assert.Equal("sort", step.GetProperty("inputs")[0].GetString());
        Assert.Equal("Findings", step.GetProperty("agents")[0].GetProperty("output").GetString());
        Assert.Equal("collect-reports", step.GetProperty("agents")[0].GetProperty("action").GetString());
        await using var dashboard = await McpDashboard.StartAsync(workspace.Folder);
        var response = await dashboard.Client.CallToolAsync("get_step",
            new Dictionary<string, object?> { ["board"] = $"{workspace.Id}/garden", ["step"] = "gather" },
            cancellationToken: TestContext.Current.CancellationToken);
        var text = Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(response.Content)).Text;
        var detail = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.Equal("sort", detail.GetProperty("inputs")[0].GetString());
        Assert.Equal("Findings", detail.GetProperty("agents")[0].GetProperty("output").GetString());
        Assert.Equal("collect-reports", detail.GetProperty("agents")[0].GetProperty("action").GetString());
    }

    [Fact]
    public void NamedResults_DraftFollowsAnOutputRenameAndRejectsBrokenReferences()
    {
        var workspace = Workspaces.Create("Studio");
        var dir = WriteCustomBoard(workspace, "design", "none", ("draw", "compare"), ("compare", "done"));
        var source = Path.Combine(dir, "steps", "draw.yaml");
        var yaml = File.ReadAllText(source).Replace("skill: worker", "skill: worker\n    output: Concept");
        File.WriteAllText(source, yaml);
        var target = Path.Combine(dir, "steps", "compare.yaml");
        File.AppendAllText(target, "inputs: ['result:Concept']\n");
        var draft = new BoardDraft(workspace.Folder, "design");
        var open = draft.Open();
        var saved = draft.SaveText(open.Base, open.Model, "./steps/draw.yaml", yaml.Replace("Concept", "Prototype"));
        Assert.Null(saved.Problem);
        draft.Publish(saved.Base);
        Assert.Equal(["result:Prototype"], BoardDefinition.Load(dir).Steps["compare"].Inputs);
        var published = File.ReadAllText(target);
        File.WriteAllText(target, published.Replace("skill: worker", "skill: worker\n    output: Prototype"));
        Assert.Throws<InvalidDataException>(() => BoardDefinition.Load(dir));
        File.WriteAllText(target, published.Replace("result:Prototype", "result:Missing"));
        Assert.Throws<InvalidDataException>(() => BoardDefinition.Load(dir));
    }

    [Fact]
    public void NamedResults_RequireTheLatestCompleteVisitOnThisBoardAndFollowRenames()
    {
        var workspace = Workspaces.Create("Field notes");
        var dir = WriteCustomBoard(workspace, "garden", "none", ("pick", "label"), ("label", "done"));
        File.AppendAllText(Path.Combine(dir, "steps", "label.yaml"), "inputs: [pick]\n");
        var draft = new BoardDraft(workspace.Folder, "garden");
        var opened = draft.Open();
        var yaml = File.ReadAllText(Path.Combine(dir, "steps", "pick.yaml")).Replace("id: pick", "id: harvest");
        var saved = draft.SaveText(opened.Base, opened.Model, "./steps/pick.yaml", yaml);
        Assert.Null(saved.Problem);
        draft.Publish(saved.Base);
        var board = BoardDefinition.Load(dir);
        var step = board.Steps["label"];
        Assert.Equal(["harvest"], step.Inputs);
        var card = new Card { Id = "fruit", Title = "Fruit", Branch = "", Base = "", Workflow = new() { Workspace = "garden", Visit = 4 } };
        var task = new StepDelivery.MemberTask(board, card, step, step.Agents.Single(), Path.Combine(_root, "visit-4"));
        foreach (var visit in new[] { 1, 2, 3 })
        {
            card.Steps.Add(new() { Step = "worker", Outcome = "completed", Status = StepStatus.Done,
                WorkspaceRun = new(visit, "harvest", "Harvest", null, false, visit == 3 ? "other" : "garden") });
            var folder = Directory.CreateDirectory(Path.Combine(_root, $"visit-{visit}"));
            StepDelivery.SaveReceipt(Path.Combine(folder.FullName, "worker.receipt.json"), new("worker", "completed", $"notes {visit}"));
        }
        Assert.Equal("notes 2", StepDelivery.Results(task).Single().Report.Text);
        var latest = Path.Combine(_root, "visit-2", "worker.receipt.json");
        StepDelivery.SaveReceipt(latest, new("worker", "other", "Wrong outcome"));
        Assert.Throws<InvalidOperationException>(() => StepDelivery.Results(task).ToList());
        File.Delete(latest);
        Assert.Throws<InvalidOperationException>(() => StepDelivery.Results(task).ToList());
    }

    [Fact]
    public void NamedResults_OnlyAllowKnownActionsWithTheirWorkspace()
    {
        var workspace = Workspaces.Create("Field notes");
        var dir = WriteCustomBoard(workspace, "garden", "required", ("share", "done"));
        var path = Path.Combine(dir, "steps", "share.yaml");
        var yaml = File.ReadAllText(path).Replace("skill: worker", "id: link\n    action: github-open-change");
        File.WriteAllText(path, yaml.Replace("github-open-change", "arbitrary-command"));
        Assert.Throws<InvalidDataException>(() => BoardDefinition.Load(dir));
        File.WriteAllText(path, yaml + "repository: none\n");
        Assert.Throws<InvalidDataException>(() => BoardDefinition.Load(dir));
        File.WriteAllText(path, yaml.Replace("id: link", "id: link\n    skill: worker"));
        Assert.Throws<InvalidDataException>(() => BoardDefinition.Load(dir));
        File.WriteAllText(path, yaml);
        Assert.Equal("read-only", BoardDefinition.Load(dir).Steps["share"].Agents.Single().Access);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("label")]
    [InlineData("pick, pick")]
    public void NamedResults_RejectInvalidSources(string inputs)
    {
        var workspace = Workspaces.Create("Field notes");
        var dir = WriteCustomBoard(workspace, "garden", "none", ("pick", "label"), ("label", "done"));
        File.AppendAllText(Path.Combine(dir, "steps", "label.yaml"), $"inputs: [{inputs}]\n");
        Assert.Contains("Invalid input", Assert.Throws<InvalidDataException>(() => BoardDefinition.Load(dir)).Message);
    }

    [Fact]
    public void TrialPausesBeforeTheRecommendedDestinationEvenOnAutomaticRuns()
    {
        var workspace = Workspaces.Create("Studio");
        var dir = WriteCustomBoard(workspace, "canvas", "none", ("draw", "share"), ("share", "done"));
        File.AppendAllText(Path.Combine(dir, "steps", "draw.yaml"), "    approval: {mode: trial, onRework: draw, question: Confirm?}\n");
        var board = BoardDefinition.Load(dir);
        var job = new Card { Id = "123", Title = "Sketch", Branch = "", Base = "", Stage = "draw", AutoBuild = true, Workflow = new() { Workspace = "canvas" } };
        Workflow.FollowRoute(job, new(board, "canvas", new HashSet<string>()), board.Steps["draw"], new("completed", "Sketch attached"));
        Assert.Equal(Stage.NeedsHuman, job.Stage);
        Assert.Contains("Trial", job.Note);
        Assert.Contains("share", job.Note);
        Assert.Contains("Confirm?", job.Note);
        Assert.Contains("Sketch attached", job.Note);
        var saved = JsonSerializer.Deserialize<Card>(JsonSerializer.Serialize(job, BoardJson.Options), BoardJson.Options)!;
        Assert.Equal("draw", saved.Progress.Rework);
        Assert.Equal("share", saved.Progress.Destination);
        Workflow.Enter(saved, board, "canvas", saved.Progress.Destination!);
        Assert.Equal("share", saved.Stage);
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task NamedResults_CollectWithoutAnAgentAndResumeOnlyTheConsumer()
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Field notes");
        var dir = WriteCustomBoard(workspace, "garden", "none", ("gather-and-sort", "bundle"), ("bundle", "label"), ("label", "done"));
        var bundle = Path.Combine(dir, "steps", "bundle.yaml");
        File.WriteAllText(bundle, File.ReadAllText(bundle).Replace("skill: worker", "id: binder\n    action: collect-reports\n    output: Findings") + "inputs: [gather-and-sort]\n");
        File.AppendAllText(Path.Combine(dir, "steps", "label.yaml"), "inputs: [bundle]\n");
        var id = await Cards.CreateAsync(new(workspace.Folder, "garden", "Label plants") { Tool = "claude", Source = ColumnTrigger.Dashboard }, token);
        var store = CardStore.Runtime(workspace.Folder, "garden");
        var prompts = new List<string>();
        var agent = new WorkspaceAgent((opts, _) =>
        {
            prompts.Add(File.ReadAllText(opts.PromptFile));
            return Task.FromResult(("Private plant notes", prompts.Count is 2 or 3 ? "FAIL" : "completed"));
        });
        var request = new CardRequest(workspace.Folder, "garden", id) { Agents = agent };
        await Cards.ExecuteAsync(request, TextWriter.Null, _ => { }, token);
        Assert.Equal("label", store.Board.Find(id)!.FailedAt);
        Assert.Equal(0, await Cards.ExecuteAsync(request, TextWriter.Null, _ => { }, token));
        Assert.Equal("done", store.Board.Find(id)!.Stage);
        Assert.Equal(4, prompts.Count);
        Assert.Equal("Findings", Assert.Single(store.Board.Find(id)!.Steps, s => s.Step == "binder").WorkspaceRun!.ResultName);
        Assert.All(prompts.Skip(1), prompt =>
        {
            Assert.Contains("bundle", prompt);
            Assert.Contains("visit-2/binder.receipt.json", prompt.Replace('\\', '/'));
            Assert.DoesNotContain("Private plant notes", prompt);
            Assert.DoesNotContain("visit-1/", prompt.Replace('\\', '/'));
        });
        var receipt = Assert.Single(Directory.GetFiles(store.JobDirectory(id), "binder.receipt.json", SearchOption.AllDirectories));
        Assert.Contains("Private plant notes", StepDelivery.ReadReceipt(receipt)!.Text);
    }

    [Fact]
    public async Task InvalidAutomaticOutcome_RetriesFailsAndResumesOnlyTheFailedStep()
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Field notes");
        WriteCustomBoard(workspace, "garden", StepDefinition.RepositoryNone, ("gather-and-sort", "label"), ("label", "done"));
        var id = await Cards.CreateAsync(new(workspace.Folder, "garden", "Label plants") { Tool = "claude", Source = ColumnTrigger.Dashboard }, token);
        var store = CardStore.Runtime(workspace.Folder, "garden");
        var calls = 0;
        var agent = new WorkspaceAgent((_, _) => Task.FromResult(("Notes", ++calls is 2 or 3 ? "FAIL" : "completed")));
        var request = new CardRequest(workspace.Folder, "garden", id) { Agents = agent };
        await Cards.ExecuteAsync(request, TextWriter.Null, _ => { }, token);
        var failed = store.Board.Find(id)!;
        Assert.Equal(Stage.Failed, failed.Stage);
        Assert.Equal("label", failed.FailedAt);
        Assert.Contains("FAIL", failed.Note);
        Assert.Equal(3, calls);
        Assert.Equal(0, await Cards.ExecuteAsync(request, TextWriter.Null, _ => { }, token));
        Assert.Equal(4, calls);
        Assert.Equal("done", store.Board.Find(id)!.Stage);
    }

    [Fact]
    public async Task ForeignOwner_CannotBeReleasedWhileLocked_AndCanBeResumedAfterRelease()
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Orchard");
        WriteCustomBoard(workspace, "fruit", StepDefinition.RepositoryNone, ("pick-and-pack", "done"));
        var id = await Cards.CreateAsync(new(workspace.Folder, "fruit", "Pick apples") { Tool = "claude", Source = ColumnTrigger.Dashboard }, token);
        var store = CardStore.Runtime(workspace.Folder, "fruit");
        var card = store.Board.UpdateJob(id, job => job.Owner = new(1, DateTime.UtcNow, "retired-host"));
        using (CardStore.RunnerLease(store.JobDirectory(id)))
            Assert.False(CardStore.ReleaseOrphan(store, card, stopping: true));
        Assert.True(CardStore.ReleaseOrphan(store, card, stopping: true, confirmed: true));
        Assert.Null(store.Board.Find(id)!.Owner);
        Assert.Throws<InvalidOperationException>(() => CardStore.ReleaseOrphan(store, card, stopping: true, confirmed: true));
        var agent = new WorkspaceAgent((_, _) => Task.FromResult(("Basket", "completed")));
        Assert.Equal(0, await Cards.ExecuteAsync(new(workspace.Folder, "fruit", id) { Agents = agent }, TextWriter.Null, _ => { }, token));
    }

    [Fact]
    [Trait("Storage", "Regression")]
    public async Task RepolessBoard_RunsEndToEndWithoutGit_And_PreservesWorkspaceFilesAcrossRunners()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var workspace = Workspaces.Create("Enterprise Discovery");
        var folder = WriteCustomBoard(workspace, "discovery", StepDefinition.RepositoryNone, ("research", "synthesize"), ("synthesize", "done"));
        var producer = Path.Combine(folder, "steps", "research.yaml");
        File.WriteAllText(producer, File.ReadAllText(producer).Replace("skill: worker", "skill: worker\n    output: Findings"));
        File.AppendAllText(Path.Combine(folder, "steps", "synthesize.yaml"), "inputs: ['result:Findings']\n");
        var boardId = $"{workspace.Id}/discovery";

        await using var dashboard = await McpDashboard.StartAsync(workspace.Folder, runnerLease: TimeSpan.FromMinutes(1));
        using var http = new HttpClient();

        // Start a card via the dashboard HTTP API without any Git repository in the workspace.
        using var startResponse = await http.SendAsync(new HttpRequestMessage(HttpMethod.Post, dashboard.Server.Url + "api/workspace/run")
        {
            Headers = { { "Origin", dashboard.Server.Url.TrimEnd('/') }, { "X-Kugg-Dashboard", "workspace" } },
            Content = new StringContent(JsonSerializer.Serialize(new { workspace = boardId, request = "Evaluate market demand", tool = "claude", model = "claude-sonnet-5-5" }), System.Text.Encoding.UTF8, "application/json"),
        }, token);
        Assert.True(startResponse.StatusCode == HttpStatusCode.Accepted, $"{startResponse.StatusCode}: {await startResponse.Content.ReadAsStringAsync(token)}");

        var step = 0;
        string? seenFromStep1 = null;
        var agent = new WorkspaceAgent(async (opts, ct) =>
        {
            var n = Interlocked.Increment(ref step);
            if (n == 1)
            {
                await File.WriteAllTextAsync(Path.Combine(opts.WorkingDirectory, "notes.md"), "Market insight from step 1", ct);
                return ("Researched", "completed");
            }
            Assert.Contains("worker.inputs.json", File.ReadAllText(opts.PromptFile));
            var input = await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(opts.PromptFile)!, "worker.inputs.json"), ct);
            Assert.Equal("Researched", JsonSerializer.Deserialize<JsonElement>(input).GetProperty("Findings").GetString());
            seenFromStep1 = await File.ReadAllTextAsync(Path.Combine(opts.WorkingDirectory, "notes.md"), ct);
            return ("Synthesized", "completed");
        });
        var runner = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => agent, Clis = ["claude"], PulseEvery = TimeSpan.FromMilliseconds(100),
        };

        Assert.True(await runner.RunOnceAsync(20, token));
        Assert.True(await runner.RunOnceAsync(20, token));

        var store = CardStore.Runtime(workspace.Folder, "discovery");
        var deadline = DateTime.UtcNow.AddSeconds(15);
        Card? card = null;
        while (DateTime.UtcNow < deadline)
        {
            card = store.Board.Read().Jobs.SingleOrDefault();
            if (card?.Ended != null) break;
            await Task.Delay(50, token);
        }

        Assert.NotNull(card);
        Assert.Equal("done", card.Stage);
        Assert.Equal("", card.Branch);
        Assert.Equal("", card.Base);
        Assert.Null(card.Repo);
        Assert.Null(card.AwaitingRepositoryAt);
        Assert.Equal("Market insight from step 1", seenFromStep1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Category", "Smoke")]
    public async Task MixedSteps_UseCallerOrPauseAtFirstRequiredStep_AndResumeSavedVersion(bool fromCheckout)
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Studio");
        var dir = WriteCustomBoard(workspace, "canvas", "none", ("ignore", "sketch"), ("sketch", "paint"),
            ("paint", "describe"), ("describe", "frame"), ("frame", "done"));
        void Mode(string step, string mode)
        {
            var path = Path.Combine(dir, "steps", step + ".yaml");
            File.WriteAllText(path, File.ReadAllText(path).Replace("repository: none", $"repository: {mode}"));
        }
        Mode("ignore", "required\ndisabled: true");
        Mode("sketch", "optional");
        Mode("paint", "required");
        Mode("frame", "optional");
        File.AppendAllText(Path.Combine(dir, "skills", "worker", "SKILL.md"), "Git inputs [{{repo_root}}|{{branch}}|{{base}}]\n");
        var repo = Directory.CreateDirectory(Path.Combine(_root, "studio")).FullName;
        var git = new GitCli(new ProcessRunner());
        foreach (var cmd in new[] { "init -q -b main", "config user.name Test", "config user.email test@example.com",
            "commit -q --allow-empty -m base", "branch alternate" })
            Assert.True((await git.RunAsync(repo, cmd, token)).Succeeded, cmd);
        WorkspaceRepos.Add(workspace, repo);
        var visits = new List<(string Repo, string Branch, string Base, string Prompt)>();
        var agent = new WorkspaceAgent((opts, _) =>
        {
            visits.Add((opts.Environment["KUGG_REPO"], opts.Environment["KUGG_BRANCH"], opts.Environment["KUGG_BASE"],
                File.ReadAllText(opts.PromptFile)));
            return Task.FromResult(("Artwork", "completed"));
        });
        var store = CardStore.Runtime(workspace.Folder, "canvas");
        var args = new Dictionary<string, object?> { ["board"] = workspace.Id + "/canvas", ["request"] = "Create artwork", ["cli"] = "claude" };
        if (fromCheckout)
        {
            args["repo"] = repo;
            args["baseBranch"] = "alternate";
        }
        // The server itself has a checkout, even when the caller supplied none.
        await using (var dashboard = await McpDashboard.StartAsync(repo, agents: agent, ownRunner: true, firstLook: 10))
        {
            var result = await dashboard.Client.CallToolAsync("create_card", args, cancellationToken: token);
            Assert.NotEqual(true, result.IsError);
        }
        if (!fromCheckout)
        {
            var waiting = Assert.Single(store.Board.Read().Jobs);
            Assert.Equal((Stage.NeedsHuman, "paint", null), (waiting.Stage, waiting.AwaitingRepositoryAt, waiting.Repo));
            Assert.Null(waiting.Assignment);
            Assert.Single(visits);
            Mode("describe", "required"); // A restart must use the original snapshot.
            await using var restarted = await McpDashboard.StartAsync(repo, agents: agent, ownRunner: true, firstLook: 10);
            var result = await restarted.Client.CallToolAsync("answer_card", new Dictionary<string, object?>
            {
                ["board"] = workspace.Id + "/canvas", ["card"] = waiting.Id, ["answer"] = repo, ["visit"] = waiting.Progress.Visit,
            }, cancellationToken: token);
            Assert.NotEqual(true, result.IsError);
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (store.Board.Find(waiting.Id)?.Ended == null && DateTime.UtcNow < deadline)
                await Task.Delay(50, token);
        }
        var card = Assert.Single(store.Board.Read().Jobs);
        Assert.True(card.Stage == "done", card.Note);
        Assert.Equal(repo, card.Repo);
        Assert.Equal(fromCheckout ? "alternate" : "main", card.Base);
        Assert.Equal(4, visits.Count);
        for (var i = 0; i < visits.Count; i++)
        {
            var useGit = i == 0 ? fromCheckout : i != 2;
            var visit = visits[i];
            Assert.Equal(useGit ? (repo, card.Branch, card.Base) : ("", "", ""), (visit.Repo, visit.Branch, visit.Base));
            Assert.Equal(!useGit, visit.Prompt.Contains("Git inputs [||]", StringComparison.Ordinal));
            Assert.Equal(useGit ? card.Worktree : Path.Combine(store.JobDirectory(card.Id), "workspace"), agent.WorkingDirectories[i]);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TakeoverAndRepositoryAnswerFollowTheCardAcrossBoards(bool fromCheckout)
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Stages");
        WriteCustomBoard(workspace, "ideas", "none", ("draw", "workspace/craft"));
        WriteCustomBoard(workspace, "craft", "required", ("shape", "done"));
        var repo = Directory.CreateDirectory(Path.Combine(_root, "craft")).FullName;
        var git = new GitCli(new ProcessRunner());
        foreach (var cmd in new[] { "init -q -b trunk", "config user.name Test", "config user.email test@example.com", "commit -q --allow-empty -m base" })
            Assert.True((await git.RunAsync(repo, cmd, token)).Succeeded, cmd);
        WorkspaceRepos.Add(workspace, repo);
        var id = await Cards.CreateAsync(new(workspace.Folder, "ideas", "A bowl")
            { AwaitingTakeover = true, Source = ColumnTrigger.Dashboard }, token);
        // The receiving board has a different card with the very same local ID.
        var other = await Cards.CreateAsync(new(workspace.Folder, "craft", "A bowl")
            { AwaitingTakeover = true, Source = ColumnTrigger.Dashboard }, token);
        Assert.Equal(id, other);
        var agent = new WorkspaceAgent((_, _) => Task.FromResult(("Bowl", "completed")));
        await using var server = await McpDashboard.StartAsync(repo, agents: agent, ownRunner: true, firstLook: 10);
        var result = await server.Client.CallToolAsync("take_over_card", new Dictionary<string, object?>
        {
            ["board"] = workspace.Id + "/ideas", ["card"] = id, ["repo"] = fromCheckout ? repo : null, ["cli"] = "claude",
        }, cancellationToken: token);
        Assert.NotEqual(true, result.IsError);
        var store = CardStore.Runtime(workspace.Folder, "ideas");
        if (!fromCheckout)
        {
            var waiting = store.Board.Find(id)!;
            Assert.Equal("shape", waiting.AwaitingRepositoryAt);
            var answer = await server.Client.CallToolAsync("answer_card", new Dictionary<string, object?>
            {
                ["board"] = workspace.Id + "/craft", ["card"] = id + "~ideas", ["answer"] = repo,
                ["visit"] = waiting.Progress.Visit,
            }, cancellationToken: token);
            Assert.NotEqual(true, answer.IsError);
        }
        Assert.True(CardStore.Runtime(workspace.Folder, "craft").Board.Find(other)!.AwaitingTakeover);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (store.Board.Find(id)?.Ended == null && DateTime.UtcNow < deadline)
            await Task.Delay(50, token);
        var card = store.Board.Find(id)!;
        Assert.Equal(("done", repo, "trunk"), (card.Stage, card.Repo, card.Base));
        Assert.NotNull(card.Worktree);
        Assert.Equal([Path.Combine(store.JobDirectory(id), "workspace"), card.Worktree], agent.WorkingDirectories);
    }

    [Fact]
    public async Task HandoffFromRepolessBoardToGitBoard_WaitsForRepository_Then_RunsInAssignedRepo()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var workspace = Workspaces.Create("Discovery To Code");
        WriteCustomBoard(workspace, "discovery", StepDefinition.RepositoryNone, ("analyze", "workspace/delivery"));
        WriteCustomBoard(workspace, "delivery", StepDefinition.RepositoryRequired, ("build", "done"));

        // Create a git repository separately (not initially added to the workspace so the handoff pauses to ask).
        var repo = Path.Combine(_root, "service");
        Directory.CreateDirectory(repo);
        var git = new GitCli(new ProcessRunner());
        foreach (var cmd in new[] { "init -q -b main", "config user.name Test", "config user.email test@example.com", "commit -q --allow-empty -m base" })
            Assert.True((await git.RunAsync(repo, cmd, token)).Succeeded, cmd);

        string? activeBranch = null, deliveryPrompt = null;
        var agent = new WorkspaceAgent(async (opts, ct) =>
        {
            if (File.Exists(Path.Combine(opts.WorkingDirectory, ".git")))
            {
                activeBranch = (await git.RunAsync(opts.WorkingDirectory, "branch --show-current", ct)).Output.Trim();
                deliveryPrompt = await File.ReadAllTextAsync(opts.PromptFile, ct);
            }
            else
                await File.WriteAllTextAsync(Path.Combine(opts.WorkingDirectory, "draft.md"), "Original", ct);
            return ("Done in " + opts.WorkingDirectory, "completed");
        });
        var id = await Cards.CreateAsync(new(workspace.Folder, "discovery", "Turn discovery into code") { Tool = "claude", Source = ColumnTrigger.Dashboard }, token);

        var paused = await Cards.ExecuteAsync(new(workspace.Folder, "discovery", id) { Agents = agent }, TextWriter.Null, _ => { }, token);
        var waiting = CardStore.Runtime(workspace.Folder, "discovery").Board.Find(id)!;
        Assert.True(paused == 2, $"Expected 2 (NeedsHuman), got {paused}. Stage={waiting.Stage}, Note={waiting.Note}");
        Assert.Equal(Stage.NeedsHuman, waiting.Stage);
        Assert.NotNull(waiting.AwaitingRepositoryAt);
        Assert.Equal("delivery", waiting.Workflow?.CurrentWorkspace);
        Assert.Null(activeBranch);

        // Assign the repository and resume: card should now get a Git branch + worktree and finish.
        WorkspaceRepos.Add(workspace, repo);
        var finished = await Cards.ExecuteAsync(new(workspace.Folder, "delivery", id)
        {
            Agents = agent, Answer = repo, Guard = new(waiting.Progress.Visit, null),
        }, TextWriter.Null, _ => { }, token);
        Assert.Equal(0, finished);

        var completed = CardStore.Runtime(workspace.Folder, "discovery").Board.Find(id)!;
        Assert.Equal("done", completed.Stage);
        Assert.StartsWith("workspace/discovery/", completed.Branch);
        Assert.Equal("main", completed.Base);
        Assert.Equal(2, agent.WorkingDirectories.Count);
        Assert.Equal(completed.Branch, activeBranch);
        var source = agent.WorkingDirectories.First();
        Assert.Contains(source.Replace('\\', '/'), deliveryPrompt);
        Assert.Equal("Original", File.ReadAllText(Path.Combine(source, "draft.md")));
        Assert.False(File.Exists(Path.Combine(completed.Worktree!, "draft.md")));
    }

    [Fact]
    public async Task ACardWithoutARepositoryContinuesWithFiles_When_ThePersonChoosesTo()
    {
        // Arrange: the second board's steps want a repository, and the workspace has none.
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var workspace = Workspaces.Create("Files Only");
        WriteCustomBoard(workspace, "discovery", StepDefinition.RepositoryNone, ("analyze", "workspace/delivery"));
        WriteCustomBoard(workspace, "delivery", StepDefinition.RepositoryRequired, ("build", "check"), ("check", "done"));
        var agent = new WorkspaceAgent((_, _) => Task.FromResult(("Done", "completed")));
        var id = await Cards.CreateAsync(new(workspace.Folder, "discovery", "Write a report") { Tool = "claude", Source = ColumnTrigger.Dashboard }, token);
        await Cards.ExecuteAsync(new(workspace.Folder, "discovery", id) { Agents = agent }, TextWriter.Null, _ => { }, token);
        var store = CardStore.Runtime(workspace.Folder, "discovery");
        var waiting = store.Board.Find(id)!;
        Assert.Contains(CardRepository.WithoutRepository, waiting.Note);

        // Act
        var finished = await Cards.ExecuteAsync(new(workspace.Folder, "delivery", id)
        {
            Agents = agent, Answer = "Continue without a repository.", Guard = new(waiting.Progress.Visit, null),
        }, TextWriter.Null, _ => { }, token);

        // Assert: it is asked once, the finished step is not repeated and every step works in the card's own folder.
        Assert.Equal(0, finished);
        var card = store.Board.Find(id)!;
        Assert.Equal(("done", "", null), (card.Stage, card.Branch, card.Repo));
        Assert.Equal(Enumerable.Repeat(Path.Combine(store.JobDirectory(id), "workspace"), 3), agent.WorkingDirectories);
    }

    [Theory]
    [InlineData("local", false, true)]
    [InlineData("local", true, false)]
    [InlineData("origin", false, false)]
    [InlineData("origin", true, false)]
    public async Task BranchPublication_DirectExecutionChecksTheDeclaredEnvironmentBeforeAgentStart(string mode, bool origin, bool allowed)
    {
        using var sample = await SampleRepository.CreateAsync(("draft", "done"));
        var token = TestContext.Current.CancellationToken;
        if (origin)
        {
            var git = new GitCli(new ProcessRunner());
            Assert.True((await git.RunAsync(sample.Repo, "remote add origin ../unavailable.git", token)).Succeeded);
            WorkspaceRepos.Add(sample.Workspace, sample.Repo);
        }
        var file = Path.Combine(Workspaces.BoardFolder(sample.Workspace, "sample"), "steps", "draft.yaml");
        File.AppendAllText(file, $"\npublication: {mode}\n");
        var id = await Cards.CreateAsync(new(sample.Repo, "sample", "Draft") { Tool = "claude", Source = ColumnTrigger.Mcp }, token);
        var agent = new WorkspaceAgent((_, _) => Task.FromResult(("Draft complete", "completed")));
        await Cards.ExecuteAsync(new(sample.Repo, "sample", id) { Agents = agent }, TextWriter.Null, _ => { }, token);
        var card = sample.Card(id);
        Assert.Equal(allowed ? "done" : Stage.Failed, card.Stage);
        Assert.Equal(allowed ? 1 : 0, agent.WorkingDirectories.Count);
        if (!allowed) Assert.Contains("publication", card.Note, StringComparison.OrdinalIgnoreCase);
        Assert.Null(card.PublishedHead);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("origin")]
    [InlineData("local")]
    public async Task ReadOnlyStepWithoutCommits_DoesNotPushRemoteBranch(string? publication)
    {
        using var sample = await SampleRepository.CreateAsync(("inspect", "done"));
        var step = Path.Combine(Workspaces.BoardFolder(sample.Workspace, "sample"), "steps", "inspect.yaml");
        File.WriteAllText(step, File.ReadAllText(step).Replace("    instructions:", "    access: read-only\n    instructions:"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var remote = Path.Combine(sample.Root, "origin.git");
        if (publication != null) File.AppendAllText(step, $"\npublication: {publication}\n");
        foreach (var cmd in new[] { $"clone --bare . \"{remote}\"", $"remote add origin \"{remote}\"" })
            Assert.True((await git.RunAsync(sample.Repo, cmd, token)).Succeeded);
        WorkspaceRepos.Add(sample.Workspace, sample.Repo);

        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        using var http = new HttpClient();
        var card = await Cards.CreateAsync(new(sample.Repo, "sample", "Inspect code only") { Tool = "claude", Source = ColumnTrigger.Mcp }, token);
        var execution = Task.Run(() => Cards.ExecuteAsync(new(sample.Repo, "sample", card) { Steps = dashboard.Server.Queue }, TextWriter.Null, _ => { }, token), token);

        var agent = new WorkspaceAgent((_, _) => Task.FromResult(("Looks good", "completed")));
        var runner = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => agent, Clis = ["claude"], PulseEvery = TimeSpan.FromMilliseconds(100),
        };
        Assert.True(await runner.RunOnceAsync(20, token));

        await execution.WaitAsync(TimeSpan.FromSeconds(15), token);
        var done = sample.Card(card);
        Assert.Null(done.PublishedHead);
        Assert.False((await git.RunAsync(remote, $"rev-parse --verify refs/heads/{done.Branch}", token)).Succeeded);
        if (publication == "local")
        {
            Assert.Null(done.Ended);
            Assert.Equal(Stage.Failed, done.Stage);
            Assert.Contains("without an origin", done.Note);
            Assert.Empty(agent.WorkingDirectories);
            return;
        }
        Assert.NotNull(done.Ended);
        Assert.Equal("done", done.Stage);
        Assert.Equal("read-only", Assert.Single(done.Steps).Access);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelCard_DeletesRemoteBranch_And_OpenPrPreservesRemoteBranch(bool cancelPr)
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        File.AppendAllText(Path.Combine(BoardFolders.DirectoryFor(sample.Repo, "sample"), "steps", "work.yaml"), "retainBranch: false\n");
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var remote = Path.Combine(sample.Root, "origin.git");
        foreach (var cmd in new[] { $"clone --bare . \"{remote}\"", $"remote add origin \"{remote}\"" })
            Assert.True((await git.RunAsync(sample.Repo, cmd, token)).Succeeded);

        var branch = new RunnerBranch(git);
        var store = CardStore.Runtime(sample.Repo, "sample");

        // 1. Cancelled card: remote branch must be deleted.
        var cancelId = await Cards.CreateAsync(new(sample.Repo, "sample", "Abort this work") { Tool = "claude", Source = ColumnTrigger.Mcp }, token);
        var cancelCard = store.Board.Find(cancelId)!;
        var start = Assert.IsType<string>(await branch.PrepareAsync(sample.Repo, cancelCard, token));
        var cancelTree = StepRunner.Worktree(cancelCard);
        await File.WriteAllTextAsync(Path.Combine(cancelTree, "draft.txt"), "wip", token);
        Assert.True((await git.RunAsync(cancelTree, "add draft.txt", token)).Succeeded);
        Assert.True((await git.RunAsync(cancelTree, "commit -m wip", token)).Succeeded);
        var head = Assert.IsType<string>(await branch.StageAsync(sample.Repo, cancelCard, start, "a1", token));
        await branch.PublishAsync(sample.Repo, cancelCard, "a1", head, token);
        store.Board.UpdateJob(cancelId, j => j.PublishedHead = head);
        Assert.True((await git.RunAsync(remote, $"rev-parse --verify refs/heads/{cancelCard.Branch}", token)).Succeeded);

        var code = await Cards.ExecuteAsync(new(sample.Repo, "sample", cancelId) { Cancel = true }, TextWriter.Null, _ => { }, token);
        Assert.Equal(0, code);
        Assert.False((await git.RunAsync(remote, $"rev-parse --verify refs/heads/{cancelCard.Branch}", token)).Succeeded);

        // An open PR still needs its remote branch when its card is cancelled or finishes.
        var prId = await Cards.CreateAsync(new(sample.Repo, "sample", "Ship via PR") { Tool = "claude", Source = ColumnTrigger.Mcp }, token);
        var prCard = store.Board.Find(prId)!;
        var prStart = Assert.IsType<string>(await branch.PrepareAsync(sample.Repo, prCard, token));
        var prTree = StepRunner.Worktree(prCard);
        await File.WriteAllTextAsync(Path.Combine(prTree, "feature.txt"), "pr", token);
        Assert.True((await git.RunAsync(prTree, "add feature.txt", token)).Succeeded);
        Assert.True((await git.RunAsync(prTree, "commit -m feature", token)).Succeeded);
        var prHead = Assert.IsType<string>(await branch.StageAsync(sample.Repo, prCard, prStart, "a2", token));
        await branch.PublishAsync(sample.Repo, prCard, "a2", prHead, token);
        prCard = store.Board.UpdateJob(prId, j =>
        {
            j.PublishedHead = prHead;
            if (!cancelPr) { j.Stage = "done"; j.Ended = DateTimeOffset.UtcNow; }
            // Exercise both the current report protocol and a card saved in the legacy format.
            if (cancelPr) ReportMilestones.Record(j, "Milestone: pr.created https://example.org/pr/42 ?");
            else j.PullRequest = new PullRequestReference(42, "https://example.org/pr/42", prHead, "active");
        });

        if (cancelPr)
            Assert.Equal(0, await Cards.ExecuteAsync(new(sample.Repo, "sample", prId) { Cancel = true }, TextWriter.Null, _ => { }, token));
        else
            await new CardWorktrees(store, git).ReleaseAsync(prCard, remote: false);
        Assert.True((await git.RunAsync(remote, $"rev-parse --verify refs/heads/{prCard.Branch}", token)).Succeeded);
    }

    [Theory]
    [InlineData("merged", false)]
    [InlineData("done", true)]
    [InlineData("done", null)]
    [InlineData("done", false, "approval")]
    [InlineData("done", false, "summary")]
    public async Task HeadlessDeliveryCleansUpWithoutChangingTheDevelopersFiles(string terminal, bool? retain, string? finish = null)
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var workspace = Workspaces.Create("Headless " + Guid.NewGuid().ToString("N"));
        var folder = WriteCustomBoard(workspace, "delivery", StepDefinition.RepositoryRequired, ("pack", "ship"), ("ship", terminal));
        var manifest = Path.Combine(folder, "board.yaml");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("states: [done,", $"states: [{terminal},"));
        var pack = Path.Combine(folder, "steps", "pack.yaml");
        var ship = Path.Combine(folder, "steps", "ship.yaml");
        if (finish == "approval") File.AppendAllText(ship, "    approval: {mode: always, question: 'Accept delivery?'}\n");
        if (finish == "summary") File.AppendAllText(ship, "repository: none\n");
        if (retain.HasValue)
        {
            File.AppendAllText(pack, "retainBranch: false\n");
            File.AppendAllText(ship, retain.Value ? "retainBranch: true\n" : "retainBranch: false\n");
        }
        // External runner's own checkout + bare remote (server workspace folder itself has NO .git).
        var remote = Path.Combine(_root, "origin.git");
        var runnerRepo = Path.Combine(_root, "runner-checkout");
        Directory.CreateDirectory(runnerRepo);
        var git = new GitCli(new ProcessRunner());
        foreach (var cmd in new[] { "init -q -b main", "config user.name Runner", "config user.email runner@example.com", "commit -q --allow-empty -m base", $"clone --bare . \"{remote}\"", $"remote add origin \"{remote}\"" })
            Assert.True((await git.RunAsync(runnerRepo, cmd, token)).Succeeded, cmd);

        Assert.True((await git.RunAsync(runnerRepo, "fetch origin", token)).Succeeded);
        Assert.True((await git.RunAsync(runnerRepo, "branch --set-upstream-to origin/main", token)).Succeeded);
        var original = (await git.RunAsync(runnerRepo, "rev-parse HEAD", token)).Output;
        await using var dashboard = await McpDashboard.StartAsync(workspace.Folder, runnerLease: TimeSpan.FromMinutes(1));
        using var http = new HttpClient();
        var repoAddress = RepoAddress.Of(runnerRepo)!;

        // Create card directly in headless workspace folder with origin pointing to runner's repo.
        var cardId = await Cards.CreateAsync(new(workspace.Folder, "delivery", "Build on headless server")
        {
            Tool = "claude", Source = ColumnTrigger.Mcp, Runners = true,
            Origin = new("main", "Runner", repoAddress),
        }, token);
        if (retain == null)
        {
            // An older edited board had neither setting. A subsequent edit cannot change this card's frozen steps.
            File.AppendAllText(pack, "retainBranch: false\n");
            File.AppendAllText(ship, "retainBranch: false\n");
        }
        var running = Task.Run(() => Cards.ExecuteAsync(new(workspace.Folder, "delivery", cardId) { Steps = dashboard.Server.Queue }, TextWriter.Null, _ => { }, token), token);

        var step = 0;
        var observed = new List<(string Head, string Content)>();
        string? runnerWorktree = null;
        var agent = new WorkspaceAgent(async (opts, ct) =>
        {
            if (finish == "summary" && step == 1) return ("Summary", "completed");
            runnerWorktree = opts.WorkingDirectory;
            if (step >= 2)
            {
                observed.Add(((await git.RunAsync(opts.WorkingDirectory, "rev-parse HEAD", ct)).Output,
                    File.ReadAllText(Path.Combine(opts.WorkingDirectory, "out.txt"))));
                return ("OK", "completed");
            }
            if (Interlocked.Increment(ref step) == 1)
            {
                await File.WriteAllTextAsync(Path.Combine(opts.WorkingDirectory, "out.txt"), "built", ct);
                Assert.True((await git.RunAsync(opts.WorkingDirectory, "add out.txt", ct)).Succeeded);
                Assert.True((await git.RunAsync(opts.WorkingDirectory, "commit -m built", ct)).Succeeded);
                if (finish == "summary")
                    Assert.True((await git.RunAsync(opts.WorkingDirectory, "push origin HEAD:refs/heads/main", ct)).Succeeded);
            }
            else
            {
                // Simulate the hosting provider advancing main, without changing the personal checkout.
                Assert.True((await git.RunAsync(opts.WorkingDirectory, "push origin HEAD:refs/heads/main", ct)).Succeeded);
            }
            return ("OK", "completed");
        });
        using var log = new RecordingLogger();
        var runner = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), log)
        {
            Agents = _ => agent, Clis = ["claude"], Checkouts = [runnerRepo], PulseEvery = TimeSpan.FromMilliseconds(100),
        };

        Assert.True(await runner.RunOnceAsync(20, token));
        var mid = CardStore.Runtime(workspace.Folder, "delivery").Board.Find(cardId)!;
        Assert.NotNull(mid.PublishedHead);
        Assert.True((await git.RunAsync(remote, $"rev-parse --verify refs/heads/{mid.Branch}", token)).Succeeded);

        // Run step 2: card finishes -> headless server enqueues cleanup -> next poll drains it.
        Assert.True(await runner.RunOnceAsync(20, token));
        if (finish == "approval")
        {
            Assert.Equal(2, await running.WaitAsync(TimeSpan.FromSeconds(15), token));
            var paused = CardStore.Runtime(workspace.Folder, "delivery").Board.Find(cardId)!;
            Assert.Equal(Stage.NeedsHuman, paused.Stage);
            running = Cards.ExecuteAsync(new(workspace.Folder, "delivery", cardId)
            {
                Steps = dashboard.Server.Queue, Answer = "Approved", Guard = new(paused.Progress.Visit, null)
            }, TextWriter.Null, _ => { }, token);
        }
        try { await running.WaitAsync(TimeSpan.FromSeconds(15), token); }
        catch (TimeoutException)
        {
            var stalled = CardStore.Runtime(workspace.Folder, "delivery").Board.Find(cardId)!;
            var output = TestContext.Current.TestOutputHelper;
            output?.WriteLine($"Stage {stalled.Stage}, visit {stalled.Progress.Visit}, attempt {stalled.Assignment?.Attempt}, calls {step}");
            foreach (var entry in log.Entries) output?.WriteLine($"{entry.Message} {entry.Error}");
            throw;
        }
        var delivered = Path.Combine(runnerRepo, "out.txt");
        Assert.False(File.Exists(delivered));
        var draft = Path.Combine(runnerRepo, "notes.txt");
        File.WriteAllText(draft, "personal notes");
        // Resuming an approval may already have released the worktree on this machine.
        if (Directory.Exists(runnerWorktree)) Assert.True(await runner.RunOnceAsync(5, token));
        Assert.Equal("personal notes", File.ReadAllText(draft));

        Assert.Equal(retain ?? true, (await git.RunAsync(remote, $"rev-parse --verify refs/heads/{mid.Branch}", token)).Succeeded);
        Assert.False(Directory.Exists(runnerWorktree!));
        var finished = CardStore.Runtime(workspace.Folder, "delivery").Board.Find(cardId)!;
        Assert.Equal(terminal, finished.Stage);
        Assert.False(File.Exists(delivered));
        Assert.Equal(original, (await git.RunAsync(runnerRepo, "rev-parse HEAD", token)).Output);
        Assert.Equal("built", (await git.RunAsync(remote, "show main:out.txt", token)).Output.Trim());

        if (terminal != "merged") return;
        // A second developer advances main without updating the runner's tracking refs.
        var peer = Path.Combine(_root, "peer");
        Assert.True((await git.RunAsync(_root, "clone origin.git peer", token)).Succeeded);
        File.WriteAllText(Path.Combine(peer, "out.txt"), "latest");
        foreach (var command in new[] { "config user.name Peer", "config user.email peer@example.com", "commit -am latest", "push origin main" })
            Assert.True((await git.RunAsync(peer, command, token)).Succeeded, command);
        var latest = (await git.RunAsync(remote, "rev-parse main", token)).Output;
        Assert.NotEqual(latest, (await git.RunAsync(runnerRepo, "rev-parse origin/main", token)).Output);

        var next = await Cards.CreateAsync(new(workspace.Folder, "delivery", "Check the latest delivery")
        {
            Tool = "claude", Source = ColumnTrigger.Mcp, Runners = true, Origin = new("main", "Runner", repoAddress),
        }, token);
        var execution = Cards.ExecuteAsync(new(workspace.Folder, "delivery", next) { Steps = dashboard.Server.Queue }, TextWriter.Null, _ => { }, token);
        Assert.True(await runner.RunOnceAsync(20, token));
        Assert.True(await runner.RunOnceAsync(20, token));
        Assert.Equal(0, await execution.WaitAsync(TimeSpan.FromSeconds(15), token));
        if (Directory.Exists(runnerWorktree)) Assert.True(await runner.RunOnceAsync(5, token));
        Assert.False(Directory.Exists(runnerWorktree));
        Assert.Equal(2, observed.Count);
        Assert.All(observed, actual => Assert.Equal((latest, "latest"), actual));
        Assert.Equal(original, (await git.RunAsync(runnerRepo, "rev-parse HEAD", token)).Output);
        Assert.False(File.Exists(delivered));
        Assert.Equal("personal notes", File.ReadAllText(draft));
    }

    [Theory]
    [InlineData(true, "none")]
    [InlineData(false, "optional")]
    public async Task CliOutsideWorkspaceCreatesAnUnboundCard(bool local, string mode)
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Orchard " + Guid.NewGuid().ToString("N"));
        WriteCustomBoard(workspace, "garden", mode, ("observe", "done"));
        var agent = new WorkspaceAgent((_, _) => Task.FromResult(("Observed", "completed")));
        await using var dashboard = await McpDashboard.StartAsync(workspace.Folder, local ? agent : null,
            runnerLease: TimeSpan.FromMinutes(2), ownRunner: local, firstLook: local ? 5 : 0);
        using var http = new HttpClient();
        var client = new KuggServerClient(http, dashboard.Server.Url);
        var boards = await client.GetBoardsAsync(cancellationToken: token);
        var board = boards.SafeRepos.Single(b => b.Id == $"{workspace.Id}/garden");
        var request = RunCommand.BuildCreateRequest(board, "Observe", new RunSettings { Cli = "claude" },
            new("/elsewhere", "https://example.com/unrelated.git", "topic", local ? null : "Pat"));
        var turn = await client.CreateCardAsync(request, token);
        var job = CardStore.Runtime(workspace.Folder, "garden").Board.Find(turn.Card)!;
        Assert.Null(job.Repo);
        Assert.True(string.IsNullOrEmpty(job.Base));
        if (local) Assert.Equal("done", job.Stage);
        else Assert.Equal("Pat", job.StartedBy);
    }

    [Fact]
    public async Task McpCreateCard_OnRepolessBoard_WorksWithOwnRunner_And_PreservesStarterWithoutRepo()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var workspace = Workspaces.Create("Zero Git Workspace");
        WriteCustomBoard(workspace, "discovery", StepDefinition.RepositoryNone, ("analyze", "done"));
        var boardId = $"{workspace.Id}/discovery";

        var agent = new WorkspaceAgent((_, _) => Task.FromResult(("Discovery complete", "completed")));
        await using var dashboard = await McpDashboard.StartAsync(workspace.Folder, agents: agent, ownRunner: true, firstLook: 0);

        // 1. Only the step describes its Git requirement.
        var boardsResult = await dashboard.Client.CallToolAsync("list_boards", new Dictionary<string, object?>(), cancellationToken: token);
        var boardsJson = string.Concat(boardsResult.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
        using (var doc = JsonDocument.Parse(boardsJson))
        {
            var entry = doc.RootElement.EnumerateArray().Single(e => e.GetProperty("id").GetString() == boardId);
            Assert.False(entry.TryGetProperty("usesRepository", out _));
            Assert.False(entry.TryGetProperty("repository", out _));
            Assert.Equal(workspace.Id, entry.GetProperty("workspace").GetString());
        }
        var detail = await dashboard.Client.CallToolAsync("get_step", new Dictionary<string, object?>
        {
            ["board"] = boardId, ["step"] = "analyze",
        }, cancellationToken: token);
        using var step = JsonDocument.Parse(string.Concat(detail.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text)));
        Assert.Equal("none", step.RootElement.GetProperty("repository").GetString());

        // 2. create_card with no repo runs to completion via the unified OwnRunner.
        var created = await dashboard.Client.CallToolAsync("create_card", new Dictionary<string, object?>
        {
            ["board"] = boardId,
            ["request"] = "Research enterprise roadmap",
            ["cli"] = "claude",
        }, cancellationToken: token);
        var createdJson = string.Concat(created.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
        Assert.DoesNotContain("Invalid repository", createdJson);

        var store = CardStore.Runtime(workspace.Folder, "discovery");
        var deadline = DateTime.UtcNow.AddSeconds(15);
        Card? card = null;
        while (DateTime.UtcNow < deadline)
        {
            card = store.Board.Read().Jobs.FirstOrDefault(j => j.Title == "Research enterprise roadmap");
            if (card?.Ended != null) break;
            await Task.Delay(50, token);
        }
        Assert.NotNull(card);
        Assert.Equal("done", card.Stage);
        Assert.Null(card.Repo);
        Assert.Null(card.AwaitingRepositoryAt);

        // 3. A step without Git cannot bypass the workspace check for an explicitly supplied checkout.
        var withCallerRepo = await dashboard.Client.CallToolAsync("create_card", new Dictionary<string, object?>
        {
            ["board"] = boardId,
            ["request"] = "Check competitor offerings",
            ["cli"] = "claude",
            ["repo"] = "https://example.org/other-org/unrelated.git",
            ["startedBy"] = "Alice",
        }, cancellationToken: token);
        Assert.True(withCallerRepo.IsError);
        Assert.Single(store.Board.Read().Jobs);

        // A named starter still owns the job while it waits for their personal runner.
        var personal = await dashboard.Client.CallToolAsync("create_card", new Dictionary<string, object?>
        {
            ["board"] = boardId, ["request"] = "Personal research", ["cli"] = "claude", ["startedBy"] = "Alice",
        }, cancellationToken: token);
        Assert.NotEqual(true, personal.IsError);
        var aliceCard = store.Board.Read().Jobs.Single(j => j.Title == "Personal research");
        Assert.Equal("Alice", aliceCard.StartedBy);
        Assert.Null(aliceCard.Repo);
        Assert.Null(aliceCard.AwaitingRepositoryAt);
    }

    [Fact]
    public async Task TwoSeparateClones_TeamTakeoverAcrossSteps_And_AutoCleanupOnOrigin()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var workspace = Workspaces.Create("Shared Team Factory");
        WriteDisposableBoard(workspace, "delivery", StepDefinition.RepositoryRequired, ("implement", "verify"), ("verify", "done"));

        // Bare shared origin + two completely independent developer/runner clones (cloneA and cloneB).
        var remote = Path.Combine(_root, "origin.git");
        var seed = Path.Combine(_root, "seed");
        var cloneA = Path.Combine(_root, "clone-a");
        var cloneB = Path.Combine(_root, "clone-b");
        Directory.CreateDirectory(seed);
        var git = new GitCli(new ProcessRunner());
        foreach (var cmd in new[] { "init -q -b main", "config user.name Seed", "config user.email seed@example.com", "commit -q --allow-empty -m base", $"clone --bare . \"{remote}\"" })
            Assert.True((await git.RunAsync(seed, cmd, token)).Succeeded, cmd);
        Assert.True((await git.RunAsync(_root, $"clone -q \"{remote}\" \"{cloneA}\"", token)).Succeeded);
        Assert.True((await git.RunAsync(_root, $"clone -q \"{remote}\" \"{cloneB}\"", token)).Succeeded);
        foreach (var clone in new[] { cloneA, cloneB })
        {
            Assert.True((await git.RunAsync(clone, "config user.name TeamBot", token)).Succeeded);
            Assert.True((await git.RunAsync(clone, "config user.email bot@example.com", token)).Succeeded);
        }

        await using var dashboard = await McpDashboard.StartAsync(workspace.Folder, runnerLease: TimeSpan.FromMinutes(1));
        using var http = new HttpClient();
        var repoAddress = RepoAddress.Of(cloneA)!;

        var cardId = await Cards.CreateAsync(new(workspace.Folder, "delivery", "Cross-machine takeover")
        {
            Tool = "claude", Source = ColumnTrigger.Mcp, Runners = true, TeamRuns = true,
            Origin = new("main", "Alice", repoAddress),
        }, token);
        var running = Task.Run(() => Cards.ExecuteAsync(new(workspace.Folder, "delivery", cardId) { Steps = dashboard.Server.Queue }, TextWriter.Null, _ => { }, token), token);

        // Runner A (cloneA) runs step 1, commits step1.txt, pushes to origin, then disappears.
        var agentA = new WorkspaceAgent(async (opts, ct) =>
        {
            await File.WriteAllTextAsync(Path.Combine(opts.WorkingDirectory, "step1.txt"), "from-runner-a", ct);
            Assert.True((await git.RunAsync(opts.WorkingDirectory, "add step1.txt", ct)).Succeeded);
            Assert.True((await git.RunAsync(opts.WorkingDirectory, "commit -m \"step 1\"", ct)).Succeeded);
            return ("Step 1 committed", "completed");
        });
        var runnerA = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => agentA, Clis = ["claude"], Checkouts = [cloneA], Team = true, Home = "runner-a", PulseEvery = TimeSpan.FromMilliseconds(100),
        };
        Assert.True(await runnerA.RunOnceAsync(20, token));

        var afterStep1 = CardStore.Runtime(workspace.Folder, "delivery").Board.Find(cardId)!;
        Assert.NotNull(afterStep1.PublishedHead);
        Assert.True((await git.RunAsync(remote, $"rev-parse --verify refs/heads/{afterStep1.Branch}", token)).Succeeded);

        // Runner B (cloneB — totally separate clone!) takes over step 2, sees step1.txt, commits step2.txt, finishes.
        string? seenOnRunnerB = null;
        string? worktreeB = null;
        var agentB = new WorkspaceAgent(async (opts, ct) =>
        {
            worktreeB = opts.WorkingDirectory;
            seenOnRunnerB = await File.ReadAllTextAsync(Path.Combine(opts.WorkingDirectory, "step1.txt"), ct);
            await File.WriteAllTextAsync(Path.Combine(opts.WorkingDirectory, "step2.txt"), "from-runner-b", ct);
            Assert.True((await git.RunAsync(opts.WorkingDirectory, "add step2.txt", ct)).Succeeded);
            Assert.True((await git.RunAsync(opts.WorkingDirectory, "commit -m \"step 2\"", ct)).Succeeded);
            return ("Step 2 verified", "completed");
        });
        var runnerB = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => agentB, Clis = ["claude"], Checkouts = [cloneB], Team = true, Home = "runner-b", PulseEvery = TimeSpan.FromMilliseconds(100),
        };
        Assert.True(await runnerB.RunOnceAsync(20, token));
        await running.WaitAsync(TimeSpan.FromSeconds(15), token);

        Assert.Equal("from-runner-a", seenOnRunnerB);
        var done = CardStore.Runtime(workspace.Folder, "delivery").Board.Find(cardId)!;
        Assert.Equal("done", done.Stage);

        // Next poll cleans up remote branch on origin and Runner B's worktree.
        Assert.True(await runnerB.RunOnceAsync(5, token));
        Assert.False((await git.RunAsync(remote, $"rev-parse --verify refs/heads/{done.Branch}", token)).Succeeded);
        Assert.False(Directory.Exists(worktreeB!));
    }

    [Fact]
    public async Task DirtyUncommittedWorktree_FailsLoudly_And_DoesNotPushBranch()
    {
        using var sample = await SampleRepository.CreateAsync(("build", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var remote = Path.Combine(sample.Root, "origin.git");
        foreach (var cmd in new[] { $"clone --bare . \"{remote}\"", $"remote add origin \"{remote}\"" })
            Assert.True((await git.RunAsync(sample.Repo, cmd, token)).Succeeded);
        WorkspaceRepos.Add(sample.Workspace, sample.Repo);

        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        using var http = new HttpClient();
        var cardId = await Cards.CreateAsync(new(sample.Repo, "sample", "Forget to commit") { Tool = "claude", Source = ColumnTrigger.Mcp }, token);
        var running = Task.Run(() => Cards.ExecuteAsync(new(sample.Repo, "sample", cardId) { Steps = dashboard.Server.Queue }, TextWriter.Null, _ => { }, token), token);

        var dirtyAgent = new WorkspaceAgent(async (opts, ct) =>
        {
            await File.WriteAllTextAsync(Path.Combine(opts.WorkingDirectory, "uncommitted.txt"), "oops", ct);
            return ("Forgot commit", "completed");
        });
        var runner = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => dirtyAgent, Clis = ["claude"], PulseEvery = TimeSpan.FromMilliseconds(100),
        };
        Assert.True(await runner.RunOnceAsync(20, token));
        await running.WaitAsync(TimeSpan.FromSeconds(15), token);

        var failed = sample.Card(cardId);
        Assert.Equal(Stage.Failed, failed.Stage);
        Assert.Contains("uncommitted files", failed.Note ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Null(failed.PublishedHead);
        Assert.False((await git.RunAsync(remote, $"rev-parse --verify refs/heads/{failed.Branch}", token)).Succeeded);
    }

    [Fact]
    public async Task EnterpriseChain_Discovery_To_DarkFactory_To_BrownfieldOps_WithReverseHandoffAndCleanup()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var workspace = Workspaces.Create("Full Enterprise Chain");
        WriteDisposableBoard(workspace, "discovery", StepDefinition.RepositoryNone, ("analyze", "workspace/dark-factory"));
        WriteDisposableBoard(workspace, "dark-factory", StepDefinition.RepositoryRequired, ("implement", "workspace/brownfield"));
        WriteDisposableBoard(workspace, "brownfield", StepDefinition.RepositoryNone, ("observe", "done"));

        var remote = Path.Combine(_root, "origin.git");
        var repo = Path.Combine(_root, "checkout");
        Directory.CreateDirectory(repo);
        var git = new GitCli(new ProcessRunner());
        const string remoteUrl = "https://example.test/enterprise/app.git";
        foreach (var cmd in new[]
        {
            "init -q -b main", "config user.name Dev", "config user.email dev@example.com", "commit -q --allow-empty -m base",
            $"clone --bare . \"{remote}\"", $"remote add origin \"{remoteUrl}\"",
            $"config \"url.{remote.Replace('\\', '/')}.insteadOf\" \"{remoteUrl}\"",
        })
            Assert.True((await git.RunAsync(repo, cmd, token)).Succeeded, cmd);

        // 1. Local server (ExternalRunnersOnly = false) handoff asks local repo list, NOT RunnerRepositoryQuestion.
        var localWs = Workspaces.Create("Local Chain");
        WriteCustomBoard(localWs, "discovery", StepDefinition.RepositoryNone, ("analyze", "workspace/dark-factory"));
        WriteCustomBoard(localWs, "dark-factory", StepDefinition.RepositoryRequired, ("implement", "done"));
        WorkspaceRepos.Add(localWs, repo);
        await using var localServer = await McpDashboard.StartAsync(localWs.Folder, ownRunner: true, runnerLease: TimeSpan.FromMinutes(1));
        Assert.False(localServer.Server.Queue.ExternalRunnersOnly);

        // 2. Headless server (ExternalRunnersOnly = true, workspace has NO local Git checkouts) full 3-board chain:
        //    discovery (no git) -> dark-factory (commits + pushes) -> brownfield (no git, runner has NO repo!) -> cleanup!
        await using var dashboard = await McpDashboard.StartAsync(workspace.Folder, runnerLease: TimeSpan.FromMinutes(1));
        Assert.True(dashboard.Server.Queue.ExternalRunnersOnly);
        using var http = new HttpClient();

        var cardId = await Cards.CreateAsync(new(workspace.Folder, "discovery", "Idea to code to ops")
        {
            Tool = "claude", Source = ColumnTrigger.Dashboard, Runners = true, TeamRuns = true,
        }, token);
        var phase1 = Task.Run(() => Cards.ExecuteAsync(new(workspace.Folder, "discovery", cardId) { Steps = dashboard.Server.Queue }, TextWriter.Null, _ => { }, token), token);

        var repolessAgent = new WorkspaceAgent(async (opts, ct) =>
        {
            var draft = Path.Combine(opts.WorkingDirectory, "app.cs");
            if (!File.Exists(draft))
            {
                await File.WriteAllTextAsync(draft, "// agreed draft", ct);
                await File.WriteAllTextAsync(Path.Combine(opts.WorkingDirectory, "notes.txt"), "Private notes", ct);
            }
            return ("Repoless step ok", "completed");
        });
        var repolessRunner = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => repolessAgent, Clis = ["claude"], Checkouts = [], Team = true, Home = "ops-runner", PulseEvery = TimeSpan.FromMilliseconds(100),
        };
        // Step 1: discovery (repolessRunner) -> hands off to dark-factory -> pauses asking for repository.
        Assert.True(await repolessRunner.RunOnceAsync(20, token));
        Assert.Equal(2, await phase1.WaitAsync(TimeSpan.FromSeconds(15), token));

        var waiting = CardStore.Runtime(workspace.Folder, "discovery").Board.Find(cardId)!;
        Assert.Equal(Stage.NeedsHuman, waiting.Stage);
        Assert.Equal("dark-factory", waiting.Workflow?.CurrentWorkspace);
        Assert.Contains("Git remote address", waiting.Note ?? "");

        WorkspaceRepos.AttachRunner(workspace, RepoAddress.Of(repo)!);
        // Assign repo and resume: dark-factory commits & pushes via codeRunner, then hands off to brownfield (no git).
        var phase2 = Task.Run(() => Cards.ExecuteAsync(new(workspace.Folder, "dark-factory", cardId)
        {
            Steps = dashboard.Server.Queue, Answer = "app", Guard = new(waiting.Progress.Visit, null),
        }, TextWriter.Null, _ => { }, token), token);

        var codeAgent = new WorkspaceAgent(async (opts, ct) =>
        {
            var inputs = Path.Combine(opts.Environment["KUGG_JOB_DIR"]!, "workspace");
            Assert.Contains(inputs.Replace('\\', '/'), await File.ReadAllTextAsync(opts.PromptFile, ct));
            Assert.True(File.Exists(Path.Combine(inputs, "notes.txt")));
            File.Copy(Path.Combine(inputs, "app.cs"), Path.Combine(opts.WorkingDirectory, "app.cs"));
            Assert.True((await git.RunAsync(opts.WorkingDirectory, "add app.cs", ct)).Succeeded);
            Assert.True((await git.RunAsync(opts.WorkingDirectory, "commit -m \"ship feature\"", ct)).Succeeded);
            return ("Code committed", "completed");
        });
        var codeRunner = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => codeAgent, Clis = ["claude"], Checkouts = [repo], Team = true, Home = "code-runner", PulseEvery = TimeSpan.FromMilliseconds(100),
        };
        Assert.True(await codeRunner.RunOnceAsync(20, token));

        var afterCode = CardStore.Runtime(workspace.Folder, "discovery").Board.Find(cardId)!;
        Assert.NotNull(afterCode.PublishedHead);
        Assert.True((await git.RunAsync(remote, $"rev-parse --verify refs/heads/{afterCode.Branch}", token)).Succeeded);
        Assert.Equal("app.cs", (await git.RunAsync(remote, $"ls-tree --name-only {afterCode.PublishedHead}", token)).Output.Trim());
        Assert.Equal("// agreed draft", (await git.RunAsync(remote, $"show {afterCode.PublishedHead}:app.cs", token)).Output.Trim());

        // Step 3 (REVERSE HANDOFF): brownfield (repository: none) runs on repolessRunner (which does NOT have repo!),
        // must NOT fail ValidateReport or MayTake!
        Assert.True(await repolessRunner.RunOnceAsync(20, token));
        Assert.Equal(0, await phase2.WaitAsync(TimeSpan.FromSeconds(15), token));

        var finished = CardStore.Runtime(workspace.Folder, "discovery").Board.Find(cardId)!;
        Assert.Equal("done", finished.Stage);
        Assert.Equal("brownfield", finished.Workflow?.CurrentWorkspace);

        // Even though the card finished on a repo-less board, its earlier Git branch on origin is cleaned up!
        Assert.True(await codeRunner.RunOnceAsync(5, token));
        Assert.False((await git.RunAsync(remote, $"rev-parse --verify refs/heads/{finished.Branch}", token)).Succeeded);
    }
}
