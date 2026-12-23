using Kugg.Dashboard.Features.Runners;
using Kugg.Domain.Cards;
using Kugg.Features.Runners;

namespace Kugg.UnitTests.Features.Runners;

public sealed class RunnerMatchingTests
{
    private static Card Job(string? repo) => new() { Id = "1", Title = "Work", Branch = "workspace/a/1", Base = "", Tool = "claude", Repo = repo };

    [Theory]
    [InlineData("github.com/team/api", false, false)]
    [InlineData("github.com/team/api", true, true)]
    [InlineData("/home/me/api", true, false)]
    [InlineData(@"C:\work\api", true, false)]
    public void MayTake_LetsARunnerThatCanCloneTakeAnAddressedRepository(string repo, bool clones, bool expected)
    {
        RunnerCall sut = new(Clis: ["claude"], Repositories: []) { AcceptClone = clones };

        Assert.Equal(expected, RunnerMatching.MayTake(sut, Job(repo)));
        Assert.False(RunnerMatching.HasCheckout(sut, Job(repo)));
    }
}
