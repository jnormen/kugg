using Kugg.Dashboard.Features.Insights;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;

namespace Kugg.UnitTests.Features.Insights;

/// <summary>How often a step stops a card, counted from the card's own events. The steps have names
/// no template uses: the count knows nothing of what a step is for.</summary>
public sealed class InsightsStopsTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static JobEvent Entered(string step) => new(At, $"Entered {step}", Workspace: "sample", StepId: step);

    private static JobEvent Chose(string step, string outcome, string destination) =>
        new(At, $"{step}: {outcome}", Workspace: "sample", StepId: step, Outcome: outcome, Destination: destination);

    private static JobEvent Waiting(string question = "May it go on?") => new(At, $"Waiting for a response: {question}");

    private static Card CardWith(params JobEvent[] events) => new()
    {
        Id = "001-card", Title = "Card", Branch = "work/001-card", Base = "main", Stage = "done",
        Workflow = new() { Workspace = "sample" },
        Steps = [new StepRun { Step = "code", Tool = "claude", Status = StepStatus.Done, WorkspaceRun = new(1, "draft", "Draft", null, false, "sample") }],
        Events = [.. events],
    };

    [Fact]
    public void StepDecisions_CountsASendBack_When_TheRouteLeadsToAStepTheCardHasBeenIn()
    {
        // Arrange: the inspection sends the card back once, then lets it through.
        var card = CardWith(
            Chose("draft", "completed", "inspect"), Entered("inspect"),
            Chose("inspect", "REDO", "draft"), Entered("draft"),
            Chose("draft", "completed", "inspect"), Entered("inspect"),
            Chose("inspect", "FINE", "ship"), Entered("ship"));

        // Act
        var sut = InsightsTools.StepDecisions(card);

        // Assert
        Assert.Equal(new InsightsTools.StepStops(2, 1, 0), sut["inspect"]);
        Assert.Equal(50.0, sut["inspect"].RatePercent);
        Assert.Equal(new InsightsTools.StepStops(2, 0, 0), sut["draft"]);
    }

    [Fact]
    public void StepDecisions_CountsAWaitForTheOwner_AndNotASendBack_When_TheRouteBackAsksFirst()
    {
        // Arrange: one stop, whichever way it is looked at.
        var card = CardWith(
            Chose("draft", "completed", "inspect"), Entered("inspect"),
            Chose("inspect", "REDO", "draft"), Waiting());

        // Act
        var sut = InsightsTools.StepDecisions(card);

        // Assert
        Assert.Equal(new InsightsTools.StepStops(1, 0, 1), sut["inspect"]);
        Assert.Equal(100.0, sut["inspect"].RatePercent);
    }

    [Fact]
    public void StepDecisions_CountsAWaitForTheOwner_When_AnAgentAsksWithoutARoute()
    {
        // Arrange
        var card = CardWith(Chose("draft", "ASK", "needs-human"), Waiting("Which colour?"));

        // Act
        var sut = InsightsTools.StepDecisions(card);

        // Assert
        Assert.Equal(new InsightsTools.StepStops(1, 0, 1), sut["draft"]);
    }

    [Fact]
    public void StepDecisions_LeavesTheStepOut_When_ItIsSwitchedOff_AndChoseNothing()
    {
        // Arrange: the card passed through a step that is off, by its PASS route.
        var card = CardWith(
            Chose("draft", "completed", "polish"), Entered("polish"),
            new JobEvent(At, "Skipped polish: the step is off", Workspace: "sample", StepId: "polish"),
            Chose("polish", "PASS", "ship"), Entered("ship"));

        // Act
        var sut = InsightsTools.StepDecisions(card);

        // Assert
        Assert.DoesNotContain("polish", sut.Keys);
        Assert.Equal(new InsightsTools.StepStops(1, 0, 0), sut["draft"]);
    }

    [Fact]
    public void StepDecisions_DoesNotBlameTheStep_When_TheBoardsLimitHoldsTheCard()
    {
        // Arrange
        var card = CardWith(
            Chose("draft", "completed", "inspect"),
            Waiting("This card has made 60 step visits, the board's limit (maxVisits). Answer to allow more, or cancel the card."));

        // Act
        var sut = InsightsTools.StepDecisions(card);

        // Assert
        Assert.Equal(new InsightsTools.StepStops(1, 0, 0), sut["draft"]);
    }

    [Fact]
    public void RatePercent_IsNull_When_TheStepChoseNoOutcome()
    {
        // Arrange
        var sut = new InsightsTools.StepStops(0, 0, 0);

        // Assert: nothing measured is not the same as never stopping a card.
        Assert.Null(sut.RatePercent);
    }
}
