using Microsoft.EntityFrameworkCore;
using Kugg.Infrastructure.Storage;

namespace Kugg.Postgres;

internal sealed partial class PostgresBoard
{
    // Membership and delivery need a consistent set of rows. A single-card operation
    // shares the board lock with other cards but excludes another writer on the same ID.
    // These are transaction locks; disposal, exceptions and lost connections release them.
    private FormattableString LockQuery(string? id, bool immediate)
    {
        var key = $"{workspace}/{board}";
        var member = $"{key}/{id}";
        return (id, immediate) switch
        {
            (null, true) => $"SELECT pg_try_advisory_xact_lock(hashtextextended({key}, 0)) AS \"Value\"",
            (null, false) => $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0)) IS NOT NULL AS \"Value\"",
            (_, true) => $"""
                SELECT CASE WHEN pg_try_advisory_xact_lock_shared(hashtextextended({key}, 0))
                  THEN pg_try_advisory_xact_lock(hashtextextended({member}, 0)) ELSE false END AS "Value"
                """,
            _ => $"""
                SELECT CASE WHEN pg_advisory_xact_lock_shared(hashtextextended({key}, 0)) IS NOT NULL
                  THEN pg_advisory_xact_lock(hashtextextended({member}, 0)) IS NOT NULL ELSE false END AS "Value"
                """
        };
    }

    private CardDatabase? Begin(string? id = null, bool immediate = false)
    {
        var db = storage.Connect();
        try
        {
            db.Database.BeginTransaction();
            if (db.Database.SqlQuery<bool>(LockQuery(id, immediate)).Single()) return db;
            db.Dispose();
            return null;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private async ValueTask<CardDatabase> BeginAsync(string? id, CancellationToken token)
    {
        var db = storage.Connect();
        try
        {
            await db.Database.BeginTransactionAsync(token);
            await db.Database.SqlQuery<bool>(LockQuery(id, false)).SingleAsync(token);
            return db;
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    private FormattableString Notify() => $"""
        INSERT INTO kugg.changes(workspace, board, revision)
        VALUES ({workspace}, {board}, {Guid.NewGuid()})
        ON CONFLICT (workspace, board) DO UPDATE SET revision = EXCLUDED.revision
        """;

    private void Commit(CardDatabase db)
    {
        db.SaveChanges();
        db.Database.ExecuteSql(Notify());
        db.Database.CommitTransaction();
        BoardStore.Changed();
    }

    private async Task CommitAsync(CardDatabase db, CancellationToken token, bool visible = true)
    {
        await db.SaveChangesAsync(token);
        if (visible) await db.Database.ExecuteSqlAsync(Notify(), token);
        await db.Database.CommitTransactionAsync(token);
        if (visible) BoardStore.Changed();
    }
}
