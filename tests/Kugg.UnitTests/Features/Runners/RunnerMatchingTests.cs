using Kugg.Dashboard.Features.Runners;
using Kugg.Domain.Cards;
using Kugg.Features.Runners;

namespace Kugg.UnitTests.Features.Runners;

public sealed class RunnerMatchingTests
{
    private static Card Job(string? repo) => new() { Id = "1", Title = "Work", Branch = "workspace/a/1", Base = "", Tool = "claude", Repo = repo };

    [Theory]
    [InlineData(true, "github.com/team/api,github.com/team/web", true)]
    [InlineData(true, "github.com/team/api", false)]
    [InlineData(false, "github.com/team/api,github.com/team/web", false)]
    public void MayTake_NeedsEveryRepositoryOfTheCard(bool supported, string repositories, bool expected)
    {
        RunnerCall sut = new(Clis: ["claude"], Repositories: repositories.Split(','), CanPublish: true) { AcceptOtherRepositories = supported, ChecksIgnoreFiles = true };
        var job = Job("github.com/team/api");
        job.OtherRepositories = [new("github.com/team/web")];

        Assert.Equal(expected, RunnerMatching.MayTake(sut, job));
        Assert.True(RunnerMatching.MayTake(sut, job, usesRepository: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MayTake_LeavesPushesToARunnerThatChecksTheIgnoreFile(bool checks)
    {
        const string repo = "github.com/team/api";
        RunnerCall sut = new(Clis: ["claude"], Repositories: [repo], CanPublish: true, Home: "studio:/home/me/.kugg") { ChecksIgnoreFiles = checks };

        Assert.Equal(checks, RunnerMatching.MayTake(sut, Job(repo)));
        Assert.True(RunnerMatching.MayTake(sut, Job(repo), usesRepository: false));
        Assert.Equal(checks ? null : RunnerQueue.Target(sut).Name, RunnerMatching.NeedsUpdate([sut], Job(repo)));
        Assert.Null(RunnerMatching.NeedsUpdate([sut, sut with { ChecksIgnoreFiles = true }], Job(repo)));
    }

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
