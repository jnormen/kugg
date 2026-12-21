using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;

namespace Kugg.UnitTests.Features.Insights;

public class ReportComparisonTests
{
    [Theory]
    [InlineData("weight=0/? size=2/3", true)]
    [InlineData("weight=0/0 weight=2/3", false)]
    [InlineData("weight=1/2\nOther output", false)]
    [InlineData("weight=1/<b>", false)]
    public void OptionalComparisonSurvivesPersistenceWithoutChoosingTheRoute(string counts, bool valid)
    {
        var step = new StepDefinition { Id = "weigh", Name = "Weigh", Routes = [new() { Outcome = "READY", To = "done" }] };
        var board = new BoardDefinition
        {
            Folder = "sample", ReadSource = _ => "",
            Board = new("sample", "Sample", "weigh", [], BoardDefinition.DefaultMaxVisits, null),
            Steps = new() { [step.Id] = step }
        };
        var card = new Card { Id = "001", Title = "Parcel", Base = "", Branch = "", Stage = step.Id, Workflow = new() };
        var line = $"{new string('a', 40)} {new string('b', 40)} {counts}";
        Workflow.FollowRoute(card, new(board, "sample", new HashSet<string>()), step, new("READY", $"Details\nComparison: {line}\n"));
        Assert.Equal("done", card.Stage);
        var entry = card.Events.Single(e => e.Outcome == "READY");
        var saved = System.Text.Json.JsonSerializer.Serialize(entry);
        Assert.Equal(valid ? line : null, System.Text.Json.JsonSerializer.Deserialize<JobEvent>(saved)!.Comparison);
    }
}
