using Kugg.Dashboard.Features.Runners;
using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Home;

namespace Kugg.Tests.Features.Runners;

public sealed class PushAheadTests
{
    /// <summary>The shipped factories push where they open the pull request, also those that hand the job to another board for it.</summary>
    [Theory]
    [InlineData("enterprise", "orchestrator")]
    [InlineData("enterprise", "ux-factory")]
    [InlineData("enterprise", "bug-factory")]
    [InlineData("enterprise", "dark-factory")]
    [InlineData("github-factory", "github-factory")]
    public async Task ShippedFactoriesKeepWorkLocalUntilThePullRequest(string template, string board)
    {
        using var sample = await SampleRepository.FromTemplateAsync(template, board);
        var folder = BoardFolders.DirectoryFor(sample.Home, board);

        Assert.True(PushAhead.IsExpected(sample.Home, BoardDefinition.Load(folder)));
    }

    [Fact]
    public async Task ABoardThatNeverAsksKeepsPushingAfterEachStep()
    {
        using var sample = await SampleRepository.CreateAsync(("one", "two"), ("two", "done"));

        Assert.False(PushAhead.IsExpected(sample.Home, BoardDefinition.Load(BoardFolders.DirectoryFor(sample.Home, SampleRepository.Key))));
    }
}
