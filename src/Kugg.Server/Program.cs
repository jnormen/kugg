using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Actions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using Kugg.Postgres;
using Kugg.Server;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

// The standalone dashboard and its MCP tools:
//   Kugg.Server [--port <port>] [--repo <path>] [--runners [--own-runner]] [--any-address]
//   Kugg.Server probe [--port <port>]     exit code 0 while the server on this machine is healthy
// --any-address listens on every address instead of localhost only: for a container whose port is
// published on loopback or behind a private TLS ingress with configured identity.
// With --runners the server keeps the cards and chooses the steps, and runners do the work
// (Kugg.Runner, on the machines that have the repositories). --own-runner makes this program
// one of them too.
// The repository defaults to the current directory; every registered repository is shown as well.
// It stops on Ctrl+C, SIGTERM or a stop request from the page, like the CLI's dashboard.

// A container's health check. The image has no curl, so this program asks the server that runs beside it.
if (args is ["check-upgrade"]) return Kugg.Server.RepositoryUpgrade.Check();
if (args is ["probe", ..]) return await ProbeAsync(args[1..]);

var port = DashboardAddress.DefaultPort;
int? parent = null;
var repo = Environment.CurrentDirectory;
var runners = false;
var ownRunner = false;
var anyAddress = false;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var value) && value is > 0 and < 65536:
            port = value; i++; break;
        case "--repo" when i + 1 < args.Length:
            repo = Path.GetFullPath(args[++i]); break;
        case "--parent" when i + 1 < args.Length && int.TryParse(args[i + 1], out var pid) && pid > 0:
            parent = pid; i++; break;
        case "--runners":
            runners = true; break;
        case "--own-runner":
            ownRunner = true; break;
        case "--any-address":
            anyAddress = true; break;
        default:
            Console.Error.WriteLine($"Unknown argument '{args[i]}'. Usage: Kugg.Server [--port <port>] [--repo <path>] [--runners [--own-runner]] [--any-address]");
            return 2;
    }
}

var ingressHost = Environment.GetEnvironmentVariable("KUGG_INGRESS_HOST");
if (!DashboardServer.ValidIngress(ingressHost, anyAddress, !runners || ownRunner))
{
    Console.Error.WriteLine("KUGG_INGRESS_HOST requires one DNS name, --any-address and external runners only.");
    return 2;
}

// Only the server connects to the database. Never pass its credentials to a child process.
var connection = Environment.GetEnvironmentVariable("ConnectionStrings__kugg");
Environment.SetEnvironmentVariable("ConnectionStrings__kugg", null);
Environment.SetEnvironmentVariable("ConnectionStrings__postgres", null);
if (connection != null && (!runners || ownRunner || string.IsNullOrWhiteSpace(connection) ||
    string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KUGG_FACTORY_HOME"))))
{
    Console.Error.WriteLine("PostgreSQL requires an explicit KUGG_FACTORY_HOME, --runners and external workers.");
    return 2;
}
if (connection == null && File.Exists(BoardStorage.Marker))
{
    Console.Error.WriteLine("This factory uses PostgreSQL. Supply ConnectionStrings__kugg.");
    return 2;
}
PostgresStorage? postgres;
try { postgres = connection == null ? null : PostgresStorage.UsePostgres(connection); }
catch (Exception error) when (error is not OutOfMemoryException)
{
    Console.Error.WriteLine($"PostgreSQL startup failed ({error.GetType().Name}). Check connectivity, schema and the factory home binding.");
    return 2;
}
using var database = postgres;

// Only an attached checkout selects a workspace at startup.
var inRepository = Directory.Exists(Path.Combine(repo, ".git")) || File.Exists(Path.Combine(repo, ".git"));
var started = FirstStart.Prepare(inRepository ? repo : null);
if (!inRepository || WorkspaceRepos.WorkspaceOf(repo) == null) repo = started?.Folder ?? Workspaces.Root;

using var stop = new CancellationTokenSource();
if (parent.HasValue) _ = DashboardServer.StopWithParentAsync(parent.Value, stop);
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
// SIGTERM (Aspire, a container, a service manager) stops it as cleanly as Ctrl+C.
using var terminate = System.Runtime.InteropServices.PosixSignalRegistration.Create(
    System.Runtime.InteropServices.PosixSignal.SIGTERM, context => { context.Cancel = true; stop.Cancel(); });

var server = new DashboardServer(port, repo)
{
    AllWorkspaces = Workspaces.All,
    OwnRunner = !runners || ownRunner,
    AnyAddress = anyAddress,
    IngressHost = ingressHost,
    // OpenTelemetry to Aspire's dashboard when it runs this (it sets OTEL_* in the environment), and /health.
    ConfigureHost = builder =>
    {
        builder.Configuration.AddEnvironmentVariables();
        // What goes wrong is also said on the console: a container's log is where its owner looks first.
        builder.Logging.AddSimpleConsole(console => console.SingleLine = true);
        builder.Logging.AddFilter<ConsoleLoggerProvider>(null, LogLevel.Warning);
        builder.AddServiceDefaults();
        // Ready only while the boards and cards can be written: a volume that is full or read-only fails every card.
        var checks = builder.Services.AddHealthChecks().AddCheck("home", HomeIsWritable);
        if (database != null)
            checks.AddCheck("cards", () => database.Ready() ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy());
    },
    ConfigureApp = app => app.MapDefaultEndpoints(),
};
try
{
    var serving = await server.StartAsync(stop.Token);
    Console.WriteLine($"Kugg on {server.Url} (MCP: {server.Url.TrimEnd('/')}{DashboardServer.McpPath}). Ctrl+C to stop.");
    await serving;
    return 0;
}
catch (Exception e) when (e is DashboardListenException or InvalidOperationException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

static async Task<int> ProbeAsync(string[] options)
{
    var port = options is ["--port", var named] && int.TryParse(named, out var value) ? value : DashboardAddress.DefaultPort;
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
    try
    {
        using var answer = await http.GetAsync($"http://localhost:{port}/health");
        return answer.IsSuccessStatusCode ? 0 : 1;
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return 1; }
}

static HealthCheckResult HomeIsWritable()
{
    try
    {
        Directory.CreateDirectory(KuggHome.Directory);
        var probe = Path.Combine(KuggHome.Directory, $".health-{Guid.NewGuid():N}");
        File.WriteAllBytes(probe, []);
        File.Delete(probe);
        return HealthCheckResult.Healthy();
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        return HealthCheckResult.Unhealthy($"Kugg's folder {KuggHome.Directory} cannot be written: {e.Message}", e);
    }
}
