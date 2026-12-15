using System.Net;
using System.Text.Json;
using Kugg.Boards;
using Kugg.Engine;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kugg.Tests;

/// <summary>Custom enterprise boards that work without a Git repository (<c>repository: none</c>),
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
        var repoLine = repositoryMode == BoardDefinition.RepositoryRequired ? "" : $"repository: {repositoryMode}\n";
        var stepRefs = string.Join(", ", steps.Select(s => $"./steps/{s.Step}.yaml"));
        File.WriteAllText(Path.Combine(boardDir, "board.yaml"),
            $"id: {key}\nname: {key}\n{repoLine}start: {steps[0].Step}\ncolumns:\n  - name: Work\n    steps: [{stepRefs}]\n    triggers: [dashboard, mcp]\n  - name: Done\n    states: [done, failed, rejected]\n");
        foreach (var (step, to) in steps)
        {
            File.WriteAllText(Path.Combine(boardDir, "steps", $"{step}.yaml"),
                $"id: {step}\nname: {step}\nagents:\n  - skill: worker\nroutes:\n  - outcome: completed\n    to: {to}\n");
        }
        Workspaces.AddBoard(workspace, key);
        return boardDir;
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
                WriteCustomBoard(ws, board, BoardDefinition.RepositoryNone, ("pack", "sort"), ("sort", "done"));
                WorkspaceDocuments.Export(ws, board);
            }
            var market = new BoardDraft(ws.Folder, "market");
            var farm = new BoardDraft(ws.Folder, "farm");
            var initial = market.Open();
            initial.Model.Columns[0].Triggers.Add(new() { Source = ColumnTrigger.Reference, Settings = "delivery" });
            Assert.Contains("Unknown workspace trigger", market.Save(initial.Base, initial.Model).Problem);
            Assert.Throws<InvalidDataException>(() => market.Publish());
            ConnectionStore.Read(ws).Save(new("Connection", "farm", new("Harvest", "azure-devops", "Work", Organization: "farm")), null);
            ConnectionStore.Read(ws).SaveTrigger(new("Trigger", "delivery", new("Delivery", "polling", "farm", "5m")), null);
            Assert.Null(market.Open().Problem);
            var other = farm.Open();
            other.Model.Columns[0].Triggers.Add(new() { Source = ColumnTrigger.Reference, Settings = "delivery" });
            Assert.Null(farm.Save(other.Base, other.Model).Problem);
            market.Publish();
            Assert.Contains("receiving column", farm.Open().Problem);
            Assert.Throws<InvalidDataException>(() => farm.Publish());
            var store = ConnectionStore.Read(ws);
            Assert.Throws<InvalidOperationException>(() => store.DeleteTrigger(Assert.Single(store.Triggers)));
            var linked = market.Open();
            linked.Model.Columns[0].Triggers.RemoveAll(t => t.Source == ColumnTrigger.Reference);
            market.Save(linked.Base, linked.Model);
            market.Publish();
            Assert.Null(farm.Open().Problem);
            farm.Publish();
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
            var dir = WriteCustomBoard(ws, "orchard", BoardDefinition.RepositoryNone, ("pack", "sort"), ("sort", "done"));
            WorkspaceDocuments.Export(ws, "orchard");
            var editor = new BoardDraft(ws.Folder, "orchard");
            var opened = editor.Open();
            var column = opened.Model.Columns[0];
            column.Triggers.Add(new() { Source = "azure-devops", Settings = "connection: farm\nstatus: Active" });
            Assert.Contains("connection", editor.Save(opened.Base, opened.Model).Problem);
            Assert.Throws<InvalidDataException>(() => editor.Publish());
            ConnectionStore.Read(ws).Save(new("Connection", "farm", new("Harvest", "azure-devops", "Work", Organization: "farm")), null);
            Assert.Null(editor.Open().Problem);
            editor.Publish();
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
    public void BoardDefinition_RejectsUnknownRepositoryMode_And_RoundTripsNoneThroughDraft()
    {
        var workspace = Workspaces.Create("Schema Check");
        var dir = WriteCustomBoard(workspace, "discovery", BoardDefinition.RepositoryNone, ("research", "done"));

        var loaded = BoardDefinition.Load(dir);
        Assert.Equal(BoardDefinition.RepositoryNone, loaded.Board.Repository);
        Assert.False(loaded.Board.UsesRepository);

        var draft = new BoardDraft(workspace.Folder, "discovery");
        var state = draft.Open();
        Assert.Equal(BoardDefinition.RepositoryNone, state.Model.Repository);
        Assert.Contains("repository: none", state.Files.Single(f => f.Path == "./board.yaml").Text);

        var saved = draft.Save(state.Base, state.Model with { Repository = BoardDefinition.RepositoryRequired });
        Assert.DoesNotContain("repository:", saved.Files.Single(f => f.Path == "./board.yaml").Text);

        File.WriteAllText(Path.Combine(dir, "board.yaml"), File.ReadAllText(Path.Combine(dir, "board.yaml")).Replace("repository: none", "repository: maybe"));
        var ex = Assert.Throws<InvalidDataException>(() => BoardDefinition.Load(dir));
        Assert.Contains("repository", ex.Message);
    }

    private sealed class Regrant(StepAssignment original, string? change) : HttpMessageHandler
    {
        private int _takes;
        internal List<RunnerCall> Reports { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/take", StringComparison.Ordinal))
            {
                var step = original with { Attempt = ++_takes, LeaseId = $"lease-{_takes}" };
                if (_takes == 2 && change == "reference") step.State!.Reference = "New owner input";
                if (_takes == 2 && change == "file") step = step with { Files = [new RunnerFile(RunnerFile.Card, "feature.md", Convert.ToBase64String("Changed"u8))] };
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
    public async Task FreshLease_ReusesCompleteReportOnlyWithIdenticalInputs(string? change, int expectedCalls)
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("New grant");
        WriteCustomBoard(workspace, "garden", BoardDefinition.RepositoryNone, ("pack", "done"));
        var id = await Cards.CreateAsync(new(workspace.Folder, "garden", "Pick fruit") { Tool = "claude", Source = ColumnTrigger.Dashboard }, token);
        var job = CardStore.Runtime(workspace.Folder, "garden").Board.Find(id)!;
        var assignment = new StepAssignment("same-work", workspace.Id, workspace.Name, "garden", "garden",
            job.BoardVersions["garden"], id, "pack", job.Progress.Visit, ["worker"], 1, "lease-1", 600, "claude", null)
            { State = job, UsesRepository = false };
        var agent = new WorkspaceAgent((_, _) => Task.FromResult(("Basket", "completed")));
        using var server = new Regrant(assignment, change);
        using var http = new HttpClient(server);
        var runner = new RemoteRunner(http, "http://localhost/", new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => agent, Clis = ["claude"], Team = true, RegistryPath = null, PulseEvery = TimeSpan.FromMinutes(1),
        };
        Assert.True(await runner.RunOnceAsync(0, token));
        Assert.True(await runner.RunOnceAsync(0, token));
        Assert.Equal(["lease-1", "lease-2"], server.Reports.Select(r => r.LeaseId));
        Assert.All(server.Reports, report => Assert.Null(report.Error));
        Assert.Equal(expectedCalls, agent.WorkingDirectories.Count);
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
            var dir = WriteCustomBoard(workspace, "garden", BoardDefinition.RepositoryNone, ("pack", "done"));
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
    public async Task BudgetNeedsItsOwnAnswer_AndOnlyNewUnknownCostsPauseAgain()
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Plants");
        var dir = WriteCustomBoard(workspace, "garden", BoardDefinition.RepositoryNone, ("pick", "sort"), ("sort", "pack"), ("pack", "done"));
        File.AppendAllText(Path.Combine(dir, "board.yaml"), "maxCostUsd: 4\n");
        var id = await Cards.CreateAsync(new(workspace.Folder, "garden", "Pick fruit") { Tool = "codex", Source = ColumnTrigger.Dashboard }, token);
        var store = CardStore.Runtime(workspace.Folder, "garden");
        var agent = new WorkspaceAgent((_, _) => Task.FromResult(("Basket", "completed")));
        var request = new CardRequest(workspace.Folder, "garden", id) { Agents = agent };
        for (var n = 1; n <= 2; n++)
        {
            Assert.Equal(2, await Cards.ExecuteAsync(request, TextWriter.Null, _ => { }, token));
            var paused = store.Board.Find(id)!;
            Assert.Equal(Stage.NeedsHuman, paused.Stage);
            Assert.Contains("at least $0.00", paused.Note);
            Assert.Equal(n, paused.Progress.PendingUnknownCosts);
            Assert.Equal(n - 1, paused.Progress.ApprovedUnknownCosts);
            request = request with { Answer = "Continue", Guard = new(paused.Progress.Visit, null) };
        }
        Assert.Equal(0, await Cards.ExecuteAsync(request, TextWriter.Null, _ => { }, token));
        Assert.Equal(3, agent.WorkingDirectories.Count);
    }

    [Fact]
    public async Task CostQuestionAfterAnAnswer_PreservesBothRepliesAndRejectsAStaleAnswer()
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Fruit selection");
        var dir = WriteCustomBoard(workspace, "garden", BoardDefinition.RepositoryNone, ("pick", "done"));
        File.AppendAllText(Path.Combine(dir, "board.yaml"), "maxCostUsd: 4\nmaxVisits: 2\n");
        var id = await Cards.CreateAsync(new(workspace.Folder, "garden", "Pick fruit") { Tool = "codex", Source = ColumnTrigger.Dashboard }, token);
        var store = CardStore.Runtime(workspace.Folder, "garden");
        var calls = 0;
        var agent = new WorkspaceAgent((_, _) => Task.FromResult(++calls == 1 ? ("Which fruit?", "ASK") : ("Picked pears", "completed")));
        var request = new CardRequest(workspace.Folder, "garden", id) { Agents = agent };
        Assert.Equal(2, await Cards.ExecuteAsync(request, TextWriter.Null, _ => { }, token));
        var first = store.Board.Find(id)!;
        var answer = request with { Answer = "Pears", Guard = new(first.Progress.Visit, null) };
        Assert.Equal(2, await Cards.ExecuteAsync(answer, TextWriter.Null, _ => { }, token));
        var budget = store.Board.Find(id)!;
        Assert.Contains("maxCostUsd", budget.Note);
        Assert.False(answer.Guard!.Matches(budget));
        Assert.Equal(1, budget.Progress.VisitLimit - budget.Progress.Visit);
        var consent = request with { Answer = "Continue", Guard = new(budget.Progress.Visit, null) };
        Assert.Equal(0, await Cards.ExecuteAsync(consent, TextWriter.Null, _ => { }, token));
        string FileText(string kind, Card card) => File.ReadAllText(Path.Combine(store.JobDirectory(id), $"{kind}-{card.Progress.Visit}.md"));
        Assert.Equal("Pears", FileText("response", first));
        Assert.Contains("maxCostUsd", FileText("question", budget));
        Assert.Equal("Continue", FileText("response", budget));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task InvalidAutomaticOutcome_RetriesFailsAndResumesOnlyTheFailedStep()
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = Workspaces.Create("Field notes");
        WriteCustomBoard(workspace, "garden", BoardDefinition.RepositoryNone, ("gather-and-sort", "label"), ("label", "done"));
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
        WriteCustomBoard(workspace, "fruit", BoardDefinition.RepositoryNone, ("pick-and-pack", "done"));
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
        WriteCustomBoard(workspace, "discovery", BoardDefinition.RepositoryNone, ("research", "synthesize"), ("synthesize", "done"));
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

    [Fact]
    public async Task HandoffFromRepolessBoardToGitBoard_WaitsForRepository_Then_RunsInAssignedRepo()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var workspace = Workspaces.Create("Discovery To Code");
        WriteCustomBoard(workspace, "discovery", BoardDefinition.RepositoryNone, ("analyze", "workspace/delivery"));
        WriteCustomBoard(workspace, "delivery", BoardDefinition.RepositoryRequired, ("build", "done"));

        // Create a git repository separately (not initially added to the workspace so the handoff pauses to ask).
        var repo = Path.Combine(_root, "service");
        Directory.CreateDirectory(repo);
        var git = new GitCli(new ProcessRunner());
        foreach (var cmd in new[] { "init -q -b main", "config user.name Test", "config user.email test@example.com", "commit -q --allow-empty -m base" })
            Assert.True((await git.RunAsync(repo, cmd, token)).Succeeded, cmd);

        var agent = new WorkspaceAgent((opts, _) => Task.FromResult(("Done in " + opts.WorkingDirectory, "completed")));
        var id = await Cards.CreateAsync(new(workspace.Folder, "discovery", "Turn discovery into code") { Tool = "claude", Source = ColumnTrigger.Dashboard }, token);

        var paused = await Cards.ExecuteAsync(new(workspace.Folder, "discovery", id) { Agents = agent }, TextWriter.Null, _ => { }, token);
        var waiting = CardStore.Runtime(workspace.Folder, "discovery").Board.Find(id)!;
        Assert.True(paused == 2, $"Expected 2 (NeedsHuman), got {paused}. Stage={waiting.Stage}, Note={waiting.Note}");
        Assert.Equal(Stage.NeedsHuman, waiting.Stage);
        Assert.NotNull(waiting.AwaitingRepositoryAt);
        Assert.Equal("delivery", waiting.Workflow?.CurrentWorkspace);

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
        Assert.True(Directory.Exists(Path.Combine(agent.WorkingDirectories[1], ".git")) || File.Exists(Path.Combine(agent.WorkingDirectories[1], ".git")) || completed.Ended != null);
    }

    [Fact]
    public async Task ReadOnlyStepWithoutCommits_DoesNotPushRemoteBranch()
    {
        using var sample = await SampleRepository.CreateAsync(("review", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var remote = Path.Combine(sample.Root, "origin.git");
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
        Assert.NotNull(done.Ended);
        Assert.Equal("done", done.Stage);
        Assert.Null(done.PublishedHead);
        Assert.False((await git.RunAsync(remote, $"rev-parse --verify refs/heads/{done.Branch}", token)).Succeeded);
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
    [InlineData("done", null, false, false)]
    [InlineData("done", "done", true, false)]
    [InlineData("merged", "none", false, false)]
    [InlineData("merged", null, true, false)]
    [InlineData("done", "done", true, true)]
    [InlineData("done", null, false, null)]
    public async Task HeadlessServer_CleansUpAndSyncsOnlyTheConfiguredTerminalState(string terminal, string? setting, bool sync, bool? retain)
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var workspace = Workspaces.Create("Headless " + Guid.NewGuid().ToString("N"));
        var folder = WriteCustomBoard(workspace, "delivery", BoardDefinition.RepositoryRequired, ("pack", "ship"), ("ship", terminal));
        var manifest = Path.Combine(folder, "board.yaml");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("states: [done,", $"states: [{terminal},"));
        var pack = Path.Combine(folder, "steps", "pack.yaml");
        var ship = Path.Combine(folder, "steps", "ship.yaml");
        if (retain.HasValue)
        {
            File.AppendAllText(pack, "retainBranch: false\n");
            File.AppendAllText(ship, retain.Value ? "retainBranch: true\n" : "retainBranch: false\n");
        }
        if (setting != null) File.WriteAllText(Path.Combine(folder, "config.md"), $"## Settings\n- syncCheckoutOn: {setting}\n");

        // External runner's own checkout + bare remote (server workspace folder itself has NO .git).
        var remote = Path.Combine(_root, "origin.git");
        var runnerRepo = Path.Combine(_root, "runner-checkout");
        Directory.CreateDirectory(runnerRepo);
        var git = new GitCli(new ProcessRunner());
        foreach (var cmd in new[] { "init -q -b main", "config user.name Runner", "config user.email runner@example.com", "commit -q --allow-empty -m base", $"clone --bare . \"{remote}\"", $"remote add origin \"{remote}\"" })
            Assert.True((await git.RunAsync(runnerRepo, cmd, token)).Succeeded, cmd);

        Assert.True((await git.RunAsync(runnerRepo, "fetch origin", token)).Succeeded);
        Assert.True((await git.RunAsync(runnerRepo, "branch --set-upstream-to origin/main", token)).Succeeded);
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
        string? runnerWorktree = null;
        var agent = new WorkspaceAgent(async (opts, ct) =>
        {
            runnerWorktree = opts.WorkingDirectory;
            if (Interlocked.Increment(ref step) == 1)
            {
                await File.WriteAllTextAsync(Path.Combine(opts.WorkingDirectory, "out.txt"), "built", ct);
                Assert.True((await git.RunAsync(opts.WorkingDirectory, "add out.txt", ct)).Succeeded);
                Assert.True((await git.RunAsync(opts.WorkingDirectory, "commit -m built", ct)).Succeeded);
            }
            else
            {
                // Simulate the hosting provider advancing main, without changing the personal checkout.
                Assert.True((await git.RunAsync(opts.WorkingDirectory, "push origin HEAD:refs/heads/main", ct)).Succeeded);
            }
            return ("OK", "completed");
        });
        var runner = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => agent, Clis = ["claude"], Checkouts = [runnerRepo], PulseEvery = TimeSpan.FromMilliseconds(100),
        };

        Assert.True(await runner.RunOnceAsync(20, token));
        var mid = CardStore.Runtime(workspace.Folder, "delivery").Board.Find(cardId)!;
        Assert.NotNull(mid.PublishedHead);
        Assert.True((await git.RunAsync(remote, $"rev-parse --verify refs/heads/{mid.Branch}", token)).Succeeded);

        // Run step 2: card finishes -> headless server enqueues cleanup -> next poll drains it.
        Assert.True(await runner.RunOnceAsync(20, token));
        await running.WaitAsync(TimeSpan.FromSeconds(15), token);
        var delivered = Path.Combine(runnerRepo, "out.txt");
        Assert.False(File.Exists(delivered));
        var draft = Path.Combine(runnerRepo, "notes.txt");
        File.WriteAllText(draft, "personal notes");
        Assert.True(await runner.RunOnceAsync(5, token));
        Assert.Equal("personal notes", File.ReadAllText(draft));

        Assert.Equal(retain ?? true, (await git.RunAsync(remote, $"rev-parse --verify refs/heads/{mid.Branch}", token)).Succeeded);
        Assert.False(Directory.Exists(runnerWorktree!));
        var finished = CardStore.Runtime(workspace.Folder, "delivery").Board.Find(cardId)!;
        Assert.Equal(terminal, finished.Stage);
        Assert.True(sync == finished.Events.Any(entry => entry.Text.Contains("Personal checkout updated")),
            string.Join("\n", finished.Events.Select(entry => entry.Text)) + "\n" + (await git.RunAsync(runnerRepo, "status -sb", token)).Combined);
        Assert.Equal(sync, File.Exists(delivered));
        if (sync)
        {
            Assert.Equal("built", File.ReadAllText(delivered));
            Assert.Equal((await git.RunAsync(remote, "rev-parse main", token)).Output,
                (await git.RunAsync(runnerRepo, "rev-parse HEAD", token)).Output);
        }
    }

    [Fact]
    public async Task McpCreateCard_OnRepolessBoard_WorksWithOwnRunner_And_PreservesStarterWithoutRepo()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var workspace = Workspaces.Create("Zero Git Workspace");
        WriteCustomBoard(workspace, "discovery", BoardDefinition.RepositoryNone, ("analyze", "done"));
        var boardId = $"{workspace.Id}/discovery";

        var agent = new WorkspaceAgent((_, _) => Task.FromResult(("Discovery complete", "completed")));
        await using var dashboard = await McpDashboard.StartAsync(workspace.Folder, agents: agent, ownRunner: true, firstLook: 5);

        // 1. list_boards reports usesRepository: false
        var boardsResult = await dashboard.Client.CallToolAsync("list_boards", new Dictionary<string, object?>(), cancellationToken: token);
        var boardsJson = string.Concat(boardsResult.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
        using (var doc = JsonDocument.Parse(boardsJson))
        {
            var entry = doc.RootElement.EnumerateArray().Single(e => e.GetProperty("id").GetString() == boardId);
            Assert.False(entry.GetProperty("usesRepository").GetBoolean());
        }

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

        // 3. create_card with an unrelated caller repo and explicit startedBy does not fail and preserves startedBy.
        var withCallerRepo = await dashboard.Client.CallToolAsync("create_card", new Dictionary<string, object?>
        {
            ["board"] = boardId,
            ["request"] = "Check competitor offerings",
            ["cli"] = "claude",
            ["repo"] = "https://example.org/other-org/unrelated.git",
            ["startedBy"] = "Alice",
        }, cancellationToken: token);
        Assert.NotEqual(true, withCallerRepo.IsError);
        var aliceCard = store.Board.Read().Jobs.Single(j => j.Title == "Check competitor offerings");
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
        WriteDisposableBoard(workspace, "delivery", BoardDefinition.RepositoryRequired, ("implement", "verify"), ("verify", "done"));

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
        WriteDisposableBoard(workspace, "discovery", BoardDefinition.RepositoryNone, ("analyze", "workspace/dark-factory"));
        WriteDisposableBoard(workspace, "dark-factory", BoardDefinition.RepositoryRequired, ("implement", "workspace/brownfield"));
        WriteDisposableBoard(workspace, "brownfield", BoardDefinition.RepositoryNone, ("observe", "done"));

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
        WriteCustomBoard(localWs, "discovery", BoardDefinition.RepositoryNone, ("analyze", "workspace/dark-factory"));
        WriteCustomBoard(localWs, "dark-factory", BoardDefinition.RepositoryRequired, ("implement", "done"));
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

        var repolessAgent = new WorkspaceAgent((_, _) => Task.FromResult(("Repoless step ok", "completed")));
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

        // Assign repo and resume: dark-factory commits & pushes via codeRunner, then hands off to brownfield (no git).
        var phase2 = Task.Run(() => Cards.ExecuteAsync(new(workspace.Folder, "dark-factory", cardId)
        {
            Steps = dashboard.Server.Queue, Answer = RepoAddress.Of(repo)!, Guard = new(waiting.Progress.Visit, null),
        }, TextWriter.Null, _ => { }, token), token);

        var codeAgent = new WorkspaceAgent(async (opts, ct) =>
        {
            await File.WriteAllTextAsync(Path.Combine(opts.WorkingDirectory, "app.cs"), "// shipped", ct);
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
