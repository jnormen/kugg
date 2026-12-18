using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Kugg;

// A response on the candidate port may come from another fixture. Trust the packaged
// server's own readiness message, and choose a new port only after an explicit bind failure.
internal static class PackagedServer
{
    public static async Task<(Process Server, Uri Address)> StartAsync(ProcessStartInfo start, CancellationToken token,
        Action<string>? log = null, int? firstPort = null)
    {
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.ArgumentList.Add("--port");
        for (var attempt = 0; ; attempt++)
        {
            var port = attempt == 0 && firstPort.HasValue ? firstPort.Value : Candidate();
            var address = new Uri($"http://localhost:{port}/");
            start.ArgumentList.Add(port.ToString());
            var server = Process.Start(start) ?? throw new InvalidOperationException("Could not start packaged Kugg.");
            try
            {
                if (await WaitForListenerAsync(server, address, log, token)) return (server, address);
                if (attempt >= 2)
                    throw new InvalidOperationException($"Packaged Kugg could not bind after three attempts. Last address was {address}.");
            }
            catch
            {
                if (!server.HasExited) server.Kill(entireProcessTree: true);
                server.Dispose();
                throw;
            }
            server.Dispose();
            start.ArgumentList.RemoveAt(start.ArgumentList.Count - 1);
        }
    }

    private static int Candidate()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<bool> WaitForListenerAsync(Process server, Uri address, Action<string>? log, CancellationToken token)
    {
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bindFailed = false;
        server.OutputDataReceived += (_, entry) =>
        {
            if (entry.Data == null) { ready.TrySetResult(false); return; }
            log?.Invoke(entry.Data);
            if (entry.Data.StartsWith($"Kugg on {address}", StringComparison.Ordinal)) ready.TrySetResult(true);
        };
        server.ErrorDataReceived += (_, entry) =>
        {
            if (entry.Data == null) return;
            log?.Invoke(entry.Data);
            if (entry.Data.StartsWith($"Could not listen on {address}", StringComparison.Ordinal)) bindFailed = true;
        };
        server.BeginOutputReadLine();
        server.BeginErrorReadLine();
        if (await ready.Task.WaitAsync(TimeSpan.FromSeconds(30), token)) return true;

        // Drain stderr before deciding whether a different port can help.
        await server.WaitForExitAsync(token);
        if (!bindFailed)
            throw new InvalidOperationException($"Packaged Kugg exited with code {server.ExitCode} before listening on {address}.");
        return false;
    }
}
