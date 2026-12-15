namespace Kugg.Boards;

/// <summary>Publish complete files in one move. State transitions and receipts are durable.
/// Only replaceable live observations can use the operating system's write cache.</summary>
internal static class AtomicFile
{
    public static void Write(string path, string text, bool overwrite = true) =>
        Write(path, stream =>
        {
            using var writer = new StreamWriter(stream, leaveOpen: true);
            writer.Write(text);
        }, overwrite);

    public static void Write(string path, Action<Stream> write, bool overwrite = true, string? temp = null, bool durable = true)
    {
        temp ??= Path.Combine(Path.GetDirectoryName(path) ?? ".", $".{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                write(stream);
                if (durable) stream.Flush(flushToDisk: true);
            }
            if (overwrite) Retry(() => { File.Move(temp, path, overwrite: true); return 0; });
            else File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }

    /// <summary>Retry a racing Windows handle close, without sleeping under a writer lock.
    /// Persistent failures must reach the caller's cancellable retry or recovery path.</summary>
    internal static T Retry<T>(Func<T> action)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return action(); }
            catch (Exception e) when (OperatingSystem.IsWindows() && attempt < 3 &&
                e is IOException or UnauthorizedAccessException && (e.HResult & 0xffff) is 5 or 32 or 33)
            {
                Thread.Yield();
            }
        }
    }
}
