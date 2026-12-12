using System.Threading.Channels;
using Kugg.Boards;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;

namespace Kugg.Dashboard;

internal sealed class BoardHub : Hub
{
    internal const string Path = "/live/boards";
}

/// <summary>Local CLI processes and runners share the file store. A single watcher per store
/// notifies all connected dashboards, including when a different process was the writer.</summary>
internal sealed class BoardChanges(IHubContext<BoardHub> hub) : BackgroundService
{
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropWrite,
    });

    private long _revision;
    internal long Revision => Volatile.Read(ref _revision);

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
                _changes.Writer.TryWrite(true);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var exits = ObserveExitsAsync(lifetime.Token);
        try { await ObserveFilesAsync(stoppingToken); }
        finally
        {
            await lifetime.CancelAsync();
            try { await exits; }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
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
        watcher.Error += (_, _) => _changes.Writer.TryWrite(true);
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    private void Changed(object sender, FileSystemEventArgs e) => Notify(e.Name);

    private void Notify(string? name)
    {
        if (Path.GetExtension(name) is ".json" or ".yaml" or ".md" or ".display-order" or ".default" or ".log" or ".jsonl" or "")
            _changes.Writer.TryWrite(true);
    }
}
