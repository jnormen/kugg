using Kugg.Dashboard.Features.Jobs;
using Kugg.Domain.Cards;

namespace Kugg.UnitTests.Features.Jobs;

public sealed class McpCardWatcherTests
{
    private static Card Waiting(string? destination, string? rework) => new()
    {
        Id = "001-pears", Title = "Pears", Base = "", Branch = "", Stage = Stage.NeedsHuman,
        Workflow = new() { Workspace = "orchard", Destination = destination, Rework = rework },
    };

    [Fact]
    public void WaitingNext_SaysHowToAcceptASuggestedRejection_When_AnAnswerHasTheJobLookedAtAgain()
    {
        // Act
        var sut = McpCardWatcher.WaitingNext(Waiting(Stage.Rejected, "intake"));

        // Assert
        Assert.Contains("answer_card", sut);
        Assert.Contains("stop_card with cancel=true", sut);
        Assert.DoesNotContain("instead of answering", sut);
    }

    [Theory]
    [InlineData("build", "spec", "rework=true when the reply asks for changes")]
    [InlineData(null, "spec", "only takes the changes")]
    [InlineData("rejected", null, "call answer_card with this visit.")]
    public void WaitingNext_KeepsTheReplyForOtherQuestions(string? destination, string? rework, string expected)
    {
        // Act
        var sut = McpCardWatcher.WaitingNext(Waiting(destination, rework));

        // Assert
        Assert.Contains(expected, sut);
        Assert.DoesNotContain("stop_card", sut);
    }
}
