using Kugg.Features.Agents;
using Kugg.Domain.Cards;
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
        Assert.StartsWith("code: it wrote a report but no outcome.", sut);
    }

    [Fact]
    public void RetryEvent_NamesTheDeliveryError_When_AFieldIsMissing()
    {
        // Arrange
        var attempt = new AgentAttempt(new() { Step = "review" }, 0, "", true, "PASS", "PASS");

        // Act
        var sut = StepRunner.RetryEvent(Review, "code", attempt, "Missing field 'risk'.");

        // Assert
        Assert.StartsWith("code: incomplete delivery: Missing field 'risk'.", sut);
    }

    [Fact]
    public void RetryEvent_SaysWhyTheRunnerStoppedIt_When_TheRunWentInCircles()
    {
        // Arrange
        var attempt = new AgentAttempt(new() { Step = "review", Status = StepStatus.Looping }, 137, "", false, "", null);

        // Act
        var sut = StepRunner.RetryEvent(Review, "code", attempt, null);

        // Assert
        Assert.StartsWith("code: it was stopped because it made the same call over and over.", sut);
    }

    [Theory]
    [InlineData("Expected a non-empty single line", "Every text value must be one line")]
    [InlineData("Something nobody has seen before", "The evidence did not pass Kugg's check")]
    public void WhyFailed_SaysTheReportWasNotAccepted_When_ItWasRefused(string error, string expected)
    {
        // Arrange
        var run = new StepRun { Step = "health", Status = StepStatus.Error, RejectedReport = ReportProcessor.Rejection("Review incomplete: " + error) };

        // Act
        var sut = StepDiagnostics.WhyFailed(Review, new(run, 1, "", false, "", null));

        // Assert
        Assert.Contains("Kugg could not accept its report. " + expected, sut);
        Assert.DoesNotContain("wrote no report", sut);
        Assert.DoesNotContain("--plan", sut);
        Assert.True(run.ReportRejected);
    }

    [Fact]
    public void RejectedEvidenceNeverDeliversAndUsesOnlyTheExistingRetry()
    {
        var run = new StepRun { Step = "custom", RejectedReport = "Invalid evidence" };
        var sut = new AgentAttempt(run, 1, "", true, "PASS", "PASS");

        Assert.Null(sut.Delivered);
        Assert.Equal(StepRunner.AttemptAction.Retry,
            StepRunner.DecideAttempt(sut, new(run.RejectedReport, null, false, true)));
        Assert.Equal(StepRunner.AttemptAction.Fail,
            StepRunner.DecideAttempt(sut, new(run.RejectedReport, null, false, false)));
        Assert.Equal(StepRunner.AttemptAction.Fail,
            StepRunner.DecideAttempt(sut with { Run = new StepRun { Step = "custom" } }, new(null, null, false, true)));
    }

    [Fact]
    public void DeclaredRevisionListRejectsACorruptedHeadingEvenWhenTheTableIsRight()
    {
        string a = new('a', 40), b = new('b', 40);
        var table = $"\n| repo a | {a} |\n| repo b | {b} |";

        StepDelivery.CheckRevisions("## Sources", [a, b], $"## Sources {a} {b}" + table);
        StepDelivery.CheckRevisions("## Sources", [a, b], "An unrelated report");
        Assert.Throws<InvalidDataException>(() =>
            StepDelivery.CheckRevisions("## Sources", [a, b], $"## Sources {a[..12]}Active {a[15..]} {b}" + table));
        Assert.Throws<InvalidDataException>(() =>
            StepDelivery.CheckRevisions("## Sources", [a, b], $"## Sources {b} {a}" + table));
        Assert.Throws<InvalidDataException>(() =>
            StepDelivery.CheckRevisions("## Sources", [a, b], $"## Sources {a}" + table));
    }

    [Fact]
    public void DeliveryRepairKeepsAnApprovalRequestOnTheSameVisitOnly()
    {
        var visit = new StepVisit(5, "phase", "Phase", null, false, "board");
        var previous = new StepRun { Step = "custom", WorkspaceRun = visit, PendingApprovalOutcome = "CHECK" };
        var step = new StepDefinition
        {
            Id = "phase", Name = "Phase",
            Routes = [new() { Outcome = "NEXT", To = "done" }, new() { Outcome = "CHECK", Approval = new() { Mode = "always" } }]
        };

        Assert.Equal("CHECK", StepDelivery.ApprovalForRepair(step, "CHECK"));
        Assert.Null(StepDelivery.ApprovalForRepair(step, "NEXT"));
        var sut = StepDelivery.PendingApproval([previous.Snapshot()], "custom", visit);

        Assert.Equal("CHECK", sut);
        Assert.Throws<InvalidDataException>(() => StepDelivery.CheckRepair(sut, "NEXT"));
        StepDelivery.CheckRepair(sut, "CHECK");
        StepDelivery.CheckRepair(null, "NEXT");
        Assert.Null(StepDelivery.PendingApproval([previous], "other", visit));
        Assert.Null(StepDelivery.PendingApproval([previous], "custom", visit with { Visit = 6 }));
        Assert.Null(StepDelivery.PendingApproval([previous], "custom", visit with { Workspace = "different" }));
    }
}
