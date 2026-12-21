using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Kugg.Cli.Infrastructure.Ui;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Repositories;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;

namespace Kugg.Cli.Features.LocalServer;

/// <summary>Result of ensuring a Kugg server is reachable.</summary>
public sealed record EnsureServerResult(bool Ready, bool StartedNow, string ServerUrl, string? Version = null, string? Error = null, string? Runtime = null, Guid? LocalSession = null);

/// <summary>Start the managed server and host worker together. Explicit URLs are connect-only.</summary>
public static class KuggLocalHost
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);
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
        bool requireCurrentBuild = false,
        bool autoStart = true,
        bool deferRunner = false)
    {
        if (!autoStart || !KuggConfig.IsLocal(serverUrl))
        {
            var version = await ProbeAsync(http, serverUrl, cancellationToken);
            return version is not null ? new(true, false, serverUrl, version)
                : new(false, false, serverUrl, Error: $"Kugg server at {serverUrl.TrimEnd('/')} is not reachable. Check the URL or switch back with 'kugg connect local'.");
        }

        if (!string.IsNullOrWhiteSpace(repoRoot)) TryRegisterRepo(repoRoot);
        var port = new Uri(serverUrl).Port;
        var dataDir = home is null ? KuggHome.Directory : KuggConfig.DirectoryFor(home);
        Directory.CreateDirectory(dataDir);
        await using var startLock = await AcquireServerLockAsync(dataDir, port, cancellationToken);
        if (startLock is null)
            return new(false, false, serverUrl, Error: "Timed out waiting for another Kugg process to start the local server.");

        try
        {
            var result = await EnsureContainerAsync(http, serverUrl, requireCurrentBuild, cancellationToken);
            if (!deferRunner && result.LocalSession is Guid session)
                await PersonalRunner.EnsureAsync(serverUrl, session, cancellationToken);
            return result;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return new(false, false, serverUrl, Error: error.Message);
        }
    }

    private static async Task<EnsureServerResult> EnsureContainerAsync(HttpClient http, string serverUrl,
        bool requireCurrentBuild, CancellationToken cancellationToken)
    {
        var port = new Uri(serverUrl).Port;
        var current = await ReadInstanceAsync(http, serverUrl, cancellationToken);
        var runtime = await LocalContainer.FindAsync(port, cancellationToken);
        string? replace = null;
        if (current?.Session is Guid running)
        {
            replace = await runtime.OwnedIdAsync(running, cancellationToken);
            if (replace == null)
                return new(false, false, serverUrl, Error: $"Another server owns port {port}. Use --server {serverUrl} to connect to it.");
            if (current.NewerContainer)
                return new(false, false, serverUrl, Error: $"Server {current.Version} is newer than this CLI. Update the CLI before managing it.");
            if (current.MatchesImage && await runtime.IsCurrentAsync(replace, cancellationToken))
                return new(true, false, serverUrl, current.Version, Runtime: runtime.Description, LocalSession: running);
        }
        else if (current != null && (!NeedsUpgrade(serverUrl, current, requireCurrentBuild)
            || current.HomeDirectory != KuggHome.Directory))
            return new(false, false, serverUrl, Error: $"A different server is already on port {port}. Stop it first or use --server {serverUrl}.");

        // Keep the previous server available until the replacement image is present.
        await runtime.EnsureImageAsync(cancellationToken);
        if (replace != null)
        {
            using var drain = await http.PostAsync(serverUrl.TrimEnd('/') + "/api/local-drain", null, cancellationToken);
            if (!drain.IsSuccessStatusCode)
                return new(false, false, serverUrl, Error: drain.StatusCode == System.Net.HttpStatusCode.Conflict
                    ? "The local server is busy. Let current work finish before replacing it."
                    : "This server cannot confirm idle runners. When the board is idle, stop the old server with kugg down before upgrading.");
            await runtime.StopAsync(replace, cancellationToken);
        }
        else if (current != null && !await StopLocalAsync(http, serverUrl, cancellationToken))
            return new(false, false, serverUrl, Error: $"Could not stop the old CLI server on {serverUrl}.");

        var session = Guid.NewGuid();
        await runtime.StartAsync(session, cancellationToken);
        var started = await WaitForSessionAsync(http, serverUrl, session, cancellationToken);
        if (started == null)
            return new(false, false, serverUrl, Error: $"Container did not answer on {serverUrl} within {StartupTimeout.TotalSeconds:0}s. Check {runtime.Description}.");
        if (!started.MatchesImage)
            return new(false, false, serverUrl, Error: "Unexpected server version or runner mode. Check the server image.");
        return new(true, true, serverUrl, started.Version, Runtime: runtime.Description, LocalSession: session);
    }

    private static async Task<Instance?> WaitForSessionAsync(HttpClient http, string serverUrl, Guid session, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < StartupTimeout)
        {
            var instance = await ReadInstanceAsync(http, serverUrl, token);
            if (instance?.Session == session) return instance;
            await Task.Delay(PollInterval, token);
        }
        return null;
    }

    /// <summary>Returns the server version when a Kugg server answers at <paramref name="serverUrl"/>, otherwise null.</summary>
    public static async Task<string?> ProbeAsync(HttpClient http, string serverUrl, CancellationToken cancellationToken = default) =>
        (await ReadInstanceAsync(http, serverUrl, cancellationToken))?.Version;

    internal sealed record Instance(string Version, bool? Managed, string? HomeDirectory = null, Guid? DashboardBuild = null, Guid? Session = null, bool Container = false, bool OwnRunner = true)
    {
        internal bool NewerContainer => Container && System.Version.TryParse(Version.Split('+', '-')[0], out var active)
            && active > System.Version.Parse(KuggBanner.Version.Split('+', '-')[0]);
        internal bool MatchesImage => Container && !OwnRunner && Version.Split('+')[0] == KuggBanner.Version;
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

        return requireCurrentBuild ? !instance.IsCurrentBuild : parsed && Version.Parse(KuggBanner.Version) > running;
    }

    private static Guid? ReadGuid(JsonElement data, string key) =>
        data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id)
            ? id : null;

    internal static async Task<Instance?> ReadInstanceAsync(HttpClient http, string serverUrl, CancellationToken cancellationToken)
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
            return new(version, managed, home, ReadGuid(doc.RootElement, "dashboardBuild"), ReadGuid(doc.RootElement, "localSession"),
                doc.RootElement.TryGetProperty("container", out var container) && container.ValueKind == JsonValueKind.True,
                !doc.RootElement.TryGetProperty("ownRunner", out var runner) || runner.ValueKind != JsonValueKind.False);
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
        var runner = new Kugg.Infrastructure.Processes.ProcessRunner();
        if (runner.Locate("git") == null) return null;
        var top = await runner.CaptureAsync("git", "rev-parse --show-toplevel", workingDirectory, cancellationToken);
        return top.Succeeded && !string.IsNullOrWhiteSpace(top.Output) ? Path.GetFullPath(top.Output.Trim()) : null;
    }

    /// <summary>Advertise a checkout to the local runner without changing workspace membership.</summary>
    public static void TryRegisterRepo(string repoRoot)
    {
        try
        {
            var gitPath = Path.Combine(repoRoot, GitMarker);
            // An agent CLI working on a card starts Kugg inside the card's worktree: that is not a checkout.
            if ((Directory.Exists(gitPath) || File.Exists(gitPath)) && !Kugg.Infrastructure.Home.KuggHome.IsCardWorktree(repoRoot))
                RepoRegistry.TryRememberForRunner(repoRoot, RepoRegistry.FilePath);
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

    internal static Task<FileStream?> AcquireServerLockAsync(string directory, int port, CancellationToken token) =>
        AcquireLockFileAsync(Path.Combine(directory, $"serve-{port.ToString(CultureInfo.InvariantCulture)}.lock"), TimeSpan.FromMinutes(3), token);

    internal static async Task<FileStream?> AcquireLockFileAsync(string lockPath, TimeSpan timeout, CancellationToken cancellationToken)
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
}
