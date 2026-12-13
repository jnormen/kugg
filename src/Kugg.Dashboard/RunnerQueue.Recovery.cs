using System.Text.Json;
using Kugg.Boards;
using Kugg.Engine;

namespace Kugg.Dashboard;

internal sealed partial class RunnerQueue
{
    private readonly RecoveryVault _vault = new(Path.Combine(KuggHome.Directory, "recovery-points"));

    private string? RecoveryKeyFor(Waiting waiting, RunnerCall call) =>
        ExternalRunnersOnly && call is { Team: false, CanPublish: true, Repositories: not null, RecoveryKeyId: { Length: 64 } key }
        && key.All(char.IsAsciiHexDigit) && waiting.Work.Definition.Board.UsesRepository
        && !string.IsNullOrWhiteSpace(waiting.Work.Job.StartedBy) && !string.IsNullOrWhiteSpace(waiting.Work.Job.Repo)
        && waiting.Work.Step.Agents.Any(member => !StepDelivery.IsReadOnly(member)) ? key : null;

    private static bool CanRecover(Card card, RunnerCall call) =>
        card.DiscardUnfinishedWork || card.Recovery == null ||
        (!call.Team && call.CanPublish && call.Repositories != null && call.RecoveryKeyId == card.Recovery.KeyId);

    // Check ownership twice. A stop or a new lease can race a slow file write.
    internal void SaveRecovery(string assignment, string lease, RunnerCall call)
    {
        var packet = call.Recovery;
        packet?.Validate();
        if (packet == null && call.RecoveryStatus is not ("skipped" or "restored" or "local"))
            throw new InvalidDataException("Missing recovery data.");
        lock (_gate) VerifyWriter();
        var id = Guid.NewGuid();
        var saving = packet is { Ciphertext.Length: > 0 };
        if (saving) _vault.Write(id, packet!);
        Guid? remove = null;
        try
        {
            lock (_gate)
            {
                var waiting = VerifyWriter();
                var work = waiting.Work;
                work.Store.Board.UpdateJob(work.Job.Id, job =>
                {
                    // Even under one lease, a timed-out upload can arrive after a later save.
                    if (job.Assignment is not { } current || current.LeaseId != lease || current.RecoverySequence >= call.RecoverySequence)
                        throw new LeaseLostException("Recovery upload superseded.");
                    job.Assignment = current with { RecoverySequence = call.RecoverySequence };
                    if (packet == null)
                    {
                        job.RecoveryStatus = call.RecoveryStatus;
                        return;
                    }
                    if (packet.Visit != job.Progress.Visit ||
                        (job.PublishedHead != null && packet.BaseHead != job.PublishedHead))
                        throw new InvalidDataException("Recovery point has a different base or visit.");
                    remove = job.Recovery?.Id;
                    job.Recovery = saving ? new(id, waiting.RecoveryKeyId!, packet.BaseHead, job.Progress.Board,
                        work.Step.Id, _clock.GetUtcNow()) : null;
                    job.RecoveryStatus = saving ? "saved" : "clean";
                });
            }
        }
        catch
        {
            if (saving) _vault.Remove(id);
            throw;
        }
        _vault.Remove(remove);

        Waiting VerifyWriter()
        {
            var waiting = Held(assignment, lease);
            if (waiting.RecoveryKeyId == null || call.RecoveryKeyId != waiting.RecoveryKeyId ||
                Target(call).Id != waiting.RunnerId || File.Exists(RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id)))
                throw new LeaseLostException("Recovery is unavailable for this attempt.");
            return waiting;
        }
    }

    private void ClearRecovery(StepWork work)
    {
        var current = work.Store.Board.Find(work.Job.Id);
        if (current?.Recovery == null && current?.RecoveryStatus == null) return;
        work.Store.Board.UpdateJob(work.Job.Id, job =>
        {
            job.Recovery = null;
            job.RecoveryStatus = null;
        });
        _vault.Remove(current.Recovery?.Id);
    }
}

/// <summary>Packets never become card files, dashboard JSON, prompts or normal step inputs.</summary>
internal sealed class RecoveryVault(string folder)
{
    internal static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    private long _nextSweep;

    private string FileOf(Guid id) => Path.Combine(folder, $"{id:N}.json");

    public void Write(Guid id, RecoveryPacket packet)
    {
        Directory.CreateDirectory(folder);
        AtomicFile.Write(FileOf(id), JsonSerializer.Serialize(packet, BoardJson.Options));
    }

    public RecoveryPacket Read(RecoveryPoint point, DateTimeOffset now)
    {
        if (now - point.SavedAt >= Retention)
            throw new InvalidDataException("The recovery point expired. Inspect the original worktree or discard unfinished work to retry.");
        var file = FileOf(point.Id);
        if (ConfinedFile.Resolve(folder, Path.GetFileName(file)) == null)
            throw new InvalidDataException("The recovery point is unavailable. Check the server volume before retrying.");
        var data = JsonSerializer.Deserialize<RecoveryPacket>(File.ReadAllText(file), BoardJson.Options)
            ?? throw new InvalidDataException("Empty recovery point.");
        data.Validate();
        if (point.BaseHead != data.BaseHead) throw new InvalidDataException("Recovery point does not match the saved base.");
        return data;
    }

    public void Remove(Guid? id)
    {
        if (id == null) return;
        try { File.Delete(FileOf(id.Value)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Retried by the sweep.
    }

    public void Prune(DateTimeOffset now)
    {
        var due = Interlocked.Read(ref _nextSweep);
        if (due > now.UtcTicks || Interlocked.CompareExchange(ref _nextSweep, now.AddHours(1).UtcTicks, due) != due) return;
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.json"))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out var id)
                    && now - file.LastWriteTimeUtc >= Retention) Remove(id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
