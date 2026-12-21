using Kugg.Domain.Cards;

namespace Kugg.Infrastructure.Storage;

/// <summary>
/// Which board a card was on through its timeline, read from its events: the event that creates a
/// card and the one that transfers it name their board. If the beginning of the timeline has
/// expired, what happened before the first event that names a board belongs to no board.
/// </summary>
internal sealed class BoardTrail
{
    private readonly List<(JobEvent Event, string? Before, string? After)> _steps = [];

    /// <param name="events">The card's events, oldest first.</param>
    public BoardTrail(IReadOnlyList<JobEvent> events)
    {
        string? board = null;
        foreach (var e in events)
        {
            var after = e.Workspace ?? board;
            _steps.Add((e, board, after));
            board = after;
        }
    }

    /// <summary>The board the card was on at <paramref name="time"/>, or null when the events do not say.</summary>
    public string? At(DateTimeOffset time) =>
        _steps.TakeWhile(step => step.Event.At <= time).Select(step => step.After).LastOrDefault();

    /// <summary>The events <paramref name="board"/> shows for the card: those that happened while
    /// it was there, and the one that took it to another board.</summary>
    public IEnumerable<JobEvent> EventsOn(string board) =>
        _steps.Where(step => (step.Event.Workspace ?? At(step.Event.At)) == board || Leaves(step, board)).Select(step => step.Event);

    private static bool Leaves((JobEvent Event, string? Before, string? After) step, string board) =>
        step.Event.Workspace is { } destination && step.Before == board && destination != board;
}
