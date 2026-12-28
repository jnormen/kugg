using Kugg.Domain.Cards;

namespace Kugg.Dashboard.Features.Jobs;

/// <summary>Streams live card progress for MCP wait/watch calls and formats turn instructions.</summary>
internal static class McpCardWatcher
{
    internal const string WorkingStatus = "working";
    private const int MinWatchSeconds = 1;
    private const int MaxWatchSeconds = 300;

    internal sealed record CardSnapshot(Card Job, string Folder, CardTurn Turn);
    internal sealed record WaitOptions(TimeSpan PollInterval, int? Seconds, Func<string, Task>? OnProgress);
    internal sealed record WatchRequest(int Seconds, int AfterSteps, int AfterEvents, bool StopOnStep, Func<string, Task>? OnProgress);

    internal static async Task<CardTurn> WaitAsync(Func<CardSnapshot> read, WaitOptions options, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (options.Seconds is { } most) limit.CancelAfter(TimeSpan.FromSeconds(Math.Max(most, 0)));
        var stream = options.OnProgress != null ? new CardWaitStream() : null;
        while (true)
        {
            var snapshot = read();
            var working = snapshot.Turn.Status == WorkingStatus;
            await FlushProgressAsync(stream, snapshot, working, options.OnProgress);
            if (!working) return snapshot.Turn;
            try { await Task.Delay(options.PollInterval, limit.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return snapshot.Turn; }
        }
    }

    internal static async Task<CardWaitTurn> WatchAsync(Func<CardSnapshot> read, TimeSpan pollInterval,
        WatchRequest request, CancellationToken token)
    {
        var clampedSeconds = Math.Clamp(request.Seconds, MinWatchSeconds, MaxWatchSeconds);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(clampedSeconds));

        var baselineSteps = Math.Max(request.AfterSteps, 0);
        var stream = new CardWaitStream(baselineSteps, Math.Max(request.AfterEvents, 0));
        var milestones = new List<string>();

        while (true)
        {
            var snapshot = read();
            var working = snapshot.Turn.Status == WorkingStatus;
            await CollectUpdatesAsync(stream, snapshot, request.OnProgress, milestones);

            var completedNow = stream.CompletedStepCount;
            if (!working || (request.StopOnStep && completedNow > baselineSteps))
                return BuildWaitTurn(snapshot, milestones, completedNow);

            try { await Task.Delay(pollInterval, limit.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return BuildWaitTurn(snapshot, milestones, completedNow);
            }
        }
    }

    private static async Task FlushProgressAsync(CardWaitStream? stream, CardSnapshot snapshot,
        bool working, Func<string, Task>? onProgress)
    {
        if (stream == null || onProgress == null) return;
        foreach (var line in stream.CollectDelta(snapshot.Job, snapshot.Folder, working))
            await onProgress(line);
    }

    private static async Task CollectUpdatesAsync(CardWaitStream stream, CardSnapshot snapshot,
        Func<string, Task>? onProgress, List<string> milestones)
    {
        var working = snapshot.Turn.Status == WorkingStatus;
        foreach (var update in stream.CollectUpdates(snapshot.Job, snapshot.Folder, working, includeLiveActions: onProgress != null))
        {
            if (update.IsMilestone) milestones.Add(update.Line);
            if (onProgress != null) await onProgress(update.Line);
        }
    }

    private static CardWaitTurn BuildWaitTurn(CardSnapshot snapshot, List<string> milestones, int completedSteps)
    {
        var turn = snapshot.Turn;
        var eventCount = snapshot.Job.EventCount;
        var activeAction = turn.Status == WorkingStatus ? CardWaitStream.DescribeActiveAction(snapshot.Job) : null;
        var next = turn.Status == WorkingStatus
            ? $"Show only the new progress lines (or activeAction if still on the same step) briefly to the user, then call wait_card(board: \"{turn.Board}\", card: \"{turn.Card}\", afterSteps: {completedSteps}, afterEvents: {eventCount}) to keep streaming live updates until the card asks or ends."
            : turn.Next;
        return new(turn.Board, turn.Card, turn.Stage, turn.Status, next, turn.Url, milestones,
            activeAction, completedSteps, eventCount, turn.Question, turn.Note, turn.Visit);
    }

    /// <summary>One plain HTTP request with unbuffered live step streaming: nothing but curl is needed on the machine that waits.</summary>
    internal static string WaitCommand(string url, string boardId, string cardReference) =>
        $"curl -sSN --retry 20 --retry-delay 3 --retry-all-errors \"{url}api/card/wait?board={Uri.EscapeDataString(boardId)}&card={Uri.EscapeDataString(cardReference)}&stream=1\"";

    /// <summary>What the CLI does with a question: how a reply in chat is sent depends on what the
    /// question offers (an answer, requested changes, or both).</summary>
    internal static string WaitingNext(Card job)
    {
        var reply = (job.Progress.Destination != null, job.Progress.Rework != null) switch
        {
            _ when job.ReconsidersRejection => "call answer_card with this visit: any answer has the job looked at again. "
                + "Only when the person accepts the rejection, call stop_card with cancel=true instead",
            (true, true) => "call answer_card with this visit, and rework=true when the reply asks for changes instead of answering",
            (false, true) => "call answer_card with this visit and rework=true: this question only takes the changes the person asks for",
            _ => "call answer_card with this visit",
        };
        return $"Show the question once. The person may reply in this chat or on the dashboard. For a reply in chat, {reply}. "
            + "Do not wait for an answer given on the dashboard: the card goes on by itself.";
    }
}
