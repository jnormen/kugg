namespace Kugg.Dashboard.Features.Runners;

internal sealed partial class RunnerQueue
{
    // Reserve under _gate, do the I/O without it. A retry waits only for the same
    // assignment and rechecks the receipt, stop and lease after the writer leaves.
    private sealed class LeaseWrite : IDisposable
    {
        private readonly RunnerQueue _queue;
        private TaskCompletionSource? _released;

        public LeaseWrite(RunnerQueue queue, Waiting item)
        {
            _queue = queue;
            Item = item;
            item.Write = this;
        }

        public Waiting Item { get; }
        public Task Released => (_released ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

        public void Dispose()
        {
            lock (_queue._gate)
            {
                Item.Write = null;
                // A stop cannot clear an in-flight journal. An accepted report has
                // already completed Done and its saved route survives server shutdown.
                if (Item.Stopped) Item.Done.TrySetCanceled(Item.StopToken);
                _released?.TrySetResult();
            }
        }
    }

    private async ValueTask<LeaseWrite?> BeginWriteAsync(string assignment, string lease, CancellationToken token,
        string? digest = null, bool pulse = false)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task previous;
            lock (_gate)
            {
                if (digest != null && _reported.TryGetValue(assignment, out var saved) && saved.Until > _clock.GetUtcNow())
                {
                    if (saved.Digest != digest)
                        throw new LeaseLostException("This assignment already accepted a different report or lease.");
                    return null;
                }
                if (pulse && _stopped.ContainsKey(assignment)) return null;
                var item = _waiting.Find(waiting => waiting.Id == assignment);
                if (item?.Write is not { } active)
                    return new LeaseWrite(this, Held(item, lease, reporting: digest != null));
                previous = active.Released;
            }
            await previous.WaitAsync(token);
        }
    }

    // Called only by the reserved writer. It owns Expires until release. Read the
    // navigator's cancellation directly, without nesting _gate inside the board lock.
    private void CheckBeforeCommit(Waiting item)
    {
        if (item.StopToken.IsCancellationRequested || item.Expires <= _clock.GetUtcNow())
            throw new LeaseLostException("The assignment stopped or expired while validating the submission.");
    }
}
