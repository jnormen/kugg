using Microsoft.EntityFrameworkCore;

namespace Kugg.Engine;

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
        Directory.CreateDirectory(Kugg.Boards.KuggHome.Directory);
        using var tx = Database.BeginTransaction();
        Database.ExecuteSqlRaw("SELECT pg_advisory_xact_lock(1535421410, 0)");
        Database.ExecuteSqlRaw("""
            CREATE SCHEMA IF NOT EXISTS kugg;
            CREATE TABLE IF NOT EXISTS kugg.installation (
                singleton boolean PRIMARY KEY CHECK (singleton),
                version integer NOT NULL, home uuid NOT NULL
            )
            """);
        var binding = ReadBinding();
        var marker = BoardStorage.Marker;
        if (File.Exists(marker))
        {
            CheckHome(binding);
        }
        else
        {
            if (binding != null || Directory.Exists(Kugg.Boards.HomeLayout.Cards) &&
                Directory.EnumerateFileSystemEntries(Kugg.Boards.HomeLayout.Cards).Any())
                throw new InvalidOperationException("Use an empty database and a new factory home. Existing cards require a verified migration.");
            CreateTables();
            var id = Guid.NewGuid();
            Database.ExecuteSql($"INSERT INTO kugg.installation VALUES (true, 1, {id})");
            Kugg.Boards.AtomicFile.Write(marker, id.ToString(), overwrite: false);
        }
        tx.Commit();
    }

    internal void VerifyInstallation() => CheckHome(ReadBinding());

    private Binding? ReadBinding()
    {
        var binding = Database.SqlQueryRaw<Binding>("SELECT version AS \"Version\", home AS \"Home\" FROM kugg.installation").SingleOrDefault();
        if (binding is { Version: not 1 })
            throw new InvalidOperationException("Unsupported Kugg database schema. Check the server version.");
        return binding;
    }

    private static void CheckHome(Binding? binding)
    {
        if (binding == null || !Guid.TryParse(File.ReadAllText(BoardStorage.Marker), out var id) || binding.Home != id)
            throw new InvalidOperationException("The selected database does not match this factory home. Restore the matching pair.");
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
