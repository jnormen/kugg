using System.Text.Json.Serialization;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;

namespace Kugg.Infrastructure.Storage;

public sealed class BoardState
{
    // A replacement always gets a new identity, even on file systems with coarse timestamps.
    [JsonInclude, JsonPropertyOrder(-1)]
    internal Guid Generation { get; set; }

    [JsonRequired]
    public List<Card> Jobs { get; set; } = [];

    // Server-only metadata. It must never come from the runner's copy of a card.
    [JsonInclude]
    internal Dictionary<string, ReportReceipt>? ReportReceipts { get; set; }

    internal void ConsumeDeliveredResults()
    {
        // Consume results in the same write as the route or removal of a transient
        // agent card. Keep only the digest for later retries.
        if (ReportReceipts is { } receipts)
            foreach (var (id, receipt) in receipts)
                if (receipt.Pending != null && !Jobs.Exists(card => card.Assignment?.Id == id))
                    receipts[id] = receipt with { Pending = null };
    }
}

internal sealed record ReportReceipt(string Digest, DateTimeOffset Until, PendingRoute? Pending);
internal sealed record PendingRoute(IReadOnlyList<MemberResult>? Results, string? Error);

/// <summary>Reads and updates a board using its configured storage.</summary>
public sealed class BoardStore
{
    private readonly IBoardStorage _storage;

    public BoardStore(string stateDirectory) : this(BoardStorage.Open(stateDirectory)) { }
    internal BoardStore(IBoardStorage storage) => _storage = storage;

    private static long _changes;
    internal static long Changes => Volatile.Read(ref _changes);
    internal static void Changed() => Interlocked.Increment(ref _changes);
    internal sealed class BusyException() : IOException("Another writer holds the board.");

    internal string? WorkerLeaseId
    {
        get => _storage.WorkerLeaseId;
        set => _storage.WorkerLeaseId = value;
    }

    public BoardState Read() => _storage.Read();
    internal ValueTask<BoardState> ReadAsync(CancellationToken token) => _storage.ReadAsync(token);
    public Card? Find(string jobId) => _storage.Find(jobId);

    /// <summary>Apply <paramref name="change"/> to the board under the lock and save it.</summary>
    public BoardState Update(Action<BoardState> change) => _storage.Update(change);
    internal ValueTask<BoardState> UpdateAsync(Action<BoardState> change, CancellationToken token) =>
        _storage.UpdateAsync(change, token);
    internal void UpdateDelivery(string cardId, Action<BoardState> change) => _storage.UpdateDelivery(cardId, change);
    internal void UpdateNow(Action<BoardState> change) => _storage.UpdateNow(change);

    /// <summary>Change one job and stamp it as updated. Throws if the job is not on the board.</summary>
    public Card UpdateJob(string jobId, Action<Card> change) => _storage.UpdateJob(jobId, change);
    internal ValueTask<Card> UpdateJobAsync(string jobId, Action<Card> change, CancellationToken token) =>
        _storage.UpdateJobAsync(jobId, change, token);
    internal Card? TryUpdateJob(string jobId, Action<Card> change, int attempt) =>
        _storage.TryUpdateJob(jobId, change, attempt);

    internal void SaveRunning(string id, StepRun snapshot) => _storage.SaveRunning(id, snapshot);
    internal ValueTask<bool> TryPulseAsync(string id, DateTimeOffset now, TimeSpan lease, Func<Card, StepLease> validate,
        Action<Card>? progress, int attempt, CancellationToken token) =>
        _storage.TryPulseAsync(id, now, lease, validate, progress, attempt, token);
    internal void Archive(Action move) => _storage.Archive(move);
    internal IDisposable AcquireLock() => _storage.AcquireLock();
}
