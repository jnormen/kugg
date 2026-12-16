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
            if (overwrite) Retry(() => { File.Move(temp, path, overwrite: true); return 0; }, durable);
            else File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }

    /// <summary>Give a Windows reader time to release the destination of a durable
    /// replacement. Retry only the move, never the callback that produced the file.
    /// Reads and replaceable observations keep their short retry path.</summary>
    internal static T Retry<T>(Func<T> action, bool durable = false) =>
        OperatingSystem.IsWindows() ? RetryWindows(action, durable) : action();

    internal static T RetryWindows<T>(Func<T> action, bool durable)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return action(); }
            catch (Exception e) when (attempt < (durable ? 40 : 3) &&
                e is IOException or UnauthorizedAccessException && (e.HResult & 0xffff) is 5 or 32 or 33)
            {
                if (durable) Thread.Sleep(50);
                else Thread.Yield();
            }
        }
    }
}
