using Kugg.Dashboard.Features.Jobs;

namespace Kugg.UnitTests.Features.Jobs;

public sealed class HiddenCardRunsCountTests
{
    [Fact]
    public async Task Count_IncludesARunUntilItEnds_When_ACardStarts()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var finish = new TaskCompletionSource();
        var sut = new CardRuns(token, TextWriter.Null, _ => { }, _ => { });
        var before = sut.Count;

        // Act
        var (_, run) = await sut.StartAsync(accept => { accept(); return finish.Task; });
        var during = sut.Count;
        finish.SetResult();
        await run;
        for (var i = 0; i < 100 && sut.Count > 0; i++) await Task.Delay(20, token);

        // Assert
        Assert.Equal((0, 1, 0), (before, during, sut.Count));
    }
}
