using System.ComponentModel;
using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Features.Mcp;
using Kugg.Cli.Infrastructure.Ui;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Kugg.Cli.Features.Init;

public sealed class InitSettings : CommandSettings
{
    [CommandOption("--server <URL>")]
    [Description("Point Kugg at a remote server URL instead of local auto-start (or 'local' to reset).")]
    public string? Server { get; init; }

    [CommandOption("--http")]
    [Description("Register direct HTTP MCP URL instead of the auto-starting 'kugg mcp' stdio bridge.")]
    public bool DirectHttp { get; init; }

    [CommandOption("--refresh-skills")]
    [Description("Refresh installed global /factory files, keeping local edits and MCP settings.")]
    public bool RefreshSkills { get; init; }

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
        if (settings.RefreshSkills)
        {
            var skills = FactoryLauncher.Apply(KuggConfig.DefaultHome, LauncherMode.Refresh);
            if (skills.Count == 0)
            {
                KuggTheme.Info(console, "No /factory copies installed. Use kugg init --no-start to install without starting a server.");
                return 0;
            }
            WriteSection(console, "Global /factory skill", skills);
            return skills.All(s => s.Ok) ? 0 : 1;
        }
        var config = KuggConfig.Load();
        if (settings.Server != null) config = config.WithTarget(settings.Server);
        var serverUrl = config.ResolveServerUrl();
        var displayUrl = KuggConfig.DisplayUrl(serverUrl);
        if (!KuggTheme.InShell) KuggBanner.WriteCompact(console, displayUrl);

        // A missing container engine or unreachable server must not block a launcher repair.
        var installed = FactoryLauncher.Apply(KuggConfig.DefaultHome, LauncherMode.Install);
        WriteSection(console, "1. Global /factory skill", installed);
        if (settings.NoStart && settings.Server != null) KuggConfig.Save(config);
        if (!settings.NoStart && await ServerCommand.SelectAsync(console, config, ct, save: settings.Server != null) != 0)
        {
            KuggTheme.Warn(console, "Server unavailable. MCP settings unchanged. Run kugg init --no-start to set up MCP offline.");
            return 1;
        }

        var clients = await KuggMcpSetup.RegisterClientsAsync(KuggConfig.DefaultHome, settings.DirectHttp ? serverUrl : null, ct);
        console.WriteLine();
        WriteSection(console, "2. MCP registration", clients);
        if (installed.Any(skill => !skill.Ok) || !clients.Any(client => client.Ok)) return 1;

        WriteNextSteps(console);
        return 0;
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

    private static void WriteNextSteps(IAnsiConsole console)
    {
        console.WriteLine();
        console.MarkupLine($"[{KuggTheme.GoodHex}]Ready![/] Next steps:");
        console.MarkupLine($"  [{KuggTheme.MutedHex}]•[/] In Claude Code / Copilot CLI / Codex: type [{KuggTheme.CyanHex}]/factory <your task>[/]");
        console.MarkupLine($"  [{KuggTheme.MutedHex}]•[/] Stream live at 0 tokens: [{KuggTheme.CyanHex}]kugg run \"<your task>\"[/] or [{KuggTheme.CyanHex}]kugg watch[/]");
        console.MarkupLine($"  [{KuggTheme.MutedHex}]•[/] Open board UI: [{KuggTheme.CyanHex}]kugg dashboard[/]");
        console.MarkupLine($"  [{KuggTheme.MutedHex}]•[/] Use the local container: [{KuggTheme.CyanHex}]kugg connect local[/]");
    }
}
