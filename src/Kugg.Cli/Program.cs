using System.Reflection;
using System.Text;
using Kugg.Cli.Features.Attachments;
using Kugg.Cli.Features.Checkouts;
using Kugg.Cli.Features.Init;
using Kugg.Cli.Features.Jobs;
using Kugg.Cli.Features.Lint;
using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Features.Recovery;
using Kugg.Cli.Features.Skills;
using Kugg.Cli.Features.Updates;
using Kugg.Cli.Infrastructure.Shell;
using Kugg.Cli.Infrastructure.Ui;
using Spectre.Console;
using Spectre.Console.Cli;

// Keep `kugg mcp` completely clean on stdio (UTF-8 without BOM, zero banners/markup on stdout).
var isMcp = args.Length > 0 && args[0].Equals("mcp", StringComparison.OrdinalIgnoreCase);
if (isMcp)
{
    var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    Console.InputEncoding = utf8NoBom;
    Console.OutputEncoding = utf8NoBom;
}
else
{
    try
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        Console.InputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    }
    catch (IOException)
    {
        // Ignore on redirected / non-interactive consoles.
    }
}

// A concurrent Windows self-update can move this global-tool installation while a command or
// local server is running. Pre-load its packaged assemblies so later steps keep working.
if (OperatingSystem.IsWindows() && Path.GetFullPath(AppContext.BaseDirectory).StartsWith(
    Path.Combine(KuggLockedToolReplacer.GlobalToolsRoot, ".store") + Path.DirectorySeparatorChar,
    StringComparison.OrdinalIgnoreCase) && AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string assemblies)
{
    foreach (var library in assemblies.Split(Path.PathSeparator).Where(path =>
                 string.Equals(Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                     StringComparison.OrdinalIgnoreCase)))
        Assembly.Load(AssemblyName.GetAssemblyName(library));
}

if (args is ["local-runner", var url, var id] && Guid.TryParseExact(id, "N", out var session))
    return await PersonalRunner.RunAsync(url, session);
if (args is ["personal-runner", var remoteUrl])
    return await PersonalRunner.RunAsync(remoteUrl, null);

if (args.Length == 0 && AnsiConsole.Profile.Capabilities.Interactive)
    return await new KuggInteractiveShell(BuildApp).RunAsync();

return await BuildApp().RunAsync(args);

static CommandApp BuildApp()
{
    var app = new CommandApp();
    app.Configure(cfg =>
    {
        cfg.SetApplicationName("kugg");
        cfg.SetApplicationVersion(KuggBanner.Version);
        cfg.ValidateExamples();

        cfg.AddCommand<InitCommand>("init")
            .WithDescription("Choose agent CLIs to connect, or connect them again. Use --cli to name them and --remove to disconnect.");

        cfg.AddCommand<CheckoutCommand>("checkout")
            .WithDescription("Show the current checkout for /factory as JSON, optionally registering it for the personal runner.");

        cfg.AddCommand<AttachCommand>("attach")
            .WithDescription("Upload images, PDFs or text files for /factory and print their IDs as JSON.")
            .WithExample("attach", "./screenshot.png");

        cfg.AddCommand<ReceiveCommand>("receive")
            .WithDescription("Preview external references or queue them locally for manual takeover with --accept.");

        cfg.AddCommand<LintCommand>("lint")
            .WithDescription("Check a workspace, a repository with .kugg/workspaces or a standalone agent locally.")
            .WithExample("lint", "./.kugg/workspaces/support");

        cfg.AddCommand<SkillOptCommand>("skillopt")
            .WithDescription("Install, check or update the optional SkillOpt tool in a private Python environment.");

        cfg.AddCommand<SkillSpectorCommand>("skillspector")
            .WithDescription("Install, check or remove Kugg's optional static skill scanner.");

        cfg.AddCommand<UpdateCommand>("update")
            .WithDescription("Check for and install a newer version of the kugg CLI.");

        cfg.AddCommand<RunCommand>("run")
            .WithDescription("Start a new card on a board and stream it live in this terminal (0 tokens).")
            .WithExample("run", "\"Fix pagination in Orders API\"");

        cfg.AddCommand<WatchCommand>("watch")
            .WithDescription("Attach zero-token live streaming and inline Q&A to any active card.")
            .WithExample("watch", "001");

        cfg.AddCommand<CardsCommand>("cards")
            .WithDescription("List cards across boards with stage, usage and latest activity.");

        cfg.AddCommand<AnswerCommand>("answer")
            .WithDescription("Answer a card waiting in Needs you (or --rework to request changes).");

        cfg.AddCommand<ResumeCommand>("resume")
            .WithDescription("Resume a failed, stopped or interrupted card.");

        cfg.AddCommand<StopCommand>("stop")
            .WithDescription("Pause a running card (or --cancel to permanently cancel a waiting/failed card).");

        cfg.AddCommand<DashboardCommand>("dashboard")
            .WithDescription("Open Kugg. Use dashboard <URL> or dashboard local to switch the CLI and MCP.");

        cfg.AddCommand<RecoveryCommand>("recovery")
            .WithDescription("Set up encrypted recovery for interrupted personal Git jobs.");

        cfg.AddCommand<ServerCommand>("server")
            .WithDescription("Choose Local or Remote for the dashboard and MCP, and manage the personal runner.");

        cfg.AddCommand<StartCommand>("start")
            .WithDescription("Start the local server with Docker or Podman and a separate runner.");

        cfg.AddCommand<DownCommand>("down")
            .WithDescription("Stop the local Kugg server. Boards and cards stay on disk.");

        cfg.AddCommand<ServeCommand>("serve")
            .WithDescription("Run the Kugg server in the foreground.");

        cfg.AddCommand<ConnectCommand>("connect")
            .WithDescription("Point kugg CLI and MCP at a remote Kugg server URL, or 'local'.")
            .WithExample("connect", "https://kugg.example.com");

        cfg.AddCommand<StatusCommand>("status")
            .WithDescription("Show target server, health, active cards and MCP setup.");

        cfg.AddCommand<RunnerCommand>("runner")
            .WithDescription("Run a local Kugg worker against a shared remote Kugg server.");

        cfg.AddCommand<McpCommand>("mcp")
            .WithDescription("Run the auto-starting stdio MCP bridge (used by Claude Code, Copilot CLI and Codex).");

        cfg.AddCommand<VersionCommand>("version")
            .WithDescription("Show the Kugg banner and version.");
    });
    return app;
}
