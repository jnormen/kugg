using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;

namespace Kugg.UnitTests.Features.CardExecution;

public sealed class ReworkLimitTests
{
    private static readonly StepDefinition Pack = new()
    {
        Id = "pack", Name = "Pack", MaxReworkAttempts = 2,
        Routes = [new() { Outcome = "weigh", To = "scale" },
            new() { Outcome = "again", To = "pack", Measurement = new() { Rework = true } }]
    };
    private static readonly StepDefinition Scale = new()
    {
        Id = "scale", Name = "Weigh",
        Routes = [new() { Outcome = "light", To = "pack", Measurement = new() { Rework = true } },
            new() { Outcome = "wait", To = "pack" }, new() { Outcome = "ok", To = "done" }]
    };
    private static readonly RouteScope Scope = new(new()
    {
        Folder = ".", ReadSource = _ => "",
        Board = new("fruit", "Fruit", "pack", [], 60, null, QuestionColumn: "questions"),
        Steps = new() { ["scale"] = Scale, ["pack"] = Pack }
    }, "fruit", new HashSet<string>());
    private static Card Start(string step = "pack") => new()
    {
        Id = "001", Title = "Plums", Base = "", Branch = "", Stage = step, QualityEvents = [],
        Workflow = new() { Workspace = "fruit", VisitLimit = 60 }
    };

    private static void Follow(Card card, string outcome) =>
        Workflow.FollowRoute(card, Scope, Scope.Definition.Steps[card.Stage], new(outcome, "The report"));

    [Fact]
    public void TwoMarkedReturnsShareOneAllowanceAcrossRoutesAndReload()
    {
        var sut = Start();
        sut.QualityEvents!.Add(new(1, "other", "pack", "decision", Rework: true, Destination: "pack"));
        Follow(sut, "weigh");
        Follow(sut, "wait");
        Follow(sut, "again");
        Follow(sut, "weigh");
        Follow(sut, "light");
        Assert.Equal("pack", sut.Stage);
        sut = System.Text.Json.JsonSerializer.Deserialize<Card>(System.Text.Json.JsonSerializer.Serialize(sut))!;

        Follow(sut, "again");

        Assert.Equal(Stage.NeedsHuman, sut.Stage);
        Assert.Equal("pack", sut.Progress.Destination);
        Assert.Equal("questions", sut.Progress.QuestionColumn);
        Assert.Contains("2", sut.Note);
        Assert.Contains("The report", sut.Note);
    }

    [Fact]
    public void FirstEntryEvenOnAMarkedRouteDoesNotCount()
    {
        var sut = Start("scale");
        Follow(sut, "light");
        Follow(sut, "again");
        Follow(sut, "again");

        Follow(sut, "weigh");
        Follow(sut, "ok");

        Assert.Equal("done", sut.Stage);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(null)]
    public void UnmarkedCycleStillStopsAtTheBoardSafetyLimit(int? savedLimit)
    {
        var sut = Start();
        sut.Progress.VisitLimit = savedLimit;
        for (var i = 1; i < 60; i++) Follow(sut, i % 2 == 1 ? "weigh" : "wait");

        Follow(sut, "wait");

        Assert.Equal(Stage.NeedsHuman, sut.Stage);
        Assert.Equal("pack", sut.Progress.Destination);
        Assert.Equal(60, sut.Progress.Visit);
        Assert.Equal("questions", sut.Progress.QuestionColumn);
        Workflow.ExtendLimits(sut, Scope.Definition.Board);
        Assert.Equal(120, sut.Progress.VisitLimit);
    }
}
