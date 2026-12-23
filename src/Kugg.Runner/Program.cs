using Kugg.Features.Agents;
using Kugg.Features.Harnesses;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Observability;
using Kugg.Infrastructure.Processes;

// A runner for a Kugg server that hands out its cards' steps (Kugg.Server --runners):
//   Kugg.Runner [--server <url>] [--repo <path>]... [--team] [--log <file>]
//   Kugg.Runner register [<path>]
// --log writes what it says to a file instead of the terminal: for a worker started in the background.
// Without --team it is your own runner: it takes the cards you started (by the name your checkouts
// commit under). With --team it takes the cards handed to the team, and nobody's own.
// It works in this machine's own Kugg folder (KUGG_FACTORY_HOME, else the user's), in the
// checkouts its workspaces list, those registered with `register` and those named with --repo, with
// the agent CLIs installed here.
// With OTEL_EXPORTER_OTLP_ENDPOINT set it exports its spans, metrics and log there: the agents' time, tokens and cost.
// It stops on Ctrl+C or SIGTERM; a step it was running is offered to a runner again when its lease runs out.

if (args.Length >= 1 && string.Equals(args[0], "register", StringComparison.OrdinalIgnoreCase))
{
    if (args.Length > 2)
    {
        Console.Error.WriteLine("Usage: Kugg.Runner register [<path>]");
        return 2;
    }
    var target = Path.GetFullPath(args.Length == 2 ? args[1] : Directory.GetCurrentDirectory());
    if (!Directory.Exists(target))
    {
        Console.Error.WriteLine($"Folder not found: {target}");
        return 1;
    }
    var git = new GitCli(new ProcessRunner());
    var top = await git.RunAsync(target, "rev-parse --show-toplevel", CancellationToken.None);
    if (!top.Succeeded || string.IsNullOrWhiteSpace(top.Output))
    {
        Console.Error.WriteLine($"Not a Git repository: {target}");
        return 1;
    }
    var repo = RepoRegistry.TryRememberForRunner(top.Output.Trim(), RepoRegistry.FilePath);
    if (repo == null)
    {
        Console.Error.WriteLine("Remove query parameters and fragments from the Git remote before sharing it.");
        return 1;
    }
    Console.WriteLine($"Registered {repo.Name} ({repo.Path}) for Kugg runner.");
    return 0;
}

var server = "http://localhost:5171/";
var checkouts = new List<string>();
var team = false;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--server" when i + 1 < args.Length && Uri.TryCreate(args[i + 1], UriKind.Absolute, out var url) && url.Scheme is "http" or "https":
            server = url.ToString().TrimEnd('/') + "/"; i++; break;
        case "--repo" when i + 1 < args.Length && Directory.Exists(args[i + 1]):
            checkouts.Add(Path.GetFullPath(args[++i])); break;
        case "--team":
            team = true; break;
        case "--log" when i + 1 < args.Length:
            Console.SetOut(new StreamWriter(args[++i], append: true) { AutoFlush = true });
            Console.SetError(Console.Out);
            break;
        default:
            Console.Error.WriteLine($"Unknown or invalid argument '{args[i]}'. Usage: Kugg.Runner [--server <url>] [--repo <path>]... [--team] [--log <file>] | register [<path>]");
            return 2;
    }
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
using var terminate = System.Runtime.InteropServices.PosixSignalRegistration.Create(
    System.Runtime.InteropServices.PosixSignal.SIGTERM, context => { context.Cancel = true; stop.Cancel(); });

var processes = new ProcessRunner();
var clis = AgentCli.Supported.Where(tool => processes.Locate(tool) != null).ToList();
if (clis.Count == 0)
{
    Console.Error.WriteLine($"No agent CLI ({string.Join(", ", AgentCli.Supported)}) is installed here, so this runner can run nothing.");
    return 1;
}
Directory.CreateDirectory(KuggHome.Directory);
using var http = ServerAccess.CreateClient(new Uri(server));
http.Timeout = RunnerLimits.ClientTimeout;
http.MaxResponseContentBufferSize = RunnerLimits.MaxTransferBytes;
using var telemetry = RunnerTelemetry.Start(Environment.GetEnvironmentVariable, Console.Out, team ? "team" : "standalone");
Console.WriteLine($"Kugg {(team ? "team runner" : "runner")} for {server} with {string.Join(", ", clis)}, in {KuggHome.Directory}. Ctrl+C to stop.");
await new RemoteRunner(http, server, processes, telemetry.Logger)
{ Checkouts = checkouts, Team = team, Clones = new(processes), Probe = new HarnessProbe(processes, TimeProvider.System) }.RunAsync(stop.Token);
return 0;
