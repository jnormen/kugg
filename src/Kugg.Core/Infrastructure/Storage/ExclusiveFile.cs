namespace Kugg.Infrastructure.Storage;

internal static class ExclusiveFile
{
    // Keep the file in place. Unlinking it can give two processes locks on different files.
    internal static async Task<FileStream> OpenAsync(string path, TimeSpan timeout, CancellationToken token)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            // Sharing violation on Windows, EAGAIN on Linux or macOS.
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 11 or 35)
            {
                if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= timeout)
                    throw new IOException($"Timed out waiting for the lock at '{path}'.", error);
                await Task.Delay(50, token);
            }
        }
    }
}
