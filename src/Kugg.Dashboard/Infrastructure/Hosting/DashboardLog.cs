using Microsoft.Extensions.Logging;

namespace Kugg.Dashboard.Infrastructure.Hosting;

internal static partial class DashboardLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Card failed: {Message}")]
    public static partial void CardFailed(this ILogger logger, string message);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The run of a card ended with an error after its runner had taken it")]
    public static partial void CardRunCrashed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "{Method} {Path} failed")]
    public static partial void RequestFailed(this ILogger logger, string method, string path, Exception exception);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "The lease on step {Step} of card {Card} ran out before its runner reported (attempt {Attempt}): the step is offered again")]
    public static partial void LeaseLost(this ILogger logger, string step, string card, int attempt);

    [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "Step {Step} of card {Card} failed: {Attempts} runners in a row took it and stopped answering")]
    public static partial void StepAbandoned(this ILogger logger, string step, string card, int attempts);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "A runner's {Action} on assignment {Assignment} was refused: {Reason}")]
    public static partial void RunnerRefused(this ILogger logger, string action, string assignment, string reason);

    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "The cards of board {Board} could not be checked for interrupted steps at startup, so none of them was offered again: {Reason}")]
    public static partial void RecoverySkipped(this ILogger logger, string board, string reason);

    [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "Could not remove staged files for accepted assignment {Assignment} ({ErrorType})")]
    public static partial void DeliveryCleanupFailed(this ILogger logger, string assignment, string errorType);

    [LoggerMessage(EventId = 9, Level = LogLevel.Warning, Message = "Storage unavailable for assignment {Assignment} ({ErrorType}). Its staged files will be retried on a later poll.")]
    public static partial void DeliveryDeferred(this ILogger logger, string assignment, string errorType);

    [LoggerMessage(EventId = 10, Level = LogLevel.Information, Message = "Recovered staged delivery for assignment {Assignment}")]
    public static partial void DeliveryRecovered(this ILogger logger, string assignment);

    [LoggerMessage(EventId = 11, Level = LogLevel.Warning, Message = "Storage interrupted report for assignment {Assignment} ({ErrorType})")]
    public static partial void ReportInterrupted(this ILogger logger, string assignment, string errorType);

    [LoggerMessage(EventId = 12, Level = LogLevel.Warning, Message = "Input unavailable for assignment {Assignment} ({ErrorType}). Retrying on a later poll.")]
    public static partial void InputDeferred(this ILogger logger, string assignment, string errorType);

    [LoggerMessage(EventId = 13, Level = LogLevel.Warning, Message = "Could not broadcast or acknowledge database changes ({ErrorType}). Retrying in five seconds.")]
    public static partial void BoardChangesInterrupted(this ILogger logger, string errorType);

    [LoggerMessage(EventId = 14, Level = LogLevel.Information, Message = "Runner request waiting for {Phase} during startup")]
    public static partial void RunnerWaitingForRecovery(this ILogger logger, string phase);

    [LoggerMessage(EventId = 15, Level = LogLevel.Warning, Message = "Archived job {File} could not be read, so lists and totals leave it out: {Reason}")]
    public static partial void ArchiveUnreadable(this ILogger logger, string file, string reason);
}
