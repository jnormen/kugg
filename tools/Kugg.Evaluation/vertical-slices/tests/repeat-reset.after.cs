using Kugg.Features.CardExecution;

namespace Kugg.UnitTests.Features.CardExecution;

public sealed class HiddenRepeatResetTests
{
    [Fact]
    public void Reset_StartsTheCountOver_When_AnActionRepeated()
    {
        // Arrange
        var sut = new RepeatDetector();
        foreach (var action in new[] { "a", "a", "a" }) sut.Observe(action);

        // Act
        sut.Reset();
        var cleared = sut.Repeats;
        sut.Observe("a");

        // Assert
        Assert.Equal((0, 1), (cleared, sut.Repeats));
    }

    [Fact]
    public void Reset_ForgetsAnAlternatingPair_When_TwoActionsTookTurns()
    {
        // Arrange
        var sut = new RepeatDetector();
        foreach (var action in new[] { "a", "b", "a", "b" }) sut.Observe(action);

        // Act
        sut.Reset();
        sut.Observe("a");
        sut.Observe("b");

        // Assert
        Assert.Equal(1, sut.Repeats);
    }
}
