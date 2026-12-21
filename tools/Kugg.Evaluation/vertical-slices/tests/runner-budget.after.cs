using Kugg.Features.Runners;

namespace Kugg.UnitTests.Features.Runners;

public sealed class HiddenRunnerBudgetTests
{
    [Fact]
    public void Remaining_IsTheWholeBudget_When_NothingWasCharged()
    {
        // Arrange
        var sut = new RunnerFileBudget();

        // Act
        var remaining = (sut.RemainingFiles, sut.RemainingBytes);

        // Assert
        Assert.Equal((RunnerLimits.MaxFiles, (long)RunnerLimits.MaxBundleBytes), remaining);
    }

    [Fact]
    public void Remaining_ShrinksByEachCharge_When_FilesAreCharged()
    {
        // Arrange
        var sut = new RunnerFileBudget();

        // Act
        sut.Charge(10);
        sut.Charge(0);

        // Assert
        Assert.Equal((RunnerLimits.MaxFiles - 2, RunnerLimits.MaxBundleBytes - 10L), (sut.RemainingFiles, sut.RemainingBytes));
    }
}
