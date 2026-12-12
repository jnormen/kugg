using System.Net;
using System.Text;
using System.Text.Json;
using Kugg.Boards;
using Kugg.Dashboard;
using Kugg.Engine;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kugg.Tests;

public sealed class StandaloneAgentTests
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
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Wait { get; init; }

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken token)
        {
            Inputs.Add(options);
            Prompt = await File.ReadAllTextAsync(options.PromptFile, token);
            Ready.TrySetResult();
            if (Wait) await Task.Delay(Timeout.Infinite, token);
            await File.WriteAllTextAsync(options.ReportFile!, "Pear harvest", token);
            await File.WriteAllTextAsync(options.ReportFile! + ".outcome", "completed", token);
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
        Assert.True(doc.Definition.Spec.Schedule!.Enabled);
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
        Assert.Equal("Pear harvest", await execution.RunAsync(ws, Document(), "first", () => { }, token));
        Assert.Contains("Count pears.", writer.Prompt);
        Assert.Equal("my-model", Assert.Single(writer.Inputs).Model);
        Assert.NotEqual(ws.Folder, writer.Inputs[0].WorkingDirectory);
        var remote = execution.RunAsync(ws, Document("remote"), "second", () => { }, token);
        using var http = new HttpClient();
        var external = new RemoteRunner(http, server.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Team = true, Clis = ["claude"], Agents = _ => writer, RegistryPath = null, Home = "another-machine"
        };
        Assert.True(await external.RunOnceAsync(3, token));
        Assert.Equal("Pear harvest", await remote.WaitAsync(TimeSpan.FromSeconds(10), token));
        Assert.Equal(2, writer.Inputs.Count);
        Assert.Contains("Count pears.", writer.Prompt);
        Assert.DoesNotContain(Workspaces.Boards(ws), key => key.StartsWith("agent-"));
    }

    [Fact]
    public async Task RemoteLeaseIsWithdrawnWhenRecordingTheRunningStateFails()
    {
        var ws = Workspaces.Create("Queued report");
        var token = TestContext.Current.CancellationToken;
        var queue = new RunnerQueue(token);
        var execution = new AgentExecution(queue, null, false);
        var run = execution.RunAsync(ws, Document("remote"), "leased", () => throw new IOException("status unavailable"), token);
        Assert.Null(await queue.TakeAsync(new RunnerCall(Clis: ["claude"]), TimeSpan.Zero, token));
        var lease = await queue.TakeAsync(new RunnerCall(Clis: ["claude"], Team: true), TimeSpan.FromSeconds(1), token);
        Assert.NotNull(lease);
        var error = await Assert.ThrowsAsync<IOException>(() => run.WaitAsync(TimeSpan.FromSeconds(5), token));
        Assert.Equal("status unavailable", error.Message);
        Assert.True(queue.Pulse(lease.Assignment, lease.LeaseId).Stop);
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
        var context = new DashboardContext("http://localhost/", ws.Folder, new BoardIndex(ws.Folder, () => [], () => [ws]));
        var scheduler = new AgentScheduler(context, new(new(), writer, true), clock, token, Assert.Fail);
        using (Workspaces.Exclusive())
        {
            store.Save(doc, null, clock.Now);
            Assert.Equal(clock.Now.AddMinutes(1), store.State("orchard").Next);
            Assert.Throws<InvalidOperationException>(() => store.Save(doc, "stale", clock.Now));
        }
        clock.Now = clock.Now.AddMinutes(1);
        scheduler.Tick();
        await writer.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        new AgentScheduler(context, new(new(), writer, true), clock, token, Assert.Fail).Tick();
        using (Workspaces.Exclusive())
        {
            Assert.Throws<InvalidOperationException>(() => scheduler.Start(ws, doc, "manual"));
            var state = store.State("orchard");
            Assert.Equal(clock.Now.AddDays(1), state.Next);
            Assert.Equal("schedule", Assert.Single(state.Runs).Trigger);
            scheduler.Stop(state.Active!);
        }
        for (var i = 0; i < 100 && store.State("orchard").Active != null; i++) await Task.Delay(50, token);
        Assert.Equal("stopped", store.State("orchard").Runs[0].Status);
        clock.Now = clock.Now.AddDays(1).AddHours(1);
        scheduler.Tick();
        Assert.Single(writer.Inputs);
        Assert.Equal(clock.Now.AddHours(23), store.State("orchard").Next);
        File.WriteAllText(Path.Combine(store.Folder, "orchard", "AGENT.md"), "Edited elsewhere.");
        clock.Now = clock.Now.AddHours(23);
        scheduler.Tick();
        Assert.Single(store.State("orchard").Runs);
        Assert.False(scheduler.KeepAlive);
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
        var active = new AgentRun("active", clock.Now, "manual", "running", Owner: JobOwner.Current());
        store.Write("orchard", state with { Runs = [active] });
        Assert.Throws<InvalidOperationException>(store.PauseForDisconnect);
        store.Write("orchard", state with { Runs = [active with { Owner = active.Owner! with { StartedUtc = DateTime.UnixEpoch } }] });
        store.PauseForDisconnect();
        var paused = store.State("orchard");
        Assert.Equal("interrupted", Assert.Single(paused.Runs).Status);
        Assert.Null(paused.Revision);
        Assert.Null(paused.Next);
        Assert.Null(paused.Active);
    }

    [Fact]
    public void SkillOptRequiresLocalExecutionAndAConnectedProject()
    {
        var ws = Workspaces.Create("Local optimizer");
        var spec = new AgentSpec("Optimizer", "local", "codex", "automatic", "skillopt",
            Repository: Path.GetTempPath(), Skill: "workflow/spec", Source: "codex");
        var doc = new AgentDefinition("Agent", "optimizer", spec);
        doc.Validate();
        Assert.Throws<InvalidDataException>(() => SkillOpt.Target(ws, spec));
        foreach (var invalid in new[] {spec with { Execution = "remote" }, spec with { Skill = "../test" },
            spec with { Source = "all" }, spec with { Instructions = "./AGENT.md" }})
            Assert.Throws<InvalidDataException>(() => (doc with { Spec = invalid }).Validate());
    }

    [Fact]
    public async Task SavesRequireOriginAndConfirmationForUnattendedWork()
    {
        var ws = Workspaces.Create("Schedule access");
        await using var server = await McpDashboard.StartAsync(ws.Folder);
        using var http = new HttpClient();
        var doc = Document();
        async Task<HttpStatusCode> Save(string origin, bool confirm)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, server.Server.Url + "api/agents/save");
            request.Headers.Add("Origin", origin);
            request.Headers.Add("X-Kugg-Dashboard", "workspace");
            request.Content = new StringContent(JsonSerializer.Serialize(new
            {
                workspace = ws.Id, id = "orchard", yaml = doc.Yaml, markdown = doc.Markdown, confirm
            }), Encoding.UTF8, "application/json");
            using var res = await http.SendAsync(request, TestContext.Current.CancellationToken);
            return res.StatusCode;
        }
        Assert.Equal(HttpStatusCode.Forbidden, await Save("https://elsewhere.test", true));
        Assert.Equal(HttpStatusCode.BadRequest, await Save(server.Server.Url.TrimEnd('/'), false));
        Assert.False(Directory.Exists(new AgentStore(ws).Folder));
    }
}
