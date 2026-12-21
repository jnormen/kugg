using Kugg.Evaluation.Structure;

namespace Kugg.UnitTests.Evaluation.Structure;

public sealed class StructureReportTests
{
    private static StructureResult Result(string revision, string status, long input, int files, string[] outside, decimal? cost) =>
        new("limit", revision, 1, status, status == "passed", false, 60,
            new SessionMetrics(4, 2, [.. Enumerable.Range(0, files).Select(i => $"f{i}.cs")], 1000, true, input, 0, 10),
            ["a.cs", .. outside], outside, cost, null);

    [Fact]
    public void Summarize_GivesMediansRatesAndCostPerSuccess_When_RunsFinished()
    {
        // Arrange
        StructureResult[] results =
        [
            Result("before", "passed", 300, 9, ["x.cs"], 0.30m),
            Result("before", "failed", 500, 7, [], 0.50m),
            Result("after", "passed", 100, 3, [], 0.10m),
            Result("after", "passed", 200, 5, [], 0.20m),
            Result("after", "error", 0, 0, [], null),
        ];

        // Act
        var sut = StructureReport.Summarize(results, ["before", "after"]);

        // Assert
        var before = sut[0];
        var after = sut[1];
        Assert.Equal((2, 0.5, 400.0, 8.0, 0.5, 0.80m), (before.Runs, before.SuccessRate, before.MedianInputTokens, before.MedianFilesRead, before.MedianOutsideScope, before.CostPerSuccess));
        Assert.Equal((2, 1, 1.0, 150.0, 0.15m), (after.Runs, after.Errors, after.SuccessRate, after.MedianInputTokens, after.CostPerSuccess));
    }

    [Fact]
    public void Summarize_LeavesCostUnknown_When_NoRunSucceededOrNoPriceWasGiven()
    {
        // Arrange
        StructureResult[] results = [Result("before", "failed", 300, 1, [], 0.3m), Result("after", "passed", 100, 1, [], null)];

        // Act
        var sut = StructureReport.Summarize(results, ["before", "after"]);

        // Assert
        Assert.Null(sut[0].CostPerSuccess);
        Assert.Null(sut[1].CostPerSuccess);
    }

    [Fact]
    public void Cost_UsesThePlansPrices_When_TokensWereReported()
    {
        // Arrange
        var sut = new Prices(InputPerMillion: 2m, CachedInputPerMillion: 0.5m, OutputPerMillion: 8m);
        var metrics = new SessionMetrics(0, 0, [], null, true, 1_000_000, 2_000_000, 500_000);

        // Act
        var cost = sut.Cost(metrics);

        // Assert
        Assert.Equal(7m, cost);
    }
}
