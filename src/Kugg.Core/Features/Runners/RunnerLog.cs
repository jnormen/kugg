using Microsoft.Extensions.Logging;

namespace Kugg.Features.Runners;

/// <summary>What a runner says while it works. Each entry's text is the line its console shows.</summary>
internal static partial class RunnerLog
{
    [LoggerMessage(EventId = 19, Level = LogLevel.Warning, Message = "{Card}: could not remove the delivered runner copy.")]
    public static partial void CopyCleanupFailed(this ILogger logger, string card, Exception exception);

    [LoggerMessage(EventId = 18, Level = LogLevel.Warning, Message = "{Card}: could not remove the local lease authorization file ({Reason}).")]
    public static partial void AuthorizationCleanupFailed(this ILogger logger, string card, string reason);

    [LoggerMessage(EventId = 16, Level = LogLevel.Information, Message = "{Card}: {Result}")]
    public static partial void CheckoutSynced(this ILogger logger, string card, string result);

    [LoggerMessage(EventId = 17, Level = LogLevel.Warning, Message = "{Card}: personal checkout sync failed and will be retried.")]
    public static partial void CheckoutSyncFailed(this ILogger logger, string card);

    [LoggerMessage(EventId = 15, Level = LogLevel.Warning, Message = "{Card}: recovery save failed. The last acknowledged point is unchanged ({Reason}).")]
    public static partial void RecoverySkipped(this ILogger logger, string card, string reason);

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The server at {Server} does not answer ({Reason}). Trying again.")]
    public static partial void ServerAway(this ILogger logger, string server, string reason);

    [LoggerMessage(EventId = 21, Level = LogLevel.Information, Message = "{Card}: cloning {Repository} into {Folder}")]
    public static partial void Cloning(this ILogger logger, string card, string repository, string folder);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "{Card}: step {Step} (attempt {Attempt})")]
    public static partial void StepTaken(this ILogger logger, string card, string step, int attempt);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "{Card}: step {Step} stopped.")]
    public static partial void StepStopped(this ILogger logger, string card, string step);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "{Card}: step {Step} reported")]
    public static partial void StepReported(this ILogger logger, string card, string step);

    [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "{Card}: step {Step} failed: {Error}")]
    public static partial void StepFailed(this ILogger logger, string card, string step, string error, Exception exception);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "{Card}: the server did not take the report of step {Step}: {Reason}")]
    public static partial void ReportRefused(this ILogger logger, string card, string step, string reason);

    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "{Card}: the server is away; handing in step {Step} again.")]
    public static partial void HandingInAgain(this ILogger logger, string card, string step);

    [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "{Card}: the lease on step {Step} was lost.")]
    public static partial void LeaseLost(this ILogger logger, string card, string step);

    [LoggerMessage(EventId = 9, Level = LogLevel.Information, Message = "{Card}: stopped by its owner.")]
    public static partial void StoppedByOwner(this ILogger logger, string card);
    [LoggerMessage(EventId = 10, Level = LogLevel.Debug, Message = "Could not read the Git owner in {Checkout}: {Reason}")]
    public static partial void OwnerLookupFailed(this ILogger logger, string checkout, string reason);

    [LoggerMessage(EventId = 12, Level = LogLevel.Information, Message = "{Card}: cleanup of {Branch} completed.{Result}")]
    private static partial void CleanupDone(ILogger logger, string card, string branch, string result);

    /// <summary>Either result is null when there was nothing to remove.</summary>
    public static void CleanupCompleted(this ILogger logger, string card, string branch, string? local, string? remote) =>
        CleanupDone(logger, card, branch, string.Concat(new[] { local?.TrimEnd('.'), remote }.Where(part => part != null).Select((part, index) => (index == 0 ? " " : ". ") + part)));

    [LoggerMessage(EventId = 22, Level = LogLevel.Information, Message = "{Card}: unpushed work on {Branch} was left in {Folder}")]
    public static partial void OldWorkKept(this ILogger logger, string card, string branch, string folder);

    [LoggerMessage(EventId = 13, Level = LogLevel.Warning, Message = "{Card}: cleanup of {Branch} failed and will be retried.")]
    public static partial void CleanupFailed(this ILogger logger, string card, string branch, Exception exception);

    [LoggerMessage(EventId = 23, Level = LogLevel.Warning, Message = "Could not answer a question about an ignore file.")]
    public static partial void IgnoreFilesFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 14, Level = LogLevel.Warning, Message = "Could not retrieve pending runner cleanups.")]
    public static partial void CleanupPollFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 20, Level = LogLevel.Warning, Message = "Skipping the repository in {Checkout} until it can be read: {Reason}")]
    public static partial void CheckoutUnreadable(this ILogger logger, string checkout, string reason);

    [LoggerMessage(EventId = 21, Level = LogLevel.Error, Message = "The runner could not ask for work ({Reason}). Trying again.")]
    public static partial void PollFailed(this ILogger logger, string reason, Exception exception);

    [LoggerMessage(EventId = 11, Level = LogLevel.Warning, Message = "{Card}: runner pulse failed: {Reason}")]
    public static partial void PulseFailed(this ILogger logger, string card, string reason);

}

/// <summary>A logger that says each entry's text as a line on a writer: a console, a log file, or
/// the output of the program a runner is part of.</summary>
internal sealed class WriterLogger(TextWriter writer) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        writer.WriteLine(exception == null ? formatter(state, exception) : $"{formatter(state, exception)}{Environment.NewLine}{exception}");
}

/// <summary>Send runner events to the output selected by the command that hosts it.</summary>
internal sealed class RunnerOutputProvider(TextWriter writer) : ILoggerProvider
{
    internal const string Category = "Kugg.Runner";
    public ILogger CreateLogger(string categoryName) => categoryName == Category
        ? new WriterLogger(writer) : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    public void Dispose() { }
}
