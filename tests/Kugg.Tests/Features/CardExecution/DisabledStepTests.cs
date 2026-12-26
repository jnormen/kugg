using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Tests.Features.CardExecution;

/// <summary>A step that is switched off on a board of the owner's own: it runs nothing, and its cards
/// follow the route the board names for it. The steps here have names no template uses.</summary>
public sealed class DisabledStepTests
{
    private sealed class Elsewhere : IStepExecutor
    {
        public List<string> Ran { get; } = [];

        public Task<List<MemberReport>> RunAsync(StepWork work, CancellationToken token)
        {
            Ran.Add(work.Step.Id);
            return Task.FromResult(work.Step.Agents.Select(member => new MemberReport(member.Id, "completed", $"{work.Step.Id} is done.\n")).ToList());
        }
    }

    private static string StepFile(SampleRepository sample, string step) =>
        Path.Combine(Workspaces.BoardFolder(sample.Workspace, SampleRepository.Key), "steps", $"{step}.yaml");

    /// <summary>Write <paramref name="step"/> again with <paramref name="yaml"/> after its ID and name.</summary>
    private static void Rewrite(SampleRepository sample, string step, string yaml) =>
        File.WriteAllText(StepFile(sample, step), $"id: {step}\nname: {step}\n{yaml}");

    private const string OneMember = "agents:\n  - id: code\n    instructions: ./instructions/work.md\n";

    private static Task<string> NewCardAsync(SampleRepository sample) =>
        Cards.CreateAsync(new(sample.Repo, SampleRepository.Key, "Write a greeting") { Tool = "claude", Source = ColumnTrigger.Mcp }, TestContext.Current.CancellationToken);

    private static Task<int> RunAsync(SampleRepository sample, string card, Elsewhere steps, string? answer = null) =>
        Cards.ExecuteAsync(new(sample.Repo, SampleRepository.Key, card) { Agents = new NoAgent(), Steps = steps, Answer = answer },
            TextWriter.Null, _ => { }, TestContext.Current.CancellationToken);

    private static BoardDefinition Load(SampleRepository sample) =>
        BoardDefinition.Load(Workspaces.BoardFolder(sample.Workspace, SampleRepository.Key));

    [Fact]
    public async Task Navigator_PassesTheStepBy_When_ItIsOff_AndHasOneRoute()
    {
        // Arrange: three steps, the middle one off.
        using var sample = await SampleRepository.CreateAsync(("draft", "polish"), ("polish", "ship"), ("ship", "done"));
        Rewrite(sample, "polish", $"disabled: true\n{OneMember}routes:\n  - outcome: completed\n    to: ship\n");
        var card = await NewCardAsync(sample);
        var sut = new Elsewhere();

        // Act
        await RunAsync(sample, card, sut);

        // Assert: the step that is off ran nothing, the card's history says so, and the card ended.
        Assert.Equal(["draft", "ship"], sut.Ran);
        var left = sample.Card(card);
        Assert.Equal("done", left.Stage);
        Assert.Contains(left.Events, e => e.Text == "Skipped polish: the step is off" && e.StepId == "polish");
    }

    [Fact]
    public async Task Navigator_FollowsTheNamedOutcome_When_TheStepThatIsOffHasSeveralRoutes()
    {
        // Arrange: the step that is off would send a card back with REDO; the board names FINE for it.
        using var sample = await SampleRepository.CreateAsync(("draft", "inspect"), ("inspect", "ship"), ("ship", "done"));
        Rewrite(sample, "inspect", $"disabled: true\nwhenDisabled: FINE\n{OneMember}routes:\n"
            + "  - outcome: REDO\n    when: Something is wrong.\n    to: draft\n  - outcome: FINE\n    when: Nothing is wrong.\n    to: ship\n");
        var card = await NewCardAsync(sample);
        var sut = new Elsewhere();

        // Act
        await RunAsync(sample, card, sut);

        // Assert
        Assert.Equal(["draft", "ship"], sut.Ran);
        Assert.Contains(sample.Card(card).Events, e => e is { StepId: "inspect", Outcome: "FINE", Destination: "ship" });
    }

    [Fact]
    public async Task Navigator_StartsAtTheNextStep_When_TheStepANewCardEntersIsOff()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("sort", "draft"), ("draft", "done"));
        Rewrite(sample, "sort", $"disabled: true\n{OneMember}routes:\n  - outcome: completed\n    to: draft\n");
        var card = await NewCardAsync(sample);
        var sut = new Elsewhere();

        // Act
        await RunAsync(sample, card, sut);

        // Assert
        Assert.Equal(["draft"], sut.Ran);
        Assert.Equal("done", sample.Card(card).Stage);
    }

    [Fact]
    public async Task Navigator_WaitsForTheOwner_AndGoesOnAfterTheAnswer_When_TheRouteOfTheStepThatIsOffAsksFirst()
    {
        // Arrange: the route a skipped card follows asks its owner before the card moves on.
        using var sample = await SampleRepository.CreateAsync(("draft", "polish"), ("polish", "ship"), ("ship", "done"));
        Rewrite(sample, "polish", $"disabled: true\n{OneMember}routes:\n  - outcome: completed\n    to: ship\n    approval:\n      mode: always\n");
        var card = await NewCardAsync(sample);
        var sut = new Elsewhere();

        // Act: the first run stops at the question; a second one answers it.
        await RunAsync(sample, card, sut);
        var waiting = sample.Card(card);
        await RunAsync(sample, card, sut, answer: "Go on.");

        // Assert: the owner was told nothing ran, and the answer took the card on from where it waited.
        Assert.Equal(Stage.NeedsHuman, waiting.Stage);
        Assert.Contains("polish is switched off on this board, so it did not run", waiting.Note);
        Assert.Equal(["draft", "ship"], sut.Ran);
        Assert.Equal("done", sample.Card(card).Stage);
    }

    [Fact]
    public async Task Navigator_RunsTheStep_When_ItNamesAnOutcomeForBeingOff_ButIsOn()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("draft", "polish"), ("polish", "done"));
        Rewrite(sample, "polish", $"whenDisabled: completed\n{OneMember}routes:\n  - outcome: completed\n    to: done\n");
        var card = await NewCardAsync(sample);
        var sut = new Elsewhere();

        // Act
        await RunAsync(sample, card, sut);

        // Assert
        Assert.Equal(["draft", "polish"], sut.Ran);
    }

    [Fact]
    public void SkipDisabled_KeepsWhatTheCardWasGiven_When_NoStepHasReadItYet()
    {
        // Arrange: a card carrying its owner's change request into a step that is off.
        var step = new StepDefinition
        {
            Id = "polish", Name = "Polish", Disabled = true,
            Routes = [new RouteDefinition { Outcome = "completed", To = "ship" }],
        };
        var ship = new StepDefinition { Id = "ship", Name = "Ship", Routes = [new RouteDefinition { Outcome = "completed", To = "done" }] };
        var definition = new BoardDefinition
        {
            Folder = "sample", ReadSource = _ => "",
            Board = new("sample", "Sample", "polish", [], BoardDefinition.DefaultMaxVisits, null),
            Steps = new() { ["polish"] = step, ["ship"] = ship },
        };
        var sut = new Card { Id = "001-card", Title = "Card", Branch = "work/001-card", Base = "main", Stage = "polish", Workflow = new(), Feedback = ["response-3.md"] };

        // Act
        Workflow.SkipDisabled(sut, new(definition, "sample", new HashSet<string>()), step);

        // Assert
        Assert.Equal("ship", sut.Stage);
        Assert.Equal(["response-3.md"], sut.Feedback);
    }

    [Theory]
    [InlineData("gate", "FAIL", "build")]
    [InlineData("gate", "PASS", "acceptance")]
    [InlineData("acceptance", "CHANGES", "build")]
    [InlineData("acceptance", "ROUTINE", "pr")]
    [InlineData("acceptance", "SYSTEMS", "pr")]
    [InlineData("acceptance", "PASS", "pr")]
    [InlineData("review-change-decision", "BROADEN", "review")]
    [InlineData("review-change-decision", "CHANGES", "build")]
    [InlineData("review-change-decision", "PASS", "docs")]
    [InlineData("gate", "HIGH_RISK", "mutation")]
    [InlineData("mutation", "FAIL", "build")]
    [InlineData("mutation", "UNMEASURED", "acceptance")]
    [InlineData("mutation", "PASS", "acceptance")]
    [InlineData("docs", "UPDATED", "gate")]
    [InlineData("docs", "UNCHANGED", "approve")]
    [InlineData("pr", "TEXT", "review-text")]
    [InlineData("pr", "ROUTINE", "review-change")]
    [InlineData("pr", "SYSTEMS", "review-systems")]
    [InlineData("pr", "FULL", "review")]
    [InlineData("pr", "ASK", Stage.NeedsHuman)]
    [InlineData("approve", "APPROVED", "merge")]
    [InlineData("approve", "ASK", Stage.NeedsHuman)]
    [InlineData("approve", "CHANGES", "build")]
    [InlineData("approve", "WAITING", "approve")]
    [InlineData("merge", "REVIEW_REQUIRED", "approve")]
    [InlineData("merge", "BLOCKED", Stage.NeedsHuman)]
    [InlineData("merge", "MERGED", "merged")]
    [InlineData("merge", "CONFLICT", "resolve")]
    [InlineData("merge", "UPDATE_REQUIRED", "refresh")]
    [InlineData("approve", "CONFLICT", "resolve")]
    [InlineData("approve", "UPDATE_REQUIRED", "refresh")]
    [InlineData("refresh", "CONFLICT", "resolve")]
    [InlineData("refresh", "RECHECK", "recheck")]
    [InlineData("gate", "DOCS_ONLY", "pr")]
    [InlineData("review-text", "PASS", "approve")]
    [InlineData("review-text", "CHANGES", "build")]
    [InlineData("refresh", "REFRESHED", "review-refresh")]
    [InlineData("review-refresh", "PASS", "approve")]
    [InlineData("review-refresh", "CHANGES", "build")]
    [InlineData("refresh", "ASK", Stage.NeedsHuman)]
    [InlineData("resolve", "RESOLVED", "rebuild")]
    [InlineData("rebuild", "completed", "recheck")]
    [InlineData("recheck", "FAIL", "rebuild")]
    [InlineData("recheck", "HIGH_RISK", "mutation")]
    [InlineData("recheck", "PASS", "acceptance")]
    [InlineData("resolve", "ASK", Stage.NeedsHuman)]
    public void TemplateRoutesReportedEvidence(string from, string outcome, string destination)
    {
        var board = BoardDefinition.Default.Value;
        var step = board.Steps[from];
        var card = new Card { Id = "001", Title = "Check", Base = "main", Branch = "topic", Stage = from, Workflow = new() };
        Assert.False(step.Disabled);
        var result = Workflow.Decide(step, step.Agents.Select(member => new MemberReport(member.Id,
            step.Agents.Count > 1 && member.Id == "health" ? "PASS" : outcome, "Observation")).ToList());
        Workflow.FollowRoute(card, new(board, board.Board.Id, new HashSet<string>()), step, result);
        Assert.Equal(destination, card.Stage);
        Assert.Equal(outcome == "WAITING", card.Progress.NotBefore.HasValue);
    }

    [Fact]
    public void IntegratedTextCannotTakeTheDocumentationShortcut()
    {
        var board = BoardDefinition.Default.Value;
        var shortcut = new MemberReport("checks", "DOCS_ONLY", "Only one documentation line changed");
        Assert.Equal("DOCS_ONLY", Workflow.Decide(board.Steps["gate"], [shortcut]).Outcome);
        Assert.Throws<InvalidDataException>(() => Workflow.Decide(board.Steps["recheck"], [shortcut]));
    }

    [Fact]
    public async Task PublishedReworkLimitPreservesOlderCardAndOnlyCountsAutomaticReturns()
    {
        using var sample = await SampleRepository.CreateAsync(("detour", "weave"), ("weave", "check"), ("check", "detour"));
        Rewrite(sample, "detour", $"disabled: true\n{OneMember}routes:\n  - outcome: completed\n    to: weave\n    measurement: {{rework: true}}\n");
        Rewrite(sample, "check", $"{OneMember}routes:\n  - outcome: completed\n    to: weave\n    measurement: {{rework: true}}\n");
        var work = $"{OneMember}routes:\n  - outcome: completed\n    to: check\n";
        Rewrite(sample, "weave", "askAfterVisits: 1\n" + work);
        var original = await NewCardAsync(sample);
        var first = new Elsewhere();
        Assert.Equal(2, await RunAsync(sample, original, first));
        Assert.Equal(["weave", "check"], first.Ran);
        var history = sample.Card(original).QualityEvents!.ToArray();

        Rewrite(sample, "weave", "maxReworkAttempts: 2\n" + work);
        var card = await NewCardAsync(sample);
        var sut = new Elsewhere();
        Assert.Equal(2, await RunAsync(sample, card, sut));

        Assert.Equal(["weave", "check", "weave", "check", "weave", "check"], sut.Ran);
        var waiting = sample.Card(card);
        Assert.Equal(Stage.NeedsHuman, waiting.Stage);
        Assert.Equal("weave", waiting.Progress.Destination);
        Assert.Equal("check", waiting.Progress.PausedAt);
        Assert.Contains("2 automatic rework attempts", waiting.Note);
        Assert.Equal(history, sample.Card(original).QualityEvents);
        foreach (var id in new[] { original, card })
        {
            var resumed = new Elsewhere();
            Assert.Equal(2, await RunAsync(sample, id, resumed, "One more pass"));
            Assert.Equal(["weave", "check"], resumed.Ran);
            Assert.Equal(Stage.NeedsHuman, sample.Card(id).Stage);
        }
    }

    [Fact]
    public async Task RepeatedBypassCountsOnlyDecisionsAtTheDestinationAndAllowsRecovery()
    {
        using var sample = await SampleRepository.CreateAsync(("detour", "weave"), ("weave", "detour"));
        Rewrite(sample, "detour", $"disabled: true\naskAfterVisits: 1\n{OneMember}routes:\n  - outcome: completed\n    to: weave\n");
        Rewrite(sample, "weave", $"askAfterVisits: 2\n{OneMember}routes:\n  - outcome: completed\n    to: detour\n");
        var card = await NewCardAsync(sample);
        var steps = new Elsewhere();

        Assert.Equal(2, await RunAsync(sample, card, steps));
        Assert.Equal(["weave", "weave"], steps.Ran);
        var waiting = sample.Card(card);
        Assert.Equal(Stage.NeedsHuman, waiting.Stage);
        Assert.Equal("weave", waiting.Progress.Destination);
        Assert.Equal("detour", waiting.Progress.PausedAt);

        var resumed = new Elsewhere();
        Assert.Equal(2, await RunAsync(sample, card, resumed, "One more pass"));
        Assert.Equal(["weave"], resumed.Ran);
        Assert.Equal("weave", sample.Card(card).Progress.Destination);
    }

    [Fact]
    public void CleanUpdatesNeverConsumeTheConflictLimit()
    {
        var board = BoardDefinition.Default.Value;
        var card = new Card { Id = "001", Title = "Update", Base = "main", Branch = "topic", Stage = "approve",
            AutoBuild = true, Workflow = new(), QualityEvents = [] };
        var scope = new RouteScope(board, board.Board.Id, new HashSet<string>());
        for (var i = 0; i < 3; i++)
        {
            Workflow.FollowRoute(card, scope, board.Steps["approve"], new("UPDATE_REQUIRED", "new base"));
            Assert.Equal("refresh", card.Stage);
            Workflow.FollowRoute(card, scope, board.Steps["refresh"], new("REFRESHED", "same change"));
            Assert.Equal("review-refresh", card.Stage);
            Workflow.FollowRoute(card, scope, board.Steps["review-refresh"], new("PASS", "verified"));
            Assert.Equal("approve", card.Stage);
        }
        foreach (var from in new[] { "approve", "refresh" })
        {
            Workflow.FollowRoute(card, scope, board.Steps[from], new("CONFLICT", "formats"));
            Assert.Equal("resolve", card.Stage);
            Workflow.FollowRoute(card, scope, board.Steps["resolve"], new("RESOLVED", "both changes"));
            Assert.Equal("rebuild", card.Stage);
        }
        Workflow.FollowRoute(card, scope, board.Steps["merge"], new("CONFLICT", "new conflict"));
        Assert.Equal(Stage.NeedsHuman, card.Stage);
        Assert.Equal("resolve", card.Progress.Destination);
        Assert.Contains("new conflict", card.Note);
    }

    [Theory]
    [InlineData("BROADEN", "CHANGES", "build")]
    [InlineData("CHANGES", "BROADEN", "build")]
    [InlineData("PASS", "BROADEN", "review")]
    [InlineData("BROADEN", "PASS", "review")]
    [InlineData("PASS", "PASS", "docs")]
    public void SystemsReviewPrioritizesCorrectionsThenEscalation(string design, string testing, string destination)
    {
        var board = BoardDefinition.Default.Value;
        var step = board.Steps["review-systems"];
        var card = new Card { Id = "001", Title = "Retry", Base = "main", Branch = "topic", Stage = step.Id, Workflow = new() };
        var result = Workflow.Decide(step, step.Agents.Select(agent => new MemberReport(agent.Id,
            agent.Id switch { "design" => design, "testing" => testing, _ => "PASS" }, agent.Name ?? agent.Id)).ToList());
        Workflow.FollowRoute(card, new(board, board.Board.Id, new HashSet<string>()), step, result);
        Assert.Equal(step.Id + "-decision", card.Stage);
        var summary = board.Steps[card.Stage];
        Assert.Contains(step.Id, summary.Inputs);
        Workflow.FollowRoute(card, new(board, board.Board.Id, new HashSet<string>()), summary, result);
        Assert.Equal(destination, card.Stage);
    }

    [Theory]
    [InlineData("review-change")]
    [InlineData("review-systems")]
    [InlineData("review")]
    public void RepositoryHealthCanRequireRebuildAndRetestOnEveryReviewPath(string id)
    {
        var board = BoardDefinition.Default.Value;
        var step = board.Steps[id];
        var health = Assert.Single(step.Agents, agent => agent.Skill == "review/repository-health");
        Assert.Equal(SkillProfile.ReadOnly, health.Access);
        Assert.Contains("score.py", StepPrompts.AgentInstructions(board, health));
        var card = new Card { Id = "001", Title = "Repair", Base = "main", Branch = "topic", Stage = id, Workflow = new() };
        var scope = new RouteScope(board, board.Board.Id, new HashSet<string>());
        StepOutcome Decision(string outcome) => Workflow.Decide(step, step.Agents.Select(agent =>
            new MemberReport(agent.Id, agent == health ? outcome : "PASS", "Observation")).ToList());

        Assert.Equal("PASS", Decision("PASS").Outcome);
        var waiting = new Card { Id = "002", Title = "Scope", Base = "main", Branch = "other", Stage = id, Workflow = new() };
        Workflow.FollowRoute(waiting, scope, step, Decision("ASK"));
        Assert.Equal((Stage.NeedsHuman, step.Id), (waiting.Stage, waiting.Progress.Destination));
        Assert.Equal("UNCLEAR", Decision("UNCLEAR").Outcome);
        Workflow.FollowRoute(card, scope, step, Decision("CHANGES"));
        Assert.Equal(step.Id + "-decision", card.Stage);
        var summary = board.Steps[card.Stage];
        Assert.Contains(step.Id, summary.Inputs);
        Workflow.FollowRoute(card, new(board, board.Board.Id, new HashSet<string>()), summary, Decision("CHANGES"));
        Assert.Equal("build", card.Stage);
        Workflow.FollowRoute(card, scope, board.Steps[card.Stage], new("completed", "Repaired"));
        Assert.Equal("gate", card.Stage);
    }

    [Fact]
    public void TestReviewerCanReturnAMaskedFailureEvenWhenOtherReviewersPass()
    {
        var board = BoardDefinition.Default.Value;
        var step = board.Steps["review"];
        var card = new Card { Id = "001", Title = "Retry", Base = "main", Branch = "topic", Stage = step.Id, Workflow = new() };
        var reports = step.Agents.Select(member => member.Skill == "review/test-mindset"
            ? new MemberReport(member.Id, "CHANGES", "The test now accepts duplicate orders on retry.")
            : new MemberReport(member.Id, "PASS", "No findings.")).ToList();
        var result = Workflow.Decide(step, reports);
        Workflow.FollowRoute(card, new(board, board.Board.Id, new HashSet<string>()), step, result);
        Assert.Equal(step.Id + "-decision", card.Stage);
        var summary = board.Steps[card.Stage];
        Assert.Contains(step.Id, summary.Inputs);
        Workflow.FollowRoute(card, new(board, board.Board.Id, new HashSet<string>()), summary, result);
        Assert.Equal("build", card.Stage);
    }

    [Fact]
    public async Task Load_Throws_When_AStepThatIsOffHasSeveralRoutes_AndNamesNone()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("draft", "inspect"), ("inspect", "done"));
        Rewrite(sample, "inspect", $"disabled: true\n{OneMember}routes:\n"
            + "  - outcome: REDO\n    when: Something is wrong.\n    to: draft\n  - outcome: FINE\n    when: Nothing is wrong.\n    to: done\n");

        // Act
        var sut = Assert.Throws<InvalidDataException>(() => Load(sample));

        // Assert
        Assert.Contains("is off and has several routes. Name the outcome its cards follow in whenDisabled: REDO, FINE.", sut.Message);
    }

    [Fact]
    public async Task Load_Throws_When_WhenDisabledNamesAnOutcomeTheStepHasNoRouteFor()
    {
        // Arrange: the step is on, and the mistake is found all the same.
        using var sample = await SampleRepository.CreateAsync(("draft", "done"));
        Rewrite(sample, "draft", $"whenDisabled: FINE\n{OneMember}routes:\n  - outcome: completed\n    to: done\n");

        // Act
        var sut = Assert.Throws<InvalidDataException>(() => Load(sample));

        // Assert
        Assert.Contains("Unknown outcome 'FINE' for whenDisabled", sut.Message);
    }

    [Fact]
    public async Task Load_Throws_When_StepsThatAreOffLeadOnlyToEachOther()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("draft", "polish"), ("polish", "draft"));
        foreach (var (step, to) in new[] { ("draft", "polish"), ("polish", "draft") })
            Rewrite(sample, step, $"disabled: true\n{OneMember}routes:\n  - outcome: completed\n    to: {to}\n");

        // Act
        var sut = Assert.Throws<InvalidDataException>(() => Load(sample));

        // Assert
        Assert.Contains("Steps that are off lead only to each other: draft, polish.", sut.Message);
    }

    [Fact]
    public async Task Step_WritesTheSwitchAndItsOutcome_When_TheStepIsOff()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("draft", "inspect"), ("inspect", "done"));
        Rewrite(sample, "inspect", $"disabled: true\nwhenDisabled: FINE\n{OneMember}routes:\n"
            + "  - outcome: REDO\n    when: Something is wrong.\n    to: draft\n  - outcome: FINE\n    when: Nothing is wrong.\n    to: done\n");
        var loaded = Load(sample);

        // Act
        var sut = BoardYamlWriter.Step(loaded.Steps["inspect"]);
        var on = BoardYamlWriter.Step(loaded.Steps["draft"]);

        // Assert: the editor writes what the loader read, and nothing for a step that is on.
        Assert.Contains("disabled: true\nwhenDisabled: FINE\n", sut);
        Assert.DoesNotContain("isabled", on);
    }
}
