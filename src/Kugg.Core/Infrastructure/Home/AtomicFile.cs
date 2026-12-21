
namespace Kugg.Infrastructure.Home;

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
            Stage(stream, write, durable);
            if (overwrite) Retry(() => { File.Move(temp, path, overwrite: true); return 0; }, durable);
            else File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }

    // A board change has already run under the writer lock. Finish publishing it
    // even if the request ends. Only a refused rename can be repeated safely.
    internal static async ValueTask ReplaceAsync(string path, string temp, Action<Stream> write)
    {
        var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
        try
        {
            Stage(stream, write, durable: true);
            for (var attempt = 0; ; attempt++)
            {
                try { File.Move(temp, path, overwrite: true); return; }
                catch (Exception e) when (OperatingSystem.IsWindows() && Retryable(e, attempt, durable: true))
                {
                    await Task.Delay(50);
                }
            }
        }
        finally { File.Delete(temp); }
    }

    private static void Stage(FileStream stream, Action<Stream> write, bool durable)
    {
        using (stream)
        {
            write(stream);
            if (durable) stream.Flush(flushToDisk: true);
        }
    }

    private static bool Retryable(Exception e, int attempt, bool durable) =>
        attempt < (durable ? 40 : 3) && e is IOException or UnauthorizedAccessException && (e.HResult & 0xffff) is 5 or 32 or 33;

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
            catch (Exception e) when (Retryable(e, attempt, durable))
            {
                if (durable) Thread.Sleep(50);
                else Thread.Yield();
            }
        }
    }
}
