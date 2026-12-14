using System.Security.Cryptography;
using System.Text.Json;
using Kugg.Boards;

namespace Kugg.Dashboard;

internal sealed partial class RunnerQueue
{
    // Hash the submitted call (including its lease), not the prepared payload a
    // confirmation refers to. A replacement runner may confirm on a new lease.
    private static string ReportDigest(RunnerCall call)
    {
        // A report may be tens of megabytes. Hash it without a second full buffer.
        using var sha = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
        JsonSerializer.Serialize(stream, call, BoardJson.Options);
        stream.FlushFinalBlock();
        return Convert.ToHexString(sha.Hash!);
    }

    internal void RestoreReceipts(BoardState board)
    {
        if (board.ReportReceipts == null) return;
        var now = _clock.GetUtcNow();
        foreach (var (id, receipt) in board.ReportReceipts)
            if (receipt.Until > now) RememberReceipt(id, receipt);
    }

    private void RememberReceipt(string id, ReportReceipt receipt)
    {
        lock (_gate) _reported[id] = receipt with { Pending = null };
    }

    public void Report(string assignment, string leaseId, RunnerCall call)
    {
        if (call.Assignment != assignment || call.LeaseId != leaseId)
            throw new LeaseLostException("The assignment and lease must match the report.");
        var digest = ReportDigest(call);
        lock (_gate)
        {
            if (_reported.TryGetValue(assignment, out var saved) && saved.Until > _clock.GetUtcNow())
            {
                if (saved.Digest != digest) throw new LeaseLostException("This assignment already accepted a different report or lease.");
                return;
            }
            var waiting = Held(assignment, leaseId, reporting: true);
            if (waiting.ApplyingFiles)
            {
                FinishDelivery(waiting, ResumeFiles(waiting, digest));
                return;
            }
            FinishDelivery(waiting, Accept(waiting, new(digest, call)));
        }
    }

    // Before changing any remote file, journal the validated delta outside the card
    // folder. After a crash, finish the exact same writes under the original grant.
    private sealed record FileDelivery(string Digest, RunnerCall Call);

    private static string DeliveryPath(Waiting waiting) =>
        ConfinedFile.ResolveTarget(waiting.Work.Store.StateDirectory, $"delivery-{waiting.Id}.json")
        ?? throw new InvalidDataException("Invalid delivery path.");

    private PendingRoute ResumeFiles(Waiting waiting, string? digest = null)
    {
        FileDelivery delivery;
        using (var stream = File.OpenRead(DeliveryPath(waiting)))
            delivery = JsonSerializer.Deserialize<FileDelivery>(stream, BoardJson.Options)
                ?? throw new InvalidDataException("Empty staged delivery.");
        if (delivery.Call.Assignment != waiting.Id || delivery.Call.LeaseId != waiting.LeaseId || waiting.LeaseId == null)
            throw new LeaseLostException("The staged report belongs to a different grant.");
        if (digest != null && delivery.Digest != digest)
            throw new LeaseLostException("A different report is already being applied.");
        if (ReportDigest(delivery.Call) != delivery.Digest)
            throw new InvalidDataException("Staged report content changed.");
        var accepted = Accept(waiting, delivery);
        Logger?.DeliveryRecovered(waiting.Id);
        return accepted;
    }

    private PendingRoute? RestoreDelivery(Waiting waiting)
    {
        var board = waiting.Work.Store.Board.Read();
        if (board.ReportReceipts?.GetValueOrDefault(waiting.Id)?.Pending is { } pending)
        {
            RemoveDeliveryFiles(waiting);
            return pending;
        }
        if (!File.Exists(DeliveryPath(waiting))) return null;
        waiting.ApplyingFiles = true;
        return TryResumeFiles(waiting);
    }

    // The runner may have given up by now. Keep the durable delivery while
    // storage is unavailable and retry it on a later poll without reassigning it.
    private PendingRoute? TryResumeFiles(Waiting waiting)
    {
        try { return ResumeFiles(waiting); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            waiting.CheckAfter = _clock.GetUtcNow() + TimeSpan.FromSeconds(10);
            Logger?.DeliveryDeferred(waiting.Id, error.GetType().Name);
            return null;
        }
    }

    private PendingRoute Accept(Waiting waiting, FileDelivery delivery)
    {
        var work = waiting.Work;
        var report = ConfirmedReport(waiting, delivery.Call);
        ValidateReport(waiting, report);
        var remote = !Shares(report.Home);
        var now = _clock.GetUtcNow();
        var pending = new PendingRoute(report.Results, report.Error);
        var receipt = new ReportReceipt(delivery.Digest, now + Lease + Lease, pending);
        Guid? recovery = null;
        work.Store.Board.Update(board =>
        {
            var job = board.Jobs.Find(card => card.Id == work.Job.Id)
                ?? throw new LeaseLostException("The assigned card was removed.");
            var grant = CurrentGrant(waiting, job);
            if (remote)
            {
                if (report.State != null) RunnerStepFiles.MergeState(job, report.State);
                if (report.Files is { Count: > 0 } files) ApplyFiles(waiting, delivery, files);
            }
            if (report.Error == null)
            {
                if (report.PublishedHead != null) job.PublishedHead = report.PublishedHead;
                recovery = job.Recovery?.Id;
                job.Recovery = null;
                job.RecoveryStatus = null;
            }

            // Revoke shared-store writer access, but keep the assignment for startup
            // until the navigator consumes Pending and moves the card atomically.
            job.Assignment = grant with { LeaseId = null, Expires = null };
            job.Updated = now;
            var receipts = board.ReportReceipts ??= [];
            foreach (var id in receipts.Where(p => p.Value.Pending == null && p.Value.Until <= now).Select(p => p.Key).ToList())
                receipts.Remove(id);
            receipts.Add(waiting.Id, receipt);
        });
        waiting.Accepted = true;
        RememberReceipt(waiting.Id, receipt);
        _vault.Remove(recovery);
        RemoveDeliveryFiles(waiting);
        return pending;
    }

    private static void ApplyFiles(Waiting waiting, FileDelivery delivery, IReadOnlyList<RunnerFile> files)
    {
        if (!waiting.ApplyingFiles)
        {
            RunnerStepFiles.ValidateFiles(waiting.Work, files);
            AtomicFile.Write(DeliveryPath(waiting), JsonSerializer.Serialize(delivery, BoardJson.Options));
            waiting.ApplyingFiles = true;
        }
        foreach (var file in files) RunnerStepFiles.Save(waiting.Work, file);
    }

    // Housekeeping after acceptance must never prevent the navigator from routing.
    private void RemoveDeliveryFiles(Waiting waiting)
    {
        try
        {
            File.Delete(DeliveryPath(waiting));
            File.Delete(RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Logger?.DeliveryCleanupFailed(waiting.Id, error.GetType().Name);
        }
    }

    private static List<MemberReport> Results(PendingRoute delivery)
    {
        if (delivery.Error != null) throw new InvalidOperationException(delivery.Error);
        return [.. (delivery.Results ?? []).Select(result => new MemberReport(result.Member, result.Outcome, result.Report))];
    }

    private static void FinishDelivery(Waiting waiting, PendingRoute delivery)
    {
        if (delivery.Error != null) waiting.Done.TrySetException(new InvalidOperationException(delivery.Error));
        else waiting.Done.TrySetResult(Results(delivery));
    }
}
