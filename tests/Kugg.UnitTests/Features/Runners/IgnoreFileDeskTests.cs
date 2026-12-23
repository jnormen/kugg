using Kugg.Dashboard.Features.Runners;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;

namespace Kugg.UnitTests.Features.Runners;

public sealed class IgnoreFileDeskTests
{
    private const string Repository = "github.com/team/api";

    [Theory]
    [InlineData(null, 60)]
    [InlineData("local/", 600)]
    public async Task TakeFor_TellsTheComputerHowLongThePersonWaits(string? text, int expected)
    {
        // Arrange
        var runner = new RunnerCall(Repositories: [Repository], Owners: ["Test"], CanPublish: true) { ChecksIgnoreFiles = true, Home = "home" };
        var sut = new IgnoreFileDesk();
        var asked = sut.AskAsync(new(Guid.NewGuid(), Repository, text), "demo", null, [runner], () => { }, TestContext.Current.CancellationToken);

        // Act
        var request = Assert.Single(sut.TakeFor(runner));
        sut.Answer(runner, new(request.Id, "main"));

        // Assert
        Assert.InRange(request.Seconds, expected - 5, expected);
        Assert.Equal("main", (await asked).Base);
        Assert.Empty(sut.TakeFor(runner));
    }
}
