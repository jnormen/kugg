using System.Diagnostics;
using System.Net;
using Kugg.Tests.Features.Runners;

namespace Kugg.Tests.Infrastructure.Processes;

// Activity listeners and the first-run workspace marker are shared across test threads.
[CollectionDefinition(DisableParallelization = true)]
public sealed class ProcessStateCollection { }

[Collection<ProcessStateCollection>]
public sealed class ProcessStateTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TakeCarriesTraceOnlyWhenServerTelemetryIsObserved(bool listening)
    {
        using var listener = listening ? RecordingLogger.ListenToRunnerActivities() : null;
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        await RunnerQueueTests.NewCardAsync(dashboard, sample);

        var taken = await RunnerQueueTests.TakeAsync(dashboard, ["claude"]);

        Assert.Equal(HttpStatusCode.OK, taken.Status);
        var carried = taken.Body.TryGetProperty("traceParent", out var value) ? value.GetString() : null;
        if (listening) Assert.True(ActivityContext.TryParse(carried, null, out _), carried);
        else Assert.Null(carried);
    }
}
