using System.Text.Json;
using Kugg.Dashboard.Features.Agents;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Features.Skills;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Runners;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Tests.Features.Agents;

public sealed partial class StandaloneAgentTests
{
    [Fact]
    public async Task AppliedProposalSurvivesHistoryRotation()
    {
        SkillCatalog.EnsureGlobalSkills();
        var ws = Workspaces.Create("Review");
        var clock = new Clock();
        var store = new AgentStore(ws);
        var doc = Document();
        var token = TestContext.Current.CancellationToken;
        var scheduler = new AgentScheduler(() => [ws], new(new(), new Writer(), true), clock, token, Assert.Fail);
        using (Workspaces.Exclusive())
        {
            store.Save(doc, null, clock.Now);
            var body = FactoryOptimizer.Skills(ws).Single(s => s.Id == "workflow/intake").Profile.Body;
            var runs = Enumerable.Range(1, 10).Select(n => new AgentRun(n.ToString(), clock.Now, "manual", "completed", clock.Now, "complete")).ToList();
            runs[9] = runs[9] with { Proposal = new SkillProposal("workflow/intake", body, body + "\n- Trial.\n") };
            store.Write("orchard", store.State("orchard") with { Runs = runs });
            Assert.Equal(SkillProposal.Applied, SkillProposals.Change(ws, "orchard", "10", true).Proposal?.Status);
            scheduler.Start(ws, doc, "manual");
        }
        for (var i = 0; i < 100 && store.State("orchard").Active != null; i++) await Task.Delay(50, token);
        using (Workspaces.Exclusive())
        {
            Assert.Null(store.State("orchard").Active);
            Assert.Contains(store.State("orchard").Runs, r => r.Id == "10");
            SkillProposals.Change(ws, "orchard", "10", false);
            Assert.DoesNotContain("Trial.", FactoryOptimizer.Skills(ws).Single(s => s.Id == "workflow/intake").Profile.Body);
        }
    }

    [Fact]
    public async Task PersonalRunnerAdvertisesStaticScanningWithoutSkillOpt()
    {
        var ws = Workspaces.Create("Scan");
        var token = TestContext.Current.CancellationToken;
        var queue = new RunnerQueue(token) { ExternalRunnersOnly = true };
        var machine = JsonSerializer.Deserialize<RunnerCall>("""{"home":"pc","clis":["codex"],"skillScan":true}""", BoardJson.Options)!;
        Assert.Null(await queue.TakeAsync(machine, TimeSpan.Zero, token));
        var selected = Assert.Single(queue.PersonalMachines(ws.Id, null));
        Assert.True(selected.SkillScan);
        var execution = new AgentExecution(queue, null, false);
        var run = execution.ScanAsync(ws, selected, null, "{}", token);
        await WaitForQueuedAgentAsync(queue, token);
        Assert.Null(await queue.TakeAsync(machine with { SkillScan = false }, TimeSpan.Zero, token));
        Assert.Null(await queue.TakeAsync(machine with { Home = "other" }, TimeSpan.Zero, token));
        var grant = Assert.IsType<StepAssignment>(await queue.TakeAsync(machine, TimeSpan.Zero, token));
        Assert.True(grant.SkillScan);
        Assert.Null(grant.Optimization);
        Assert.False(grant.UsesRepository);
        var report = new RunnerCall(Home: machine.Home, Assignment: grant.Assignment, LeaseId: grant.LeaseId,
            Results: [new(grant.Members.Single(), "completed", "scan")]);
        await queue.ReportAsync(grant.Assignment, grant.LeaseId, report, token);
        Assert.Equal("scan", await run.WaitAsync(TimeSpan.FromSeconds(5), token));
    }

    [Fact]
    public void OptimizerCannotAddPermissionsToAHeaderlessSkill()
    {
        var ws = Workspaces.Create("Plain notes");
        var folder = Directory.CreateDirectory(Path.Combine(Workspaces.SkillsFolder(ws), "notes"));
        var file = Path.Combine(folder.FullName, "SKILL.md");
        const string original = "Collect notes.";
        File.WriteAllText(file, original);
        var suggestion = new SkillProposal("notes", original, "---\naccess: write\ntools: [Bash]\n---\nCollect notes.");
        Assert.Throws<InvalidOperationException>(() => SkillProposals.Apply(ws, suggestion));
        Assert.Equal(original, File.ReadAllText(file));
        SkillProposals.Apply(ws, suggestion with { Body = "Summarize notes." });
        Assert.Equal("Summarize notes.", File.ReadAllText(file).Trim());
    }

    private static void CheckSkillPermissionsAndFiles(SkillEntry shared, SkillEntry copy)
    {
        // What the skill may do comes from its header, which no suggestion touches.
        Assert.Equal((shared.Profile.Access, shared.Profile.Name), (copy.Profile.Access, copy.Profile.Name));
        Assert.Equal(shared.Profile.Models, copy.Profile.Models);
        Assert.Equal(shared.Profile.Skills, copy.Profile.Skills);
        Assert.Equal(shared.Profile.AllowedTools, copy.Profile.AllowedTools);
        Assert.Equal(shared.Files.Order(), copy.Files.Order());
    }

    private static void CheckOwnerEdits(WorkspaceInfo ws, SkillProposal undone)
    {
        var id = undone.Skill;
        SkillEntry Current() => FactoryOptimizer.Skills(ws).Single(s => s.Id == id);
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
    }

    [Fact]
    public void AnOptimizerSuggestionIsAppliedToTheWorkspaceCopyAndCanBeUndone()
    {
        SkillCatalog.EnsureGlobalSkills();
        var ws = Workspaces.Create("Heron pond");
        const string id = "workflow/spec";
        SkillEntry Current() => FactoryOptimizer.Skills(ws).Single(s => s.Id == id);
        var shared = Current();
        Assert.Equal(SkillCatalog.GlobalScope, shared.Scope);
        var sharedText = File.ReadAllText(shared.SkillFile);
        var proposal = new SkillProposal(id, shared.Profile.Body, shared.Profile.Body + "\n\n## Learned\n- Ask about herons first.\n");

        var applied = SkillProposals.Apply(ws, proposal);
        var copy = Current();
        Assert.Equal(SkillCatalog.WorkspaceScope, copy.Scope);
        Assert.EndsWith("- Ask about herons first.", copy.Profile.Body.TrimEnd());
        CheckSkillPermissionsAndFiles(shared, copy);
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

        CheckOwnerEdits(ws, undone);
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
        var body = FactoryOptimizer.Skills(ws).Single(s => s.Id == "workflow/intake").Profile.Body;
        var state = store.State("orchard");
        store.Write("orchard", state with
        {
            Runs = [
            new AgentRun("second", clock.Now, "manual", "completed", clock.Now, "No validated improvement."),
            new AgentRun("first", clock.Now, "manual", "completed", clock.Now, "Proposed edits.",
                Proposal: new SkillProposal("workflow/intake", body, body + "\n- Count the otters.\n"))]
        });

        Assert.Throws<InvalidOperationException>(() => SkillProposals.Change(ws, "orchard", "second", apply: true));
        Assert.Throws<InvalidOperationException>(() => SkillProposals.Change(ws, "orchard", "missing", apply: true));
        var applied = SkillProposals.Change(ws, "orchard", "first", apply: true);
        Assert.Equal(SkillProposal.Applied, applied.Proposal?.Status);
        Assert.Equal(SkillProposal.Applied, store.State("orchard").Runs.Single(run => run.Id == "first").Proposal?.Status);
        Assert.Contains("Count the otters.", FactoryOptimizer.Skills(ws).Single(s => s.Id == "workflow/intake").Profile.Body);
        var reverted = SkillProposals.Change(ws, "orchard", "first", apply: false);
        Assert.Equal(SkillProposal.Pending, reverted.Proposal?.Status);
        Assert.Equal(SkillCatalog.GlobalScope, FactoryOptimizer.Skills(ws).Single(s => s.Id == "workflow/intake").Scope);
        var saved = store.State("orchard").Runs.Single(run => run.Id == "first").Proposal;
        Assert.NotNull(saved);
        Assert.Null(saved.Written);
    }

    private static string SaveTriageSuggestion(WorkspaceInfo ws)
    {
        var clock = new Clock();
        var body = FactoryOptimizer.Skills(ws).Single(s => s.Id == "workflow/triage").Profile.Body;
        using (Workspaces.Exclusive())
        {
            var store = new AgentStore(ws);
            store.Save(Document(), null, clock.Now);
            store.Write("orchard", store.State("orchard") with
            {
                Runs = [
                new AgentRun("dawn", clock.Now, "manual", "completed", clock.Now, "Score 0.500 → 0.750",
                    Proposal: new SkillProposal("workflow/triage", body, body + "\n- Name the kingfisher.\n"))]
            });
        }
        return body;
    }

    private static async Task CheckMissingOptimizerAsync(McpDashboard server, string workspace)
    {
        // Starting a run needs the tool on the server: the refusal says how to get it.
        var start = await server.Client.CallToolAsync("optimize_skill", new Dictionary<string, object?>
        { ["workspace"] = workspace, ["skill"] = "workflow/triage", ["cli"] = "claude", ["source"] = "claude", ["confirmed"] = true }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(start.IsError);
        Assert.Contains("kugg skillopt install", Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(start.Content)).Text);
    }

    [Fact]
    public async Task SuggestionsAreListedAppliedAndUndoneOverMcp()
    {
        SkillCatalog.EnsureGlobalSkills();
        var ws = Workspaces.Create("Kingfisher bank");
        var body = SaveTriageSuggestion(ws);
        var token = TestContext.Current.CancellationToken;
        await using var server = await McpDashboard.StartAsync(ws.Folder, new Writer());
        async Task<(bool Error, JsonElement Value, string Text)> Call(string tool, string? run = null)
        {
            var args = new Dictionary<string, object?> { ["workspace"] = ws.Id };
            if (run != null) (args["agent"], args["run"]) = ("orchard", run);
            var result = await server.Client.CallToolAsync(tool, args, cancellationToken: token);
            var text = Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(result.Content)).Text;
            return (result.IsError == true, result.IsError == true ? default : JsonSerializer.Deserialize<JsonElement>(text), text);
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
        Assert.Contains("Name the kingfisher.", FactoryOptimizer.Skills(ws).Single(s => s.Id == "workflow/triage").Profile.Body);
        Assert.True((await Call("apply_skill_proposal", "dawn")).Error);
        Assert.Equal("pending", (await Call("revert_skill_proposal", "dawn")).Value.GetProperty("status").GetString());
        Assert.Equal(body, FactoryOptimizer.Skills(ws).Single(s => s.Id == "workflow/triage").Profile.Body);
        Assert.Equal("pending", Assert.Single((await Call("list_skill_proposals")).Value.EnumerateArray()).GetProperty("status").GetString());

        var followed = (await Call("get_skill_optimization", "dawn")).Value;
        Assert.Equal(("completed", true, "pending"), (followed.GetProperty("status").GetString(), followed.GetProperty("ended").GetBoolean(),
            followed.GetProperty("proposalStatus").GetString()));
        Assert.Contains("Name the kingfisher.", followed.GetProperty("proposedInstructions").GetString());
        Assert.True((await Call("get_skill_optimization", "dusk")).Error);

        await CheckMissingOptimizerAsync(server, ws.Id);
    }

    [Theory]
    [InlineData("personal")]
    [InlineData("team")]
    public async Task RunnerSkillOptRequiresOptInAndMatchingCheckoutBeforeReceivingInstructions(string mode)
    {
        SkillCatalog.EnsureGlobalSkills();
        var ws = Workspaces.Create("History");
        const string repo = "github.com/acme/sample";
        WorkspaceRepos.AttachRunner(ws, repo);
        var spec = new AgentSpec("Optimizer", mode, "codex", "automatic", "skillopt",
            Repository: repo, Skill: "workflow/spec", Source: "codex");
        var doc = AgentDocument.Read(new AgentDefinition("Agent", "optimizer", spec).Yaml(), "");
        var token = TestContext.Current.CancellationToken;
        var queue = new RunnerQueue(token) { ExternalRunnersOnly = true };
        var machine = new RunnerCall(Home: "pc", Clis: ["codex"], Team: mode == "team", Repositories: [repo], SkillOpt: true);
        Task<StepAssignment?> Take(RunnerCall runner) => queue.TakeAsync(runner, TimeSpan.Zero, token);
        Assert.Null(await Take(machine));
        var target = queue.BindPersonal(ws.Id, spec, null);
        var run = new AgentExecution(queue, null, false).RunAsync(ws, doc, "optimize", _ => Task.CompletedTask, token, target);
        await WaitForQueuedAgentAsync(queue, token);
        Assert.Null(await Take(machine with { SkillOpt = false }));
        Assert.Null(await Take(machine with { Repositories = ["github.com/acme/other"] }));
        Assert.Null(await Take(machine with { Team = !machine.Team }));
        var grant = Assert.IsType<StepAssignment>(await Take(machine));
        Assert.Equal(new RunnerOptimization(repo, "codex", "workflow/spec"), grant.Optimization);
        var result = JsonSerializer.Serialize(new OptimizationResult("score", "Proposal"), BoardJson.Options);
        var report = new RunnerCall(Home: machine.Home, Assignment: grant.Assignment, LeaseId: grant.LeaseId,
            Results: [new(grant.Members.Single(), "completed", result)]);
        await queue.ReportAsync(grant.Assignment, grant.LeaseId, report, token);
        var completed = await run.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal("score", completed.Report);
        Assert.NotNull(completed.Proposal);
        Assert.Equal("Proposal", completed.Proposal.Body);
        Assert.Equal(SkillOpt.Target(ws, spec).Profile.Body, completed.Proposal.Base);
    }

    [Fact]
    public void AManualOptimizationCannotOverwriteAnotherRunnerOrSchedule()
    {
        var store = new AgentStore(Workspaces.Create("Scheduled optimization"));
        const string id = "optimize-workflow-spec";
        var spec = new AgentSpec("Optimizer", "local", "codex", "automatic", "skillopt",
            Repository: Path.GetTempPath(), Skill: "workflow/spec", Source: "codex");
        AgentDocument DocumentFor(AgentSpec value) => AgentDocument.Read(new AgentDefinition("Agent", id, value).Yaml(), "");
        using var hold = Workspaces.Exclusive();
        var now = DateTimeOffset.UtcNow;
        SkillProposalTools.SaveManualOptimizer(store, DocumentFor(spec), now);
        SkillProposalTools.SaveManualOptimizer(store, DocumentFor(spec with { Cli = "claude" }), now);
        Assert.Equal("claude", store.Get(id).Definition.Spec.Cli);
        foreach (var configured in new[] { spec with { Execution = "team", Repository = "github.com/team/project" },
                     spec with { Schedule = new("0 8 * * 1", "UTC", true) } })
        {
            store.Save(DocumentFor(configured), store.Get(id).Revision, now);
            var next = store.State(id).Next;
            Assert.Throws<InvalidOperationException>(() => SkillProposalTools.SaveManualOptimizer(store, DocumentFor(spec), now));
            Assert.Equal(configured, store.Get(id).Definition.Spec);
            Assert.Equal(next, store.State(id).Next);
        }
    }

    [Fact]
    public void SkillOptRequiresExplicitExecutionAndAConnectedProject()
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
}
