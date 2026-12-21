using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;

namespace Kugg.UnitTests.Features.CardExecution;

public sealed class StepRunnerTests
{
    private static readonly StepDefinition Review = new()
    {
        Id = "review",
        Name = "Review",
        Routes = [new RouteDefinition { Outcome = "PASS", When = "It passes.", To = "done" }, new RouteDefinition { Outcome = "CHANGES", When = "It needs work.", To = "build" }],
    };

    [Fact]
    public void RetryEvent_SaysWhatWasMissing_When_TheMemberWroteNoOutcome()
    {
        // Arrange
        var attempt = new AgentAttempt(new() { Step = "review" }, 0, "", true, "", null);

        // Act
        var sut = StepRunner.RetryEvent(Review, "code", attempt, null);

        // Assert
        Assert.Equal("code: it wrote a report but no outcome. Retrying once with a note on what to fix.", sut);
    }

    [Fact]
    public void RetryEvent_NamesTheDeliveryError_When_AFieldIsMissing()
    {
        // Arrange
        var attempt = new AgentAttempt(new() { Step = "review" }, 0, "", true, "PASS", "PASS");

        // Act
        var sut = StepRunner.RetryEvent(Review, "code", attempt, "Missing field 'risk'.");

        // Assert
        Assert.Equal("code: incomplete delivery: Missing field 'risk'. Retrying once with a note on what to fix.", sut);
    }
}
