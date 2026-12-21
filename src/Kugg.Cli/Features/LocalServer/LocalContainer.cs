using Kugg.Cli.Infrastructure.Ui;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;

namespace Kugg.Cli.Features.LocalServer;

/// <summary>One CLI-owned server per factory home and port. Only the data volume survives replacement.</summary>
internal sealed class LocalContainer(string engine, int port, string? sourceRoot)
{
    private readonly ProcessRunner _process = new();
    private readonly string _name = $"kugg-{KuggHome.ShortHash(KuggHome.Directory)}-{port}";
    private static string EngineFile(int port) => Path.Combine(KuggHome.Directory, $"serve-{port}.engine");
    internal static bool HasSavedEngine(int port) => File.Exists(EngineFile(port));
    private const string Owner = "io.kugg.local";
    private const string Session = "io.kugg.session";
    internal string Image => sourceRoot is null ? $"ghcr.io/jnormen/kugg-server:{KuggBanner.Version}"
        : $"localhost/kugg-server:dev-{DashboardServer.DashboardBuild:N}-{typeof(KuggHome).Module.ModuleVersionId:N}";

    // A global tool must never build a Dockerfile from the user's current repository.
    internal static string? SourceRoot(string directory)
    {
        var bin = new DirectoryInfo(directory).Parent?.Parent;
        if (bin?.Name != "bin" || bin.Parent?.Name != "Kugg.Cli" || bin.Parent.Parent?.Name != "src") return null;
        var root = bin.Parent.Parent.Parent?.FullName;
        return root != null && File.Exists(Path.Combine(root, "Kugg.slnx")) && File.Exists(Path.Combine(root, "Dockerfile"))
            ? root : null;
    }

    internal static async Task<LocalContainer> FindAsync(int port, CancellationToken token)
    {
        var process = new ProcessRunner();
        // Engines have separate volume stores, even when both use the same volume name.
        var file = EngineFile(port);
        var previous = File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        foreach (var engine in new[] { "docker", "podman" })
        {
            if (previous != null && previous != engine) continue;
            if (process.Locate(engine) is null) continue;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                if ((await process.CaptureAsync(engine, "info", cancellationToken: timeout.Token)).Succeeded)
                    return new(engine, port, SourceRoot(AppContext.BaseDirectory));
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        }
        if (previous != null)
            throw new InvalidOperationException($"Start {previous} to access the existing data on port {port}. Engine selection is saved in {file}.");
        throw new InvalidOperationException("No running Docker or Podman engine. Start Docker Desktop or run 'podman machine start', then retry.");
    }

    private async Task<string> RunAsync(string arguments, CancellationToken token, IReadOnlyDictionary<string, string>? environment = null)
    {
        var result = await _process.CaptureAsync(engine, arguments, sourceRoot, token, environment);
        if (!result.Succeeded)
            throw new InvalidOperationException($"{engine} {arguments.Split(' ')[0]} failed. {result.Combined}");
        return result.Output.Trim();
    }

    internal async Task EnsureImageAsync(CancellationToken token)
    {
        if ((await _process.CaptureAsync(engine, $"image inspect {Image}", cancellationToken: token)).Succeeded) return;
        await Console.Error.WriteLineAsync(sourceRoot is null
            ? $"Pulling {Image} with {engine}…" : $"Building the Kugg server from source with {engine}…");
        if (sourceRoot is null)
            await RunAsync($"pull {Image}", token);
        else
            await RunAsync($"build --build-arg VERSION={KuggBanner.Version} -t {Image} .", token);
    }

    // Use the immutable container ID, never a name alone, for lifecycle operations.
    internal async Task<string?> OwnedIdAsync(Guid session, CancellationToken token)
    {
        var id = await RunAsync($"ps --no-trunc -q --filter label={Owner}={_name} --filter label={Session}={session:N}", token);
        return ContainerId(id);
    }

    private string? ContainerId(string id) =>
        id.Length == 0 ? null : id.Length == 64 && id.All(char.IsAsciiHexDigit) ? id
            : throw new InvalidOperationException($"Could not identify one CLI-owned container on port {port}.");

    internal async Task<bool> IsCurrentAsync(string id, CancellationToken token) =>
        await RunAsync($"container inspect --format {{{{.Config.Image}}}} {id}", token) == Image;

    internal Task StopAsync(string id, CancellationToken token) => RunAsync($"stop {id}", token);

    // When the HTTP endpoint is down, require both CLI labels and an exact name.
    // Never issue a stop by name. A replacement could take that name between calls.
    internal async Task<bool> StopUnresponsiveAsync(Func<string, CancellationToken, Task<string>>? run, CancellationToken token)
    {
        run ??= (arguments, ct) => RunAsync(arguments, ct);
        var id = ContainerId(await run($"ps --no-trunc -q --filter label={Owner}={_name} --filter label={Session} --filter name=^/?{_name}$", token));
        if (id == null) return false;
        await run($"stop {id}", token);
        return true;
    }

    internal async Task StartAsync(Guid session, CancellationToken token)
    {
        // Opt in separately. The host runner's localhost and Aspire credentials belong to the host.
        var export = string.Equals(Environment.GetEnvironmentVariable("KUGG_CONTAINER_OTLP"), "true", StringComparison.OrdinalIgnoreCase)
            ? "--env OTEL_EXPORTER_OTLP_ENDPOINT --env OTEL_EXPORTER_OTLP_PROTOCOL --env OTEL_SDK_DISABLED "
            : "";
        var network = _name + "-private";
        if (!(await _process.CaptureAsync(engine, $"network inspect {network}", cancellationToken: token)).Succeeded)
            await RunAsync($"network create {network}", token);
        var key = LocalAccess.Rotate(port);
        await RunAsync($"run -d --rm --network {network} --env KUGG_LOCAL_KEY --name {_name} --label {Owner}={_name} --label {Session}={session:N} " +
            $"--env KUGG_LOCAL_SESSION={session:N} -p 127.0.0.1:{port}:{port} -v {_name}-data:/data " +
            export +
            $"--health-cmd \"dotnet Kugg.Server.dll probe --port {port}\" " +
            $"{Image} --runners --any-address --port {port} --repo /data", token, new Dictionary<string, string> { ["KUGG_LOCAL_KEY"] = key });
        AtomicFile.Write(EngineFile(port), engine);
    }

    internal string Description => $"{engine} · server {KuggBanner.Version} · volume {_name}-data";
}
