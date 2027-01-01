using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Kugg.Cli.Infrastructure.Ui;
using Kugg.Features.Harnesses;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Observability;
using Kugg.Infrastructure.Processes;

namespace Kugg.Cli.Features.LocalServer;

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

    /// <summary>Whether a runner holds its lock. A stopped runner leaves the file behind.</summary>
    internal static bool IsRunning(string home, Guid? session)
    {
        var file = LockPath(home, session);
        if (!File.Exists(file)) return false;
        using var probe = TryLock(file);
        return probe == null;
    }

    internal static string Describe(bool serverAnswers, bool running) =>
        !serverAnswers ? "Unknown · the server does not answer"
        : running ? "Running" : "Not running · start it with kugg start";

    private static string LockPath(string home, Guid? session) =>
        Path.Combine(home, session.HasValue ? $"runner-{session:N}.lock" : "personal-runner.lock");

    // The old worker releases acquisition but continues reporting its existing leases.
    // A long-lived MCP client from an older installation cannot downgrade its successor.
    internal sealed class RunnerVersion(string file, Version current)
    {
        private readonly string _path = file + ".version";
        public void Publish() => AtomicFile.Write(_path, current.ToString());
        private Version? Read() => File.Exists(_path) && Version.TryParse(AtomicFile.Retry(() => File.ReadAllText(_path)), out var found)
            ? found : null;
        public bool Superseded() => Read() > current;
        public bool RequestUpgrade(bool explicitUpgrade = true)
        {
            var running = Read();
            if (running == null)
            {
                // Older runners cannot see an upgrade request. Keep the current owner until it exits.
                if (!explicitUpgrade) return false;
                throw new InvalidOperationException("The active runner does not publish a version. " +
                    "In 'kugg server', disable the personal runner, let active steps finish, then enable it again.");
            }
            if (running >= current) return false;
            Publish();
            return true;
        }
    }

    internal static async Task EnsureRemoteAsync(string url, string? repoRoot, CancellationToken token)
    {
        if (!KuggConfig.Load().AllowsRunner(url)) return;
        var home = RemoteHome(url);
        Directory.CreateDirectory(home);
        if (!string.IsNullOrEmpty(repoRoot) && !KuggHome.IsCardWorktree(repoRoot)
            && !Path.GetFullPath(repoRoot).StartsWith(Path.Combine(home, "wt") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            RepoRegistry.TryRememberForRunner(repoRoot, Path.Combine(home, "repos.json"));
        await EnsureAsync(url, null, token);
    }

    internal static Task RefreshActiveRemoteAsync(string executable, Version target, CancellationToken token)
    {
        var config = KuggConfig.Load();
        if (config.Server is not { } url || !config.AllowsRunner(url) || !File.Exists(LockPath(RemoteHome(url), null)))
            return Task.CompletedTask;
        return EnsureAsync(url, null, token, (executable, target));
    }

    internal static Task EnsureAsync(string url, Guid? session, CancellationToken token,
        (string Executable, Version Version)? upgrade = null)
    {
        var home = session.HasValue ? KuggHome.Directory : RemoteHome(url);
        var file = LockPath(home, session);
        return EnsureStartedAsync(file, upgrade?.Version,
            () => StartAsync(url, session, home, file, upgrade?.Executable, token), token);
    }

    internal static async Task EnsureStartedAsync(string file, Version? upgrade, Func<Task> start, CancellationToken token)
    {
        await using var starting = await KuggLocalHost.AcquireLockFileAsync(file + ".start", TimeSpan.FromSeconds(25), token)
            ?? throw new InvalidOperationException("Another process is still starting the personal runner.");
        using (var probe = TryLock(file))
        {
            if (probe != null && upgrade != null) return; // Updating never starts an idle runner.
            if (probe is null)
            {
                var version = new RunnerVersion(file, upgrade ?? Version.Parse(KuggBanner.Version));
                if (!version.RequestUpgrade(explicitUpgrade: upgrade != null)) return;
                var waiting = Stopwatch.StartNew();
                while (true)
                {
                    await Task.Delay(100, token);
                    using var released = TryLock(file);
                    if (released != null) break;
                    if (waiting.Elapsed > TimeSpan.FromSeconds(10))
                        throw new InvalidOperationException("The previous personal runner did not release its lock.");
                }
            }
        }

        await start();
    }

    private static async Task StartAsync(string url, Guid? session, string home, string file, string? target, CancellationToken token)
    {
        var (executable, prefix) = KuggLocalHost.SelfInvocation(target);
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = home, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        // A remote has isolated card storage but uses the same locally installed optimizer.
        info.Environment["KUGG_RUNNER_SKILLOPT_ROOT"] = RunnerOptimization.Root;
        info.Environment["KUGG_FACTORY_HOME"] = home;
        // The folder is chosen once per computer, not per server.
        if (KuggHome.WorkFolder != KuggHome.Directory) info.Environment[KuggHome.WorkFolderVariable] = KuggHome.WorkFolder;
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

    /// <summary>Whether the user still wants this runner. Settings that cannot be read are not a new choice.</summary>
    internal sealed class Selection(Func<bool> read, Action<string> report)
    {
        private volatile bool _last;
        private volatile string? _reported;

        public bool Current()
        {
            try
            {
                _last = read();
                _reported = null;
            }
            catch (InvalidOperationException error)
            {
                if (_reported != error.Message) report(error.Message);
                _reported = error.Message;
            }
            return _last;
        }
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
        TextWriter? log = null;
        var selection = new Selection(() => IsSelected(url, session, initial), message => log?.WriteLine(message));
        bool Selected() => selection.Current();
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
        var version = new RunnerVersion(file, Version.Parse(KuggBanner.Version));
        using var owner = TryLock(file);
        var lease = owner;
        if (lease == null) return 0;
        version.Publish();
        using var output = new PersonalLog(Path.Combine(KuggHome.Directory, "personal-runner.log"));
        log = output;
        using var telemetry = RunnerTelemetry.Start(Environment.GetEnvironmentVariable, output, "personal");
        var processes = new ProcessRunner();
        var runner = new RemoteRunner(http, url, processes, telemetry.Logger) { Probe = new HarnessProbe(processes, TimeProvider.System), Clones = new(processes) };
        var work = runner.RunConcurrentLoopAsync(stop.Token, polling.Token);
        try
        {
            var monitor = session is Guid id ? new SessionMonitor(id, output) : null;
            var lifetime = Stopwatch.StartNew();
            var probe = Stopwatch.StartNew();
            while (!work.IsCompleted)
            {
                await Task.Delay(500);
                await CheckSelectionAsync();

                if (monitor == null || probe.ElapsedMilliseconds < 1500) continue;
                probe.Restart();
                var instance = await KuggLocalHost.ReadInstanceAsync(http, url, stop.Token);
                if (!monitor.Continue(instance, lifetime.Elapsed)) break;
                if (monitor.ShouldCheckContainer(lifetime.Elapsed) && await monitor.ContainerStoppedAsync(url, stop.Token)) break;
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
            if (lease == null) return;
            bool upgrade;
            try { upgrade = version.Superseded(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                output.WriteLine($"Unable to read runner version: {error.Message}");
                upgrade = false;
            }
            if (!upgrade && Selected()) return;
            lease.Dispose();
            // A fast switch back may have found our lock just before we released it.
            lease = !upgrade && Selected() ? TryLock(file) : null;
            if (lease == null) await polling.CancelAsync();
        }
    }

    internal sealed class SessionMonitor(Guid session, TextWriter output)
    {
        private TimeSpan? _unreachable;
        private TimeSpan? _lastInspection;

        public bool ShouldCheckContainer(TimeSpan elapsed)
        {
            if (!_unreachable.HasValue || elapsed - _unreachable < TimeSpan.FromSeconds(1)
                || elapsed - _lastInspection < TimeSpan.FromSeconds(30)) return false;
            _lastInspection = elapsed;
            return true;
        }

        public async Task<bool> ContainerStoppedAsync(string url, CancellationToken token)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var runtime = await LocalContainer.FindAsync(new Uri(url).Port, timeout.Token);
                if (await runtime.OwnedIdAsync(session, timeout.Token) != null) return false;
                output.WriteLine("Local container stopped. Stopping personal runner.");
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                or System.ComponentModel.Win32Exception || (ex is OperationCanceledException && !token.IsCancellationRequested))
            {
                output.WriteLine($"Cannot confirm container shutdown. Retrying. {ex.Message}");
                return false;
            }
        }

        public bool Continue(KuggLocalHost.Instance? instance, TimeSpan elapsed)
        {
            if (instance == null)
            {
                if (_unreachable == null) output.WriteLine("Local instance probe unreachable. Retrying.");
                _unreachable ??= elapsed;
                // No answer is not a revocation, however long it lasts. A sleeping computer wakes for seconds
                // at a time. Only a stopped container, another session or the owner's choice ends the runner.
                return true;
            }
            if (instance.Session != session)
            {
                output.WriteLine("Local server session changed. Stopping personal runner.");
                return false;
            }
            if (_unreachable != null) output.WriteLine("Local instance recovered.");
            _unreachable = null;
            _lastInspection = null;
            return true;
        }
    }

    private sealed class PersonalLog(string path) : TextWriter
    {
        private readonly Lock _gate = new();
        public override Encoding Encoding => Encoding.UTF8;
        public override void WriteLine(string? value)
        {
            lock (_gate)
            {
                try
                {
                    if (File.Exists(path) && new FileInfo(path).Length >= 1024 * 1024)
                        File.Move(path, path + ".old", overwrite: true);
                    File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {value}{Environment.NewLine}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    // Recheck the selection on both sides of a long poll. An old poll cannot start
    // work after a switch. Never follow a redirect with a runner request.
    internal sealed class SessionHandler(Guid? session, Func<bool> selected, HttpMessageHandler? inner = null) : DelegatingHandler(
        inner ?? new HttpClientHandler { AllowAutoRedirect = false, UseProxy = !session.HasValue })
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri?.AbsolutePath;
            var acquiring = path is "/api/runner/take" or "/api/runner/cleanup";
            if (acquiring && !selected()) throw new HttpRequestException("Runner disconnected.");
            var expected = acquiring ? session?.ToString("N") : null;
            if (expected != null) request.Headers.Add(RunnerLimits.SessionHeader, expected);
            var response = await base.SendAsync(request, token);
            if (acquiring && !selected())
            {
                response.Dispose();
                throw new HttpRequestException("Runner disconnected during a poll.");
            }
            if (session.HasValue && response.StatusCode == HttpStatusCode.Unauthorized)
            {
                response.Dispose();
                throw new HttpRequestException("The local server refused the key. Its clock can be behind after the computer has slept.");
            }
            // Earlier servers only echo the session on take.
            if (expected != null && (response.Headers.TryGetValues(RunnerLimits.SessionHeader, out var ids)
                    ? !ids.SequenceEqual([expected]) : path == "/api/runner/take"))
            {
                response.Dispose();
                throw new HttpRequestException("The local server changed during a runner poll.");
            }
            return response;
        }
    }
}
