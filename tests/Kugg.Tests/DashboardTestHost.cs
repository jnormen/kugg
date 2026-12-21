using System.Net;
using System.Net.Sockets;
using Kugg.Dashboard.Infrastructure.Hosting;

namespace Kugg.Tests;

internal static class DashboardTestHost
{
    // The local URL is used to configure MCP before Kestrel starts. A free port is only
    // a candidate until the server binds. Explicit restart addresses must stay fixed.
    public static async Task<(DashboardServer Server, Task Serving, int Port)> StartAsync(
        Func<int, DashboardServer> create, CancellationToken token, TimeSpan? idleExit = null, int? requiredPort = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            var port = requiredPort ?? Candidate();
            var server = create(port);
            try { return (server, await server.StartAsync(token, idleExit), port); }
            catch (DashboardListenException error) when (requiredPort == null && attempt < 2
                && error.GetBaseException() is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse })
            {
                token.ThrowIfCancellationRequested();
            }
        }
    }

    private static int Candidate()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
