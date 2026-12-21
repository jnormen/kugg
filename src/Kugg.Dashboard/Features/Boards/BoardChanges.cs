using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Kugg.Dashboard.Infrastructure.Hosting;

namespace Kugg.Dashboard.Features.Boards;

internal sealed class BoardHub : Hub
{
    internal const string Path = "/live/boards";
}

/// <summary>Local CLI processes and runners share the file store. A single watcher per store
/// notifies all connected dashboards, including when a different process was the writer.</summary>
internal sealed class BoardChanges(IHubContext<BoardHub> hub, ILogger<BoardChanges> logger, Func<long>? localVersion = null) : BackgroundService
{
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropWrite,
    });

    private long _revision;
    internal long Revision => Volatile.Read(ref _revision);
    // Invalidate immediately, before the debounced broadcast. A local board save
    // is visible even to a request that outruns the file watcher.
    private long _observed;
    internal long CacheVersion => Volatile.Read(ref _observed) + (localVersion?.Invoke() ?? BoardStore.Changes + WorkspaceRepos.Changes) + Revision;

    internal void Invalidate()
    {
        Interlocked.Increment(ref _observed);
        _changes.Writer.TryWrite(true);
    }

    // A CLI can exit without writing another file. Watch just the external processes which
    // appeared alive in the last snapshot so their cards acquire Resume while the tab stays open.
    private JobOwner[] _owners = [];

    internal void ObserveOwners(JobOwner[] owners) => Volatile.Write(ref _owners, owners);

    private async Task ObserveExitsAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(token))
        {
            var owners = Volatile.Read(ref _owners);
            if (Array.Exists(owners, owner => !owner.IsAlive()))
            {
                Interlocked.CompareExchange(ref _owners, [], owners);
                Invalidate();
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var exits = ObserveExitsAsync(lifetime.Token);
        var database = BoardStorage.Shared is { } storage ? ObserveDatabaseAsync(storage, TimeProvider.System, lifetime.Token) : Task.CompletedTask;
        try { await ObserveFilesAsync(stoppingToken); }
        finally
        {
            await lifetime.CancelAsync();
            try { await Task.WhenAll(exits, database); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        }
    }

    // A committed change remains pending across restart until the hub has sent a refresh.
    // The revision token also protects a newer commit made during the send.
    internal async Task ObserveDatabaseAsync(ISharedStorage storage, TimeProvider clock, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500), clock);
        while (await timer.WaitForNextTickAsync(token))
        {
            try
            {
                var changes = await storage.PendingChangesAsync(token);
                if (changes.Length == 0) continue;
                await hub.Clients.All.SendAsync("BoardsChanged", Interlocked.Increment(ref _revision), token);
                await storage.AcknowledgeAsync(changes, token);
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is not OutOfMemoryException)
            {
                // EF can wrap provider failures. Re-read pending revisions after any
                // failed poll, send or acknowledgement, including a transport timeout.
                logger.BoardChangesInterrupted(error.GetBaseException().GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(5), clock, token);
            }
        }
    }

    private async Task ObserveFilesAsync(CancellationToken stoppingToken)
    {
        using var cards = Watch(HomeLayout.Cards, true);
        using var workspaces = Watch(HomeLayout.Workspaces, true);
        using var registry = Watch(KuggHome.Directory, false);
        _changes.Writer.TryWrite(true);
        while (await _changes.Reader.WaitToReadAsync(stoppingToken))
        {
            // Coalesce a burst of writes before waking browsers. Files are read only by the snapshot endpoint.
            await Task.Delay(TimeSpan.FromMilliseconds(500), stoppingToken);
            _changes.Reader.TryRead(out _);
            await hub.Clients.All.SendAsync("BoardsChanged", Interlocked.Increment(ref _revision), stoppingToken);
        }
    }

    private FileSystemWatcher Watch(string directory, bool recursive)
    {
        var watcher = new FileSystemWatcher(Directory.CreateDirectory(directory).FullName)
        {
            IncludeSubdirectories = recursive,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName,
        };
        watcher.Changed += Changed;
        watcher.Created += Changed;
        watcher.Deleted += Changed;
        watcher.Renamed += (_, e) => { Changed(watcher, e); Notify(e.OldName); };
        watcher.Error += (_, _) => Invalidate();
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    private void Changed(object sender, FileSystemEventArgs e) => Notify(e.Name);

    private void Notify(string? name)
    {
        // Streaming log lines do not change the snapshot. Retain the debounced
        // notification without breaking coalescing for every line of output.
        if (Path.GetExtension(name) is ".log" or ".jsonl") _changes.Writer.TryWrite(true);
        else if (Path.GetExtension(name) is ".json" or ".yaml" or ".md" or ".display-order" or ".default" or "" ||
            Path.GetFileName(name) == "board.progress")
            Invalidate();
    }
}
