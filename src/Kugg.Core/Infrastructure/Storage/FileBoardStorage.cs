using System.Diagnostics;
using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;

namespace Kugg.Infrastructure.Storage;

/// <summary>
/// <c>board.json</c> in the board's card store — the durable state the dashboard polls. Only the orchestrator writes it.
/// Two orchestrators can run in the same repo (two terminals, two jobs), so every change is a
/// read-modify-write under an exclusive lock file, and the write is atomic (temp file + rename) so the
/// dashboard never reads half a file.
/// </summary>
internal sealed partial class FileBoardStorage(string stateDirectory) : IBoardStorage
{
    // Set on the worker's own BoardStore instance. A late progress callback must not change
    // a stopped card or the next worker's card when the navigator and worker share a store.
    public string? WorkerLeaseId { get; set; }
    private string BoardPath => Path.Combine(stateDirectory, "board.json");
    private string LockPath => Path.Combine(stateDirectory, "board.lock");

    public BoardState Read()
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return ReadOnce(); }
            catch (Exception error) when (CanRetryRead(error, attempt)) { Thread.Sleep(25); }
        }
    }

    // On Windows a deleted overlay can still be listed but deny access until its last reader closes.
    private bool CanRetryRead(Exception error, int attempt) =>
        attempt < 40 && (error is IOException || (OperatingSystem.IsWindows() && error is UnauthorizedAccessException))
        && (File.Exists(BoardPath + ".tmp") || File.Exists(BoardPath));

    private BoardState ReadOnce()
    {
        // A writer folds contacts into board.json before removing them. Read in the
        // opposite order to avoid pairing an old board with an already removed contact.
        var contacts = ReadContacts();
        var progress = ReadProgress();
        var state = ReadBoard();
        if (state.Generation != Guid.Empty && progress?.Generation == state.Generation)
            for (var i = 0; i < state.Jobs.Count; i++)
                state.Jobs[i] = progress.Current(state.Jobs[i]);
        ApplyContacts(state, contacts);
        return state;
    }

    public async ValueTask<BoardState> ReadAsync(CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return ReadOnce(); }
            catch (Exception error) when (CanRetryRead(error, attempt))
            {
                await Task.Delay(25, token);
            }
        }
    }

    private FileStream? OpenBoard()
    {
        // Never answer with an empty board during replacement, or overwrite
        // the only remaining copy after an interrupted move.
        if (!File.Exists(BoardPath))
        {
            if (File.Exists(BoardPath + ".tmp"))
                throw new IOException($"Board replacement did not finish. Inspect '{BoardPath}.tmp' before retrying.");
            if (!File.Exists(BoardPath)) return null;
        }
        return AtomicFile.Retry(() =>
            new FileStream(BoardPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
    }

    private BoardState ReadBoard()
    {
        using var stream = OpenBoard();
        if (stream == null) return new BoardState();
        var state = JsonSerializer.Deserialize<BoardState>(stream, BoardJson.Options);
        return state is { Jobs: not null } ? state : throw new JsonException($"Missing card list in '{BoardPath}'.");
    }

    public Card? Find(string jobId) => Read().Jobs.FirstOrDefault(j => j.Id == jobId);

    /// <summary>Apply <paramref name="change"/> to the board under the lock and save it.</summary>
    public BoardState Update(Action<BoardState> change)
    {
        using var gate = AcquireLock();
        return UpdateLocked(change);
    }

    public async ValueTask<BoardState> UpdateAsync(Action<BoardState> change, CancellationToken token)
    {
        using var gate = await AcquireLockAsync(token);
        var state = ReadOnce();
        change(state);
        await SaveAsync(state);
        return state;
    }

    // Delivery holds the queue lock. Never sleep on a contended file while other leases need it.
    public void UpdateNow(Action<BoardState> change)
    {
        using var gate = TryLock(0) ?? throw new BoardStore.BusyException();
        UpdateLocked(change);
    }

    private BoardState UpdateLocked(Action<BoardState> change)
    {
        // A writer already owns board.lock. No competing writer can finish a
        // replacement until we leave, so report an interrupted move immediately.
        var state = ReadOnce();
        change(state);
        Save(state);
        return state;
    }

    private static void Prepare(BoardState state)
    {
        state.ConsumeDeliveredResults();
        state.Generation = Guid.NewGuid();
    }

    private void Save(BoardState state)
    {
        Prepare(state);
        AtomicFile.Write(BoardPath, stream => JsonSerializer.Serialize(stream, state, BoardJson.Options), temp: BoardPath + ".tmp");
        Published();
    }

    private async ValueTask SaveAsync(BoardState state)
    {
        Prepare(state);
        await AtomicFile.ReplaceAsync(BoardPath, BoardPath + ".tmp", stream => JsonSerializer.Serialize(stream, state, BoardJson.Options));
        Published();
    }

    private void Published()
    {
        BoardStore.Changed();
        // The entire contact history is now folded into board.json. A crash or failed cleanup
        // here is harmless: an old contact must match the original grant, including timestamps.
        RemoveFolded(ProgressPath);
        RemoveFolded(ContactsPath);
    }

    private static void RemoveFolded(string path)
    {
        if (!File.Exists(path)) return;
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private string ContactsPath => Path.Combine(stateDirectory, "board.contacts");
    private sealed record Contact(StepLease Basis, DateTimeOffset LastContact, DateTimeOffset Expires);

    // Keep silent heartbeats separate from board changes, under the same board lock. Only
    // the two timestamps may be overlaid. A newer write, reassignment or revocation always wins.
    private Dictionary<string, Contact>? ReadContacts() => ReadOverlay<Dictionary<string, Contact>>(ContactsPath);

    private static T? ReadOverlay<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        FileStream stream;
        try { stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (FileNotFoundException) { return null; } // A writer just folded the contacts.
        try
        {
            using (stream) return JsonSerializer.Deserialize<T>(stream, BoardJson.Options);
        }
        catch (JsonException)
        {
            // A power loss can tear a buffered observation. Fall back to the
            // durable grant and attempts. Never apply this rule to board.json.
            return null;
        }
    }

    private static void ApplyContacts(BoardState state, Dictionary<string, Contact>? contacts)
    {
        if (contacts == null) return;
        foreach (var job in state.Jobs) ApplyContact(job, contacts);
    }

    private static void ApplyContact(Card job, Dictionary<string, Contact> contacts)
    {
        if (job.Assignment is { LeaseId: not null } grant && contacts.TryGetValue(job.Id, out var saved) && saved?.Basis == grant)
            job.Assignment = grant with { LastContact = saved.LastContact, Expires = saved.Expires };
    }

    // Always read the current file under board.lock. Parse the entire JSON for integrity, but
    // materialize only the requested card, including every field the grant validator may need.
    private (Card Job, Guid Generation) ReadPulseCard(string id)
    {
        using var stream = OpenBoard();
        if (stream == null) throw new InvalidOperationException($"Job '{id}' is not on the board.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("jobs"u8, out var jobs) || jobs.ValueKind != JsonValueKind.Array)
            throw new JsonException($"Missing card list in '{BoardPath}'.");
        foreach (var item in jobs.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id"u8, out var key) || key.ValueKind != JsonValueKind.String)
                throw new JsonException($"Invalid card in '{BoardPath}'.");
            if (key.ValueEquals(id))
                return (item.Deserialize<Card>(BoardJson.Options) ?? throw new JsonException($"Invalid card in '{BoardPath}'."),
                    root.TryGetProperty("generation"u8, out var version) ? version.GetGuid() : Guid.Empty);
        }
        throw new InvalidOperationException($"Job '{id}' is not on the board.");
    }

    /// <summary>Change one job and stamp it as updated. Throws if the job is not on the board.</summary>
    public Card UpdateJob(string jobId, Action<Card> change)
    {
        using var gate = AcquireLock();
        return UpdateJobLocked(jobId, change);
    }

    public Card? TryUpdateJob(string jobId, Action<Card> change, int attempt)
    {
        using var gate = TryLock(attempt);
        return gate == null ? null : UpdateJobLocked(jobId, change);
    }

    public async ValueTask<Card> UpdateJobAsync(string jobId, Action<Card> change, CancellationToken token)
    {
        using var gate = await AcquireLockAsync(token);
        var state = ReadOnce();
        var job = ApplyChange(state, jobId, change, out var changed);
        if (changed) await SaveAsync(state);
        return job;
    }

    private async ValueTask<BoardLock> AcquireLockAsync(CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (TryLock(attempt) is { } gate) return gate;
            await Task.Delay(50, token);
        }
    }

    private Card UpdateJobLocked(string jobId, Action<Card> change)
    {
        var state = ReadOnce();
        var job = ApplyChange(state, jobId, change, out var changed);
        if (changed) Save(state);
        return job;
    }

    private Card ApplyChange(BoardState state, string jobId, Action<Card> change, out bool changed)
    {
        var job = state.Jobs.Find(j => j.Id == jobId)
            ?? throw new InvalidOperationException($"Job '{jobId}' is not on the board.");
        changed = WorkerLeaseId == null || job.Assignment?.LeaseId == WorkerLeaseId;
        if (!changed) return job;
        change(job);
        job.Updated = DateTimeOffset.Now;
        return job;
    }

    // Synchronous callers wake as soon as the local writer exits. A bounded recheck
    // covers other processes that share the same lock file. Queue operations use TryLock.
    private static readonly object[] Signals = [.. Enumerable.Range(0, 64).Select(_ => new object())];
    private object Signal => Signals[StringComparer.OrdinalIgnoreCase.GetHashCode(stateDirectory) & (Signals.Length - 1)];

    private sealed class BoardLock(FileStream file, object signal) : IDisposable
    {
        public void Dispose()
        {
            file.Dispose();
            lock (signal) Monitor.PulseAll(signal);
        }
    }

    public IDisposable AcquireLock()
    {
        var signal = Signal;
        var started = Stopwatch.GetTimestamp();
        Directory.CreateDirectory(stateDirectory);
        lock (signal)
            while (true)
            {
                // Other boards can share this signal. A wake-up is a hint, not
                // 50 ms spent waiting. On timeout make one last throwing attempt.
                var remaining = TimeSpan.FromSeconds(10) - Stopwatch.GetElapsedTime(started);
                if (OpenLock(retry: remaining > TimeSpan.Zero) is { } gate) return gate;
                Monitor.Wait(signal, Math.Min(50, (int)Math.Ceiling(remaining.TotalMilliseconds)));
            }
    }

    private BoardLock? TryLock(int attempt)
    {
        if (attempt == 0) Directory.CreateDirectory(stateDirectory);
        return OpenLock(retry: attempt < 200);
    }

    private BoardLock? OpenLock(bool retry)
    {
        try
        {
            var file = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                bufferSize: 1, FileOptions.DeleteOnClose);
            return new BoardLock(file, Signal);
        }
        // Windows reports access denied while the previous holder's delete-on-close is pending.
        catch (Exception e) when (retry && e is IOException or UnauthorizedAccessException) { return null; }
    }
}
