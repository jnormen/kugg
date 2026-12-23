using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Dashboard.Features.Runners;

internal sealed partial class RunnerQueue
{
    private readonly RecoveryVault _vault = new(Path.Combine(KuggHome.Directory, "recovery-points"));

    private string? RecoveryKeyFor(Waiting waiting, RunnerCall call) =>
        ExternalRunnersOnly && call is { Team: false, CanPublish: true, Repositories: not null, RecoveryKeyId: { Length: 64 } key }
        && key.All(char.IsAsciiHexDigit) && waiting.Work.UsesRepository && waiting.Work.Job is { LocalWork: null, OtherRepositories: not { Count: > 0 } }
        && !string.IsNullOrWhiteSpace(waiting.Work.Job.StartedBy) && !string.IsNullOrWhiteSpace(waiting.Work.Job.Repo)
        && waiting.Work.Step.Agents.Any(member => !StepDelivery.IsReadOnly(member)) ? key : null;

    private static bool CanRecover(Card card, RunnerCall call) =>
        card.DiscardUnfinishedWork || card.Recovery == null ||
        (!call.Team && call.CanPublish && call.Repositories != null && call.RecoveryKeyId == card.Recovery.KeyId);

    // Check ownership twice. A stop or a new lease can race a slow file write.
    internal async Task SaveRecoveryAsync(string assignment, string lease, RunnerCall call, CancellationToken token)
    {
        var packet = call.Recovery;
        packet?.Validate();
        if (packet == null && call.RecoveryStatus is not ("skipped" or "restored" or "local"))
            throw new InvalidDataException("Missing recovery data.");
        using (var write = await BeginWriteAsync(assignment, lease, token))
            VerifyWriter(write!.Item, call);
        var id = Guid.NewGuid();
        if (packet is { Ciphertext.Length: > 0 }) _vault.Write(id, packet);
        Guid? remove;
        try { remove = await CommitRecoveryAsync(assignment, lease, call, id, token); }
        catch
        {
            if (packet is { Ciphertext.Length: > 0 }) _vault.Remove(id);
            throw;
        }
        _vault.Remove(remove);
    }

    private async Task<Guid?> CommitRecoveryAsync(string assignment, string lease, RunnerCall call, Guid id, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            using (var write = await BeginWriteAsync(assignment, lease, token))
            {
                var waiting = write!.Item;
                VerifyWriter(waiting, call);
                var work = waiting.Work;
                Guid? remove = null;
                if (work.Store.Board.TryUpdateJob(work.Job.Id, job => remove = SaveRecovery(waiting, job, call, id), attempt) != null)
                    return remove;
            }
            await Task.Delay(50, token);
        }
    }

    private Guid? SaveRecovery(Waiting waiting, Card job, RunnerCall call, Guid id)
    {
        var packet = call.Recovery;
        // Even under one lease, a timed-out upload can arrive after a later save.
        var current = CurrentGrant(waiting, job);
        CheckBeforeCommit(waiting);
        if (job.DiscardUnfinishedWork)
            throw new LeaseLostException("Confirm the requested worktree reset before saving new work.");
        if (current.RecoverySequence >= call.RecoverySequence)
            throw new LeaseLostException("Recovery upload superseded.");
        job.Assignment = current with { RecoverySequence = call.RecoverySequence };
        if (packet == null)
        {
            job.RecoveryStatus = call.RecoveryStatus;
            return null;
        }
        var expectedBase = job.PublishedHead ?? job.CleanStartHead;
        if (packet.Visit != job.Progress.Visit || (expectedBase != null && packet.BaseHead != expectedBase))
            throw new InvalidDataException("Recovery point has a different base or visit.");
        var remove = job.Recovery?.Id;
        var saving = packet.Ciphertext.Length > 0;
        if (saving) job.CleanStartHead = null;
        job.Recovery = saving ? new(id, waiting.RecoveryKeyId!, packet.BaseHead, job.Progress.Board,
            waiting.Work.Step.Id, _clock.GetUtcNow()) : null;
        job.RecoveryStatus = saving ? "saved" : "clean";
        return remove;
    }

    private static void VerifyWriter(Waiting waiting, RunnerCall call)
    {
        if (waiting.RecoveryKeyId == null || call.RecoveryKeyId != waiting.RecoveryKeyId ||
            Target(call).Id != waiting.RunnerId || File.Exists(RunnerStepFiles.PreparedPath(waiting.Work, waiting.Id)))
            throw new LeaseLostException("Recovery is unavailable for this attempt.");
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
        AtomicFile.Write(FileOf(id), stream => JsonSerializer.Serialize(stream, packet, BoardJson.Options));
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
