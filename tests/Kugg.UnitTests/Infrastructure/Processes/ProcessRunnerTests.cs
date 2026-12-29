using Kugg.Infrastructure.Processes;

namespace Kugg.UnitTests.Infrastructure.Processes;

public sealed class ProcessRunnerTests
{
    private static string Paths(params string[] directories) => string.Join(Path.PathSeparator, directories);

    [Fact]
    public void JoinPaths_KeepsTheProcessPathFirstAndAddsOnlyNewFolders()
    {
        // Arrange
        var own = Paths("/tools", "/node/");

        // Act
        var sut = ProcessRunner.JoinPaths(own, Paths("/Tools/", "/system"), null, Paths("/node", "/codex", "/system"));

        // Assert
        Assert.Equal(Paths("/tools", "/node/", "/system", "/codex"), sut);
    }

    [Theory]
    [InlineData(null, "/codex")]
    [InlineData("", "/codex")]
    [InlineData("/tools", "/tools")]
    public void JoinPaths_AddsNoEmptyFolder_When_OnePathIsMissing(string? own, string expected)
    {
        // Act
        var sut = ProcessRunner.JoinPaths(own, own == "/tools" ? null : "/codex", "");

        // Assert
        Assert.Equal(expected, sut);
    }
}
