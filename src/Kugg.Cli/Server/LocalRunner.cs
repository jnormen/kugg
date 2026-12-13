using System.Diagnostics;
using System.Runtime.InteropServices;
using Kugg.Boards;
using Kugg.Engine;
using Kugg.Processes;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kugg.Cli.Server;

/// <summary>A separate worker for one local container lifetime. A new listener on the port is a different server.</summary>
internal static class LocalRunner
{
    // The launcher can be a short-lived terminal or an MCP client with redirected streams.
    [DllImport("libc", EntryPoint = "setsid")]
    private static extern int StartSession();

    private static FileStream? TryLock(Guid session, bool owner = false)
    {
        var file = Path.Combine(KuggHome.Directory, $"runner-{session:N}.lock");
        try
        {
            return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1,
                owner ? FileOptions.DeleteOnClose : FileOptions.None);
        }
        catch (IOException) when (File.Exists(file))
        {
            return null;
        }
    }

    internal static async Task EnsureAsync(string url, Guid session, CancellationToken token)
    {
        using (var probe = TryLock(session))
            if (probe is null) return;

        var (executable, prefix) = KuggLocalHost.SelfInvocation();
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = KuggHome.Directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.Environment["KUGG_FACTORY_HOME"] = KuggHome.Directory;
        foreach (var arg in prefix) info.ArgumentList.Add(arg);
        info.ArgumentList.Add("local-runner");
        info.ArgumentList.Add(url);
        info.ArgumentList.Add(session.ToString("N"));
        using var child = Process.Start(info) ?? throw new InvalidOperationException("Could not start the local runner.");
        child.StandardInput.Close();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            await Task.Delay(100, token);
            if (child.HasExited) throw new InvalidOperationException($"Local runner stopped during startup. {await child.StandardError.ReadToEndAsync(token)}");
            using var probe = TryLock(session);
            if (probe is null) return;
        }
        throw new InvalidOperationException("The local runner did not start within 10 seconds.");
    }

    internal static async Task<int> RunAsync(string url, Guid session)
    {
        if (!KuggConfig.IsLocal(url)) return 1;
        if (!OperatingSystem.IsWindows()) _ = StartSession();
        using var stop = new CancellationTokenSource();
        using var http = new HttpClient(new SessionHandler(session)) { Timeout = TimeSpan.FromMinutes(2) };
        if ((await KuggLocalHost.ReadInstanceAsync(http, url, stop.Token))?.Session != session) return 1;
        using var lease = TryLock(session, owner: true);
        if (lease == null) return 0;
        var runner = new RemoteRunner(http, url, new ProcessRunner(), NullLogger.Instance) { MaxConcurrentSteps = 8 };
        var work = runner.RunAsync(stop.Token);
        try
        {
            while (!work.IsCompleted)
            {
                await Task.Delay(1500);
                var instance = await KuggLocalHost.ReadInstanceAsync(http, url, stop.Token);
                if (instance == null)
                {
                    await Task.Delay(1500);
                    instance = await KuggLocalHost.ReadInstanceAsync(http, url, stop.Token);
                }
                if (instance?.Session != session) break;
            }
        }
        finally
        {
            await stop.CancelAsync();
            await work;
        }
        return 0;
    }

    // Reject a lease from a replacement server even if it binds the same port between two probes.
    private sealed class SessionHandler(Guid session) : DelegatingHandler(
        new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = await base.SendAsync(request, token);
            if (request.RequestUri?.AbsolutePath == "/api/runner/take" &&
                (!response.Headers.TryGetValues("X-Kugg-Session", out var ids) || !ids.Contains(session.ToString("N"))))
            {
                response.Dispose();
                throw new HttpRequestException("The local server changed during a runner poll.");
            }
            return response;
        }
    }
}
