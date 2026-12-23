using Kugg.Features.Runners;
using Microsoft.Extensions.Logging;

namespace Kugg.UnitTests.Features.Runners;

public sealed class RunnerLogTests
{
    [Theory]
    [InlineData("Worktree removed", null, "7: cleanup of workspace/a/7 completed. Worktree removed")]
    [InlineData("Worktree removed", "Remote branch deleted", "7: cleanup of workspace/a/7 completed. Worktree removed. Remote branch deleted")]
    [InlineData(null, null, "7: cleanup of workspace/a/7 completed.")]
    public void CleanupCompleted_SaysOnlyWhatWasDone(string? local, string? remote, string expected)
    {
        // Arrange
        var sut = new Lines();

        // Act
        sut.CleanupCompleted("7", "workspace/a/7", local, remote);

        // Assert
        Assert.Equal(expected, Assert.Single(sut.Written));
    }

    private sealed class Lines : ILogger
    {
        public List<string> Written { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Written.Add(formatter(state, exception));
    }
}
