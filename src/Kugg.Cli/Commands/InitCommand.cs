using System.ComponentModel;
using Kugg.Cli.Client;
using Kugg.Cli.Mcp;
using Kugg.Cli.Server;
using Kugg.Cli.Ui;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Kugg.Cli.Commands;

public sealed class InitSettings : CommandSettings
{
    [CommandOption("--server <URL>")]
    [Description("Point Kugg at a remote server URL instead of local auto-start (or 'local' to reset).")]
    public string? Server { get; init; }

    [CommandOption("--http")]
    [Description("Register direct HTTP MCP URL instead of the auto-starting 'kugg mcp' stdio bridge.")]
    public bool DirectHttp { get; init; }

    [CommandOption("--no-start")]
    [Description("Skip starting the local Kugg server during init.")]
    public bool NoStart { get; init; }
}

/// <summary>One-time setup: installs /factory skill, connects kugg MCP to AI CLIs, and starts local Kugg.</summary>
public sealed class InitCommand : AsyncCommand<InitSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, InitSettings settings, CancellationToken ct)
    {
        var console = AnsiConsole.Console;
        var config = ApplyServerOverride(KuggConfig.Load(), settings.Server);
        var serverUrl = config.ResolveServerUrl();
        var displayUrl = KuggConfig.DisplayUrl(serverUrl);
        if (!KuggTheme.InShell) KuggBanner.WriteCompact(console, displayUrl);

        var report = await KuggMcpSetup.InstallAsync(explicitHttpUrl: settings.DirectHttp ? serverUrl : null, ct: ct);
        WriteSection(console, "1. Global /factory skill", report.Skills);
        console.WriteLine();
        WriteSection(console, "2. MCP registration", report.McpClients);

        if (!settings.NoStart)
            await EnsureServerReadyAsync(console, serverUrl, displayUrl, config.AutoStart(), ct);

        WriteNextSteps(console);
        return 0;
    }

    private static KuggConfig ApplyServerOverride(KuggConfig config, string? server)
    {
        if (string.IsNullOrWhiteSpace(server)) return config;
        var nextServer = server.Equals("local", StringComparison.OrdinalIgnoreCase)
            ? null
            : KuggConfig.NormalizeUrl(server);
        var updated = config with { Server = nextServer };
        KuggConfig.Save(updated);
        return updated;
    }

    private static void WriteSection(IAnsiConsole console, string heading, IReadOnlyList<SetupEntryResult> items)
    {
        console.MarkupLine($"[bold {KuggTheme.PurpleHex}]{Markup.Escape(heading)}[/]");
        foreach (var item in items)
        {
            if (item.Ok) KuggTheme.Success(console, $"[{KuggTheme.SkyHex}]{Markup.Escape(item.Target)}[/]  [{KuggTheme.MutedHex}]{Markup.Escape(item.Detail)}[/]");
            else KuggTheme.Warn(console, $"{Markup.Escape(item.Target)}: {Markup.Escape(item.Detail)}");
        }
    }

    private static async Task EnsureServerReadyAsync(IAnsiConsole console, string serverUrl, string displayUrl, bool autoStart, CancellationToken ct)
    {
        console.WriteLine();
        console.MarkupLine($"[bold {KuggTheme.PurpleHex}]3. Kugg server[/]");
        using var http = CommandHelpers.CreateHttpClient();
        var git = await KuggServerClient.DetectGitContextAsync(Environment.CurrentDirectory, ct);
        var ensured = await KuggLocalHost.EnsureRunningAsync(http, serverUrl, git.Root, cancellationToken: ct, autoStart: autoStart);
        if (ensured.Ready)
        {
            var verb = ensured.StartedNow ? "Started" : "Connected to";
            KuggTheme.Success(console, $"{verb} [{KuggTheme.CyanHex}]{Markup.Escape(displayUrl)}[/] [{KuggTheme.MutedHex}](v{Markup.Escape(ensured.Version ?? "?")})[/]");
            return;
        }
        KuggTheme.Warn(console, Markup.Escape(ensured.Error ?? $"Server at {displayUrl} not reachable yet."));
    }

    private static void WriteNextSteps(IAnsiConsole console)
    {
        console.WriteLine();
        console.MarkupLine($"[{KuggTheme.GoodHex}]Ready![/] Next steps:");
        console.MarkupLine($"  [{KuggTheme.MutedHex}]•[/] In Claude Code / Copilot CLI / Codex: type [{KuggTheme.CyanHex}]/factory <your task>[/] (auto-starts local Kugg if stopped)");
        console.MarkupLine($"  [{KuggTheme.MutedHex}]•[/] Stream live at 0 tokens: [{KuggTheme.CyanHex}]kugg run \"<your task>\"[/] or [{KuggTheme.CyanHex}]kugg watch[/]");
        console.MarkupLine($"  [{KuggTheme.MutedHex}]•[/] Open board UI: [{KuggTheme.CyanHex}]kugg dashboard[/]");
        console.MarkupLine($"  [{KuggTheme.MutedHex}]•[/] Switch to a shared server later: [{KuggTheme.CyanHex}]kugg connect https://kugg.your-team.example[/]");
    }
}
