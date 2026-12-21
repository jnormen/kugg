using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Kugg.Postgres;

internal sealed partial class PostgresBoard(PostgresStorage storage, string workspace, string board) : IBoardStorage
{
    private static readonly JsonSerializerOptions Json = new(BoardJson.Options) { WriteIndented = false };
    private readonly PostgresArchive _archive = new(KuggHome.Directory, workspace, board);
    public string? WorkerLeaseId { get; set; }
    private IQueryable<StoredEntry> Rows(CardDatabase db)
    {
        // The archive callback reads the original state to validate the removal.
        // Other handles must not expose old rows or add new ones during recovery.
        if (!storage.ArchiveGate.IsHeldByCurrentThread && _archive.Exists)
            throw new InvalidDataException($"Reopen {workspace}/{board} to finish archiving before accessing its cards.");
        return db.Entries.Where(x => x.Workspace == workspace && x.Board == board);
    }

    private IQueryable<StoredEntry> CardRow(CardDatabase db, string id) =>
        Rows(db).Where(x => !x.Receipt && x.Id == id);

    private static T Decode<T>(StoredEntry row) => JsonSerializer.Deserialize<T>(row.Body, Json)
        ?? throw new JsonException("Missing stored value.");

    private static Card DecodeCard(StoredEntry row)
    {
        var card = Decode<Card>(row);
        if (row.Id != card.Id) throw new InvalidDataException("Stored card ID mismatch.");
        return card;
    }

    private static BoardState Snapshot(List<StoredEntry> rows)
    {
        var result = new BoardState();
        foreach (var row in rows.OrderBy(r => r.Position))
        {
            if (row.Receipt) (result.ReportReceipts ??= []).Add(row.Id, Decode<ReportReceipt>(row));
            else result.Jobs.Add(DecodeCard(row));
        }
        return result;
    }

    public BoardState Read()
    {
        using var db = storage.Connect();
        return Snapshot(Rows(db).AsNoTracking().ToList());
    }

    public async ValueTask<BoardState> ReadAsync(CancellationToken token)
    {
        await using var db = storage.Connect();
        return Snapshot(await Rows(db).AsNoTracking().ToListAsync(token));
    }

    public Card? Find(string jobId)
    {
        using var db = storage.Connect();
        var row = CardRow(db, jobId).AsNoTracking().SingleOrDefault();
        return row == null ? null : DecodeCard(row);
    }

    public BoardState Update(Action<BoardState> change) => EditBoard(change, false);
    public void UpdateNow(Action<BoardState> change) => EditBoard(change, true);
    public void UpdateDelivery(string cardId, Action<BoardState> change) => EditBoard(change, true, cardId);

    private BoardState EditBoard(Action<BoardState> change, bool immediate, string? delivery = null)
    {
        using var db = Begin(immediate: immediate) ?? throw new BoardStore.BusyException();
        var query = Rows(db);
        // Delivery mutates a single card and receipts, even on a board with years of history.
        if (delivery != null) query = query.Where(r => r.Receipt || r.Id == delivery);
        var state = Apply(db, query.ToList(), change, delivery);
        Commit(db);
        return state;
    }

    public async ValueTask<BoardState> UpdateAsync(Action<BoardState> change, CancellationToken token)
    {
        await using var db = await BeginAsync(null, token);
        var state = Apply(db, await Rows(db).ToListAsync(token), change, null);
        await CommitAsync(db, token);
        return state;
    }

    private BoardState Apply(CardDatabase db, List<StoredEntry> rows, Action<BoardState> change, string? delivery)
    {
        var current = rows.ToDictionary(r => (r.Receipt, r.Id));
        var state = Snapshot(rows);
        change(state);
        for (var i = 0; i < state.Jobs.Count; i++)
        {
            var card = state.Jobs[i];
            var row = Take(false, card.Id);
            if (delivery == null) row.Position = i;
            row.Body = JsonSerializer.Serialize(card, Json);
        }
        if (state.ReportReceipts != null)
        {
            if (delivery == null) state.ConsumeDeliveredResults();
            foreach (var (id, receipt) in state.ReportReceipts)
                Take(true, id).Body = JsonSerializer.Serialize(receipt, Json);
        }
        db.Entries.RemoveRange(current.Values);
        return state;

        StoredEntry Take(bool receipt, string id)
        {
            if (current.Remove((receipt, id), out var row)) return row;
            var created = new StoredEntry { Workspace = workspace, Board = board, Receipt = receipt, Id = id };
            db.Entries.Add(created);
            return created;
        }
    }

    public IDisposable AcquireLock() => Begin() ?? throw new BoardStore.BusyException();

    public void Archive(Action move)
    {
        lock (storage.ArchiveGate)
        {
            using var db = Begin() ?? throw new BoardStore.BusyException();
            var id = Guid.NewGuid();
            ArchiveRows(db, id);
            _archive.Move(id, move);
            Commit(db);
            _archive.Complete();
        }
    }

    internal void ResumeArchive()
    {
        if (!_archive.Exists) return;
        lock (storage.ArchiveGate)
        {
            if (_archive.Pending() is not { } id) return;
            using var db = Begin() ?? throw new BoardStore.BusyException();
            ArchiveRows(db, id);
            Commit(db);
            _archive.Complete();
        }
    }

    private void ArchiveRows(CardDatabase db, Guid id)
    {
        var archive = ".deleted-" + id.ToString("N");
        db.Database.ExecuteSql($"UPDATE kugg.entries SET \"Board\" = {archive} WHERE \"Workspace\" = {workspace} AND \"Board\" = {board}");
    }
}
