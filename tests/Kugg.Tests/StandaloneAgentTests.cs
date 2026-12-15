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
        Assert.Equal("Pear harvest", (await execution.RunAsync(ws, Document(), "first", () => { }, token)).Report);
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
        Assert.Equal("Pear harvest", (await remote.WaitAsync(TimeSpan.FromSeconds(10), token)).Report);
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
        Assert.True((await queue.PulseAsync(lease.Assignment, lease.LeaseId, token: token)).Stop);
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
        using (Workspaces.Exclusive())
        {
            store.Save(doc, null, clock.Now);
            Assert.Equal(clock.Now.AddMinutes(1), store.State("orchard").Next);
            Assert.Throws<InvalidOperationException>(() => store.Save(doc, "stale", clock.Now));
        }
        clock.Now = clock.Now.AddMinutes(1);
        scheduler.Tick();
        await writer.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        new AgentScheduler(() => [ws], new(new(), writer, true), clock, token, Assert.Fail).Tick();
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
    public void AnOptimizerSuggestionIsAppliedToTheWorkspaceCopyAndCanBeUndone()
    {
        SkillCatalog.EnsureGlobalSkills();
        var ws = Workspaces.Create("Heron pond");
        const string id = "workflow/spec";
        SkillEntry Current() => SkillOpt.Skills(ws).Single(s => s.Id == id);
        var shared = Current();
        Assert.Equal(SkillCatalog.GlobalScope, shared.Scope);
        var sharedText = File.ReadAllText(shared.SkillFile);
        var proposal = new SkillProposal(id, shared.Profile.Body, shared.Profile.Body + "\n\n## Learned\n- Ask about herons first.\n");

        var applied = SkillProposals.Apply(ws, proposal);
        var copy = Current();
        Assert.Equal(SkillCatalog.WorkspaceScope, copy.Scope);
        Assert.EndsWith("- Ask about herons first.", copy.Profile.Body.TrimEnd());
        // What the skill may do comes from its header, which no suggestion touches.
        Assert.Equal((shared.Profile.Access, shared.Profile.Name), (copy.Profile.Access, copy.Profile.Name));
        Assert.Equal(shared.Profile.Models, copy.Profile.Models);
        Assert.Equal(shared.Profile.Skills, copy.Profile.Skills);
        Assert.Equal(shared.Profile.AllowedTools, copy.Profile.AllowedTools);
        Assert.Equal(shared.Files.Order(), copy.Files.Order());
        Assert.Equal(sharedText, File.ReadAllText(shared.SkillFile));
        Assert.Equal(SkillProposal.Applied, applied.Status);
        Assert.Throws<InvalidOperationException>(() => SkillProposals.Apply(ws, applied));
        // A second suggestion made from the earlier instructions is stale now.
        Assert.Throws<InvalidOperationException>(() => SkillProposals.Apply(ws, proposal));

        var undone = SkillProposals.Revert(ws, applied);
        Assert.Equal(SkillProposal.Pending, undone.Status);
        Assert.False(Directory.Exists(copy.Directory));
        Assert.Equal(SkillCatalog.GlobalScope, Current().Scope);
        Assert.Throws<InvalidOperationException>(() => SkillProposals.Revert(ws, undone));

        // An owner's edit after applying is theirs: undoing must not discard it.
        var again = SkillProposals.Apply(ws, undone);
        File.AppendAllText(Current().SkillFile, "\nThe owner's own rule.\n");
        Assert.Throws<InvalidOperationException>(() => SkillProposals.Revert(ws, again));

        // A skill the workspace already owns is replaced and restored, not removed.
        var owned = Current();
        var ownedText = File.ReadAllText(owned.SkillFile);
        var next = SkillProposals.Apply(ws, new SkillProposal(id, owned.Profile.Body, "Write the specification in three lines."));
        Assert.Equal("Write the specification in three lines.", Current().Profile.Body.Trim());
        SkillProposals.Revert(ws, next);
        Assert.Equal(ownedText, File.ReadAllText(owned.SkillFile));

        // A suggestion whose header would no longer parse, or for a skill that is gone, changes nothing.
        Assert.Throws<InvalidOperationException>(() => SkillProposals.Apply(ws, new SkillProposal("workflow/heron", "a", "b")));
    }

    [Fact]
    public void ApplyingASuggestionIsRecordedOnItsRun()
    {
        SkillCatalog.EnsureGlobalSkills();
        var ws = Workspaces.Create("Otter creek");
        var clock = new Clock();
        var store = new AgentStore(ws);
        using var hold = Workspaces.Exclusive();
        store.Save(Document(), null, clock.Now);
        var body = SkillOpt.Skills(ws).Single(s => s.Id == "workflow/intake").Profile.Body;
        var state = store.State("orchard");
        store.Write("orchard", state with { Runs = [
            new AgentRun("second", clock.Now, "manual", "completed", clock.Now, "No validated improvement."),
            new AgentRun("first", clock.Now, "manual", "completed", clock.Now, "Proposed edits.",
                Proposal: new SkillProposal("workflow/intake", body, body + "\n- Count the otters.\n"))] });

        Assert.Throws<InvalidOperationException>(() => SkillProposals.Change(ws, "orchard", "second", apply: true));
        Assert.Throws<InvalidOperationException>(() => SkillProposals.Change(ws, "orchard", "missing", apply: true));
        Assert.Equal(SkillProposal.Applied, SkillProposals.Change(ws, "orchard", "first", apply: true).Proposal!.Status);
        Assert.Equal(SkillProposal.Applied, store.State("orchard").Runs[1].Proposal!.Status);
        Assert.Contains("Count the otters.", SkillOpt.Skills(ws).Single(s => s.Id == "workflow/intake").Profile.Body);
        Assert.Equal(SkillProposal.Pending, SkillProposals.Change(ws, "orchard", "first", apply: false).Proposal!.Status);
        Assert.Equal(SkillCatalog.GlobalScope, SkillOpt.Skills(ws).Single(s => s.Id == "workflow/intake").Scope);
        Assert.Null(store.State("orchard").Runs[1].Proposal!.Written);
    }

    [Fact]
    public async Task SuggestionsAreListedAppliedAndUndoneOverMcp()
    {
        SkillCatalog.EnsureGlobalSkills();
        var ws = Workspaces.Create("Kingfisher bank");
        var clock = new Clock();
        var token = TestContext.Current.CancellationToken;
        var body = SkillOpt.Skills(ws).Single(s => s.Id == "workflow/triage").Profile.Body;
        using (Workspaces.Exclusive())
        {
            var store = new AgentStore(ws);
            store.Save(Document(), null, clock.Now);
            store.Write("orchard", store.State("orchard") with { Runs = [
                new AgentRun("dawn", clock.Now, "manual", "completed", clock.Now, "Score 0.500 → 0.750",
                    Proposal: new SkillProposal("workflow/triage", body, body + "\n- Name the kingfisher.\n"))] });
        }
        await using var server = await McpDashboard.StartAsync(ws.Folder, new Writer());
        async Task<(bool Error, JsonElement Value, string Text)> Call(string tool, string? run = null)
        {
            var args = new Dictionary<string, object?> { ["workspace"] = ws.Id };
            if (run != null) (args["agent"], args["run"]) = ("orchard", run);
            var result = await server.Client.CallToolAsync(tool, args, cancellationToken: token);
            var text = Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(result.Content)).Text;
            return (result.IsError == true, result.IsError == true ? default : JsonDocument.Parse(text).RootElement, text);
        }

        var listed = Assert.Single((await Call("list_skill_proposals")).Value.EnumerateArray());
        Assert.Equal(("orchard", "dawn", "workflow/triage", "pending"), (listed.GetProperty("agent").GetString(), listed.GetProperty("run").GetString(),
            listed.GetProperty("skill").GetString(), listed.GetProperty("status").GetString()));
        Assert.Contains("0.750", listed.GetProperty("report").GetString());
        Assert.Contains("Name the kingfisher.", listed.GetProperty("proposedInstructions").GetString());

        var missing = await Call("apply_skill_proposal", "dusk");
        Assert.True(missing.Error);
        Assert.Contains("no suggestion", missing.Text);
        Assert.Equal("applied", (await Call("apply_skill_proposal", "dawn")).Value.GetProperty("status").GetString());
        Assert.Contains("Name the kingfisher.", SkillOpt.Skills(ws).Single(s => s.Id == "workflow/triage").Profile.Body);
        Assert.True((await Call("apply_skill_proposal", "dawn")).Error);
        Assert.Equal("pending", (await Call("revert_skill_proposal", "dawn")).Value.GetProperty("status").GetString());
        Assert.Equal(body, SkillOpt.Skills(ws).Single(s => s.Id == "workflow/triage").Profile.Body);
        Assert.Equal("pending", Assert.Single((await Call("list_skill_proposals")).Value.EnumerateArray()).GetProperty("status").GetString());

        var followed = (await Call("get_skill_optimization", "dawn")).Value;
        Assert.Equal(("completed", true, "pending"), (followed.GetProperty("status").GetString(), followed.GetProperty("ended").GetBoolean(),
            followed.GetProperty("proposalStatus").GetString()));
        Assert.Contains("Name the kingfisher.", followed.GetProperty("proposedInstructions").GetString());
        Assert.True((await Call("get_skill_optimization", "dusk")).Error);

        // Starting a run needs the tool on the server: the refusal says how to get it.
        var start = await server.Client.CallToolAsync("optimize_skill", new Dictionary<string, object?>
            { ["workspace"] = ws.Id, ["skill"] = "workflow/triage", ["cli"] = "claude", ["confirmed"] = true }, cancellationToken: token);
        Assert.True(start.IsError);
        Assert.Contains("kugg skillopt install", Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(start.Content)).Text);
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
