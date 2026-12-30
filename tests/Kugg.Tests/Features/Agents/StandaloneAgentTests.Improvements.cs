using System.Text;
using System.Text.Json;
using Kugg.Dashboard.Features.Agents;
using Kugg.Dashboard.Features.Improvements;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.CardExecution;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;

namespace Kugg.Tests.Features.Agents;

public sealed partial class StandaloneAgentTests
{
    private const string Improved = "workflow/intake";

    private static AgentDocument ImprovementDocument() => AgentDocument.Read(new AgentDefinition("Agent", ImprovementEvidence.Agent,
        new("Find improvements", "local", "claude", "automatic", ImprovementEvidence.Task, Input: "last-30-days")).Yaml(), "");

    private static async Task AddFinishedAsync(BoardRuntime runtime, string id, DateTimeOffset created, bool trouble, CancellationToken token)
    {
        StepRun Run() => new()
        {
            Step = "intake", Status = StepStatus.Done, Skills = [Improved],
            WorkspaceRun = new(1, "intake", "Intake", null, false, "orchestrator"), Started = created, Ended = created.AddMinutes(1)
        };
        await runtime.Board.UpdateAsync(b => b.Jobs.Add(new Card
        {
            Id = id, Title = "Sensitive title", Branch = "", Base = "", Stage = "done", Type = "story", Created = created, Ended = created.AddMinutes(5),
            Steps = trouble ? [Run(), Run()] : [Run()]
        }), token);
    }

    private static async Task<ImprovementEffect> EffectAsync(WorkspaceInfo ws, CancellationToken token) =>
        ImprovementEffect.Measure(new ImprovementStore(ws).Read().Single(i => i.Status == Improvement.Applied),
            (await ImprovementEvidence.FinishedAsync(ws, token)).Select(c => (c.Card.Job, c.Good)));

    [Fact]
    public async Task ImprovementsAreFoundAppliedMeasuredAndUndone()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var ws = WorkspaceSetup.Create("Improving factory", template: BoardTemplate.Enterprise);
        var runtime = CardStore.Runtime(ws.Folder, "orchestrator");
        string Text() => FactoryOptimizer.Skills(ws).Single(s => s.Id == Improved).Profile.Body.ReplaceLineEndings("\n");
        var original = Text();
        var lines = original.Split('\n').Where(l => l.Trim().Length > 20 && !l.Contains("{{") && original.Split(l).Length == 2).Take(2).ToArray();
        object Suggest(string title, string line) => new { title, why = "It never asked.", cause = "instruction", skill = Improved,
            jobs = new[] { "orchestrator/001", "orchestrator/002" }, edits = new[] { new { find = line, replace = line + " " + title + "." } } };
        var writer = new Writer { Response = JsonSerializer.Serialize(new { report = "Two jobs repeated work.", suggestions = new[] { Suggest("Ask about herons", lines[0]), Suggest("Ask about otters", lines[1]) } }) };
        var clock = new Clock { Now = DateTimeOffset.UtcNow };
        var scheduler = new AgentScheduler(() => [ws], new(new(), writer, true), clock, token, Assert.Fail);
        var agents = new AgentStore(ws);
        async Task<AgentRun> RunAsync()
        {
            using (Workspaces.Exclusive())
            {
                if (!agents.Ids().Contains(ImprovementEvidence.Agent)) agents.Save(ImprovementDocument(), null, clock.Now);
                scheduler.Start(ws, agents.Get(ImprovementEvidence.Agent), "manual");
            }
            for (var i = 0; i < 200 && scheduler.Running; i++) await Task.Delay(50, token);
            using (Workspaces.Exclusive()) return agents.State(ImprovementEvidence.Agent).Runs[0];
        }

        // Act and assert: one job with trouble is no pattern, so no model is called
        await AddFinishedAsync(runtime, "001-one", clock.Now.AddHours(-3), trouble: true, token);
        Assert.Equal(ImprovementEvidence.Nothing, (await RunAsync()).Report);
        Assert.Empty(writer.Inputs);

        // A second one is. The owner's words travel along, titles do not.
        await AddFinishedAsync(runtime, "002-two", clock.Now.AddHours(-2), trouble: false, token);
        var ended = (await ImprovementEvidence.FinishedAsync(ws, token)).Single(c => c.Card.Job.Id == "002-two").Card.Job.Ended!.Value;
        var answer = ".evaluations-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("002-two"))) + ".json";
        JobEvaluation[] said = [new(Guid.NewGuid(), ended, ended, 1, null, [], null, null, "It forgot the herons", Good: false)];
        File.WriteAllText(Path.Combine(runtime.StateDirectory, answer), JsonSerializer.Serialize(said, BoardJson.Options));
        var run = await RunAsync();
        Assert.True(run.Status == "completed", run.Report);
        Assert.Contains("It forgot the herons", writer.Input);
        Assert.DoesNotContain("Sensitive title", writer.Input);
        var store = new ImprovementStore(ws);
        var pending = store.Read();
        Assert.Equal(2, pending.Count);

        // Both are applied to the workspace's own copy, on top of each other.
        using (Workspaces.Exclusive()) store.Apply([.. pending.Select(i => i.Id)], clock.Now);
        Assert.Contains("Ask about herons.", Text());
        Assert.Contains("Ask about otters.", Text());
        Assert.Throws<InvalidOperationException>(() => store.Apply([pending[0].Id], clock.Now));
        using (Workspaces.Exclusive()) store.Undo(pending[1].Id, clock.Now);
        Assert.DoesNotContain("otters", Text());

        // The effect waits for enough similar jobs.
        Assert.Equal("early", (await EffectAsync(ws, token)).Verdict);
        for (var i = 3; i < 9; i++) await AddFinishedAsync(runtime, $"00{i}-before", clock.Now.AddHours(-i), trouble: true, token);
        for (var i = 10; i < 18; i++) await AddFinishedAsync(runtime, $"0{i}-after", clock.Now.AddMinutes(i), trouble: false, token);
        Assert.Equal(new ImprovementEffect(8, 8, 0, 8, "better"), await EffectAsync(ws, token));

        // A change that is no longer in the skill is not presented as applied, and can only leave the list.
        var file = FactoryOptimizer.Skills(ws).Single(s => s.Id == Improved).SkillFile;
        var written = File.ReadAllText(file);
        Assert.True(store.InPlace(store.Read().Single(i => i.Id == pending[0].Id)));
        Assert.Throws<InvalidOperationException>(() => store.Forget(pending[0].Id, clock.Now));
        File.WriteAllText(file, written.Replace("Ask about herons.", "Ask about ducks."));
        Assert.False(store.InPlace(store.Read().Single(i => i.Id == pending[0].Id)));
        Assert.Throws<InvalidOperationException>(() => store.Undo(pending[0].Id, clock.Now));
        File.WriteAllText(file, written);

        // Undoing the last one brings the shared skill back.
        using (Workspaces.Exclusive()) store.Undo(pending[0].Id, clock.Now);
        Assert.Equal(original, Text());
        Assert.Equal(SkillCatalog.GlobalScope, FactoryOptimizer.Skills(ws).Single(s => s.Id == Improved).Scope);
    }

    [Fact]
    public void AnImprovementAgentReadsTheWholeWorkspaceOnly()
    {
        // Arrange
        var sut = ImprovementDocument().Definition;

        // Act and assert
        sut.Validate();
        foreach (var invalid in new[] { sut.Spec with { Skill = Improved }, sut.Spec with { Input = "card-metrics" }, sut.Spec with { Instructions = "./AGENT.md" } })
            Assert.Throws<InvalidDataException>(() => (sut with { Spec = invalid }).Validate());
        Assert.Throws<InvalidDataException>(() => (sut with { Spec = sut.Spec with { Task = "prompt", Instructions = "./AGENT.md" } }).Validate());
    }
}
