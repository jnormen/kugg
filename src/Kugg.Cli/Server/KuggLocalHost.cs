using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Kugg.Boards;
using Kugg.Dashboard;
using Kugg.Engine;

namespace Kugg.Cli.Server;

/// <summary>Result of ensuring a Kugg server is reachable.</summary>
public sealed record EnsureServerResult(bool Ready, bool StartedNow, string ServerUrl, string? Version = null, string? Error = null);

/// <summary>
/// Manages the local native <c>kugg serve</c> background process: checks health, starts it in
/// under a second without Docker when local mode is active, guards concurrent starts across
/// multiple MCP clients with an async-safe lock file, and stops it cleanly via <c>POST /api/stop</c>.
/// </summary>
public static class KuggLocalHost
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan StopPollInterval = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);
    private const string GitMarker = ".git";

    /// <summary>Connect to Kugg and start or update a CLI-owned local server when needed.</summary>
    public static async Task<EnsureServerResult> EnsureRunningAsync(
        HttpClient http,
        string serverUrl,
        string? repoRoot,
        string? home = null,
        CancellationToken cancellationToken = default,
        bool requireCurrentBuild = false)
    {
        if (!string.IsNullOrWhiteSpace(repoRoot))
            TryRegisterRepo(repoRoot);

        if (await ReadInstanceAsync(http, serverUrl, cancellationToken) is { } existing && !NeedsUpgrade(serverUrl, existing, requireCurrentBuild))
            return new(Ready: true, StartedNow: false, ServerUrl: serverUrl, Version: existing.Version);

        if (!KuggConfig.IsLocal(serverUrl))
            return new(Ready: false, StartedNow: false, ServerUrl: serverUrl,
                Error: $"Kugg server at {serverUrl.TrimEnd('/')} is not reachable. Check the URL or switch back with 'kugg connect local'.");

        var port = new Uri(serverUrl).Port;
        var dataDir = KuggConfig.DirectoryFor(home ?? KuggConfig.DefaultHome);
        Directory.CreateDirectory(dataDir);

        var lockPath = Path.Combine(dataDir, $"serve-{port.ToString(CultureInfo.InvariantCulture)}.lock");
        await using var startLock = await AcquireLockFileAsync(lockPath, StartupTimeout, cancellationToken);
        if (startLock is null)
            return new(Ready: false, StartedNow: false, ServerUrl: serverUrl,
                Error: "Timed out waiting for another Kugg process to start the local server.");

        // Another client may have started the server while we waited for the lock.
        if (await ReadInstanceAsync(http, serverUrl, cancellationToken) is { } instance)
        {
            if (!NeedsUpgrade(serverUrl, instance, requireCurrentBuild))
                return new(true, false, serverUrl, instance.Version);
            if (!await StopLocalAsync(http, serverUrl, cancellationToken))
                return new(false, false, serverUrl, Error: $"Could not restart the local Kugg server on {serverUrl} for the CLI update.");
        }

        var logPath = Path.Combine(dataDir, "server.log");
        StartDetachedServer(port, repoRoot, logPath);

        var started = await WaitForServerAsync(http, serverUrl, StartupTimeout, cancellationToken);
        if (started is not null)
            return new(Ready: true, StartedNow: true, ServerUrl: serverUrl, Version: started.Version);

        return new(Ready: false, StartedNow: false, ServerUrl: serverUrl,
            Error: $"The Kugg server from this CLI build did not answer on {serverUrl.TrimEnd('/')} within {StartupTimeout.TotalSeconds:0}s. See {logPath}.");
    }

    /// <summary>Returns the server version when a Kugg server answers at <paramref name="serverUrl"/>, otherwise null.</summary>
    public static async Task<string?> ProbeAsync(HttpClient http, string serverUrl, CancellationToken cancellationToken = default) =>
        (await ReadInstanceAsync(http, serverUrl, cancellationToken))?.Version;

    internal sealed record Instance(string Version, bool? Managed, string? HomeDirectory = null, Guid? DashboardBuild = null)
    {
        internal bool IsCurrentBuild => Version == DashboardServer.CurrentVersion && DashboardBuild == DashboardServer.DashboardBuild;
    }

    internal static bool NeedsUpgrade(string serverUrl, Instance instance, bool requireCurrentBuild = false)
    {
        if (!KuggConfig.IsLocal(serverUrl) || instance.Managed == false) return false;
        var parsed = Version.TryParse(instance.Version.Split('+', '-')[0], out var running);
        // Early standalone CLI releases didn't report cliManaged. Match their release range and
        // factory home before taking over a listener. Kugg.Server and containers can also use loopback.
        if (instance.Managed is null && (!parsed || running is not { Major: 0, Minor: 1, Build: >= 0 and < 8 }
            || !string.Equals(instance.HomeDirectory, KuggHome.Directory, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
            return false;

        return requireCurrentBuild ? !instance.IsCurrentBuild : parsed && Version.Parse(Ui.KuggBanner.Version) > running;
    }

    private static async Task<Instance?> ReadInstanceAsync(HttpClient http, string serverUrl, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            using var response = await http.GetAsync(serverUrl.TrimEnd('/') + "/api/instance", timeout.Token);
            if (!response.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            if (!doc.RootElement.TryGetProperty("dashboard", out var name) || !name.ValueEquals("kugg"))
                return null;
            var version = doc.RootElement.TryGetProperty("version", out var value) ? value.GetString() ?? "" : "";
            bool? managed = doc.RootElement.TryGetProperty("cliManaged", out var ownership)
                && ownership.ValueKind is JsonValueKind.True or JsonValueKind.False ? ownership.GetBoolean() : null;
            var home = doc.RootElement.TryGetProperty("homeDirectory", out var folder) ? folder.GetString() : null;
            Guid? build = doc.RootElement.TryGetProperty("dashboardBuild", out var id)
                && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var guid) ? guid : null;
            return new(version, managed, home, build);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>Ask a local Kugg server to shut down cleanly via <c>POST /api/stop</c>.</summary>
    public static async Task<bool> StopLocalAsync(HttpClient http, string serverUrl, CancellationToken cancellationToken = default)
    {
        if (!KuggConfig.IsLocal(serverUrl)) return false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, serverUrl.TrimEnd('/') + "/api/stop");
            request.Headers.Add(DashboardServer.StopHeader, "stop");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(StopTimeout);
            using var response = await http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode) return false;
            var deadline = DateTimeOffset.UtcNow + StopTimeout;
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (await ProbeAsync(http, serverUrl, cancellationToken) is null) return true;
                await Task.Delay(StopPollInterval, cancellationToken);
            }
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return false;
        }
    }

    /// <summary>Best-effort: locate the current Git repository root without throwing outside a repo.</summary>
    public static async Task<string?> FindGitRootAsync(string workingDirectory, CancellationToken cancellationToken = default)
    {
        var runner = new Kugg.Processes.ProcessRunner();
        var top = await runner.CaptureAsync("git", "rev-parse --show-toplevel", workingDirectory, cancellationToken);
        return top.Succeeded && !string.IsNullOrWhiteSpace(top.Output) ? top.Output.Trim() : null;
    }

    /// <summary>Register a local Git checkout so the local server and its workspace immediately see it.</summary>
    public static void TryRegisterRepo(string repoRoot)
    {
        try
        {
            var gitPath = Path.Combine(repoRoot, GitMarker);
            // An agent CLI working on a card starts Kugg inside the card's worktree: that is not a checkout.
            if ((Directory.Exists(gitPath) || File.Exists(gitPath)) && !Kugg.Boards.KuggHome.IsCardWorktree(repoRoot))
                RepoRegistry.Register(repoRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Non-fatal: the card can still proceed with the workspace's existing checkouts.
        }
    }

    /// <summary>Build the command line that re-invokes this CLI binary, working both as a global dotnet tool and via <c>dotnet kugg.dll</c>.</summary>
    internal static (string FileName, IReadOnlyList<string> PrefixArgs) SelfInvocation(string? processPath = null, string? entryAssemblyLocation = null)
    {
        var exe = processPath ?? Environment.ProcessPath ?? "kugg";
        var exeName = Path.GetFileNameWithoutExtension(exe);
        if (exeName.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var dll = entryAssemblyLocation ?? Assembly.GetEntryAssembly()?.Location;
            if (!string.IsNullOrWhiteSpace(dll))
                return (exe, [dll]);
        }
        return (exe, []);
    }

    private static async Task<FileStream?> AcquireLockFileAsync(string lockPath, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                await Task.Delay(PollInterval, cancellationToken);
            }
        }
        return null;
    }

    private static async Task<Instance?> WaitForServerAsync(HttpClient http, string serverUrl, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await ReadInstanceAsync(http, serverUrl, cancellationToken) is { Managed: true, IsCurrentBuild: true } instance)
                return instance;
            await Task.Delay(PollInterval, cancellationToken);
        }
        return null;
    }

    private static void StartDetachedServer(int port, string? repoRoot, string logPath)
    {
        var (fileName, prefix) = SelfInvocation();
        var windows = OperatingSystem.IsWindows();
        var start = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = Path.GetDirectoryName(logPath) ?? Environment.CurrentDirectory,
            UseShellExecute = windows,
            WindowStyle = ProcessWindowStyle.Hidden,
            CreateNoWindow = !windows,
        };
        foreach (var arg in prefix) start.ArgumentList.Add(arg);
        start.ArgumentList.Add("serve");
        start.ArgumentList.Add("--cli-managed");
        start.ArgumentList.Add("--port");
        start.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            start.ArgumentList.Add("--repo");
            start.ArgumentList.Add(repoRoot);
        }
        start.ArgumentList.Add("--log");
        start.ArgumentList.Add(logPath);

        using var child = Process.Start(start) ?? throw new InvalidOperationException($"Could not start local Kugg server ({fileName}).");
    }
}
