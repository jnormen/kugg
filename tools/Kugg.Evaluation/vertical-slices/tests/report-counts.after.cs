using Kugg.Features.Insights;

namespace Kugg.UnitTests.Features.Insights;

public sealed class HiddenReportCountsTests
{
    private const string Before = "0123456789abcdef0123456789abcdef01234567";
    private const string After = "89abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void Counts_ReadsEachMetric_When_TheLineIsValid()
    {
        // Arrange
        var line = $"{Before} {After} tests=3/5 lint=?/0";

        // Act
        var sut = ReportComparison.Counts(line);

        // Assert
        Assert.Equal([("lint", (int?)null, (int?)0), ("tests", (int?)3, (int?)5)],
            sut.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => (pair.Key, pair.Value.Before, pair.Value.After)));
    }

    [Theory]
    [InlineData("no comparison here")]
    [InlineData("0123456789abcdef0123456789abcdef01234567 89abcdef0123456789abcdef0123456789abcdef tests=1/2 tests=3/4")]
    public void Counts_IsEmpty_When_TheLineIsNotAValidComparison(string line)
    {
        // Arrange
        var text = line;

        // Act
        var sut = ReportComparison.Counts(text);

        // Assert
        Assert.Empty(sut);
    }
}
