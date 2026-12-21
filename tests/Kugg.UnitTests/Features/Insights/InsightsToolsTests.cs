using Kugg.Dashboard.Features.Insights;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;

namespace Kugg.UnitTests.Features.Insights;

public sealed class InsightsToolsTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("factory-telemetry-");

    public void Dispose() => TestWorkspace.DeleteCheckout(_root);

    [Fact]
    public void HostedRunKeepsCoverageWhenReopenedWithoutCliOrLog()
    {
        var card = new Card { Id = "001", Title = "Map", Branch = "", Base = "" };
        var run = new StepRun { Step = "map", Tool = "cloud-x", TokensReported = true,
            InputTokens = 7, CacheReadTokens = 3, OutputTokens = 4, ThinkingTokens = 2,
            Skills = ["navigation"], CostUsd = 0 };
        card.Steps.Add(run);
        card.Steps.Add(new() { Step = "check", Tool = "cloud-y" });
        var reopened = System.Text.Json.JsonSerializer.Deserialize<Card>(
            System.Text.Json.JsonSerializer.Serialize(card, BoardJson.Options), BoardJson.Options)!;
        var report = System.Text.Json.JsonSerializer.SerializeToElement(
            InsightsTools.Learning(reopened, DateTimeOffset.UtcNow), BoardJson.Options);
        var runs = report.GetProperty("runs");
        Assert.Equal(14, runs[0].GetProperty("usage").GetProperty("tokens").GetInt64());
        Assert.Equal("reported", runs[0].GetProperty("usage").GetProperty("costSource").GetString());
        Assert.Equal("unavailable", runs[1].GetProperty("usage").GetProperty("costSource").GetString());
        Assert.Null(QualityMetrics.Measure(reopened).TotalTokens);
        Assert.Equal(14, Kugg.Cli.Infrastructure.Client.CardInspection.StepTokens(run));
        run.Ended = DateTimeOffset.UtcNow;
        run.Status = StepStatus.Done;
        Assert.Contains(new CardWaitStream(0, 0).CollectDelta(card, _root, false), line => line.Contains("14 tok"));
    }
}
