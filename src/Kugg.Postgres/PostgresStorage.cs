using Microsoft.EntityFrameworkCore;
using Npgsql;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Kugg.Domain.Cards;
using Kugg.Infrastructure.Storage;

namespace Kugg.Postgres;

internal sealed class PostgresStorage : ISharedStorage, IDisposable
{
    private readonly NpgsqlDataSource _pool;
    private readonly PooledDbContextFactory<CardDatabase> _contexts;
    // The database releases its advisory lock at commit. Keep a second opener
    // from racing the removal of the local receipt immediately afterwards.
    internal Lock ArchiveGate { get; } = new();

    private PostgresStorage(string connection)
    {
        _pool = NpgsqlDataSource.Create(connection);
        _contexts = new(new DbContextOptionsBuilder<CardDatabase>().UseNpgsql(_pool).Options);
    }

    internal static PostgresStorage UsePostgres(string connectionString)
    {
        if (BoardStorage.Shared != null) throw new InvalidOperationException("A board database is already active.");
        var storage = new PostgresStorage(connectionString);
        try
        {
            using var db = storage.Connect();
            db.Initialize();
            BoardStorage.Shared = storage;
            return storage;
        }
        catch
        {
            storage.Dispose();
            throw;
        }
    }

    // A pre-upgrade inspection must never initialize a new database or bind a new home.
    internal static IEnumerable<(string Workspace, string Board, Card Job)> InspectCards(string connection)
    {
        using var storage = new PostgresStorage(connection);
        using var db = storage.Connect();
        db.VerifyInstallation();
        foreach (var key in db.Entries.Where(e => !e.Receipt).Select(e => new { e.Workspace, e.Board }).Distinct().ToList())
            foreach (var job in new PostgresBoard(storage, key.Workspace, key.Board).Read().Jobs)
                yield return (key.Workspace, key.Board, job);
    }

    internal CardDatabase Connect() => _contexts.CreateDbContext();
    public IBoardStorage Open(string workspace, string board)
    {
        var store = new PostgresBoard(this, workspace, board);
        try { store.ResumeArchive(); }
        catch (NpgsqlException error)
        {
            throw new InvalidDataException($"Cannot finish the archive for {workspace}/{board}. Check PostgreSQL and reopen the board.", error);
        }
        return store;
    }

    // One pending invalidation per board. A second commit changes the token, so the
    // acknowledgement of a prior send cannot swallow the newer state.
    public async Task<Guid[]> PendingChangesAsync(CancellationToken token)
    {
        await using var db = Connect();
        return await db.Database.SqlQueryRaw<Guid>("SELECT revision FROM kugg.changes").ToArrayAsync(token);
    }

    public async Task AcknowledgeAsync(Guid[] changes, CancellationToken token)
    {
        await using var db = Connect();
        await db.Database.ExecuteSqlAsync($"DELETE FROM kugg.changes WHERE revision = ANY ({changes})", token);
    }

    internal bool Ready()
    {
        using var db = Connect();
        return db.Database.CanConnect();
    }

    public void Dispose()
    {
        if (ReferenceEquals(BoardStorage.Shared, this)) BoardStorage.Shared = null;
        _pool.Dispose();
    }
}
