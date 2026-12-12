namespace Kugg.Engine;

/// <summary>Watches the local repository registry file so an idle runner poll wakes immediately when a
/// new checkout is registered on disk.</summary>
internal sealed class RegistryWatcher(CancellationTokenSource cts, FileSystemWatcher? watcher) : IDisposable
{
    private int _tripped;

    public CancellationToken Token => cts.Token;

    public bool Changed => Volatile.Read(ref _tripped) != 0;

    public static RegistryWatcher Start(string? registryPath, int waitSeconds, CancellationToken outer)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        if (!CanWatch(registryPath, waitSeconds, out var directory, out var file))
            return new(cts, null);
        return TryCreateWatcher(cts, directory, file);
    }

    private static bool CanWatch(string? registryPath, int waitSeconds, out string directory, out string file)
    {
        directory = "";
        file = "";
        if (waitSeconds <= 0 || string.IsNullOrEmpty(registryPath)) return false;
        var dir = Path.GetDirectoryName(registryPath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
        directory = dir;
        file = Path.GetFileName(registryPath);
        return true;
    }

    private static RegistryWatcher TryCreateWatcher(CancellationTokenSource cts, string directory, string file)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(directory, file)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime,
                EnableRaisingEvents = true,
            };
            var handle = new RegistryWatcher(cts, watcher);
            watcher.Changed += (_, _) => handle.Wake();
            watcher.Created += (_, _) => handle.Wake();
            watcher.Renamed += (_, _) => handle.Wake();
            return handle;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            watcher?.Dispose();
            return new(cts, null);
        }
    }

    private void Wake()
    {
        if (Interlocked.Exchange(ref _tripped, 1) != 0) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException)
        {
            // The poll already completed and disposed the linked token source before this callback ran.
        }
    }

    public void Dispose()
    {
        watcher?.Dispose();
        cts.Dispose();
    }
}
