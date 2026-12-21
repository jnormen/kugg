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
}
