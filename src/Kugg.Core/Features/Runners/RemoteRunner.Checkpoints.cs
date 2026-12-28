using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;

namespace Kugg.Features.Runners;

internal sealed partial class RemoteRunner
{
    internal Func<RecoveryKey?> ReadRecoveryKey { get; init; } = () => RecoveryKey.Load(server);
    internal TimeSpan FirstRecoveryAfter { get; init; } = TimeSpan.FromSeconds(30);
    internal TimeSpan RecoveryEvery { get; init; } = TimeSpan.FromMinutes(5);

    private async Task<T> RunWithRecoveryAsync<T>(PlacedStep placed, Card job, string? start, bool writable,
        Func<Task<T>> run, CancellationToken token)
    {
        var step = placed.DraftIsPushed ? placed.Assignment with { Recovery = null } : placed.Assignment;
        if (Team || !writable || start == null || !step.RecoveryEnabled)
        {
            if (step.Recovery != null) throw new InvalidDataException("This step cannot recover a Git draft.");
            return await run();
        }
        var key = ReadRecoveryKey();
        if (key == null || key.Id != step.State?.Assignment?.RecoveryKeyId)
            throw new InvalidOperationException("The recovery key changed. Run kugg recovery and retry.");
        long sequence = 0;
        var patch = new RecoveryPatch(processes);
        var tree = StepRunner.Worktree(job);
        var source = RunnerLimits.RoutingId(Home + "\0" + tree);
        if (step.Recovery is { } packet)
        {
            var bytes = key.Open(server, step, start, packet);
            var restored = await patch.RestoreAsync(placed.Store.Root, job, start, bytes, source == packet.Source, token);
            placed.Store.Board.UpdateJob(job.Id, card => card.Log(restored));
            await NotifyAsync(source == packet.Source ? "local" : "restored", token);
        }

        // Do not block heartbeats on Git, encryption or a slow upload. End the loop
        // before reporting and never turn a failed save into a failed agent step.
        using var saving = CancellationTokenSource.CreateLinkedTokenSource(token);
        var loop = SaveLoopAsync(saving.Token);
        var completed = false;
        try
        {
            var report = await run();
            completed = true;
            return report;
        }
        finally
        {
            await saving.CancelAsync();
            await loop;
            if (!completed && !token.IsCancellationRequested) await SaveAsync(token);
        }

        async Task SaveLoopAsync(CancellationToken ct)
        {
            try
            {
                await Task.Delay(FirstRecoveryAfter, Clock, ct);
                while (!ct.IsCancellationRequested)
                {
                    await SaveAsync(ct);
                    await Task.Delay(RecoveryEvery, Clock, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }

        async Task SaveAsync(CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var bytes = await patch.CaptureAsync(placed.Store.Root, job, start, timeout.Token);
                var upload = key.Seal(server, step, start, source, bytes);
                using var response = await PostAsync("recovery", new(Assignment: step.Assignment, LeaseId: step.LeaseId,
                    RecoveryKeyId: key.Id, Recovery: upload, RecoverySequence: ++sequence), timeout.Token);
                response.EnsureSuccessStatusCode();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (ct.IsCancellationRequested) return;
                log.RecoverySkipped(job.Id, ex.GetType().Name);
                await NotifyAsync("skipped", ct);
            }
        }

        async Task NotifyAsync(string status, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                using var response = await PostAsync("recovery", new(Assignment: step.Assignment, LeaseId: step.LeaseId,
                    RecoveryKeyId: key.Id, RecoveryStatus: status, RecoverySequence: ++sequence), timeout.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { }
        }
    }
}
