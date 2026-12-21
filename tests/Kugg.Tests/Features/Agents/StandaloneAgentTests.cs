using System.Net;
using System.Text;
using System.Text.Json;
using Kugg.Cli.Features.LocalServer;
using Kugg.Dashboard.Features.Agents;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Features.Skills;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kugg.Tests.Features.Agents;

public sealed partial class StandaloneAgentTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 14, 6, 59, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Writer : IAgentRunner
    {
        public string Tool => "claude";
        public List<AgentRunOptions> Inputs { get; } = [];
        public string? Prompt { get; private set; }
        public string? Input { get; private set; }
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Wait { get; init; }
        public string Response { get; init; } = "Pear harvest";

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken token)
        {
            Inputs.Add(options);
            Prompt = await File.ReadAllTextAsync(options.PromptFile, token);
            Input = await File.ReadAllTextAsync(Path.Combine(options.WorkingDirectory, "..", "feature.md"), token);
            Ready.TrySetResult();
            if (Wait) await Task.Delay(Timeout.Infinite, token);
            Assert.NotNull(options.ReportFile);
            await File.WriteAllTextAsync(options.ReportFile, Response, token);
            await File.WriteAllTextAsync(options.ReportFile + ".outcome", "completed", token);
            return 0;
        }
    }

    private static AgentDocument Document(string location = "local")
    {
        var spec = new AgentSpec("Orchard", location, "claude", "my-model", Instructions: "./AGENT.md",
            Schedule: new("0 8 * * 1-5", "Europe/Stockholm", true));
        return AgentDocument.Read(new AgentDefinition("Agent", "orchard", spec).Yaml(), "Count pears.");
    }

    [Fact]
    public void DocumentChecksIdentityCliPathsAndSchedule()
    {
        var doc = Document();
        Assert.Equal("orchard", doc.Definition.Id);
        Assert.True(doc.Definition.Spec.Schedule?.Enabled);
        foreach (var value in new[] { "../outside", "aux", "one/two", "x\n", "" })
            Assert.Throws<InvalidDataException>(() => AgentDefinition.CheckId(value));
        foreach (var yaml in new[] { doc.Yaml.Replace("claude", "other"), doc.Yaml.Replace("AGENT.md", "../outside"),
            doc.Yaml.Replace("Europe/Stockholm", "Invalid/Zone"), doc.Yaml.Replace("0 8 * * 1-5", "x"),
            doc.Yaml.Replace("Agent", "Board"), doc.Yaml.Replace("my-model", "-opt") })
            Assert.Throws<InvalidDataException>(() => AgentDocument.Read(yaml, doc.Markdown));
        Assert.ThrowsAny<YamlDotNet.Core.YamlException>(() => AgentDocument.Read(doc.Yaml + "\nid: duplicate\n", doc.Markdown));
    }

    [Fact]
    public async Task PromptRunsInItsOwnDirectoryAndTeamRunsUseTheRunnerQueue()
    {
        var ws = Workspaces.Create("Orchard notes");
        var token = TestContext.Current.CancellationToken;
        var writer = new Writer();
        await using var server = await McpDashboard.StartAsync(ws.Folder, writer);
        var execution = new AgentExecution(server.Server.Queue, writer, true);
        Assert.Equal("Pear harvest", (await execution.RunAsync(ws, Document(), "first", _ => Task.CompletedTask, token)).Report);
        Assert.Contains("Count pears.", writer.Prompt);
        Assert.Equal("my-model", Assert.Single(writer.Inputs).Model);
        Assert.NotEqual(ws.Folder, writer.Inputs[0].WorkingDirectory);
        var remote = execution.RunAsync(ws, Document("remote"), "second", _ => Task.CompletedTask, token);
        using var http = new HttpClient();
        var external = new RemoteRunner(http, server.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Team = true,
            Clis = ["claude"],
            Agents = _ => writer,
            RegistryPath = null,
            Home = "another-machine"
        };
        Assert.True(await external.RunOnceAsync(3, token));
        Assert.Equal("Pear harvest", (await remote.WaitAsync(TimeSpan.FromSeconds(10), token)).Report);
        Assert.Equal(2, writer.Inputs.Count);
        Assert.Contains("Count pears.", writer.Prompt);
        Assert.Equal("Orchard", writer.Input);
        Assert.DoesNotContain(Workspaces.Boards(ws), key => key.StartsWith("agent-"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnterpriseExamplesStayPausedAndRespectEditsAndDeletion(bool inherit)
    {
        var ws = WorkspaceSetup.Create(inherit ? "Linked enterprise" : "Enterprise copy", template: BoardTemplate.Enterprise, inherit: inherit);
        var store = new AgentStore(ws);
        using var hold = Workspaces.Exclusive();
        const string id = "optimization-review";
        var doc = store.Get(id);
        Assert.Equal("card-metrics", doc.Definition.Spec.Input);
        Assert.Equal("personal", doc.Definition.Spec.Execution);
        Assert.False(doc.Definition.Spec.Schedule?.Enabled);
        Assert.Null(store.State(id).Next);
        Assert.Throws<InvalidDataException>(() => AgentDocument.Read(doc.Yaml.Replace("card-metrics", "../outside"), doc.Markdown));
        var edited = doc with { Markdown = "Summarize measured work." };
        store.Save(edited, doc.Revision, DateTimeOffset.UtcNow);
        FirstStart.Refresh(ws);
        Assert.Equal(edited.Revision, store.Get(id).Revision);
        store.Delete(id, edited.Revision);
        FirstStart.Refresh(ws);
        Assert.DoesNotContain(id, store.Ids());
    }

    [Fact]
    public void TemplateUpdateSurvivesUnavailableOptionalAgentFolderAndRetries()
    {
        var ws = WorkspaceSetup.Create("Optional examples", empty: true);
        var folder = AgentExamples.Folder(ws);
        File.WriteAllText(folder, "obstruction");
        WorkspaceSetup.Edit(ws, "Published", Workspaces.FollowTemplateMode, [BoardTemplate.Enterprise], null);
        Assert.Equal("obstruction", File.ReadAllText(folder));
        Assert.NotEmpty(Workspaces.Boards(ws));
        File.Delete(folder);
        FirstStart.Refresh(ws);
        Assert.Contains("optimization-review", new AgentStore(ws).Ids());
    }

    private static Card MetricsJob(string id, DateTimeOffset? ended) => new()
    {
        Id = id,
        Title = "Sensitive title",
        Branch = "",
        Base = "",
        Stage = "archived",
        Ended = ended,
        Repo = "/private/checkout",
        Type = "story",
        Steps = [new StepRun { Step = "translator", Status = "done", Log = "logs/run.log",
            Skills = ["text/spelling"], Models = ["some-model"], TokensReported = true, InputTokens = 55,
            Context = new(4, 0, 3, 1, 0, 2000, false, true) }]
    };

    private static async Task AddMeasuredCardAsync(BoardRuntime runtime, DateTimeOffset now, CancellationToken token)
    {
        var job = MetricsJob("004-sensitive", now);
        var logs = Directory.CreateDirectory(Path.Combine(runtime.JobDirectory(job.Id), "logs"));
        ContextEvent Read(int seconds) => new(now.AddSeconds(seconds), "read", "project", "secret/file.cs", false);
        File.WriteAllText(Path.Combine(logs.FullName, "run.context.log"), JsonSerializer.Serialize(
            new[] { Read(0), Read(1), Read(2) with { Operation = "write" }, Read(3) }, BoardJson.Options));
        await runtime.Board.UpdateAsync(b => b.Jobs.Add(job), token);
    }

    private static JsonElement CheckCardMetrics(string? input)
    {
        Assert.NotNull(input);
        Assert.DoesNotContain("sensitive", input, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", input);
        Assert.DoesNotContain("private", input);
        var data = JsonSerializer.Deserialize<JsonElement>(input);
        var card = Assert.Single(data.GetProperty("cards").EnumerateArray());
        Assert.Equal(4, card.GetProperty("number").GetInt32());
        Assert.Equal(JsonValueKind.Null, card.GetProperty("verifiedDelivery").ValueKind);
        var attempt = card.GetProperty("latestAttempts")[0];
        Assert.Equal(55, attempt.GetProperty("uncachedInput").GetInt32());
        Assert.Equal(1, attempt.GetProperty("observed").GetProperty("repeatedBeforeFirstWrite").GetInt32());
        Assert.Equal("text/spelling", attempt.GetProperty("assignedSkills")[0].GetString());
        return card;
    }

    private static AgentDocument WithExecution(AgentDocument document, string mode)
    {
        var definition = document.Definition;
        var updated = definition with { Spec = definition.Spec with { Execution = mode } };
        return AgentDocument.Read(updated.Yaml(), document.Markdown);
    }

    [Fact]
    public async Task FactoryOptimizerUsesOnlyRelevantCardEvidenceAndKeepsAnUndoAfterDeletion()
    {
        var token = TestContext.Current.CancellationToken;
        var ws = WorkspaceSetup.Create("Factory trial", template: BoardTemplate.Enterprise);
        var spec = new AgentSpec("Review", "local", "claude", "automatic", "optimize", Skill: "workflow/intake");
        var doc = AgentDocument.Read(new AgentDefinition("Agent", "trial", spec).Yaml(), "");
        var writer = new Writer { Response = """{"report":"Card 7 needed rework. Compare first pass.","body":"Use verified evidence."}""" };
        var runtime = CardStore.Runtime(ws.Folder, "orchestrator");
        var execution = new AgentExecution(new(), writer, true);
        var now = DateTimeOffset.UtcNow;
        await AddMeasuredCardAsync(runtime, now, token);
        Assert.Contains("No model call", (await execution.RunAsync(ws, doc, "empty", _ => Task.CompletedTask, token)).Report);
        Assert.Empty(writer.Inputs);
        var job = MetricsJob("007-trial", now);
        job.Steps[0].Skills = ["workflow/intake"];
        await runtime.Board.UpdateAsync(b => b.Jobs.Add(job), token);
        var file = ".evaluations-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(job.Id))) + ".json";
        JobEvaluation[] feedback = [new(Guid.NewGuid(), now, now, 1, null, [], null, "Private reason", "Check prior scope")];
        File.WriteAllText(Path.Combine(runtime.StateDirectory, file), JsonSerializer.Serialize(feedback, BoardJson.Options));
        var result = await execution.RunAsync(ws, doc, "trial-run", _ => Task.CompletedTask, token);
        var proposal = Assert.IsType<SkillProposal>(result.Proposal);
        Assert.Equal("Use verified evidence.", proposal.Body);
        Assert.Contains("Check prior scope", writer.Input);
        Assert.DoesNotContain("Private reason", writer.Input);
        Assert.DoesNotContain("Sensitive title", writer.Input);
        Assert.DoesNotContain("text/spelling", writer.Input);
        Assert.False(Assert.Single(writer.Inputs).UsesRepository);
        using var hold = Workspaces.Exclusive();
        var store = new AgentStore(ws);
        store.Save(doc, null, now);
        store.Write("trial", store.State("trial") with { Runs = [new("trial-run", now, "manual", "completed", now, result.Report, Proposal: proposal)] });
        SkillProposals.Change(ws, "trial", "trial-run", true);
        store.Delete("trial", doc.Revision);
        var version = Assert.Single(SkillVersions.List(ws));
        SkillVersions.Undo(ws, version.Id);
        Assert.Equal(proposal.Base, FactoryOptimizer.Target(ws, spec).Profile.Body);
        Assert.Throws<InvalidOperationException>(() => SkillVersions.Undo(ws, version.Id));
    }

    [Fact]
    public async Task CardMetricsReachTheAgentWithoutTitlesPathsOrOtherWorkspaces()
    {
        var token = TestContext.Current.CancellationToken;
        var ws = WorkspaceSetup.Create("Analysis", template: BoardTemplate.Enterprise);
        var example = new AgentStore(ws).Get("optimization-review");
        var doc = WithExecution(example, "local");
        var writer = new Writer();
        await using var server = await McpDashboard.StartAsync(ws.Folder, writer);
        var execution = new AgentExecution(server.Server.Queue, writer, true);
        var now = DateTimeOffset.UtcNow;
        var other = WorkspaceSetup.Create("Another analysis");
        var runtime = CardStore.Runtime(ws.Folder, "orchestrator");
        await CardStore.Runtime(other.Folder, "dark-factory").Board.UpdateAsync(b => b.Jobs.Add(MetricsJob("005-other", now)), token);
        await runtime.Board.UpdateAsync(b => b.Jobs.AddRange([MetricsJob("002-open", null), MetricsJob("003-old", now.AddDays(-31))]), token);
        Assert.Contains("No model call", (await execution.RunAsync(ws, doc, "empty", _ => Task.CompletedTask, token)).Report);
        Assert.Empty(writer.Inputs);

        await AddMeasuredCardAsync(runtime, now, token);
        await execution.RunAsync(ws, doc, "measured", _ => Task.CompletedTask, token);
        Assert.False(Assert.Single(writer.Inputs).UsesRepository);
        var card = CheckCardMetrics(writer.Input);

        var team = WithExecution(example, "team");
        var remote = execution.RunAsync(ws, team, "remote", _ => Task.CompletedTask, token);
        using var http = new HttpClient();
        var external = new RemoteRunner(http, server.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Team = true,
            Clis = ["codex"],
            Agents = _ => writer,
            RegistryPath = null,
            Home = "second-machine"
        };
        Assert.True(await external.RunOnceAsync(3, token));
        Assert.Equal("card-metrics", (await remote.WaitAsync(TimeSpan.FromSeconds(10), token)).Input);
        Assert.Equal(2, writer.Inputs.Count);
        Assert.True(JsonElement.DeepEquals(card, CheckCardMetrics(writer.Input)),
            "Personal data filtering and card metrics must agree for local and team execution.");
    }

    private static async Task WaitForQueuedAgentAsync(RunnerQueue queue, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        while (queue.Snapshot().QueuedSteps.Count == 0)
            await Task.Delay(20, limit.Token);
    }

    private static async Task<(RunnerCall Desk, RunnerCall Laptop, PersonalTarget Target)> ChoosePersonalRunnerAsync(
        WorkspaceInfo ws, AgentDocument doc, Clock clock, RunnerQueue queue)
    {
        var desk = new RunnerCall(Home: "desk:/private/path", Owners: ["Alex"], Clis: ["claude"], Capacity: 3)
        { AllowedWorkspaces = new HashSet<string> { ws.Id } };
        var laptop = desk with { Home = "laptop:/private/path" };
        var spec = doc.Definition.Spec;
        Assert.Null(await queue.TakeAsync(desk, TimeSpan.Zero, TestContext.Current.CancellationToken));
        Assert.Empty(queue.PersonalMachines(ws.Id, "Taylor"));
        Assert.Empty(queue.PersonalMachines("elsewhere", "Alex"));
        var target = queue.BindPersonal(ws.Id, spec, "Alex");
        Assert.NotNull(target);
        Assert.Null(await queue.TakeAsync(laptop, TimeSpan.Zero, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidOperationException>(() => queue.BindPersonal(ws.Id, spec, "Alex"));
        Assert.Equal(target, queue.BindPersonal(ws.Id, spec with { Runner = target.Id }, "Alex"));
        var store = new AgentStore(ws);
        using (Workspaces.Exclusive())
        {
            store.Save(doc, null, clock.Now, target);
            Assert.Equal(target, store.State("orchard").ScheduledRunner);
        }
        return (desk, laptop, target);
    }

    private static void CheckAgentVisibility(RunnerQueue queue, string workspace)
    {
        var json = JsonSerializer.Serialize(queue.DashboardStatus(new HashSet<string> { workspace }, workspace), BoardJson.Options);
        Assert.Contains("Orchard", json);
        Assert.DoesNotContain("private", json);
        Assert.DoesNotContain("Orchard", JsonSerializer.Serialize(queue.DashboardStatus(null, "elsewhere")));
    }

    [Fact]
    public async Task PersonalWorkStaysOnTheChosenRunnerIncludingAfterLeaseExpiry()
    {
        var ws = Workspaces.Create("Cherry picker");
        var clock = new Clock();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var token = lifetime.Token;
        var queue = new RunnerQueue(token, clock) { Lease = TimeSpan.FromSeconds(15), ExternalRunnersOnly = true };
        var doc = Document("personal");
        Task<StepAssignment?> Take(RunnerCall runner) => queue.TakeAsync(runner, TimeSpan.Zero, token);
        var (desk, laptop, target) = await ChoosePersonalRunnerAsync(ws, doc, clock, queue);
        var execution = new AgentExecution(queue, null, false);
        var transitions = System.Threading.Channels.Channel.CreateUnbounded<bool>();
        Task<bool> NextStatus() => transitions.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), token);
        var run = execution.RunAsync(ws, doc, "pick", leased => Task.FromResult(transitions.Writer.TryWrite(leased)), token, target);
        await WaitForQueuedAgentAsync(queue, token);
        Assert.Empty(queue.TeamClis(ws.Id));
        Assert.Null(await Take(desk with { Team = true }));
        Assert.Equal(["claude"], queue.TeamClis(ws.Id));
        Assert.Empty(queue.TeamClis("elsewhere"));
        Assert.Null(await Take(desk with { Owners = ["Taylor"] }));
        Assert.Null(await Take(desk with { Clis = ["codex"] }));
        Assert.Null(await Take(laptop));
        Assert.Null(await Take(desk with { AllowedWorkspaces = new HashSet<string> { "elsewhere" } }));
        var first = Assert.IsType<StepAssignment>(await Take(desk));
        Assert.True(await NextStatus());
        CheckAgentVisibility(queue, ws.Id);
        clock.Now = clock.Now.AddSeconds(16);
        Assert.False(await NextStatus());
        Assert.Null(await Take(laptop));
        var second = Assert.IsType<StepAssignment>(await Take(desk));
        Assert.NotEqual(first.LeaseId, second.LeaseId);
        Assert.True(await NextStatus());
        await lifetime.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }

    [Fact]
    public async Task CancelledAgentStartupLeavesNoJobFiles()
    {
        var ws = Workspaces.Create("Cancelled report");
        var writer = new Writer();
        var execution = new AgentExecution(new RunnerQueue(TestContext.Current.CancellationToken), writer, true);
        var runId = Guid.NewGuid().ToString("N");
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            execution.RunAsync(ws, Document(), runId, _ => Task.CompletedTask, cancelled.Token));

        Assert.Empty(writer.Inputs);
        if (Directory.Exists(HomeLayout.Cards))
            Assert.Empty(Directory.EnumerateDirectories(HomeLayout.Cards, runId, SearchOption.AllDirectories));
    }

    [Fact]
    public async Task RemoteLeaseIsWithdrawnWhenRecordingTheRunningStateFails()
    {
        var ws = Workspaces.Create("Queued report");
        var token = TestContext.Current.CancellationToken;
        var queue = new RunnerQueue(token);
        var warnings = new List<string>();
        var execution = new AgentExecution(queue, null, false, warnings.Add);
        var doc = Document("remote");
        var folder = CardStore.Runtime(ws.Folder, "agent-" + doc.Revision[..20]).JobDirectory("leased");
        var run = execution.RunAsync(ws, doc, "leased", _ =>
        {
            // Simulate external cleanup before the server reaches its own finally block.
            Directory.Delete(folder, recursive: true);
            throw new IOException("status unavailable");
        }, token);
        Assert.Null(await queue.TakeAsync(new RunnerCall(Clis: ["claude"]), TimeSpan.Zero, token));
        var lease = await queue.TakeAsync(new RunnerCall(Clis: ["claude"], Team: true), TimeSpan.FromSeconds(1), token);
        Assert.NotNull(lease);
        var error = await Assert.ThrowsAsync<IOException>(() => run.WaitAsync(TimeSpan.FromSeconds(5), token));
        Assert.Equal("status unavailable", error.Message);
        Assert.Contains("Could not clean up agent run leased", Assert.Single(warnings));
        Assert.True((await queue.PulseAsync(lease.Assignment, lease.LeaseId, token: token)).Stop);
    }

    private static void SaveSchedule(AgentStore store, AgentDocument doc, DateTimeOffset now)
    {
        using var hold = Workspaces.Exclusive();
        store.Save(doc, null, now);
        Assert.Equal(now.AddMinutes(1), store.State("orchard").Next);
        Assert.Throws<InvalidOperationException>(() => store.Save(doc, "stale", now));
    }

    [Fact]
    public async Task ScheduledSlotIsConsumedOnceAcrossServersAndMissedSlotsAreSkipped()
    {
        var ws = Workspaces.Create("Garden calendar");
        var store = new AgentStore(ws);
        var doc = Document();
        var clock = new Clock();
        var token = TestContext.Current.CancellationToken;
        var writer = new Writer { Wait = true };
        var scheduler = new AgentScheduler(() => [ws], new(new(), writer, true), clock, token, Assert.Fail);
        SaveSchedule(store, doc, clock.Now);
        clock.Now = clock.Now.AddMinutes(1);
        await scheduler.TickAsync();
        await writer.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        await new AgentScheduler(() => [ws], new(new(), writer, true), clock, token, Assert.Fail).TickAsync();
        using (Workspaces.Exclusive())
        {
            Assert.Throws<InvalidOperationException>(() => scheduler.Start(ws, doc, "manual"));
            var state = store.State("orchard");
            Assert.Equal(clock.Now.AddDays(1), state.Next);
            Assert.Equal("schedule", Assert.Single(state.Runs).Trigger);
            Assert.NotNull(state.Active);
            scheduler.Stop(state.Active);
        }
        for (var i = 0; i < 100 && store.State("orchard").Active != null; i++) await Task.Delay(50, token);
        Assert.Equal("stopped", store.State("orchard").Runs[0].Status);
        clock.Now = clock.Now.AddDays(1).AddHours(1);
        await scheduler.TickAsync();
        Assert.Single(writer.Inputs);
        Assert.Equal(clock.Now.AddHours(23), store.State("orchard").Next);
        File.WriteAllText(Path.Combine(store.Folder, "orchard", "AGENT.md"), "Edited elsewhere.");
        clock.Now = clock.Now.AddHours(23);
        await scheduler.TickAsync();
        Assert.Single(store.State("orchard").Runs);
        Assert.False(scheduler.KeepAlive);
    }

    [Fact]
    public void AReplacedHostReleasesOnlyAnAbandonedAgentRun()
    {
        var store = new AgentStore(Workspaces.Create("Replaced host"));
        using var hold = Workspaces.Exclusive();
        var now = DateTimeOffset.UtcNow;
        store.Save(Document(), null, now);
        var run = new AgentRun("replacement", now, "manual", "running",
            Owner: JobOwner.Current() with { Machine = "previous-container" }, UsesRunLock: true);
        using (store.LockRun("orchard"))
        {
            store.Write("orchard", store.State("orchard") with { Runs = [run] });
            Assert.Equal(run, store.State("orchard").Active);
        }
        var state = store.State("orchard");
        Assert.Null(state.Active);
        Assert.Equal("interrupted", Assert.Single(state.Runs).Status);
    }

    [Fact]
    public void DisconnectPausesSchedulesAndAnInterruptedRunIsNeverReplayed()
    {
        var ws = Workspaces.Create("Local schedule");
        var store = new AgentStore(ws);
        var clock = new Clock();
        using var hold = Workspaces.Exclusive();
        store.Save(Document(), null, clock.Now);
        var state = store.State("orchard");
        var owner = JobOwner.Current();
        var active = new AgentRun("active", clock.Now, "manual", "running", Owner: owner);
        store.Write("orchard", state with { Runs = [active] });
        Assert.Throws<InvalidOperationException>(store.PauseForDisconnect);
        store.Write("orchard", state with { Runs = [active with { Owner = owner with { StartedUtc = DateTime.UnixEpoch } }] });
        store.PauseForDisconnect();
        var paused = store.State("orchard");
        Assert.Equal("interrupted", Assert.Single(paused.Runs).Status);
        Assert.Null(paused.Revision);
        Assert.Null(paused.Next);
        Assert.Null(paused.Active);
    }

    private static async Task<PersonalTarget> ConnectPersonalAsync(RunnerQueue queue, string workspace, AgentDocument doc, string home)
    {
        var machine = new RunnerCall(Home: home, Clis: ["claude"]);
        Assert.Null(await queue.TakeAsync(machine, TimeSpan.Zero, TestContext.Current.CancellationToken));
        var target = queue.BindPersonal(workspace, doc.Definition.Spec, null);
        Assert.NotNull(target);
        return target;
    }

    [Fact]
    public async Task SavesRequireOriginAndConfirmationForUnattendedWork()
    {
        var ws = Workspaces.Create("Schedule access");
        var clock = new Clock();
        await using var server = await McpDashboard.StartAsync(ws.Folder, ownRunner: false, runnerClock: clock);
        using var http = new HttpClient();
        var doc = Document("personal");
        async Task<HttpStatusCode> Save(string origin, bool confirm, string? expectedRunner = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, server.Server.Url + "api/agents/save");
            request.Headers.Add("Origin", origin);
            request.Headers.Add("X-Kugg-Dashboard", "workspace");
            request.Content = new StringContent(JsonSerializer.Serialize(new
            {
                workspace = ws.Id,
                id = "orchard",
                yaml = doc.Yaml,
                markdown = doc.Markdown,
                confirm,
                expectedRunner
            }), Encoding.UTF8, "application/json");
            using var res = await http.SendAsync(request, TestContext.Current.CancellationToken);
            return res.StatusCode;
        }
        Assert.Equal(HttpStatusCode.Forbidden, await Save("https://elsewhere.test", true));
        Assert.Equal(HttpStatusCode.BadRequest, await Save(server.Server.Url.TrimEnd('/'), false));
        Assert.False(Directory.Exists(new AgentStore(ws).Folder));

        var queue = server.Server.Queue;
        var target = await ConnectPersonalAsync(queue, ws.Id, doc, "desk:/home");
        var origin = server.Server.Url.TrimEnd('/');
        clock.Now = clock.Now.AddMinutes(3);
        var replacement = await ConnectPersonalAsync(queue, ws.Id, doc, "laptop:/home");
        Assert.NotEqual(target, replacement);
        Assert.Equal(HttpStatusCode.Conflict, await Save(origin, true, target.Id));
        Assert.False(Directory.Exists(new AgentStore(ws).Folder));
        Assert.Equal(HttpStatusCode.OK, await Save(origin, true, replacement.Id));
        Assert.Equal(replacement, new AgentStore(ws).State("orchard").ScheduledRunner);
    }
}
