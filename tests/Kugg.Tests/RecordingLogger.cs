using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Kugg.Tests;

/// <summary>A logger that keeps what it is told, for a test to read.</summary>
internal sealed class RecordingLogger : ILogger, ILoggerProvider
{
    public ConcurrentQueue<(LogLevel Level, int Event, string Message, Exception? Error, System.Diagnostics.ActivityContext? Context)> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => categoryName == Kugg.Engine.RunnerOutputProvider.Category
        ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    public void Dispose() { }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Enqueue((logLevel, eventId.Id, formatter(state, exception), exception, System.Diagnostics.Activity.Current?.Context));
}
