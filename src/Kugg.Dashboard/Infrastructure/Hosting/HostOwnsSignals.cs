using Microsoft.Extensions.Hosting;

namespace Kugg.Dashboard.Infrastructure.Hosting;

/// <summary>A lifetime that leaves SIGTERM and Ctrl+C to the process: the dashboard stops when its
/// caller cancels it or a stop request comes, as it did before it ran on Kestrel.</summary>
internal sealed class HostOwnsSignals : IHostLifetime
{
    public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
