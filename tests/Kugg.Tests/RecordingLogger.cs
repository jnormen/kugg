using System.Collections.Concurrent;
using System.Diagnostics;
using Kugg.Cli.Features.LocalServer;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Observability;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kugg.Tests;

/// <summary>A logger that keeps what it is told, for a test to read.</summary>
internal sealed class RecordingLogger : ILogger, ILoggerProvider
{
    public ConcurrentQueue<(LogLevel Level, int Event, string Message, Exception? Error, ActivityContext? Context)> Entries { get; } = new();

    // Listeners affect every dashboard in this process. An unrecorded server span
    // tells a separate runner to skip the trace even when its exporter is enabled.
    internal static ActivityListener ListenToRunnerActivities()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == KuggTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    public ILogger CreateLogger(string categoryName) => categoryName == RunnerOutputProvider.Category
        ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    public void Dispose() { }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Enqueue((logLevel, eventId.Id, formatter(state, exception), exception, Activity.Current?.Context));
}
