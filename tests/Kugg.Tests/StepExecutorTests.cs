using Kugg.Boards;
using Kugg.Engine;

namespace Kugg.Tests;

/// <summary>The navigator with its steps run elsewhere: it decides the step and follows the route,
/// and whoever runs the step only returns what the members delivered.</summary>
public sealed class StepExecutorTests
{
    private sealed class Elsewhere : IStepExecutor
    {
        public List<(string Step, int Visit)> Ran { get; } = [];

        public Task<List<MemberReport>> RunAsync(StepWork work, CancellationToken token)
        {
            Ran.Add((work.Step.Id, work.Job.Progress.Visit));
            return Task.FromResult(work.Step.Agents.Select(member => new MemberReport(member.Id, "completed", $"{work.Step.Id} is done.\n")).ToList());
        }
    }

    private sealed class NoAgent : IAgentRunner
    {
        public string Tool => "claude";

        public Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The navigator ran an agent itself.");
    }

    [Fact]
    public async Task Navigator_FollowsTheRoutes_When_TheStepsRunElsewhere()
    {
        // Arrange: a board of two steps.
        using var sample = await SampleRepository.CreateAsync(("work", "check"), ("check", "done"));
        var card = await Cards.CreateAsync(new(sample.Repo, SampleRepository.Key, "Write a greeting") { Tool = "claude", Source = ColumnTrigger.Mcp }, TestContext.Current.CancellationToken);
        var sut = new Elsewhere();

        // Act
        await Cards.ExecuteAsync(new(sample.Repo, SampleRepository.Key, card) { Agents = new NoAgent(), Steps = sut }, TextWriter.Null, _ => { }, TestContext.Current.CancellationToken);

        // Assert: each step went to the executor once, in the board's order, and the card ended.
        Assert.Equal(["work", "check"], sut.Ran.Select(r => r.Step));
        Assert.Equal(2, sut.Ran.Select(r => r.Visit).Distinct().Count());
        Assert.Equal("done", sample.Card(card).Stage);
    }
}
