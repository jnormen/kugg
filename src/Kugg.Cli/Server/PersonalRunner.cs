using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Kugg.Boards;
using Kugg.Engine;
using Kugg.Processes;

namespace Kugg.Cli.Server;

/// <summary>A detached personal worker bound to one managed container session or one approved HTTPS server.</summary>
internal static class PersonalRunner
{
    // The launcher can be a short-lived terminal or an MCP client with redirected streams.
    [DllImport("libc", EntryPoint = "setsid")]
    private static extern int StartSession();

    // Two servers can have identical workspace, board and card IDs. Keep their files,
    // checkout registries and runner locks separate even when switching mid-step.
    internal static string RemoteHome(string url, string? root = null)
    {
        // An agent may launch its own MCP bridge inside the worker. Reuse the same lock.
        var home = new DirectoryInfo(root ?? KuggHome.Directory);
        if (home.Parent is { Name: "remotes", Parent: { } parent } &&
            home.Name.Length == 64 && home.Name.All(char.IsAsciiHexDigit))
            home = parent;
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)));
        return Path.Combine(home.FullName, "remotes", id);
    }

    private static FileStream? TryLock(string file)
    {
        try
        {
            return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) when (File.Exists(file))
        {
            return null;
        }
    }

    private static string LockPath(string home, Guid? session) =>
        Path.Combine(home, session.HasValue ? $"runner-{session:N}.lock" : "personal-runner.lock");

    internal static async Task EnsureRemoteAsync(string url, string? repoRoot, CancellationToken token)
    {
        if (!KuggConfig.Load().AllowsRunner(url)) return;
        var home = RemoteHome(url);
        Directory.CreateDirectory(home);
        if (!string.IsNullOrEmpty(repoRoot) && !KuggHome.IsCardWorktree(repoRoot)
            && !Path.GetFullPath(repoRoot).StartsWith(Path.Combine(home, "wt") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            RepoRegistry.Remember(repoRoot, Path.Combine(home, "repos.json"));
        await EnsureAsync(url, null, token);
    }

    internal static async Task EnsureAsync(string url, Guid? session, CancellationToken token)
    {
        var home = session.HasValue ? KuggHome.Directory : RemoteHome(url);
        var file = LockPath(home, session);
        using (var probe = TryLock(file))
            if (probe is null) return;

        var (executable, prefix) = KuggLocalHost.SelfInvocation();
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = home, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        // A remote has isolated card storage but uses the same locally installed optimizer.
        info.Environment["KUGG_RUNNER_SKILLOPT_ROOT"] = RunnerOptimization.Root;
        info.Environment["KUGG_FACTORY_HOME"] = home;
        foreach (var arg in prefix) info.ArgumentList.Add(arg);
        info.ArgumentList.Add(session == null ? "personal-runner" : "local-runner");
        info.ArgumentList.Add(url);
        if (session.HasValue) info.ArgumentList.Add(session.Value.ToString("N"));
        using var child = Process.Start(info) ?? throw new InvalidOperationException("Could not start the personal runner.");
        child.StandardInput.Close();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            await Task.Delay(100, token);
            using var probe = TryLock(file);
            if (probe is null) return;
            if (child.HasExited) throw new InvalidOperationException($"Personal runner stopped during startup. {await child.StandardError.ReadToEndAsync(token)}");
        }
        throw new InvalidOperationException("The personal runner did not start within 10 seconds.");
    }

    private static bool IsSelected(string url, Guid? session, KuggConfig initial)
    {
        var config = KuggConfig.Load();
        if (!session.HasValue) return config.AllowsRunner(url);
        if (!KuggConfig.IsLocal(url)) return false;
        // An explicit local start on a different port is valid until the saved target changes.
        if (config.AutoStart() && config.ResolveServerUrl() == url) return true;
        return config.Server == initial.Server && config.Port == initial.Port;
    }

    internal static async Task<int> RunAsync(string url, Guid? session)
    {
        var initial = KuggConfig.Load();
        bool Selected() => IsSelected(url, session, initial);
        if (!Selected()) return 1;
        if (!OperatingSystem.IsWindows()) _ = StartSession();
        using var stop = new CancellationTokenSource();
        using var polling = new CancellationTokenSource();
        using var http = new HttpClient(ServerAccess.Handler(new SessionHandler(session, Selected)))
        {
            Timeout = RunnerLimits.ClientTimeout,
            MaxResponseContentBufferSize = RunnerLimits.MaxTransferBytes,
        };
        if (session.HasValue && (await KuggLocalHost.ReadInstanceAsync(http, url, stop.Token))?.Session != session) return 1;
        var file = LockPath(KuggHome.Directory, session);
        var lease = TryLock(file);
        if (lease == null) return 0;
        using var telemetry = RunnerTelemetry.Start(Environment.GetEnvironmentVariable, TextWriter.Null, "personal");
        var runner = new RemoteRunner(http, url, new ProcessRunner(), telemetry.Logger) { MaxConcurrentSteps = 8 };
        var work = runner.RunConcurrentLoopAsync(stop.Token, polling.Token);
        try
        {
            var missed = 0;
            var probe = Stopwatch.StartNew();
            while (!work.IsCompleted)
            {
                await Task.Delay(500);
                await CheckSelectionAsync();

                if (!session.HasValue || probe.ElapsedMilliseconds < 1500) continue;
                probe.Restart();
                var instance = await KuggLocalHost.ReadInstanceAsync(http, url, stop.Token);
                if (instance == null && ++missed < 2) continue;
                if (instance?.Session != session) break;
                missed = 0;
            }
        }
        finally
        {
            lease?.Dispose();
            await stop.CancelAsync();
            await work;
        }
        return 0;

        async Task CheckSelectionAsync()
        {
            if (lease == null || Selected()) return;
            lease.Dispose();
            // A fast switch back may have found our lock just before we released it.
            lease = Selected() ? TryLock(file) : null;
            if (lease == null) await polling.CancelAsync();
        }
    }

    // Recheck the selection on both sides of a long poll. An old poll cannot start
    // work after a switch. Never follow a redirect with a runner request.
    internal sealed class SessionHandler(Guid? session, Func<bool> selected, HttpMessageHandler? inner = null) : DelegatingHandler(
        inner ?? new HttpClientHandler { AllowAutoRedirect = false, UseProxy = !session.HasValue })
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var acquiring = request.RequestUri?.AbsolutePath is "/api/runner/take" or "/api/runner/cleanup";
            if (acquiring && !selected()) throw new HttpRequestException("Runner disconnected.");
            var response = await base.SendAsync(request, token);
            if (acquiring && !selected())
            {
                response.Dispose();
                throw new HttpRequestException("Runner disconnected during a poll.");
            }
            if (session.HasValue && request.RequestUri?.AbsolutePath == "/api/runner/take" &&
                (!response.Headers.TryGetValues("X-Kugg-Session", out var ids) || !ids.Contains(session.Value.ToString("N"))))
            {
                response.Dispose();
                throw new HttpRequestException("The local server changed during a runner poll.");
            }
            return response;
        }
    }
}
