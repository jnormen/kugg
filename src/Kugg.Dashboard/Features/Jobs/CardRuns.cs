using System.Collections.Concurrent;

namespace Kugg.Dashboard.Features.Jobs;

/// <summary>The cards this dashboard runs in its own process. It stays up until they have ended.</summary>
/// <param name="token">What cancels them: the caller's token (Ctrl+C, the process ending), not a stop request.</param>
/// <param name="reportCrash">Told the error that ended a run after its runner had taken the card: nobody waits for that run.</param>
internal sealed class CardRuns(CancellationToken token, TextWriter output, Action<string> reportFailure, Action<Exception> reportCrash)
{
    private readonly ConcurrentDictionary<Guid, Task> _runs = new();

    public CancellationToken Token => token;

    /// <summary>Where a card started from the page says how it went.</summary>
    public TextWriter Output => output;

    /// <summary>How the host tells that a card started from the page failed.</summary>
    public Action<string> ReportFailure => reportFailure;

    public bool IsEmpty => _runs.IsEmpty;

    public Task WhenAll() => Task.WhenAll(_runs.Values);

    /// <summary>Run a card in this process, in the background. Returns null once its runner has taken
    /// the card, or why it did not. The server stays up until the run ends.</summary>
    public async Task<string?> LaunchAsync(Func<Action, Task> start) => (await StartAsync(start)).Refused;

    /// <summary>Run a card in this process, in the background, and return its run with null once its
    /// runner has taken the card, or why it did not.</summary>
    public async Task<(string? Refused, Task Run)> StartAsync(Func<Action, Task> start)
    {
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = start(() => accepted.TrySetResult());
        var key = Guid.NewGuid();
        _runs[key] = run;
        _ = run.ContinueWith(t =>
        {
            _runs.TryRemove(key, out _);
            // Before the runner took the card the caller below hears why it did not. After that only this hears of it.
            if (t.Exception?.GetBaseException() is { } crash && accepted.Task.IsCompletedSuccessfully) reportCrash(crash);
        }, TaskScheduler.Default);
        await Task.WhenAny(accepted.Task, run);
        if (accepted.Task.IsCompletedSuccessfully) return (null, run);
        try { await run; }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException)
        { return (e.Message, run); }
        return ("The card is no longer waiting here.", run);
    }
}
