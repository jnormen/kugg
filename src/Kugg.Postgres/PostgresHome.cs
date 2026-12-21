using Kugg.Infrastructure.Home;

namespace Kugg.Postgres;

internal static class PostgresHome
{
    // The database durably reserves its own identity before the home records a claim.
    // Two homes can claim the same uninitialized database but only one can bind it.
    internal static Guid Claim(string marker, Guid reservation)
    {
        if (!File.Exists(marker))
        {
            var id = Guid.NewGuid();
            AtomicFile.Write(marker, $"pending:{reservation}:{id}", overwrite: false);
            return id;
        }
        if (File.ReadAllText(marker).Split(':') is ["pending", var key, var value]
            && Guid.TryParse(key, out var saved) && saved == reservation && Guid.TryParse(value, out var existing))
            return existing;
        throw Mismatch();
    }

    // Only a committed database can finalize its own claim, including a legacy pending marker.
    internal static void Confirm(string marker, Guid installed)
    {
        var text = File.Exists(marker) ? File.ReadAllText(marker) : null;
        if (Guid.TryParse(text, out var id) && id == installed) return;
        var pending = text?.Split(':') switch
        {
            ["pending", var home] => home,
            ["pending", var key, var home] when Guid.TryParse(key, out _) => home,
            _ => null
        };
        if (!Guid.TryParse(pending, out var expected) || expected != installed) throw Mismatch();
        AtomicFile.Write(marker, installed.ToString());
    }

    internal static InvalidOperationException Mismatch() =>
        new("The selected database does not match this factory home. Restore the matching pair.");
}
