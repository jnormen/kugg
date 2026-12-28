using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;

namespace Kugg.Infrastructure.Storage;

internal sealed partial class FileBoardStorage
{
    // Replace only the working set between durable board transitions. After a
    // crash between publishing board.json and deleting these files, the old
    // generation (or a different grant) can no longer overwrite the new board.
    private string ProgressPath => Path.Combine(stateDirectory, "board.progress");
    private sealed record Entry(StepLease? Basis, Card Job);
    private sealed record Progress(Guid Generation, Dictionary<string, Entry> Cards)
    {
        internal Card Current(Card raw)
        {
            if (!Cards.TryGetValue(raw.Id, out var saved) || saved?.Job is not { } job) return raw;
            if (saved.Basis != raw.Assignment || job.Id != raw.Id || job.Stage != raw.Stage ||
                job.Workflow?.Board != raw.Workflow?.Board || job.Workflow?.Visit != raw.Workflow?.Visit) return raw;
            // Progress may refresh only the two contact times of this exact grant.
            var grant = job.Assignment == null ? null : job.Assignment with
            {
                LastContact = raw.Assignment?.LastContact,
                Expires = raw.Assignment?.Expires,
            };
            return grant == raw.Assignment ? job : raw;
        }
    }

    private Progress? ReadProgress() => ReadOverlay<Progress>(ProgressPath) is { Cards: not null } current
        ? current : null;

    private void Publish(Progress progress, StepLease? basis, Card job)
    {
        job.Updated = DateTimeOffset.Now;
        progress.Cards[job.Id] = new(basis, job);
        AtomicFile.Write(ProgressPath, stream => JsonSerializer.Serialize(stream, progress, BoardJson.Options), durable: false);
        BoardStore.Changed();
    }

    // Running snapshots are cumulative. Try once and let the next update catch
    // up if another writer is busy. The first and last snapshots are durable.
    public void SaveRunning(string id, StepRun snapshot)
    {
        using var gate = TryLock(0);
        if (gate == null) return;
        var saved = ReadProgress();
        StepLease? basis;
        Card job;
        if (saved != null && saved.Cards.TryGetValue(id, out var current) && current is { Job: { } active } &&
            active.Id == id && IsCurrent(saved.Generation))
        {
            basis = current.Basis;
            job = active;
        }
        else
        {
            var (raw, generation) = ReadPulseCard(id);
            job = raw;
            basis = raw.Assignment;
            if (saved?.Generation != generation) saved = new(generation, []);
        }
        if (WorkerLeaseId != null && job.Assignment?.LeaseId != WorkerLeaseId) return;
        // The attempt is created by a durable write before launching the CLI.
        // A late output callback must never recreate one on a replaced card.
        var previous = job.Steps.Find(run => run.AttemptId == snapshot.AttemptId);
        if (previous?.Status != StepStatus.Running || previous.LastEventAt > snapshot.LastEventAt ||
            saved.Generation == Guid.Empty) return;
        StepDelivery.RecordStep(job, snapshot);
        Publish(saved, basis, job);
    }

    // This shortcut only applies to observations of an existing local attempt.
    // A lease renewal always checks the complete stored grant and parses the
    // entire board, including its tail, even when timestamps have not changed.
    private bool IsCurrent(Guid generation)
    {
        using var stream = OpenBoard();
        if (stream == null) return false;
        Span<byte> header = stackalloc byte[128];
        var count = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        var reader = new Utf8JsonReader(header[..count], isFinalBlock: false, state: default);
        return reader.Read() && reader.TokenType == JsonTokenType.StartObject &&
            reader.Read() && reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("generation"u8) &&
            reader.Read() && reader.TokenType == JsonTokenType.String && reader.GetGuid() == generation;
    }

    // Pollers retry a busy board asynchronously. Silent contacts remain invisible
    // to the watcher until the displayed time needs refreshing (warning at 30 s).
    public async ValueTask<bool> TryPulseAsync(string id, DateTimeOffset now, TimeSpan lease, Func<Card, StepLease> validate,
        Action<Card>? progress, int attempt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var gate = TryLock(attempt);
        if (gate == null) return false;
        var (raw, generation) = ReadPulseCard(id);
        var saved = ReadProgress();
        if (generation == Guid.Empty || saved?.Generation != generation) saved = new(generation, []);
        var job = saved.Current(raw);
        var basis = raw.Assignment;
        var visible = job.Assignment;
        var contacts = ReadContacts() ?? [];
        ApplyContact(job, contacts);
        var grant = validate(job);
        if (progress == null && visible != null && IsQuiet(visible, now, lease))
        {
            contacts[id] = new(visible, now, now + lease);
            AtomicFile.Write(ContactsPath, stream => JsonSerializer.Serialize(stream, contacts, BoardJson.Options), durable: false);
            return true;
        }

        var previousBase = job.Base;
        static IEnumerable<string?> Heads(Card card) => [card.PublishedHead, card.PushingHead,
            .. (card.OtherRepositories ?? []).SelectMany(other => new[] { other.PublishedHead, other.PushingHead })];
        var previousHeads = Heads(job).ToArray();
        var discardPending = job.DiscardUnfinishedWork;
        var terminal = progress == null ? null : TerminalFacts(job).ToArray();
        progress?.Invoke(job);
        job.Assignment = grant with { LastContact = now, Expires = now + lease };
        if (generation == Guid.Empty || previousBase != job.Base || !previousHeads.SequenceEqual(Heads(job)) || discardPending != job.DiscardUnfinishedWork ||
            terminal != null && !terminal.SequenceEqual(TerminalFacts(job)))
        {
            // A remote worker can finish one attempt while the others are still
            // running. Do not leave a terminal outcome or cost in the write cache.
            var state = ReadOnce();
            job.Updated = DateTimeOffset.Now;
            state.Jobs[state.Jobs.FindIndex(item => item.Id == id)] = job;
            await SaveAsync(state);
        }
        else Publish(saved, basis, job);
        if (contacts.Count == 1 && contacts.ContainsKey(id)) RemoveFolded(ContactsPath);
        return true;
    }

    private static bool IsQuiet(StepLease visible, DateTimeOffset now, TimeSpan lease) =>
        lease >= TimeSpan.FromMinutes(1) && visible.LastContact is { } last &&
        now >= last && now - last < TimeSpan.FromSeconds(15);

    private static IEnumerable<(Guid? Attempt, string Status, decimal? Cost, string? Outcome)> TerminalFacts(Card card) =>
        card.Steps.Where(run => run.Status != StepStatus.Running)
            .Select(run => (run.AttemptId, run.Status, run.KnownCostUsd, run.Outcome));
}
