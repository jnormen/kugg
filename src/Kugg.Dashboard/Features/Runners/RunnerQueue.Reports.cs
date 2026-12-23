using System.Security.Cryptography;
using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using Kugg.Dashboard.Infrastructure.Hosting;

namespace Kugg.Dashboard.Features.Runners;

internal sealed partial class RunnerQueue
{
    private static RunnerCall ConfirmedReport(Waiting waiting, RunnerCall report)
    {
        if (report.Error != null) return report;
        var path = RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id);
        if (!File.Exists(path))
        {
            // A push the server already recorded during the step has nothing left to prepare.
            if (report.PublishedHead != null && report.PublishedHead != waiting.Work.Store.Board.Find(waiting.Work.Job.Id)?.PublishedHead) throw new InvalidDataException("Prepare the publication before confirming it.");
            return report;
        }
        var saved = RunnerStepFiles.ReadPrepared(path);
        if (report.PublishedHead != saved.PublishedHead) throw new InvalidDataException("Confirm the prepared commit.");
        if ((report.Results is { Count: > 0 } || report.Files != null || report.State != null) && ReportDigest(report) != ReportDigest(saved))
            throw new InvalidDataException("The confirmation must not change the prepared report.");
        return saved;
    }

    private static void ValidateReport(Waiting waiting, RunnerCall report)
    {
        if (report.Error != null) return;
        if (report.PublishedHead is { } head && !RunnerMatching.IsValidCommitId(head))
            throw new InvalidDataException("Invalid commit ID.");
        if (report.LocalHead is { } local && (!waiting.Work.UsesRepository || !RunnerMatching.IsValidCommitId(local)))
            throw new InvalidDataException("Invalid local commit.");
        if (report.OtherRepositories is { } others) ValidateOthers(waiting, others);
        var results = report.Results ?? [];
        var step = waiting.Work.Step;
        var missing = step.Agents.Select(member => member.Id).ToHashSet(StringComparer.Ordinal);
        foreach (MemberResult? result in results)
        {
            if (result == null || !missing.Remove(result.Member))
                throw new InvalidDataException("A report must name each assigned member at most once.");
            if (string.IsNullOrWhiteSpace(result.Outcome) || StepRunner.Chosen(step, result.Outcome) != result.Outcome)
                throw new InvalidDataException($"Invalid outcome for member '{result.Member}'.");
            if (string.IsNullOrWhiteSpace(result.Report))
                throw new InvalidDataException($"Missing report for member '{result.Member}'.");
            var member = step.Agents.Single(a => a.Id == result.Member);
            if (member.Action != null && step.Routes.All(route => route.Outcome != result.Outcome))
                throw new InvalidDataException($"Invalid action outcome for '{result.Member}'.");
            if (result.Outcome != BoardDefinition.Ask) StepDelivery.ResultValue(member, result.Report);
        }
        // A sequential step stops at an implicit ASK. Every other delivery must be complete.
        var paused = step.Execution != "parallel" && !Workflow.DeclaresAsk(step) &&
            results.LastOrDefault()?.Outcome == BoardDefinition.Ask &&
            results.Select(r => r.Member).SequenceEqual(step.Agents.Take(results.Count).Select(m => m.Id));
        if (missing.Count > 0 && !paused)
            throw new InvalidDataException($"The report lacks {string.Join(", ", missing)}.");
    }

    private static StepLease ValidatePublication(Waiting waiting, RunnerCall report, Card job)
    {
        var grant = CurrentGrant(waiting, job);
        if (job.DiscardUnfinishedWork && report.Error == null)
            throw new InvalidDataException("Confirm the requested worktree reset before reporting success.");
        if (!waiting.Work.UsesRepository && report.PublishedHead != null)
            throw new InvalidDataException("A step without a repository cannot publish a commit.");
        if (waiting.Work.UsesRepository && report.Error == null &&
            report.PublishedHead == null && job.PublishedHead != null)
            throw new InvalidDataException("A published card requires a commit in its report.");
        return grant;
    }

    public async Task PrepareAsync(string assignment, string lease, RunnerCall report, CancellationToken token)
    {
        using var write = await BeginWriteAsync(assignment, lease, token);
        var waiting = write!.Item;
        ValidateReport(waiting, report);
        var job = waiting.Work.Store.Board.Find(waiting.Work.Job.Id)
            ?? throw new LeaseLostException("The assigned card was removed.");
        ValidatePublication(waiting, report, job);
        if (!Shares(report.Home))
        {
            if (report.State != null) RunnerStepFiles.ValidateState(job, report.State);
            RunnerStepFiles.ValidateFiles(waiting.Work, report.Files);
        }
        var path = RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id);
        if (File.Exists(path))
        {
            if (ReportDigest(RunnerStepFiles.ReadPrepared(path)) != ReportDigest(report))
                throw new InvalidDataException("A different report is already prepared.");
        }
        else AtomicFile.Write(path, stream =>
        {
            JsonSerializer.Serialize(stream, report, BoardJson.Options);
            CheckBeforeCommit(waiting);
        }, overwrite: false);
        // A slow validation or file write may have outlived the grant. Acknowledgement
        // authorizes publishing, so check the lease and stop once more before returning.
        lock (_gate) Held(assignment, lease);
    }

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

    public async Task ReportAsync(string assignment, string leaseId, RunnerCall call, CancellationToken token)
    {
        if (call.Assignment != assignment || call.LeaseId != leaseId)
            throw new LeaseLostException("The assignment and lease must match the report.");
        var digest = ReportDigest(call);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var write = await BeginWriteAsync(assignment, leaseId, token, digest);
                if (write == null) return;
                var waiting = write.Item;
                var pending = waiting.ApplyingFiles ? ResumeFiles(waiting, digest) : Accept(waiting, new(digest, call));
                FinishDelivery(waiting, pending);
                return;
            }
            catch (BoardStore.BusyException) when (attempt < 200)
            {
                await Task.Delay(50, token);
            }
        }
    }

    // Before changing any remote file, journal the validated delta outside the card
    // folder. After a crash, finish the exact same writes under the original grant.
    // Keep the submitted confirmation for idempotent retries and the effective
    // payload for replay. Older journals carry only the submitted call.
    private sealed record FileDelivery(string Digest, RunnerCall Call, RunnerCall? Prepared = null, string? PreparedDigest = null);

    private static string DeliveryPath(Waiting waiting) =>
        CardStore.DeliveryPath(waiting.Work.Store, waiting.Id);

    private PendingRoute ResumeFiles(Waiting waiting, string? digest = null)
    {
        FileDelivery delivery;
        using (var stream = File.OpenRead(DeliveryPath(waiting)))
            delivery = JsonSerializer.Deserialize<FileDelivery>(stream, BoardJson.Options)
                ?? throw new InvalidDataException("Empty staged delivery.");
        var original = waiting.Work.Job.Assignment?.DeliveryLeaseId ?? waiting.LeaseId;
        if (delivery.Call.Assignment != waiting.Id || delivery.Call.LeaseId != original || original == null)
            throw new LeaseLostException("The staged report belongs to a different grant.");
        if (digest != null && delivery.Digest != digest)
            throw new LeaseLostException("A different report is already being applied.");
        if (ReportDigest(delivery.Call) != delivery.Digest ||
            (delivery.Prepared == null ? delivery.PreparedDigest != null : ReportDigest(delivery.Prepared) != delivery.PreparedDigest))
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
            RemoveDeliveryFiles(waiting, waiting.Work.Job, pending.Error != null || waiting.Attempt > 1);
            return pending;
        }
        if (!File.Exists(DeliveryPath(waiting)) && waiting.Work.Job.Assignment?.DeliveryLeaseId == null) return null;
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
            RecordDelay(waiting, "The server cannot finish the saved delivery. Check storage space, permissions and locked files. Retrying in 10 seconds.");
            return null;
        }
    }

    private PendingRoute Accept(Waiting waiting, FileDelivery delivery)
    {
        var work = waiting.Work;
        var report = delivery.Prepared ?? ConfirmedReport(waiting, delivery.Call);
        ValidateReport(waiting, report);
        var remote = !Shares(report.Home);
        var pending = new PendingRoute(report.Results, report.Error);
        ReportReceipt? receipt = null;
        Card? saved = null;
        Guid? recovery = null;
        work.Store.Board.UpdateDelivery(work.Job.Id, board =>
        {
            var job = board.Jobs.Find(card => card.Id == work.Job.Id)
                ?? throw new LeaseLostException("The assigned card was removed.");
            var grant = ValidatePublication(waiting, report, job);
            saved = job;
            if (remote)
            {
                if (report.State != null) RunnerStepFiles.MergeState(job, report.State, work.UsesRepository);
                if (report.Files is { Count: > 0 } files)
                {
                    if (!waiting.ApplyingFiles && !ReferenceEquals(report, delivery.Call))
                        delivery = delivery with { Prepared = report, PreparedDigest = ReportDigest(report) };
                    ApplyFiles(waiting, delivery, files);
                }
            }
            // A durable journal must finish under the original grant, even after expiry.
            if (!waiting.ApplyingFiles) CheckBeforeCommit(waiting);
            if (report.Error == null)
            {
                if (report.PublishedHead != null) job.PublishedHead = report.PublishedHead;
                // Only a pulse says that something was pushed. The report says what is left on the computer.
                foreach (var other in report.OtherRepositories ?? [])
                    job.Update(Find(job, other.Repo) with { Base = other.Base, LocalHead = other.LocalHead });
                if (work.UsesRepository)
                    job.LocalWork = report.LocalHead == null && job.OtherRepositories?.Any(other => other.LocalHead != null) != true ? null
                        : (job.LocalWork ?? new(null, job.Progress.Board, work.Step.Id)) with { Head = report.LocalHead };
                recovery = job.Recovery?.Id;
                job.Recovery = null;
                job.RecoveryStatus = null;
                job.CleanStartHead = null;
            }

            // Revoke shared-store writer access, but keep the assignment for startup
            // until the navigator consumes Pending and moves the card atomically.
            // A long file application must not consume the retry window for a lost acknowledgement.
            var now = _clock.GetUtcNow();
            receipt = new ReportReceipt(delivery.Digest, now + Lease + Lease, pending);
            job.Assignment = grant with { LeaseId = null, Expires = null };
            job.Updated = now;
            var receipts = board.ReportReceipts ??= [];
            foreach (var id in receipts.Where(p => p.Value.Pending == null && p.Value.Until <= now).Select(p => p.Key).ToList())
                receipts.Remove(id);
            receipts.Add(waiting.Id, receipt);
        });
        lock (_gate) waiting.ObserveBase(saved!);
        waiting.Accepted = true;
        RememberReceipt(waiting.Id, receipt!);
        _vault.Remove(recovery);
        // A failure before staging cannot leave a ref. Scheduling a pointless cleanup
        // could consume the very next poll while the owner is resuming the card.
        RemoveDeliveryFiles(waiting, saved!, pending.Error != null && report.RequiresPublication || waiting.Attempt > 1);
        return pending;
    }

    private void ApplyFiles(Waiting waiting, FileDelivery delivery, IReadOnlyList<RunnerFile> files)
    {
        if (!waiting.ApplyingFiles)
        {
            RunnerStepFiles.ValidateFiles(waiting.Work, files);
            AtomicFile.Write(DeliveryPath(waiting), stream =>
            {
                JsonSerializer.Serialize(stream, delivery, BoardJson.Options);
                CheckBeforeCommit(waiting);
            });
            waiting.ApplyingFiles = true;
        }
        foreach (var file in files) RunnerStepFiles.Save(waiting.Work, file);
    }

    // Housekeeping after acceptance must never prevent the navigator from routing.
    private void RemoveDeliveryFiles(Waiting waiting, Card job, bool abandoned)
    {
        try
        {
            if (abandoned && waiting.Attempt > 0 && waiting.Work.UsesRepository &&
                job.Repo is { Length: > 0 } repo && repo == waiting.Work.Job.Repo &&
                !string.IsNullOrWhiteSpace(job.Base) && Guid.TryParseExact(waiting.Id, "N", out var assignment))
            {
                RequestCleanup(new(repo, $"kugg-pending/{assignment:N}", job.Base, job.Id, null)
                    { WorkspaceId = waiting.Work.Store.WorkspaceId, PendingAssignment = assignment });
            }
            File.Delete(DeliveryPath(waiting));
            File.Delete(RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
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
