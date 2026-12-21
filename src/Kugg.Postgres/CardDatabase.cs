using Microsoft.EntityFrameworkCore;
using Kugg.Domain.Cards;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Postgres;

// Each card and each receipt is independently addressable. The serialized payload uses
// the same version-tolerant contract as the file store, including user-defined fields.
internal sealed class StoredEntry
{
    public required string Workspace { get; init; }
    public required string Board { get; init; }
    public required bool Receipt { get; init; }
    public required string Id { get; init; }
    public int Position { get; set; }
    public string Body { get; set; } = "";
    public DateTimeOffset? LastBroadcast { get; set; }
}

internal sealed class CardDatabase(DbContextOptions<CardDatabase> options) : DbContext(options)
{
    internal DbSet<StoredEntry> Entries => Set<StoredEntry>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        var entry = builder.Entity<StoredEntry>();
        entry.ToTable("entries", "kugg");
        entry.HasKey(x => new { x.Workspace, x.Board, x.Receipt, x.Id });
    }

    internal void Initialize()
    {
        Directory.CreateDirectory(Kugg.Infrastructure.Home.KuggHome.Directory);
        using var tx = Database.BeginTransaction();
        LockInstallation();
        Database.ExecuteSqlRaw("""
            CREATE SCHEMA IF NOT EXISTS kugg;
            CREATE TABLE IF NOT EXISTS kugg.installation (
                singleton boolean PRIMARY KEY CHECK (singleton),
                version integer NOT NULL, home uuid NOT NULL
            )
            """);
        var binding = ReadBinding();
        if (binding is { Version: 1 })
        {
            PostgresHome.Confirm(BoardStorage.Marker, binding.Home);
            tx.Commit();
            return;
        }
        if (binding == null)
        {
            if (File.Exists(BoardStorage.Marker)) throw PostgresHome.Mismatch();
            CheckEmptyHome();
            Database.ExecuteSql($"INSERT INTO kugg.installation VALUES (true, 0, {Guid.NewGuid()})");
        }
        tx.Commit();
        Activate();
    }

    // Version zero contains only a reservation. Re-read under the lock in case another
    // opener finished activation while the reservation committed.
    private void Activate()
    {
        using var tx = Database.BeginTransaction();
        LockInstallation();
        var binding = ReadBinding() ?? throw PostgresHome.Mismatch();
        var installed = binding.Home;
        if (binding.Version == 0)
        {
            CheckEmptyHome();
            installed = PostgresHome.Claim(BoardStorage.Marker, binding.Home);
            CreateTables();
            Database.ExecuteSql($"UPDATE kugg.installation SET version = 1, home = {installed} WHERE singleton");
        }
        tx.Commit();
        PostgresHome.Confirm(BoardStorage.Marker, installed);
    }

    private void LockInstallation() => Database.ExecuteSqlRaw("SELECT pg_advisory_xact_lock(1535421410, 0)");

    private static void CheckEmptyHome()
    {
        var cards = Kugg.Infrastructure.Home.HomeLayout.Cards;
        if (Directory.Exists(cards) && Directory.EnumerateFileSystemEntries(cards).Any())
            throw new InvalidOperationException("Use an empty database and a new factory home. Existing cards require a verified migration.");
    }

    internal void VerifyInstallation()
    {
        if (ReadBinding() is not { Version: 1 } binding ||
            !Guid.TryParse(File.ReadAllText(BoardStorage.Marker), out var id) || binding.Home != id)
            throw PostgresHome.Mismatch();
    }

    private Binding? ReadBinding()
    {
        var binding = Database.SqlQueryRaw<Binding>("SELECT version AS \"Version\", home AS \"Home\" FROM kugg.installation").SingleOrDefault();
        if (binding is { Version: not (0 or 1) })
            throw new InvalidOperationException("Unsupported Kugg database schema. Check the server version.");
        return binding;
    }

    private sealed record Binding(int Version, Guid Home);

    private void CreateTables() => Database.ExecuteSqlRaw("""
        CREATE TABLE kugg.entries (
            "Workspace" text NOT NULL, "Board" text NOT NULL,
            "Receipt" boolean NOT NULL, "Id" text NOT NULL,
            "Position" integer NOT NULL, "Body" text NOT NULL,
            "LastBroadcast" timestamptz,
            PRIMARY KEY ("Workspace", "Board", "Receipt", "Id")
        );
        CREATE TABLE kugg.changes (
            workspace text NOT NULL, board text NOT NULL, revision uuid NOT NULL,
            PRIMARY KEY (workspace, board)
        )
        """);
}
