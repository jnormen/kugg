using Kugg.Dashboard.Features.Jobs;

namespace Kugg.UnitTests.Features.Jobs;

/// <summary>What the server hears of a card's run that ends with an error: the caller before the
/// runner has taken the card, the host after it.</summary>
public sealed class CardRunsTests
{
    private static async Task WaitForCleanupAsync(CardRuns sut)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        while (!sut.IsEmpty) await Task.Delay(10, limit.Token);
    }

    [Fact]
    public async Task StartAsync_TellsTheHostTheError_When_TheRunEndsWithOneAfterItsRunnerTookTheCard()
    {
        // Arrange
        var crashed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sut = new CardRuns(TestContext.Current.CancellationToken, TextWriter.Null, _ => { }, crashed.SetResult);
        var failing = new TaskCompletionSource();

        // Act: the runner takes the card, and only then the run fails with something nobody expected.
        var (refused, _) = await sut.StartAsync(accepted =>
        {
            accepted();
            return failing.Task;
        });
        failing.SetException(new NullReferenceException("a fault in the engine"));
        var crash = await crashed.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(refused);
        Assert.Equal("a fault in the engine", crash.Message);
        Assert.IsType<NullReferenceException>(crash);
    }

    [Fact]
    public async Task StartAsync_TellsOnlyTheCaller_When_TheCardIsRefusedBeforeARunnerTookIt()
    {
        // Arrange
        var crashes = new List<Exception>();
        var sut = new CardRuns(TestContext.Current.CancellationToken, TextWriter.Null, _ => { }, crashes.Add);

        // Act
        var (refused, _) = await sut.StartAsync(_ => Task.FromException(new InvalidOperationException("The card is in another state.")));
        await WaitForCleanupAsync(sut);

        // Assert
        Assert.Equal("The card is in another state.", refused);
        Assert.Empty(crashes);
    }

    [Fact]
    public async Task StartAsync_ReportsNothing_When_TheRunEndsWell()
    {
        // Arrange
        var crashes = new List<Exception>();
        var sut = new CardRuns(TestContext.Current.CancellationToken, TextWriter.Null, _ => { }, crashes.Add);

        // Act
        var (refused, run) = await sut.StartAsync(accepted =>
        {
            accepted();
            return Task.CompletedTask;
        });
        await run;
        await WaitForCleanupAsync(sut);

        // Assert
        Assert.Null(refused);
        Assert.Empty(crashes);
    }
}
