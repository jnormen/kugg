using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Storage;

namespace Kugg.Postgres;

internal sealed partial class PostgresBoard
{
    public Card UpdateJob(string jobId, Action<Card> change) =>
        EditCard(jobId, change, false) ?? throw new BoardStore.BusyException();

    public Card? TryUpdateJob(string jobId, Action<Card> change, int attempt) =>
        EditCard(jobId, change, attempt < 200);

    private Card? EditCard(string id, Action<Card> change, bool immediate)
    {
        using var db = Begin(id, immediate);
        if (db == null) return null;
        var row = Required(CardRow(db, id).SingleOrDefault(), id);
        var card = DecodeCard(row);
        if (!Owns(card)) return card;
        if (Apply(row, card, change) is { } consumed)
            Consume(Receipt(db, consumed).SingleOrDefault());
        Commit(db);
        return card;
    }

    public async ValueTask<Card> UpdateJobAsync(string jobId, Action<Card> change, CancellationToken token)
    {
        await using var db = await BeginAsync(jobId, token);
        var row = Required(await CardRow(db, jobId).SingleOrDefaultAsync(token), jobId);
        var card = DecodeCard(row);
        if (!Owns(card)) return card;
        if (Apply(row, card, change) is { } consumed)
            Consume(await Receipt(db, consumed).SingleOrDefaultAsync(token));
        await CommitAsync(db, token);
        return card;
    }

    private bool Owns(Card card) => WorkerLeaseId == null || card.Assignment?.LeaseId == WorkerLeaseId;

    private static StoredEntry Required(StoredEntry? row, string id) =>
        row ?? throw new InvalidOperationException($"Job '{id}' is not on the board.");

    private static string? Apply(StoredEntry row, Card card, Action<Card> change)
    {
        var previous = card.Assignment?.Id;
        change(card);
        if (row.Id != card.Id) throw new InvalidOperationException("Cannot rename a stored card.");
        card.Updated = DateTimeOffset.Now;
        row.Body = JsonSerializer.Serialize(card, Json);
        return previous == card.Assignment?.Id ? null : previous;
    }

    private IQueryable<StoredEntry> Receipt(CardDatabase db, string id) =>
        Rows(db).Where(r => r.Receipt && r.Id == id);

    private static void Consume(StoredEntry? row)
    {
        if (row != null && Decode<ReportReceipt>(row) is { Pending: not null } receipt)
            row.Body = JsonSerializer.Serialize(receipt with { Pending = null }, Json);
    }

    public void SaveRunning(string id, StepRun snapshot)
    {
        using var db = Begin(id, immediate: true);
        if (db == null) return;
        var row = Required(CardRow(db, id).SingleOrDefault(), id);
        var card = DecodeCard(row);
        if (!Owns(card)) return;
        var previous = card.Steps.Find(run => run.AttemptId == snapshot.AttemptId);
        if (previous?.Status != StepStatus.Running || previous.LastEventAt > snapshot.LastEventAt) return;
        Apply(row, card, job => StepDelivery.RecordStep(job, snapshot));
        Commit(db);
    }

    public async ValueTask<bool> TryPulseAsync(string id, DateTimeOffset now, TimeSpan lease, Func<Card, StepLease> validate,
        Action<Card>? progress, int attempt, CancellationToken token)
    {
        await using var db = storage.Connect();
        await db.Database.BeginTransactionAsync(token);
        if (!await db.Database.SqlQuery<bool>(LockQuery(id, true)).SingleAsync(token)) return false;
        var row = Required(await CardRow(db, id).SingleOrDefaultAsync(token), id);
        var card = DecodeCard(row);
        var grant = validate(card);
        var visible = progress != null || lease < TimeSpan.FromMinutes(1) ||
            row.LastBroadcast is not { } last || now < last || now - last >= TimeSpan.FromSeconds(15);
        progress?.Invoke(card);
        card.Assignment = grant with { LastContact = now, Expires = now + lease };
        if (visible)
        {
            card.Updated = now;
            row.LastBroadcast = now.ToUniversalTime();
        }
        row.Body = JsonSerializer.Serialize(card, Json);
        await CommitAsync(db, token, visible);
        return true;
    }
}
