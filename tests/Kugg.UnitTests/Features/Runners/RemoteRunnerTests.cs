using Kugg.Cli.Features.LocalServer;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Processes;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kugg.UnitTests.Features.Runners;

public sealed class RemoteRunnerTests
{
    [Fact]
    public void Defaults_LeaveStepsAndAgentsUnlimited()
    {
        // Arrange
        using var http = new HttpClient();
        var settings = new RunnerSettings();

        // Act
        var sut = new RemoteRunner(http, "http://localhost/", new ProcessRunner(), NullLogger.Instance);

        // Assert
        Assert.Null(settings.Concurrency);
        Assert.Null(sut.MaxConcurrentSteps);
        Assert.Null(sut.MaxConcurrentAgents);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Limits_RejectNonPositiveValues(int limit)
    {
        // Arrange
        using var http = new HttpClient();
        RemoteRunner Create(int? steps, int? agents) => new(http, "http://localhost/", new ProcessRunner(), NullLogger.Instance)
        {
            MaxConcurrentSteps = steps, MaxConcurrentAgents = agents,
        };

        // Act and assert
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(limit, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(null, limit));
    }
}
