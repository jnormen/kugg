using Kugg.Dashboard.Features.Insights;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Insights;

namespace Kugg.UnitTests.Features.Insights;

public sealed class ReportMilestoneTests
{
    [Fact]
    public void DelayedRechecksKeepFirstEvidenceAcrossReloadAndDoNotCountAsRework()
    {
        var step = new StepDefinition { Id = "track", Name = "Track", Routes = [new() { Outcome = "PENDING", To = "track", DelaySeconds = 45 }] };
        var board = new BoardDefinition
        {
            Folder = "sample", ReadSource = _ => "",
            Board = new("sample", "Sample", "track", [], BoardDefinition.DefaultMaxVisits, null),
            Steps = new() { [step.Id] = step }
        };
        var card = new Card { Id = "001", Title = "Parcel", Base = "", Branch = "", Stage = step.Id, Workflow = new() { Visit = 1 } };
        card.Log("Entered track", "sample", "track");
        const string line = "Milestone: parcel.sent https://example.invalid/parcels/123 ";
        foreach (var date in new[] { "?", "2026-01-01T10:00:00Z", "2026-01-01T12:00:00Z" })
        {
            Workflow.FollowRoute(card, new(board, "sample", new HashSet<string>()), step, new("PENDING", line + date));
            card = System.Text.Json.JsonSerializer.Deserialize<Card>(System.Text.Json.JsonSerializer.Serialize(card))!;
            Assert.Equal("track", card.Stage);
        }
        Assert.Equal(0, InsightsTools.Learning(card, DateTimeOffset.UtcNow).StepReturns);
        for (var i = 0; i < 250; i++) card.Log("Progress");
        var evidence = Assert.Single(card.Milestones!);
        Assert.Equal(10, evidence.At!.Value.Hour);
        Assert.Equal(1, evidence.Visit);
        Assert.Empty(PullRequestInsight.Read([card]));
    }

    [Fact]
    public void IgnoreUnsafeOrMalformedMarkersAndExcludeReversedTimes()
    {
        var card = new Card { Id = "001", Title = "Test", Base = "", Branch = "", Workflow = new() };
        ReportMilestones.Record(card, """
            Milestone: pr.created javascript:alert(1) ?
            Milestone: pr.created https://me:password@example.invalid/7 ?
            Milestone: pr.created https://example.invalid/7?token=secret ?
            Milestone: pr.created https://example.invalid/7 invalid
            Milestone: pr.created https://example.invalid/8 2026-01-10T00:00:00Z
            Milestone: pr.closed https://example.invalid/8 2026-01-01T00:00:00Z
            """);
        Assert.Equal(2, card.Milestones!.Count);
        var pr = Assert.Single(PullRequestInsight.Read([card]));
        Assert.Null(pr.ElapsedMs);
        Assert.Equal("closed", pr.State);
    }
}
