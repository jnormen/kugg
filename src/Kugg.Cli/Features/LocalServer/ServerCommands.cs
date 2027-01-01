using System.ComponentModel;
using Kugg.Cli.Features.Jobs;
using Kugg.Cli.Features.Mcp;
using Kugg.Cli.Infrastructure.Client;
using Kugg.Cli.Infrastructure.Shell;
using Kugg.Cli.Infrastructure.Ui;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Observability;
using Kugg.Infrastructure.Processes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Kugg.Cli.Features.LocalServer;

public sealed class DashboardSettings : CommandSettings
{
    [CommandArgument(0, "[TARGET]")]
    [Description("Remember this Kugg server for the dashboard, CLI and MCP. Use local to switch back.")]
    public string? Target { get; init; }

    [CommandOption("--no-open")]
    [Description("Print the dashboard URL without opening a browser.")]
    public bool NoOpen { get; init; }

    [CommandOption("--server <URL>")]
    [Description("Override configured Kugg server URL.")]
    public string? Server { get; init; }

    [CommandOption("--port <PORT>")]
    [Description("Override local server port.")]
    public int? Port { get; init; }
}

public sealed class DashboardCommand : AsyncCommand<DashboardSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, DashboardSettings settings, CancellationToken ct)
    {
        var console = AnsiConsole.Console;
        if (settings.Target != null && settings.Server != null)
        {
            KuggTheme.Error(console, "Choose a saved target or a one-time --server override.");
            return 1;
        }
        string serverUrl;
        if (settings.Target == null && (settings.Server != null || settings.Port != null))
        {
            using var http = ServerConnection.CreateHttpClient();
            var connected = await ServerConnection.ConnectAsync(console, http, settings.Server, settings.Port, ct, requireCurrentBuild: true);
            if (connected.Client == null) return 1;
            serverUrl = connected.ServerUrl;
        }
        else
        {
            var config = KuggConfig.Load();
            if (settings.Target != null) config = config.WithTarget(settings.Target, settings.Port);
            if (await ServerCommand.SelectAsync(console, config, ct, save: settings.Target != null) != 0) return 1;
            serverUrl = config.ResolveServerUrl();
        }
        if (!KuggTheme.InShell && (settings.Target != null || !settings.NoOpen))
            await KuggInteractiveShell.EnsureFirstRunSetupAsync(console);

        var url = KuggConfig.DisplayUrl(serverUrl);
        KuggTheme.Success(console, $"Dashboard: [{KuggTheme.CyanHex}]{Markup.Escape(url)}[/]");
        if (!settings.NoOpen)
            LiveCardWatcher.OpenBrowser(url);
        return 0;
    }
}

public sealed class StartSettings : CommandSettings
{
    [CommandOption("--port <PORT>")]
    [Description("Local port to run Kugg on (default 5171).")]
    public int? Port { get; init; }
}

public sealed class StartCommand : AsyncCommand<StartSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, StartSettings settings, CancellationToken ct)
    {
        var console = AnsiConsole.Console;
        var config = KuggConfig.Load();
        var port = settings.Port ?? config.Port;
        var url = KuggConfig.LocalUrl(port);

        using var http = ServerConnection.CreateHttpClient();
        var git = await KuggServerClient.DetectGitContextAsync(Environment.CurrentDirectory, ct);
        var ensured = await KuggLocalHost.EnsureRunningAsync(http, url, git.Root, cancellationToken: ct, requireCurrentBuild: true);
        if (!ensured.Ready)
        {
            KuggTheme.Error(console, Markup.Escape(ensured.Error ?? "Could not start local Kugg server."));
            return 1;
        }

        var display = KuggConfig.DisplayUrl(url);
        if (ensured.Runtime != null) KuggTheme.Info(console, Markup.Escape($"{ensured.Runtime} · local runner"));
        var verb = ensured.StartedNow ? "Started" : "Already running";
        KuggTheme.Success(console, $"{verb}: [{KuggTheme.CyanHex}]{Markup.Escape(display)}[/] [{KuggTheme.MutedHex}](v{Markup.Escape(ensured.Version ?? "?")}, MCP: {Markup.Escape(display)}/mcp)[/]");
        return 0;
    }
}

public sealed class DownSettings : CommandSettings
{
    [CommandOption("--port <PORT>")]
    [Description("Local port of the Kugg server to stop.")]
    public int? Port { get; init; }
}

public sealed class DownCommand : AsyncCommand<DownSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, DownSettings settings, CancellationToken ct)
    {
        var console = AnsiConsole.Console;
        var config = KuggConfig.Load();
        var url = KuggConfig.LocalUrl(settings.Port ?? config.Port);
        var port = new Uri(url).Port;
        Directory.CreateDirectory(KuggHome.Directory);
        await using var serverLock = await KuggLocalHost.AcquireServerLockAsync(KuggHome.Directory, port, ct);
        if (serverLock == null)
        {
            KuggTheme.Error(console, "Timed out waiting for another local server operation.");
            return 1;
        }

        using var http = ServerConnection.CreateHttpClient();
        var instance = await KuggLocalHost.ReadInstanceAsync(http, url, ct);
        bool stopped;
        if (instance == null || instance.Session.HasValue)
        {
            try
            {
                var runtime = instance != null || LocalContainer.HasSavedEngine(port)
                    ? await LocalContainer.FindAsync(port, ct) : null;
                if (instance?.Session is Guid session)
                {
                    var id = await runtime!.OwnedIdAsync(session, ct)
                        ?? throw new InvalidOperationException("This container belongs to a different Kugg installation.");
                    await runtime.StopAsync(id, ct);
                }
                else if (runtime == null || !await runtime.StopUnresponsiveAsync(null, ct))
                {
                    KuggTheme.Info(console, $"No local Kugg server is running on {Markup.Escape(KuggConfig.DisplayUrl(url))}.");
                    return 0;
                }
                stopped = true;
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or Win32Exception)
            {
                KuggTheme.Error(console, Markup.Escape(error.Message));
                return 1;
            }
        }
        else
            stopped = instance.Managed == true && instance.HomeDirectory == KuggHome.Directory
                && await KuggLocalHost.StopLocalAsync(http, url, ct);
        if (stopped)
            KuggTheme.Success(console, $"Stopped local Kugg server on [{KuggTheme.SkyHex}]{Markup.Escape(KuggConfig.DisplayUrl(url))}[/]. Boards and cards stay on disk.");
        else
            KuggTheme.Error(console, $"Could not stop Kugg server on {Markup.Escape(KuggConfig.DisplayUrl(url))}.");
        return stopped ? 0 : 1;
    }
}

public sealed class ServeSettings : CommandSettings
{
    [CommandOption("--cli-managed", IsHidden = true)]
    public bool CliManaged { get; init; }

    [CommandOption("--port <PORT>")]
    [Description("Port to listen on (default 5171).")]
    public int? Port { get; init; }

    [CommandOption("--repo <PATH>")]
    [Description("Initial Git repository path to register.")]
    public string? Repo { get; init; }

    [CommandOption("--log <PATH>")]
    [Description("Optional log file path (used by detached background startup).")]
    public string? LogPath { get; init; }

    [CommandOption("--parent <PID>")]
    [Description("Stop automatically when the given parent process exits.")]
    public int? ParentPid { get; init; }

    [CommandOption("--runners")]
    [Description("Accept remote runners instead of running cards only in-process.")]
    public bool Runners { get; init; }

    [CommandOption("--own-runner")]
    [Description("Also run cards in-process when --runners is enabled.")]
    public bool OwnRunner { get; init; }

    [CommandOption("--any-address")]
    [Description("Listen behind a configured TLS ingress with identity and external runners.")]
    public bool AnyAddress { get; init; }

    [CommandOption("--open")]
    [Description("Open the dashboard in a browser once listening.")]
    public bool Open { get; init; }
}

public sealed class ServeCommand : AsyncCommand<ServeSettings>
{
    private const string GitMarker = ".git";

    public override async Task<int> ExecuteAsync(CommandContext context, ServeSettings settings, CancellationToken ct)
    {
        var config = KuggConfig.Load();
        var port = settings.Port ?? config.Port;
        var repo = string.IsNullOrWhiteSpace(settings.Repo) ? Environment.CurrentDirectory : Path.GetFullPath(settings.Repo);

        var logWriter = OpenLogWriter(settings.LogPath);
        try
        {
            return await RunServerAsync(port, repo, settings, logWriter, ct);
        }
        catch (DashboardListenException ex)
        {
            if (logWriter is not null) await logWriter.WriteLineAsync($"[{DateTimeOffset.Now:O}] ERROR: {ex.Message}");
            else KuggTheme.Error(AnsiConsole.Console, Markup.Escape(ex.Message));
            return 1;
        }
        finally
        {
            if (logWriter is not null) await logWriter.DisposeAsync();
        }
    }

    private static async Task<int> RunServerAsync(int port, string repo, ServeSettings settings, StreamWriter? logWriter, CancellationToken ct)
    {
        var gitMarkerPath = Path.Combine(repo, GitMarker);
        var inRepository = Directory.Exists(gitMarkerPath) || File.Exists(gitMarkerPath);
        var started = FirstStart.Prepare(inRepository ? repo : null);
        if (!inRepository || WorkspaceRepos.WorkspaceOf(repo) == null) repo = started?.Folder ?? Workspaces.Root;

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (settings.ParentPid is > 0) _ = DashboardServer.StopWithParentAsync(settings.ParentPid.Value, stop);

        ConsoleCancelEventHandler onCancel = (_, args) => { args.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += onCancel;
        using var terminate = System.Runtime.InteropServices.PosixSignalRegistration.Create(
            System.Runtime.InteropServices.PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; stop.Cancel(); });

        try
        {
            var server = BuildServer(port, repo, settings, logWriter);
            var serving = await server.StartAsync(stop.Token);
            var url = server.Url.TrimEnd('/');
            var bannerLine = $"Kugg serving on {url} (MCP: {url}{DashboardServer.McpPath}). Ctrl+C to stop.";
            if (logWriter is not null) await logWriter.WriteLineAsync($"[{DateTimeOffset.Now:O}] {bannerLine}");
            else AnsiConsole.Console.MarkupLine($"[{KuggTheme.GoodHex}]✓[/] {Markup.Escape(bannerLine)}");

            if (settings.Open)
                LiveCardWatcher.OpenBrowser(url);

            await serving;
            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static DashboardServer BuildServer(int port, string repo, ServeSettings settings, StreamWriter? logWriter) =>
        new(port, repo)
        {
            CliManaged = settings.CliManaged,
            AllWorkspaces = Workspaces.All,
            OwnRunner = !settings.Runners || settings.OwnRunner,
            AnyAddress = settings.AnyAddress,
            IngressHost = Environment.GetEnvironmentVariable("KUGG_INGRESS_HOST"),
            Output = logWriter ?? Console.Out,
            ReportFailure = msg => (logWriter ?? Console.Error).WriteLine(msg),
            ConfigureHost = builder =>
            {
                builder.Configuration.AddEnvironmentVariables();
                if (logWriter is null)
                {
                    builder.Logging.AddSimpleConsole(c => c.SingleLine = true);
                    builder.Logging.AddFilter<ConsoleLoggerProvider>(null, LogLevel.Warning);
                }
                else
                {
                    builder.Logging.ClearProviders();
                }
                builder.AddServiceDefaults();
                builder.Services.AddHealthChecks().AddCheck("home", HomeIsWritable);
            },
            ConfigureApp = app => app.MapDefaultEndpoints(),
        };

    private static StreamWriter? OpenLogWriter(string? logPath)
    {
        if (string.IsNullOrWhiteSpace(logPath)) return null;
        if (Path.GetDirectoryName(logPath) is { Length: > 0 } dir)
            Directory.CreateDirectory(dir);
        return new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            AutoFlush = true,
        };
    }

    private static HealthCheckResult HomeIsWritable()
    {
        try
        {
            Directory.CreateDirectory(KuggHome.Directory);
            var probe = Path.Combine(KuggHome.Directory, $".health-{Guid.NewGuid():N}");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return HealthCheckResult.Unhealthy(ex.Message);
        }
    }
}

public sealed class ConnectSettings : CommandSettings
{
    [CommandArgument(0, "<TARGET>")]
    [Description("Remote Kugg server URL (http:// or https://), or 'local' to switch back to local auto-start.")]
    public string Target { get; init; } = "";

    [CommandOption("--port <PORT>")]
    [Description("When switching to 'local', optionally set the default local port.")]
    public int? Port { get; init; }
}

public sealed class ConnectCommand : AsyncCommand<ConnectSettings>
{
    public override Task<int> ExecuteAsync(CommandContext context, ConnectSettings settings, CancellationToken ct) =>
        ServerCommand.SelectAsync(AnsiConsole.Console, KuggConfig.Load().WithTarget(settings.Target, settings.Port), ct);
}

public sealed class StatusSettings : CommandSettings
{
    [CommandOption("--server <URL>")]
    [Description("Override configured Kugg server URL.")]
    public string? Server { get; init; }
}

public sealed class StatusCommand : AsyncCommand<StatusSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, StatusSettings settings, CancellationToken ct)
    {
        var console = AnsiConsole.Console;
        var config = KuggConfig.Load();
        var url = config.ResolveServerUrl(settings.Server);
        var display = KuggConfig.DisplayUrl(url);
        var mode = config.AutoStart(settings.Server) ? "local · Docker / Podman" : "configured server";

        if (!KuggTheme.InShell) KuggBanner.WriteCompact(console, display);

        using var http = ServerConnection.CreateHttpClient();
        var instance = await KuggLocalHost.ReadInstanceAsync(http, url, ct);
        var version = instance?.Version;

        var grid = new Grid().AddColumn().AddColumn();
        grid.AddRow($"[{KuggTheme.MutedHex}]Target[/]", $"[{KuggTheme.CyanHex}]{Markup.Escape(display)}[/] [{KuggTheme.MutedHex}]({mode})[/]");
        grid.AddRow($"[{KuggTheme.MutedHex}]Server[/]", version is not null
            ? $"[{KuggTheme.GoodHex}]● Online[/] [{KuggTheme.MutedHex}](v{Markup.Escape(version)})[/]"
            : $"[{KuggTheme.WarnHex}]○ Stopped / unreachable[/]");

        if (settings.Server == null)
            grid.AddRow("Personal runner", config.AutoStart()
                ? PersonalRunner.Describe(instance != null, PersonalRunner.IsRunning(KuggHome.Directory, instance?.Session))
                : !config.AllowsRunner(url) ? "Off · manage with kugg server"
                : PersonalRunner.IsRunning(PersonalRunner.RemoteHome(url), null) ? "Running · manage with kugg server"
                : "Not running · start it with kugg dashboard");
        if (version is not null)
            await AppendBoardsRowAsync(grid, http, url, ct);

        grid.AddRow($"[{KuggTheme.MutedHex}]Data[/]", $"[{KuggTheme.MutedHex}]{Markup.Escape(KuggHome.Directory)}[/]");
        console.Write(grid);
        console.WriteLine();

        console.MarkupLine($"[bold {KuggTheme.PurpleHex}]MCP & /factory skill[/]");
        foreach (var state in KuggMcpSetup.Inspect(KuggConfig.DefaultHome))
        {
            var line = $"[{KuggTheme.SkyHex}]{state.Client.Name}[/]  [{KuggTheme.MutedHex}]{state.Summary}[/]";
            if (state is { Found: true, Connected: true }) KuggTheme.Success(console, line);
            else if (state.Connected) KuggTheme.Warn(console, line);
            else KuggTheme.Info(console, state.Found ? $"{line} [{KuggTheme.MutedHex}](kugg init --cli {state.Client.Id})[/]" : line);
        }
        foreach (var check in KuggMcpSetup.CheckLauncher(KuggConfig.DefaultHome))
        {
            if (check.Ok) KuggTheme.Success(console, $"[{KuggTheme.SkyHex}]{Markup.Escape(check.Target)}[/]  [{KuggTheme.MutedHex}]{Markup.Escape(check.Detail)}[/]");
            else KuggTheme.Warn(console, $"{Markup.Escape(check.Target)}  [{KuggTheme.MutedHex}]{Markup.Escape(check.Detail)}[/]");
        }
        return 0;
    }

    private static async Task AppendBoardsRowAsync(Grid grid, HttpClient http, string url, CancellationToken ct)
    {
        try
        {
            var client = new KuggServerClient(http, url);
            var snap = await client.GetBoardsAsync(cancellationToken: ct);
            var allCards = snap.SafeRepos.SelectMany(board => board.SafeJobs).ToList();
            var active = allCards.Count(card => CardInspection.IsActive(card.Job));
            var waiting = allCards.Count(card => string.Equals(card.Job.Stage, Stage.NeedsHuman, StringComparison.OrdinalIgnoreCase));
            var waitingNote = waiting > 0 ? $" · [{KuggTheme.WarnHex}]{waiting} needs you[/]" : "";
            grid.AddRow($"[{KuggTheme.MutedHex}]Boards[/]", $"{snap.SafeRepos.Count} board(s) · {active} active card(s){waitingNote}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Non-fatal: server version already succeeded.
        }
    }
}

public sealed class RunnerSettings : CommandSettings
{
    [CommandOption("--server <URL>")]
    [Description("Shared Kugg server URL to pull steps from (defaults to configured server).")]
    public string? Server { get; init; }

    [CommandOption("--repo <PATH>")]
    [Description("Additional local repository checkout path(s) to expose to this runner.")]
    public string[] Repos { get; init; } = [];

    [CommandOption("--team")]
    [Description("Claim team-assigned cards instead of personal cards.")]
    public bool Team { get; init; }

    [CommandOption("--concurrency <N>")]
    [Description("Maximum concurrent steps (unlimited by default).")]
    public int? Concurrency { get; init; }
}

public sealed class RunnerCommand : AsyncCommand<RunnerSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, RunnerSettings settings, CancellationToken ct)
    {
        var console = AnsiConsole.Console;
        var config = KuggConfig.Load();
        var serverUrl = config.ResolveServerUrl(settings.Server);
        var display = KuggConfig.DisplayUrl(serverUrl);

        KuggTheme.Info(console, $"Starting Kugg worker against [{KuggTheme.CyanHex}]{Markup.Escape(display)}[/] (Ctrl+C to stop)...");

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ConsoleCancelEventHandler onCancel = (_, args) => { args.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += onCancel;
        using var terminate = System.Runtime.InteropServices.PosixSignalRegistration.Create(
            System.Runtime.InteropServices.PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; stop.Cancel(); });

        try
        {
            using var telemetry = RunnerTelemetry.Start(Environment.GetEnvironmentVariable, Console.Out, settings.Team ? "team" : "personal");
            using var http = ServerConnection.CreateHttpClient();
            var processes = new Kugg.Infrastructure.Processes.ProcessRunner();
            var runner = new RemoteRunner(http, serverUrl, processes, telemetry.Logger)
            {
                Probe = new Kugg.Features.Harnesses.HarnessProbe(processes, TimeProvider.System),
                Checkouts = [.. settings.Repos.Select(Path.GetFullPath)],
                Team = settings.Team,
                Clones = new(processes),
                MaxConcurrentSteps = settings.Concurrency is int limit ? Math.Max(1, limit) : null,
            };

            await runner.RunAsync(stop.Token);
            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }
}

public sealed class McpSettings : CommandSettings
{
    [CommandOption("--server <URL>")]
    [Description("Optional Kugg server URL override for this MCP session.")]
    public string? Server { get; init; }
}

/// <summary>Stdio MCP server bridge used by Claude Code, Copilot CLI and Codex (never writes banners to stdout).</summary>
public sealed class McpCommand : AsyncCommand<McpSettings>
{
    public override Task<int> ExecuteAsync(CommandContext context, McpSettings settings, CancellationToken ct)
    {
        var bridge = McpStdioBridge.CreateDefault(settings.Server);
        return bridge.RunAsync(Console.In, Console.Out, Console.Error, ct);
    }
}

public sealed class VersionCommand : Command
{
    public override int Execute(CommandContext context, CancellationToken ct)
    {
        var config = KuggConfig.Load();
        KuggBanner.Write(AnsiConsole.Console, KuggConfig.DisplayUrl(config.ResolveServerUrl()));
        return 0;
    }
}
