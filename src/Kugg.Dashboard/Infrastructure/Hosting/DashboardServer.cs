using System.Collections.Specialized;
using Microsoft.Extensions.Hosting;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Kugg.Dashboard.Features.Access;
using Kugg.Dashboard.Features.Agents;
using Kugg.Dashboard.Features.Boards;
using Kugg.Dashboard.Features.Connections;
using Kugg.Dashboard.Features.Decisions;
using Kugg.Dashboard.Features.Guide;
using Kugg.Dashboard.Features.Insights;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Dashboard.Features.Memory;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Features.Skills;
using Kugg.Dashboard.Features.WorkspaceFolders;
using Kugg.Dashboard.Infrastructure.Mcp;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.CardExecution;
using Kugg.Features.Decisions;
using Kugg.Features.Harnesses;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Features.Connections;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using RunnerLimits = Kugg.Features.Runners.RunnerLimits;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Infrastructure.Hosting;

/// <summary>
/// The factory dashboard: one embedded HTML page plus a small JSON API, served locally or behind a configured TLS ingress.
/// One server shows every repo in <see cref="RepoRegistry"/>, so several orchestrators in several
/// terminals feed one board. <c>/api/boards</c> returns each repo's board.json, whether each job's
/// orchestrator is alive, and the job's markdown files with their verdict tone; <c>/api/file</c>
/// returns one of those files or a run's log, and <c>/api/diff</c> what a job changes in the code.
/// File reads are confined to the jobs folder, so the page cannot be used to read anything else on disk.
/// The <c>/api/workspace/*</c> requests change something (answer or start a card, ask an agent, save a
/// skill or an agent) and are accepted only from this page: same origin plus a header a foreign
/// page cannot send.
/// </summary>
public sealed partial class DashboardServer(int port, string workspaceRepo)
{
    private const string RunnerTakePath = "/api/runner/take";
    private readonly TaskCompletionSource _runnerReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private const double MaxIdleTickMilliseconds = 1000;
    private static readonly TimeSpan TestRunnerPulse = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan OwnRunnerPulse = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(5);

    /// <summary>The port the dashboard is served on unless <c>--port</c> names another. The links in
    /// a board's README and in the handbook are written for it.</summary>
    public const int DefaultPort = DashboardAddress.DefaultPort;

    /// <summary>The exact DNS name of a TLS-terminating ingress that preserves Host.</summary>
    public string? IngressHost { get; init; }

    public string Url => IngressHost is null ? $"http://localhost:{port}/" : $"https://{IngressHost}/";

    /// <summary>Stop the hosted dashboard when the process that owns it exits, including a killed test runner.</summary>
    public static async Task StopWithParentAsync(int parent, CancellationTokenSource stop)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(parent);
            await process.WaitForExitAsync(stop.Token);
        }
        catch (ArgumentException) { /* already gone */ }
        catch (OperationCanceledException) { return; }
        await stop.CancelAsync();
    }

    internal Func<IReadOnlyList<RegisteredRepo>> RegisteredRepositories { get; init; } = RepoRegistry.All;

    /// <summary>Workspaces shown besides those of the repositories here. The CLI and Kugg.Server show every
    /// workspace in the factory folder; a test shows only what it made.</summary>
    public Func<IReadOnlyList<WorkspaceInfo>> AllWorkspaces { get; init; } = () => [];

    /// <summary>The build that serves: cards started from the page run on its engine, so a command
    /// from another build must not take this dashboard for its own. It is the version of the program
    /// that hosts this library.</summary>
    internal static string CurrentVersion { get; } = VersionOf(Assembly.GetEntryAssembly() ?? typeof(DashboardServer).Assembly);
    internal static Guid DashboardBuild { get; } = typeof(DashboardServer).Module.ModuleVersionId;

    private static string VersionOf(Assembly assembly) =>
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? assembly.GetName().Version?.ToString() ?? "";

    internal bool CliManaged { get; init; }
    internal string? LocalKey { get; init; } = Environment.GetEnvironmentVariable("KUGG_LOCAL_KEY");
    internal Guid? LocalSession { get; init; } = ConfiguredSession;
    internal static Guid? ConfiguredSession =>
        Guid.TryParseExact(Environment.GetEnvironmentVariable("KUGG_LOCAL_SESSION"), "N", out var id) ? id : null;
    internal string Version { get; init; } = CurrentVersion;

    /// <summary>A server on the owner's computer that answers only pages opened with its key.</summary>
    private bool OpenedWithKey => IngressHost == null && LocalSession.HasValue && LocalKey != null;
    internal CredentialStore Credentials { get; init; } = new();
    internal ConnectionPreview Connections { get; init; } = ConnectionPreview.Local;

    /// <summary>What a host adds to the dashboard's own services before it starts: Kugg.Server
    /// adds Aspire's service defaults (OpenTelemetry, health checks). The CLI adds nothing.</summary>
    public Action<WebApplicationBuilder>? ConfigureHost { get; init; }

    /// <summary>Endpoints a host adds beside the page and MCP, such as health checks.</summary>
    public Action<WebApplication>? ConfigureApp { get; init; }

    /// <summary>Where a card started from the page says how it went.</summary>
    internal TextWriter Output { get; init; } = Console.Out;

    /// <summary>How the host tells that a card started from the page failed.</summary>
    internal Action<string> ReportFailure { get; init; } = Console.Error.WriteLine;

    /// <summary>How long a background dashboard waits after its last tab closed: long enough for a reload.</summary>
    internal TimeSpan TabGrace { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>The header a stop request must carry. A page on another site cannot send it without
    /// a preflight this server never answers, so only local tools can stop the dashboard.</summary>
    public const string StopHeader = "X-Kugg-Dashboard";

    /// <summary>What the cards this server runs are cancelled by: the caller's token (Ctrl+C, the
    /// process ending), not a <c>POST /api/stop</c>. A stop frees the port at once, and a card that runs
    /// here goes on until it ends, so a newer dashboard can take the port without stopping it.</summary>
    private BoardIndex? _index;
    private readonly IHttpContextAccessor _caller = new HttpContextAccessor();
    private BoardIndex? _requestIndex;
    private DashboardContext? _context;
    private CardRuns? _cardRuns;
    private WorkspacesApi? _workspaces;
    private CardsApi? _cards;
    private CardFilesApi? _files;
    private GuideApi? _guide;
    private BoardEditorApi? _editor;
    private SkillsApi? _skills;
    private AgentScheduler? _scheduler;

    /// <summary>What runs the cards' agents instead of an agent CLI on this machine: a test's own.</summary>
    internal IAgentRunner? Agents { get; init; }

    /// <summary>How many seconds a card made over MCP is watched before its first turn is given. A test sets 0.</summary>
    internal int FirstLookSeconds { get; init; } = 5;

    /// <summary>Bind the container listener. Limit access to the local host or a trusted private ingress.</summary>
    public bool AnyAddress { get; init; }

    /// <summary>Also run an in-process runner for this server, in its own Kugg folder, so one program
    /// on one machine both keeps the cards and does their work through the same queue a shared server
    /// and separate runners use. Set to false for a headless server that hands all steps to external runners.</summary>
    public bool OwnRunner { get; init; } = true;

    private RunnerQueue? _queue;

    /// <summary>The steps that wait for a runner. Every server uses the same queue.</summary>
    internal RunnerQueue Queue => _queue ??= new(Runs.Token, RunnerClock, CleanupDirectory) { Lease = RunnerLease, ExternalRunnersOnly = !OwnRunner, AddedHarnesses = AddedHarnesses };

    internal string? CleanupDirectory { get; init; }

    private static IReadOnlyList<string> AddedHarnesses() => HarnessSettings.AddedIn(HarnessSettings.DefaultFile);

    internal TimeProvider RunnerClock { get; init; } = TimeProvider.System;

    /// <summary>How long a runner keeps a step without a pulse.</summary>
    internal TimeSpan RunnerLease { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>The cards an agent CLI starts, answers and waits for; set when the server starts serving.</summary>
    private McpCards? AgentCards { get; set; }

    /// <summary>Every board this dashboard shows, and their cards: see <see cref="BoardIndex"/>.</summary>
    internal BoardIndex Index => _index ??= new BoardIndex(workspaceRepo, RegisteredRepositories, AllWorkspaces);

    private BoardIndex RequestIndex => IngressHost == null ? Index : _requestIndex ??= new(workspaceRepo, RegisteredRepositories, AllWorkspaces)
    {
        Visibility = () => SharedIdentity.AccessFor(_caller.HttpContext).Workspaces
    };

    private DashboardContext Context => _context ??= new(Url, workspaceRepo, RequestIndex, IngressHost is null ? _localHosts : null);

    /// <summary>The cards this server runs; set when it starts serving.</summary>
    private CardRuns Runs => _cardRuns ?? throw new InvalidOperationException("The dashboard is not serving.");

    private WorkspacesApi WorkspacesApi => _workspaces ??= new(Context, Queue);
    private CardsApi CardsApi => _cards ??= new(Context, Runs, Agents, Queue, !OwnRunner);
    private CardFilesApi FilesApi => _files ??= new(Context);
    private GuideApi GuideApi => _guide ??= new(Context);
    private BoardEditorApi EditorApi => _editor ??= new(Context);
    private SkillsApi SkillsApi => _skills ??= new(Context, AnyAddress || !OwnRunner, Queue, () => SharedIdentity.Starter(_caller.HttpContext));

    /// <summary>The host's log (Aspire shows it); null until the server is built.</summary>
    private ILogger? _logger;

    private readonly string[] _localHosts = [$"localhost:{port}", $"127.0.0.1:{port}", $"[::1]:{port}"];
    private long _requests;
    private int _activeRequests;
    private bool _hasSeenTab;

    /// <summary>True once an agent CLI has used MCP: it calls back when its person answers, long after the last tab closed.</summary>
    private bool _servesAgents;

    /// <summary>Take the port and serve. The task this gives ends when serving does: when cancelled,
    /// after a <c>POST /api/stop</c>, or — with <paramref name="idleExit"/> — when no page has asked
    /// for anything for that long. An open browser tab holds a connection even when its timers are
    /// suspended. Once a tab has connected, closing the last tab shortens the grace period.
    /// Dashboard-owned jobs keep the server alive.</summary>
    /// <exception cref="DashboardListenException">The port is in use.</exception>
    public async Task<Task> StartAsync(CancellationToken cancellationToken, TimeSpan? idleExit = null)
    {
        if (!ValidIngress(IngressHost, AnyAddress, OwnRunner))
            throw new InvalidOperationException("KUGG_INGRESS_HOST requires one DNS name, --any-address and external runners only.");

        _cardRuns = new CardRuns(cancellationToken, Output, CardFailed, CardRunCrashed);
        var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _scheduler = new(AllWorkspaces, new(Queue, Agents, OwnRunner, ReportFailure), RunnerClock, stopping.Token, ReportFailure);
        var app = Build(stopping, idleExit is not null);
        // A runner can retry a lost response as soon as the listener binds.
        RestoreReportReceipts();
        try { await app.StartAsync(CancellationToken.None); }
        catch (IOException e)
        {
            stopping.Dispose();
            await app.DisposeAsync();
            throw new DashboardListenException($"Could not listen on {Url}: {e.Message}", e);
        }
        OfferInterruptedSteps();
        _runnerReady.SetResult();
        var ownRunner = OwnRunner
            ? RunOwnRunnerAsync(app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(Kugg.Features.Runners.RunnerOutputProvider.Category), stopping.Token)
            : Task.CompletedTask;
        return ServeAsync(app, stopping, idleExit, ownRunner);
    }

    /// <summary>The host's logging when it has any (Kugg.Server), else where the host reports failures.</summary>
    private ILogger? Listening => _logger is { } logger && logger.IsEnabled(LogLevel.Error) ? logger : null;

    private void CardFailed(string message)
    {
        if (Listening is { } logger) logger.CardFailed(message);
        else ReportFailure(message);
    }

    private void CardRunCrashed(Exception crash)
    {
        if (Listening is { } logger) logger.CardRunCrashed(crash);
        else ReportFailure($"The run of a card ended with an error after its runner had taken it: {crash}");
    }

    private void RequestFailed(HttpRequest request, Exception error)
    {
        if (Listening is { } logger) logger.RequestFailed(request.Method, request.Path, error);
        else ReportFailure($"{request.Method} {request.Path} failed: {error}");
    }

    private async Task RunOwnRunnerAsync(ILogger logger, CancellationToken token)
    {
        using var http = new HttpClient
        {
            Timeout = RunnerLimits.ClientTimeout,
            MaxResponseContentBufferSize = RunnerLimits.MaxTransferBytes,
        };
        var processes = new ProcessRunner();
        string[] checkouts = Directory.Exists(Path.Combine(workspaceRepo, ".git")) || File.Exists(Path.Combine(workspaceRepo, ".git"))
            ? [workspaceRepo] : [];
        // A test supplies its agent and checkouts independently of the shared registry.
        var runner = Agents is { } own
            ? new Kugg.Features.Runners.RemoteRunner(http, Url, processes, logger) { Agents = _ => own, Clis = [own.Tool], Checkouts = checkouts, RegistryPath = null, PulseEvery = TestRunnerPulse, TrackLocalExecution = Queue.TrackLocalExecution }
            : new Kugg.Features.Runners.RemoteRunner(http, Url, processes, logger) { Checkouts = checkouts, Probe = new Kugg.Features.Harnesses.HarnessProbe(processes, TimeProvider.System), PulseEvery = OwnRunnerPulse, TrackLocalExecution = Queue.TrackLocalExecution };
        await runner.RunAsync(token);
    }

    /// <summary>Go on with the cards whose step waited for a runner, or was with one, when the server
    /// last stopped: each offers that step again under the same ID. A card its owner stopped, one
    /// that failed and one that waits for an answer stay as they are.</summary>
    private void OfferInterruptedSteps()
    {
        // Best-effort startup recovery: a broken repository registry must not fail server startup or
        // report a card crash. A board that cannot be checked does not stop the boards after it, and
        // is logged: its interrupted cards otherwise wait unseen until someone resumes them by hand.
        IReadOnlyList<BoardSource> boards;
        try { boards = [.. Index.All().Where(board => board.BoardKey != null)]; }
        catch (Exception error) when (error is not OutOfMemoryException) { RecoverySkipped("(all boards)", error.Message); return; }
        foreach (var board in boards)
        {
            try { OfferBoardInterruptedSteps(board); }
            catch (Exception error) when (error is not OutOfMemoryException) { RecoverySkipped(board.Id, error.Message); }
        }
    }

    private void RestoreReportReceipts()
    {
        try
        {
            foreach (var board in Index.All())
            {
                try { Queue.RestoreReceipts(board.Open().Board.Read()); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
                {
                    RecoverySkipped(board.Id, e.Message);
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { RecoverySkipped("(all boards)", e.Message); }
    }

    private void RecoverySkipped(string board, string reason)
    {
        // Only to the server's log: nothing has failed that the person at a terminal started.
        if (Listening is { } logger) logger.RecoverySkipped(board, reason);
        else Console.Error.WriteLine($"Recovery skipped for {board}: {reason}");
    }

    private void OfferBoardInterruptedSteps(BoardSource board)
    {
        var cards = Index.CardsOn(board, out var unreadable);
        if (unreadable != null) RecoverySkipped(board.Id, unreadable);
        foreach (var card in cards)
        {
            var job = card.Job;
            try
            {
                if (CardStore.ReleaseOrphan(card.Store, job))
                    job = card.Store.Board.Find(job.Id);
                // Jobs cancelled by an earlier version still name the runner that had their step.
                else if (job is { Ended: not null, Assignment: not null })
                    job = card.Store.Board.UpdateJob(job.Id, ended => { if (ended.Ended != null) ended.Assignment = null; });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                RecoverySkipped(board.Id, error.Message);
                continue;
            }
            if (job == null || !ShouldReofferCard(job)) continue;
            Queue.RestoreTarget(job);
            _ = RestoreRunAsync(board, job, BoardTools.Reference(board, card));
        }
    }

    private async Task RestoreRunAsync(BoardSource board, Kugg.Domain.Cards.Card job, string reference)
    {
        try
        {
            var (refused, run) = await Runs.StartAsync(accepted => Kugg.Domain.Cards.Cards.ExecuteAsync(
                new(board.Repo.Path, board.BoardKey, reference) { Accepted = accepted, Agents = Agents, Steps = Queue },
                Runs.Output, Runs.ReportFailure, Runs.Token));
            if (refused != null) RecoverySkipped(board.Id, $"{job.Id}: {refused}");
            else await run.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing); // CardRuns reports crashes after acceptance.
        }
        catch (Exception error) when (error is not OutOfMemoryException) { RecoverySkipped(board.Id, error.Message); }
        finally
        {
            if (job.Assignment != null) Queue.EndRestore(job.Assignment.Id);
        }
    }

    private static bool ShouldReofferCard(Kugg.Domain.Cards.Card job)
    {
        if (job.Ended != null) return job.CleanupPending;
        if (job.Assignment == null && job.Workflow?.NotBefore == null) return false;
        if (job.Owner?.IsAlive() == true || job.StoppedByOwner) return false;
        return job.Stage is not (Kugg.Domain.Cards.Stage.NeedsHuman or Kugg.Domain.Cards.Stage.Failed);
    }

    private async Task ServeAsync(WebApplication app, CancellationTokenSource stopping, TimeSpan? idleExit, Task ownRunner)
    {
        await using var _ = app;
        using var __ = stopping;
        var schedules = _scheduler!.ServeAsync();
        var idle = idleExit is { } limit ? IdleWatchAsync(limit, stopping) : Task.CompletedTask;
        try { await Task.Delay(Timeout.Infinite, stopping.Token); }
        catch (OperationCanceledException) { /* stopped: Ctrl+C, the caller, POST /api/stop or idle */ }
        // Frees the port at once; a request still being answered gets a moment to finish.
        using var shutdown = new CancellationTokenSource(ShutdownGrace);
        await app.StopAsync(shutdown.Token);
        await idle;
        await schedules;
        try { await ownRunner; }
        catch (OperationCanceledException) { }
        try { await Runs.WhenAll(); }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
    }

    /// <summary>Kestrel on the configured listener, with nothing a host would add by default: no configuration
    /// files, no logging to the console, no other middleware. The page and its API answer every path
    /// but <see cref="McpPath"/>, where the MCP tools are.</summary>
    private WebApplication Build(CancellationTokenSource stopping, bool background)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        ConfigureBuilder(builder);
        var app = builder.Build();
        ConfigurePipeline(app, stopping, background);
        return app;
    }

    private void ConfigureBuilder(WebApplicationBuilder builder)
    {
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            if (AnyAddress) options.ListenAnyIP(port);
            else options.ListenLocalhost(port);
        });
        builder.Services.AddOptions();
        builder.Services.AddSingleton(services => new BoardsApi(Context, !OwnRunner) { Logger = services.GetRequiredService<ILogger<BoardsApi>>() });
        builder.Services.AddSignalR();
        builder.Services.AddSingleton<BoardChanges>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<BoardChanges>());
        // A shared server has no place for personal sign-ins yet, so only a server on the owner's computer asks by itself.
        if (OpenedWithKey || OwnRunner && !AnyAddress)
        {
            builder.Services.AddSingleton(sp => new TriggerPolling(Connections, Credentials, AllWorkspaces, TimeProvider.System, sp.GetService<ILogger<TriggerPolling>>()));
            builder.Services.AddHostedService(sp => sp.GetRequiredService<TriggerPolling>());
        }
        // Signals belong to the process that hosts the dashboard. The default lifetime would take
        // SIGTERM and Ctrl+C for itself, and a terminated dashboard would never exit.
        builder.Services.AddSingleton<IHostLifetime, HostOwnsSignals>();
        builder.Services.AddLogging().AddRoutingCore();
        ConfigureMcpServices(builder);
        ConfigureHost?.Invoke(builder);
        if (AnyAddress && IngressHost == null && LocalSession.HasValue &&
            (LocalKey is not { Length: 64 } || !LocalKey.All(char.IsAsciiHexDigit)))
            throw new InvalidOperationException("A local container requires a private KUGG_LOCAL_KEY. Start it with kugg dashboard.");
        SharedIdentity.Configure(builder, AnyAddress, IngressHost, !OwnRunner && LocalSession.HasValue);
        if (!OwnRunner) return;
        builder.Logging.AddProvider(new Kugg.Features.Runners.RunnerOutputProvider(Output));
        builder.Logging.AddFilter<Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider>(Kugg.Features.Runners.RunnerOutputProvider.Category, LogLevel.None);
    }

    private void ConfigureMcpServices(WebApplicationBuilder builder)
    {
        // The boards over MCP for an agent CLI, beside the page: the same index answers both.
        builder.Services.AddSingleton(_caller);
        builder.Services.AddSingleton(RequestIndex);
        builder.Services.AddSingleton(FilesApi);
        builder.Services.AddSingleton(Queue);
        builder.Services.AddSingleton(DecisionTool.InRun);
        builder.Services.AddSingleton(new AgentHost(() => _scheduler ?? throw new InvalidOperationException("The dashboard is still starting."), OwnRunner, RunnerClock, Queue, () => SharedIdentity.Starter(_caller.HttpContext)));
        builder.Services.AddSingleton(AgentCards = new McpCards(RequestIndex, Runs, Url, new(Agents, Queue, !OwnRunner)) { FirstLook = FirstLookSeconds });
        builder.Services.AddMcpServer(options => options.ServerInfo = new() { Name = "kugg", Version = Version })
            .WithHttpTransport(options => options.Stateless = true)
            .WithRequestFilters(filters =>
            {
                filters.AddCallToolFilter(McpTelemetry.Observe);
                if (IngressHost != null)
                    filters.AddCallToolFilter(next => SharedIdentity.ProtectTools(_caller, next));
            })
            .WithTools<BoardTools>()
            .WithTools<CardTools>()
            .WithTools<DecisionTools>()
            .WithTools<WorkspaceTools>()
            .WithTools<RunnerTools>()
            .WithTools<InsightsTools>()
            .WithTools<MemoryTools>()
            .WithTools<SkillProposalTools>();
    }

    private void ConfigurePipeline(WebApplication app, CancellationTokenSource stopping, bool background)
    {
        _logger = app.Services.GetService<ILoggerFactory>()?.CreateLogger("Kugg.Dashboard");
        Queue.Logger = _logger;
        if (app.Services.GetService<IMeterFactory>() is { } meters) Queue.Observe(meters);
        app.Use((context, next) => GateAsync(context, next));
        if (IngressHost != null)
        {
            app.UseAuthentication();
            app.Use(SharedIdentity.AuthorizeAsync);
        }
        app.UseWebSockets();
        app.Use((context, next) => ServeRequestAsync(context, next, stopping.Token));
        app.UseRouting();
        app.MapMcp(McpPath);
        ConfigureApp?.Invoke(app);
        MapDashboard(app, stopping, background);
        app.MapHub<BoardHub>(BoardHub.Path, options => options.CloseOnAuthenticationExpiration = IngressHost != null);
        app.UseEndpoints(_ => { });
    }

    private async Task IdleWatchAsync(TimeSpan limit, CancellationTokenSource stopping)
    {
        // Counted in ticks rather than clock time: a laptop that slept for an hour has not been idle.
        var tick = TimeSpan.FromMilliseconds(Math.Min(MaxIdleTickMilliseconds, Math.Min(limit.TotalMilliseconds, TabGrace.TotalMilliseconds) / 2));
        var quiet = 0;
        try
        {
            while (true)
            {
                await Task.Delay(tick, stopping.Token);
                var requests = Interlocked.Exchange(ref _requests, 0);
                quiet = requests == 0 && Volatile.Read(ref _activeRequests) == 0 && Runs.IsEmpty && _scheduler?.KeepAlive != true ? quiet + 1 : 0;
                var grace = Volatile.Read(ref _hasSeenTab) && !Volatile.Read(ref _servesAgents) ? TabGrace : limit;
                if (quiet * tick < grace)
                    continue;
                await stopping.CancelAsync();
                return;
            }
        }
        catch (OperationCanceledException) { /* stopped another way */ }
    }

    /// <summary>Where an agent CLI reaches the boards over MCP: <c>http://localhost:&lt;port&gt;/mcp</c>.</summary>
    public const string McpPath = "/mcp";

    public static bool ValidIngress(string? host, bool anyAddress, bool ownRunner) =>
        host is null || anyAddress && !ownRunner &&
        host.Length is > 0 and <= 253 && host.Contains('.') && Uri.CheckHostName(host) == UriHostNameType.Dns
        && host.Split('.').All(label => label.Length is > 0 and <= 63 && label[0] != '-' && label[^1] != '-'
            && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'));

    // The ingress terminates TLS. Neither its public address nor its scheme comes from forwarded headers.
    private bool AcceptsHost(HttpRequest request)
    {
        if (IngressHost == null) return _localHosts.Contains(request.Host.Value, StringComparer.OrdinalIgnoreCase);
        if (string.Equals(request.Host.Value, IngressHost, StringComparison.OrdinalIgnoreCase)
            || string.Equals(request.Host.Value, IngressHost + ":443", StringComparison.OrdinalIgnoreCase))
            return true;
        // The image health check runs inside the pod.
        return HttpMethods.IsGet(request.Method) && request.Path.Value is "/alive" or "/health"
            && _localHosts.Contains(request.Host.Value, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>What every request passes first, the page's and MCP's alike: it counts as activity,
    /// must name this dashboard's own address, and a stop request ends the server here.</summary>
    private async Task GateAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        var isRunnerPoll = request.Path.Equals(RunnerTakePath, StringComparison.OrdinalIgnoreCase);
        if (!isRunnerPoll) Interlocked.Increment(ref _requests);
        if (!AcceptsHost(request))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        if (IngressHost == null && LocalSession.HasValue && LocalKey != null && !await LocalAuthorizedAsync(context, LocalKey))
            return;
        if (IngressHost != null) request.Scheme = "https";
        // An agent CLI sends no Origin; a browser does, and only this dashboard's own page may use MCP.
        if (request.Path.StartsWithSegments(McpPath) && request.Headers.Origin is { Count: > 0 } && !Context.SameOrigin(request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (request.Path.StartsWithSegments(BoardHub.Path) && request.Headers.Origin is { Count: > 0 } && !Context.SameOrigin(request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (request.Path.StartsWithSegments(McpPath)) Volatile.Write(ref _servesAgents, true);
        // The listener must bind before we claim work. An early report or pulse
        // cannot be judged against the queue until its leases have been restored.
        if (request.Path.StartsWithSegments("/api/runner"))
        {
            // A local personal runner binds its poll to one container. Check before
            // granting work, reserving cleanup or recording an acknowledgement.
            var session = IngressHost == null ? LocalSession?.ToString("N") : null;
            if (session != null) context.Response.Headers[RunnerLimits.SessionHeader] = session;
            if (request.Headers.TryGetValue(RunnerLimits.SessionHeader, out var expected) &&
                (session == null || expected.Count != 1 || expected[0] != session))
            {
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                return;
            }
            var ready = _runnerReady.Task.WaitAsync(context.RequestAborted);
            if (!ready.IsCompleted) Queue.Logger?.RunnerWaitingForRecovery("board discovery");
            await ready;
        }
        if (!isRunnerPoll) Interlocked.Increment(ref _activeRequests);
        try { await next(context); }
        finally
        {
            if (!isRunnerPoll)
            {
                Interlocked.Increment(ref _requests);
                Interlocked.Decrement(ref _activeRequests);
            }
        }
    }

    private async Task TrackTabAsync(HttpContext context, CancellationToken token)
    {
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        Volatile.Write(ref _hasSeenTab, true);
        var message = await socket.ReceiveAsync(new ArraySegment<byte>(new byte[1]), token);
        if (message.MessageType == WebSocketMessageType.Close)
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, token);
    }

    private async Task ServeRequestAsync(HttpContext context, RequestDelegate next, CancellationToken token)
    {
        try
        {
            context.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'self'";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers.CacheControl = "no-store";
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested || token.IsCancellationRequested) { }
        catch (Exception e) when (e is not OperationCanceledException || !context.RequestAborted.IsCancellationRequested)
        {
            var response = context.Response;
            if (response.HasStarted) throw;
            // A browser that went away is not a failure of the server, and neither is a request the server's own stop ended.
            if (!context.RequestAborted.IsCancellationRequested && !(e is OperationCanceledException && token.IsCancellationRequested))
                RequestFailed(context.Request, e);
            // Why is the log's to say: the text of an error nobody expected can name paths and other inner workings.
            var message = "The server could not answer this request. Its log says why."u8.ToArray();
            response.StatusCode = StatusCodes.Status500InternalServerError;
            response.ContentType = "text/plain; charset=utf-8";
            response.ContentLength = message.Length;
            await response.Body.WriteAsync(message, CancellationToken.None);
        }
    }

    private static string DemoScript()
    {
        var delivery = Kugg.Features.Boards.Installation.BoardTemplate.Materialize("enterprise", demo: true).Single(b => b.Board == "dark-factory");
        var template = Kugg.Features.Boards.Definitions.BoardDefinition.Embedded(delivery.Files.Select(f => (f.Key, f.Value)));
        var layout = JsonSerializer.Serialize(new { template.Board.Columns, StepDefinitions = Kugg.Dashboard.Features.Boards.BoardsApi.DescribeSteps(template), template.Board.Start, SignalMap = new { template.Board, Steps = Kugg.Dashboard.Features.Guide.GuideApi.StructureSteps(template, embedded: true) } }, BoardJson.Options);
        return DashboardHtml("dashboard-demo.js").Replace("/* template-layout */{}", layout);
    }
}
