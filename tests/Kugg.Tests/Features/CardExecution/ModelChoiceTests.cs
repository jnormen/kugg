using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Infrastructure.Home;

namespace Kugg.Tests.Features.CardExecution;

/// <summary>An agent CLI cannot be asked which models it has, so a step tries its models in order. A
/// run that never starts gives way to the next model whatever its error says, and when none starts
/// the card asks its owner for one.</summary>
public sealed class ModelChoiceTests
{
    /// <summary>An agent CLI that starts only on the models it has. On another it ends with an error
    /// in words of its own, having taken no turn and written nothing.</summary>
    private sealed class PickyAgent(string says, params string[] has) : IAgentRunner
    {
        public List<string?> Tried { get; } = [];
        public bool StartedWork { get; init; }
        public bool SetStatusWithoutFlushing { get; init; }
        public string Tool => "codex";

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken)
        {
            lock (Tried) Tried.Add(options.Model);
            if (!has.Contains(options.Model))
            {
                var failure = System.Text.Json.JsonSerializer.Serialize(new { type = "turn.failed", error = new { message = says } });
                var stream = new CodexStream();
                stream.Accept("""{"type":"turn.started"}""", run);
                if (StartedWork) stream.Accept("""{"type":"item.started","item":{"type":"command_execution","command":"build"}}""", run);
                stream.Accept(failure, run);
                await File.WriteAllTextAsync(options.LogBase + ".jsonl", failure + "\n", cancellationToken);
                run.Turns = 0;
                if (SetStatusWithoutFlushing) run.Status = StepStatus.Error;
                return 1;
            }
            var file = options.ReportFile ?? throw new InvalidOperationException("No report file.");
            await File.WriteAllTextAsync(file, $"Done on {options.Model}.\n", cancellationToken);
            return 0;
        }
    }

    private static async Task<(SampleRepository Sample, string Card)> CardAsync(string models)
    {
        var sample = await SampleRepository.CreateAsync(("work", "done"));
        var step = Path.Combine(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key), "steps", "work.yaml");
        File.WriteAllText(step, File.ReadAllText(step).Replace("    instructions:", $"    models: [{models}]\n    instructions:"));
        var card = await Cards.CreateAsync(new(sample.Repo, SampleRepository.Key, "Write a greeting") { Tool = "codex", Source = ColumnTrigger.Mcp }, TestContext.Current.CancellationToken);
        return (sample, card);
    }

    /// <summary>An agent CLI that delivers on any model and remembers which it was given.</summary>
    private sealed class Delivering(string tool) : IAgentRunner
    {
        public List<string?> Tried { get; } = [];
        public string Tool => tool;

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken)
        {
            Tried.Add(options.Model);
            await File.WriteAllTextAsync(options.ReportFile!, $"Done on {tool}.\n", cancellationToken);
            return 0;
        }
    }

    private static async Task<(SampleRepository Sample, string Card)> PinnedCardAsync(string harness)
    {
        var sample = await SampleRepository.CreateAsync(("work", "done"));
        var step = Path.Combine(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key), "steps", "work.yaml");
        File.WriteAllText(step, File.ReadAllText(step).Replace("    instructions:", $"    harness: {harness}\n    instructions:"));
        var card = await Cards.CreateAsync(new(sample.Repo, SampleRepository.Key, "Write a greeting")
            { Tool = "codex", Model = "gpt-6.2-sol", Source = ColumnTrigger.Mcp }, TestContext.Current.CancellationToken);
        return (sample, card);
    }

    [Fact]
    public async Task Member_RunsOnItsPinnedHarnessWithAutomatic_When_TheJobsModelBelongsToAnotherHarness()
    {
        // Arrange
        var (sample, card) = await PinnedCardAsync("copilot");
        using var _ = sample;
        var (codex, copilot) = (new Delivering("codex"), new Delivering("copilot"));
        var harnesses = new RunnerHarnesses(tool => tool == "copilot" ? copilot : codex, _ => true, (_, _) => Task.FromResult<IReadOnlyList<string>?>(null));

        // Act
        await Cards.ExecuteAsync(new(sample.Repo, SampleRepository.Key, card) { Agents = codex, Harnesses = harnesses },
            TextWriter.Null, _ => { }, TestContext.Current.CancellationToken);

        // Assert
        var sut = sample.Card(card);
        Assert.Equal("done", sut.Stage);
        Assert.Empty(codex.Tried);
        Assert.Equal(["automatic"], copilot.Tried);
        Assert.Equal("copilot", sut.Steps.Single().Tool);
        Assert.StartsWith("automatic", sut.Steps.Single().ModelSource);
        Assert.Contains(sut.Events, e => e.Text.Contains("with Automatic"));
    }

    [Fact]
    public async Task Member_RunsOnTheJobsHarnessWithAutomatic_When_ItsPinnedHarnessIsNotSetUp()
    {
        // Arrange
        var (sample, card) = await PinnedCardAsync("copilot");
        using var _ = sample;
        var (codex, copilot) = (new Delivering("codex"), new Delivering("copilot"));
        var harnesses = new RunnerHarnesses(tool => tool == "copilot" ? copilot : codex, _ => false, (_, _) => Task.FromResult<IReadOnlyList<string>?>(null));

        // Act
        await Cards.ExecuteAsync(new(sample.Repo, SampleRepository.Key, card) { Agents = codex, Harnesses = harnesses },
            TextWriter.Null, _ => { }, TestContext.Current.CancellationToken);

        // Assert
        var sut = sample.Card(card);
        Assert.Equal("done", sut.Stage);
        Assert.Empty(copilot.Tried);
        Assert.Equal(["automatic"], codex.Tried);
        Assert.Contains(sut.Events, e => e.Text.Contains("copilot is not set up in Harnesses"));
    }

    [Fact]
    public async Task Member_WaitsForTheModelList_When_InheritingAcrossHarnesses()
    {
        // Arrange
        var (sample, card) = await PinnedCardAsync("copilot");
        using var _ = sample;
        var (codex, copilot) = (new Delivering("codex"), new Delivering("copilot"));
        var harnesses = new RunnerHarnesses(_ => copilot, _ => true, async (cli, token) =>
        {
            await Task.Yield();
            return cli == "copilot" ? ["gpt-6.2-sol"] : [];
        });

        // Act
        await Cards.ExecuteAsync(new(sample.Repo, SampleRepository.Key, card) { Agents = codex, Harnesses = harnesses },
            TextWriter.Null, _ => { }, TestContext.Current.CancellationToken);

        // Assert
        var sut = sample.Card(card);
        Assert.Empty(codex.Tried);
        Assert.Equal(["gpt-6.2-sol"], copilot.Tried);
        Assert.Equal("card", sut.Steps.Single().ModelSource);
    }

    [Fact]
    public async Task Member_KeepsTheJobsHarnessAndModel_When_ItInheritsBoth()
    {
        // Arrange
        var (sample, card) = await PinnedCardAsync("inherit");
        using var _ = sample;
        var (codex, copilot) = (new Delivering("codex"), new Delivering("copilot"));
        var harnesses = new RunnerHarnesses(tool => tool == "copilot" ? copilot : codex, _ => true, (_, _) => Task.FromResult<IReadOnlyList<string>?>(["gpt-6.2-sol"]));

        // Act
        await Cards.ExecuteAsync(new(sample.Repo, SampleRepository.Key, card) { Agents = codex, Harnesses = harnesses },
            TextWriter.Null, _ => { }, TestContext.Current.CancellationToken);

        // Assert
        var sut = sample.Card(card);
        Assert.Equal(["gpt-6.2-sol"], codex.Tried);
        Assert.Equal("card", sut.Steps.Single().ModelSource);
    }

    private static Task RunAsync(SampleRepository sample, string card, IAgentRunner agent, string? answer = null) =>
        Cards.ExecuteAsync(new(sample.Repo, SampleRepository.Key, card) { Agents = agent, Answer = answer }, TextWriter.Null, _ => { }, TestContext.Current.CancellationToken);

    private sealed class DelayedReport : IAgentRunner
    {
        public string Tool => "example";
        public List<int> Sizes { get; } = [];

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken token)
        {
            Sizes.Add(File.ReadAllText(options.PromptFile).Length);
            if (Sizes.Count > 1) await File.WriteAllTextAsync(options.ReportFile!, "Delivered", token);
            return 0;
        }
    }

    [Fact]
    public async Task RetryMeasuresTheActualAmendedPromptWithoutChangingTheFirstAttempt()
    {
        var (sample, card) = await CardAsync("local");
        using var _ = sample;
        var agent = new DelayedReport();
        await RunAsync(sample, card, agent);
        Assert.Equal(2, agent.Sizes.Count);
        Assert.True(agent.Sizes[1] > agent.Sizes[0]);
        Assert.Equal(agent.Sizes, sample.Card(card).Steps.Select(r => r.PromptUsage!.Chars));
    }

    [Theory]
    [InlineData("intake", "opus", "claude-opus-5.5")]
    [InlineData("test-checks", "sonnet", "claude-sonnet-5.5")]
    public async Task CompareColdStartsWithTheSameAvailableModelAndDelivery(string skill, string rejected, string alternative)
    {
        using var sample = await SampleRepository.CreateAsync(("parcel", "done"));
        var step = Path.Combine(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key), "steps", "parcel.yaml");
        var template = File.ReadAllText(step).Replace("instructions: ./instructions/work.md", $"skill: workflow/{skill}");
        foreach (var legacy in new[] { true, false })
        {
            File.WriteAllText(step, legacy ? template.Replace("    skill:", $"    models: [{rejected}, {alternative}, automatic]\n    skill:") : template);
            var id = await Cards.CreateAsync(new(sample.Repo, SampleRepository.Key, "Write a greeting")
                { Tool = "codex", Model = "automatic", Source = ColumnTrigger.Mcp }, TestContext.Current.CancellationToken);
            var agent = new PickyAgent("Unavailable in this fixture", "automatic");
            await RunAsync(sample, id, agent);
            var card = sample.Card(id);
            Assert.Equal("done", card.Stage);
            Assert.Equal(legacy ? 3 : 1, agent.Tried.Count);
            Assert.Equal(legacy ? 2 : 0, card.Steps.Count(s => s.Status == StepStatus.Error));
            Assert.Equal("completed", card.Steps.Last().Outcome);
            Assert.Equal("automatic", agent.Tried.Last());
        }
    }

    [Fact]
    public async Task BrokenStreamDoesNotRepeatAnUncertainRequestOrPublishPrivateDetails()
    {
        var (sample, card) = await CardAsync("pick-a, pick-b");
        using var _ = sample;
        var agent = new PickyAgent("stream disconnected before completion: https://private.example");
        await RunAsync(sample, card, agent);
        var failed = sample.Card(card);
        Assert.Equal(Stage.Failed, failed.Stage);
        Assert.Equal(["pick-a"], agent.Tried);
        Assert.Contains("stream disconnected", failed.Note);
        Assert.DoesNotContain("private.example", failed.Note);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConnectionFailureKeepsTheModelAndAllowsResumingTheSameCard(bool startedWork)
    {
        var (sample, card) = await CardAsync("pick-a, pick-b");
        using var _ = sample;
        var agent = new PickyAgent("workspace routing discovery failed") { StartedWork = startedWork };
        await RunAsync(sample, card, agent);
        var failed = sample.Card(card);
        Assert.Equal((Stage.Failed, "work"), (failed.Stage, failed.FailedAt));
        Assert.Contains("workspace routing discovery failed", failed.Note);
        Assert.Contains("Resume", failed.Note);
        Assert.Equal(startedWork ? 1 : 2, agent.Tried.Count);
        Assert.All(agent.Tried, model => Assert.Equal("pick-a", model));

        var recovered = new PickyAgent("", "pick-a");
        await RunAsync(sample, card, recovered);
        Assert.Equal("done", sample.Card(card).Stage);
        Assert.Equal(["pick-a"], recovered.Tried);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Step_TriesTheNextModel_When_TheCliDoesNotStartOnOne_WhateverItSays(bool setsStatus)
    {
        // Arrange: the CLI turns the first model down in words nobody has seen before.
        var (sample, card) = await CardAsync("first-pick, gpt-5.5");
        using var _ = sample;
        var agent = new PickyAgent("Your plan has no seat for that one.", "gpt-5.5") { SetStatusWithoutFlushing = setsStatus };

        // Act
        await RunAsync(sample, card, agent);

        // Assert: no error reached the card; its history says what happened.
        var sut = sample.Card(card);
        Assert.Equal("done", sut.Stage);
        Assert.Equal(["first-pick", "gpt-5.5"], agent.Tried);
        Assert.Equal([StepStatus.Error, StepStatus.Done], sut.Steps.Select(run => run.Status));
        Assert.Equal(agent.Tried, sut.Steps.Select(run => run.RequestedModel));
        Assert.All(sut.Steps, run => Assert.NotNull(run.AttemptId));
        Assert.All(sut.Steps, run => Assert.NotNull(run.Ended));
        Assert.NotEqual(sut.Steps[0].AttemptId, sut.Steps[1].AttemptId);
        Assert.Contains(sut.Events, e => e.Text.Contains("codex did not start on first-pick") && e.Text.Contains("Trying gpt-5.5"));
    }

    [Fact]
    public async Task Card_FailsWithTheClisWords_When_NoModelStarts_And_TheCliDoesNotBlameTheModel()
    {
        // Arrange: the CLI dies on every model for a reason that is not the model.
        var (sample, card) = await CardAsync("pick-a, pick-b");
        using var _ = sample;
        var agent = new PickyAgent("You are not signed in.");

        // Act
        await RunAsync(sample, card, agent);

        // Assert: both were tried, and the card failed as any failed run does, to be resumed once the reason is fixed.
        var sut = sample.Card(card);
        Assert.Equal((Stage.Failed, "work"), (sut.Stage, sut.FailedAt));
        Assert.Equal(["pick-a", "pick-b"], agent.Tried);
    }

    [Fact]
    public async Task Card_AsksItsOwnerForAModel_When_TheCliStartsOnNoneOfTheSteps()
    {
        // Arrange
        var (sample, card) = await CardAsync("opus-x, sonnet-x");
        using var _ = sample;
        var agent = new PickyAgent("The model is not supported with this account.", "gpt-5.5");

        // Act: every model of the step is turned down; the owner names another; the card goes on with it.
        await RunAsync(sample, card, agent);
        var asked = sample.Card(card);
        var refused = await Record.ExceptionAsync(() => RunAsync(sample, card, agent, "use something that works please"));
        await RunAsync(sample, card, agent, "gpt-5.5");
        var sut = sample.Card(card);

        // Assert: a question, not a failure; an answer that is no model's name is refused; the model is kept on the card.
        Assert.Equal(Stage.NeedsHuman, asked.Stage);
        Assert.Contains("Which model should codex use", asked.Note);
        Assert.Contains("opus-x, sonnet-x", asked.Note);
        Assert.Contains("The model is not supported with this account.", asked.Note);
        Assert.Contains("is not a model's name", Assert.IsType<InvalidOperationException>(refused).Message);
        Assert.Equal(("done", "gpt-5.5"), (sut.Stage, sut.Progress.ChosenModel));
        Assert.Equal(["opus-x", "sonnet-x", "gpt-5.5"], agent.Tried);
    }

    /// <summary>Reviewers that start only on gpt-5.5. The lead reads their reports and has one automatic exit.</summary>
    private sealed class Reviewers(string verdict) : IAgentRunner
    {
        private readonly PickyAgent _cli = new("The model is not supported with this account.", "gpt-5.5");
        public string Tool => _cli.Tool;
        public List<string> Started { get; } = [];

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken)
        {
            var exit = await _cli.RunAsync(options, run, flush, cancellationToken);
            if (exit != 0) return exit;
            lock (Started) Started.Add(options.Role);
            if (options.Role != "lead") await File.WriteAllTextAsync(options.ReportFile + ".outcome", verdict, cancellationToken);
            return 0;
        }
    }

    private static async Task<(SampleRepository Sample, string Card)> ReviewCardAsync(string execution, string model)
    {
        var sample = await SampleRepository.CreateAsync(("work", "check"), ("check", "done"));
        var steps = Path.Combine(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key), "steps");
        string Agent(string id, string named) => $"  - id: {id}\n    models: [{named}]\n    instructions: ./instructions/work.md\n";
        File.WriteAllText(Path.Combine(steps, "work.yaml"),
            $"id: work\nname: work\nexecution: {execution}\nagents:\n{Agent("code", model)}{Agent("test", model)}{Agent("security", "gpt-5.5")}"
            + "routes:\n  - outcome: ASK\n    when: Evidence is missing.\n    to: check\n  - outcome: PASS\n    when: No findings.\n    to: check\n");
        File.WriteAllText(Path.Combine(steps, "check.yaml"),
            $"id: check\nname: check\ninputs: [work]\nagents:\n{Agent("lead", "gpt-5.5")}routes:\n  - outcome: completed\n    to: done\n");
        var card = await Cards.CreateAsync(new(sample.Repo, SampleRepository.Key, "Write a greeting") { Tool = "codex", Source = ColumnTrigger.Mcp }, TestContext.Current.CancellationToken);
        return (sample, card);
    }

    [Theory]
    [InlineData("parallel")]
    [InlineData("sequential")]
    public async Task Card_AsksItsOwnerForAModel_When_TheStepHasAnAskRouteOfItsOwn(string execution)
    {
        // Arrange: two of three reviewers name a model the CLI does not have.
        var (sample, card) = await ReviewCardAsync(execution, "review-x");
        using var _ = sample;
        var agent = new Reviewers("PASS");

        // Act
        await RunAsync(sample, card, agent);
        var asked = sample.Card(card);
        await RunAsync(sample, card, agent, "gpt-5.5");
        var sut = sample.Card(card);

        // Assert: the question reaches the owner instead of the step's ASK route, and the answer finishes the review.
        Assert.Equal((Stage.NeedsHuman, "work"), (asked.Stage, asked.Progress.PausedAt));
        Assert.Contains("did not start code", asked.Note);
        Assert.Contains("did not start test", asked.Note);
        Assert.DoesNotContain("Done on", asked.Note);
        Assert.Equal("done", sut.Stage);
        Assert.Equal("lead", agent.Started[^1]);
    }

    [Fact]
    public async Task ModelQuestion_ResumesTheStepThatAsked_When_TheBoardSendsAnswersElsewhere()
    {
        // Arrange: the agents' own questions on check go back to work.
        using var sample = await SampleRepository.CreateAsync(("work", "check"), ("check", "done"));
        foreach (var (id, model) in new[] { ("work", "gpt-5.5"), ("check", "absent-x") })
        {
            var step = Path.Combine(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key), "steps", id + ".yaml");
            File.WriteAllText(step, File.ReadAllText(step).Replace("    instructions:", $"    models: [{model}]\n    instructions:")
                + (id == "check" ? "resumeAfterQuestion: work\n" : ""));
        }
        var card = await Cards.CreateAsync(new(sample.Repo, SampleRepository.Key, "Write a greeting") { Tool = "codex", Source = ColumnTrigger.Mcp }, TestContext.Current.CancellationToken);
        var agent = new PickyAgent("The model is not supported with this account.", "gpt-5.5");

        // Act
        await RunAsync(sample, card, agent);
        var asked = sample.Card(card);
        await RunAsync(sample, card, agent, "gpt-5.5");

        // Assert: only check runs again.
        Assert.Equal(("check", "check"), (asked.Progress.PausedAt, asked.Progress.Destination));
        Assert.Equal("done", sample.Card(card).Stage);
        Assert.Equal(["gpt-5.5", "absent-x", "gpt-5.5"], agent.Tried);
    }

    [Theory]
    [InlineData("parallel", 3)]
    [InlineData("sequential", 1)]
    public async Task LegacyRouteStillAllowsOwnerQuestionsAndResumesTheAskingStep(string execution, int started)
    {
        // Arrange
        var (sample, card) = await ReviewCardAsync(execution, "gpt-5.5");
        using var _ = sample;
        var agent = new Reviewers("@ask");

        // Act
        await RunAsync(sample, card, agent);
        var waiting = sample.Card(card);
        var resumed = new Reviewers("ASK");
        await RunAsync(sample, card, resumed, "Use European addresses.");

        // Assert
        Assert.Equal((Stage.NeedsHuman, "work", "work"), (waiting.Stage, waiting.Progress.PausedAt, waiting.Progress.Destination));
        Assert.Equal(started, agent.Started.Count);
        Assert.Contains("code", resumed.Started);
        Assert.Contains("lead", resumed.Started);
        Assert.Equal("done", sample.Card(card).Stage);
    }

    [Fact]
    public async Task Card_FollowsTheAskRoute_When_AnAgentChoseIt()
    {
        // Arrange
        var (sample, card) = await ReviewCardAsync("parallel", "gpt-5.5");
        using var _ = sample;

        // Act
        await RunAsync(sample, card, new Reviewers("ASK"));

        // Assert
        Assert.Equal("done", sample.Card(card).Stage);
    }

    [Fact]
    public async Task Agent_KeepsItsOwnModel_When_TheOwnerNamedOneForAnEarlierAgent()
    {
        // Arrange: only the first step lacks a model that starts.
        var sample = await SampleRepository.CreateAsync(("work", "check"), ("check", "done"));
        using var _ = sample;
        foreach (var (id, model) in new[] { ("work", "absent-x"), ("check", "pinned-x") })
        {
            var step = Path.Combine(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key), "steps", id + ".yaml");
            File.WriteAllText(step, File.ReadAllText(step).Replace("    instructions:", $"    models: [{model}]\n    instructions:"));
        }
        var card = await Cards.CreateAsync(new(sample.Repo, SampleRepository.Key, "Write a greeting") { Tool = "codex", Source = ColumnTrigger.Mcp }, TestContext.Current.CancellationToken);
        var agent = new PickyAgent("The model is not supported with this account.", "gpt-5.5", "pinned-x");

        // Act
        await RunAsync(sample, card, agent);
        var asked = sample.Card(card);
        await RunAsync(sample, card, agent, "gpt-5.5");
        var sut = sample.Card(card);

        // Assert
        Assert.Contains("Agents on codex use it when none of their own models start.", asked.Note);
        Assert.Equal("done", sut.Stage);
        Assert.Equal(["absent-x", "gpt-5.5", "pinned-x"], agent.Tried);
        Assert.Equal("owner", sut.Steps.Single(run => run.RequestedModel == "gpt-5.5").ModelSource);
        Assert.Equal("member", sut.Steps.Single(run => run.RequestedModel == "pinned-x").ModelSource);
        Assert.Equal("gpt-5.5", sut.Progress.ReserveModel("codex"));
        Assert.Null(sut.Progress.ReserveModel("claude"));
    }
}
