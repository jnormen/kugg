using System.Security.Cryptography;
using System.Text;
using Kugg.Infrastructure.Home;

namespace Kugg.Postgres;

// The board lock serializes archiving and recovery. A ready receipt means that
// the files have moved and only the idempotent database rename may be repeated.
internal sealed class PostgresArchive(string home, string workspace, string board)
{
    private readonly string _receipt = Path.Combine(home, ".archive-" +
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{workspace}/{board}"))));
    private string Moving => _receipt + ".moving";
    // Test the old path first so a rename between the checks remains visible.
    internal bool Exists => File.Exists(Moving) || File.Exists(_receipt);

    internal Guid? Pending()
    {
        if (File.Exists(Moving))
            throw new InvalidDataException($"Interrupted file move for {workspace}/{board}. Check its archive before restoring the board.");
        if (!File.Exists(_receipt)) return null;
        string text;
        try { text = File.ReadAllText(_receipt); }
        catch (FileNotFoundException) { return null; } // Another caller just completed recovery.
        return Guid.TryParse(text, out var id) ? id
            : throw new InvalidDataException($"Invalid archive receipt for {workspace}/{board}.");
    }

    internal void Move(Guid id, Action move)
    {
        if (Pending() != null) throw new InvalidOperationException("Reopen the board to finish archiving it first.");
        AtomicFile.Write(Moving, id.ToString(), overwrite: false);
        try { move(); }
        catch
        {
            File.Delete(Moving);
            throw;
        }
        AtomicFile.Retry(() => { File.Move(Moving, _receipt); return true; }, durable: true);
    }

    internal void Complete() => File.Delete(_receipt);
}
