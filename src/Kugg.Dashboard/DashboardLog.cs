using Microsoft.Extensions.Logging;

namespace Kugg.Dashboard;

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
}
