using System.Text.Json;
using System.Text.Json.Serialization;

using Kugg.Boards;

namespace Kugg.Engine;

public sealed class BoardState
{
    [JsonRequired]
    public List<Card> Jobs { get; set; } = [];

    // Server-only metadata. It must never come from the runner's copy of a card.
    [JsonInclude]
    internal Dictionary<string, ReportReceipt>? ReportReceipts { get; set; }
}

internal sealed record ReportReceipt(string Digest, DateTimeOffset Until, PendingRoute? Pending);
internal sealed record PendingRoute(IReadOnlyList<MemberResult>? Results, string? Error);

/// <summary>
/// <c>board.json</c> in the board's card store — the durable state the dashboard polls. Only the orchestrator writes it.
/// Two orchestrators can run in the same repo (two terminals, two jobs), so every change is a
/// read-modify-write under an exclusive lock file, and the write is atomic (temp file + rename) so the
/// dashboard never reads half a file.
/// </summary>
public sealed class BoardStore(string stateDirectory)
{
    // Set on the worker's own BoardStore instance. A late progress callback must not change
    // a stopped card or the next worker's card when the navigator and worker share a store.
    internal string? WorkerLeaseId { get; set; }
    private string BoardPath => Path.Combine(stateDirectory, "board.json");
    private string LockPath => Path.Combine(stateDirectory, "board.lock");

    public BoardState Read()
    {
        // A replace in progress shows board.json as gone for a moment while its .tmp is still there:
        // wait for it instead of answering with an empty board, which a reader would take as "no cards".
        for (var wait = 0; wait < 40 && !File.Exists(BoardPath) && File.Exists(BoardPath + ".tmp"); wait++)
            Thread.Sleep(25);
        if (!File.Exists(BoardPath))
        {
            if (File.Exists(BoardPath + ".tmp"))
                throw new IOException($"Board replacement did not finish. Inspect '{BoardPath}.tmp' before retrying.");
            if (!File.Exists(BoardPath)) return new BoardState();
        }
        var text = AtomicFile.Retry(() => BoardDefinition.ReadText(BoardPath));
        var state = JsonSerializer.Deserialize<BoardState>(text, BoardJson.Options);
        return state is { Jobs: not null } ? state : throw new JsonException($"Missing card list in '{BoardPath}'.");
    }

    public Card? Find(string jobId) => Read().Jobs.FirstOrDefault(j => j.Id == jobId);

    /// <summary>Apply <paramref name="change"/> to the board under the lock and save it.</summary>
    public BoardState Update(Action<BoardState> change)
    {
        using var gate = AcquireLock();
        var state = Read();
        change(state);
        // Consume results in the same write as the route or removal of a transient
        // agent card. Keep only the digest for later retries.
        if (state.ReportReceipts is { } receipts)
            foreach (var (id, receipt) in receipts)
                if (receipt.Pending != null && !state.Jobs.Exists(card => card.Assignment?.Id == id))
                    receipts[id] = receipt with { Pending = null };
        AtomicFile.Write(BoardPath, JsonSerializer.Serialize(state, BoardJson.Options), BoardPath + ".tmp");
        return state;
    }

    /// <summary>Change one job and stamp it as updated. Throws if the job is not on the board.</summary>
    public Card UpdateJob(string jobId, Action<Card> change)
    {
        Card Job(BoardState state) => state.Jobs.FirstOrDefault(j => j.Id == jobId)
            ?? throw new InvalidOperationException($"Job '{jobId}' is not on the board.");
        return Job(Update(state =>
        {
            var job = Job(state);
            if (WorkerLeaseId != null && job.Assignment?.LeaseId != WorkerLeaseId) return;
            change(job);
            job.Updated = DateTimeOffset.Now;
        }));
    }

    internal FileStream AcquireLock()
    {
        Directory.CreateDirectory(stateDirectory);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                    bufferSize: 1, FileOptions.DeleteOnClose);
            }
            // Opening it while the previous holder's delete-on-close is pending is refused as
            // access denied on Windows, not as a sharing violation.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 200)
            {
                Thread.Sleep(50);
            }
        }
    }
}
