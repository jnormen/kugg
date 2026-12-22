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

    [CommandOption("--cli <NAME>")]
    [Description("Connect only claude, codex or copilot, or all installed CLIs. Repeat or separate with commas. Connects again if already connected.")]
    public string[] Cli { get; init; } = [];

    [CommandOption("--remove <NAME>")]
    [Description("Disconnect claude, codex, copilot or all. Removes Kugg's MCP entry and unedited /factory files.")]
    public string[] Remove { get; init; } = [];

    public override ValidationResult Validate()
    {
        if (Cli.Length > 0 && Remove.Length > 0) return ValidationResult.Error("Use either --cli or --remove.");
        return AgentClient.FindUnknown(Cli.Concat(Remove)) is { } unknown
            ? ValidationResult.Error($"Unknown agent CLI '{unknown}'. Use claude, codex, copilot or all.")
            : ValidationResult.Success();
    }
}

/// <summary>Connects the chosen agent CLIs to kugg MCP and /factory, or disconnects them, and starts local Kugg.</summary>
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
        var home = KuggConfig.DefaultHome;
        var states = KuggMcpSetup.Inspect(home);
        if (settings.Remove.Length > 0) return await RemoveAsync(console, home, states, settings.Remove, ct);

        var config = KuggConfig.Load();
        if (settings.Server != null) config = config.WithTarget(settings.Server);
        var serverUrl = config.ResolveServerUrl();
        var displayUrl = KuggConfig.DisplayUrl(serverUrl);
        if (!KuggTheme.InShell) KuggBanner.WriteCompact(console, displayUrl);

        var ask = settings.Cli.Length == 0 && ClientMenu.IsAvailable(console);
        var clients = ask ? ClientMenu.Read(console, states)
            : settings.Cli.Length > 0 ? ClientSelection.ForConnect(settings.Cli, states)
            : ClientSelection.Unattended(config.McpClients, states);
        if (clients == null)
        {
            KuggTheme.Info(console, "Cancelled. Nothing changed.");
            return 0;
        }
        if (clients.Count == 0 && !ask)
        {
            KuggTheme.Error(console, "No agent CLI to connect. Install Claude Code, Codex or Copilot CLI, or name one with --cli.");
            return 1;
        }
        if (ask || settings.Cli.Length > 0)
        {
            config = config with { McpClients = ClientSelection.Add(config.McpClients, states, clients) };
            KuggConfig.Save(KuggConfig.Load() with { McpClients = config.McpClients });
        }

        // A missing container engine or unreachable server must not block a launcher repair.
        var installed = FactoryLauncher.Apply(home, LauncherMode.Install, clients);
        if (clients.Count > 0) WriteSection(console, "1. Global /factory skill", installed);
        if (settings.NoStart && settings.Server != null) KuggConfig.Save(config);
        if (!settings.NoStart && await ServerCommand.SelectAsync(console, config, ct, save: settings.Server != null) != 0)
        {
            KuggTheme.Warn(console, "Server unavailable. MCP settings unchanged. Run kugg init --no-start to set up MCP offline.");
            return 1;
        }

        if (clients.Count == 0)
        {
            KuggTheme.Info(console, "No agent CLI selected. MCP settings unchanged.");
            return 0;
        }
        var registered = await KuggMcpSetup.RegisterClientsAsync(home, clients, settings.DirectHttp ? serverUrl : null, ct);
        console.WriteLine();
        WriteSection(console, "2. MCP registration", registered);
        if (installed.Concat(registered).Any(result => !result.Ok)) return 1;

        WriteNextSteps(console, clients);
        return 0;
    }

    private static async Task<int> RemoveAsync(
        IAnsiConsole console, string home, IReadOnlyList<ClientState> states, string[] names, CancellationToken ct)
    {
        var clients = ClientSelection.ForDisconnect(names, states);
        var config = KuggConfig.Load();
        KuggConfig.Save(config with { McpClients = ClientSelection.Remove(config.McpClients, states, clients) });
        var results = await KuggMcpSetup.DisconnectAsync(home, clients, ct);
        if (results.Count == 0) KuggTheme.Info(console, "No connected agent CLI. Nothing to remove.");
        else WriteSection(console, "Disconnect kugg MCP and /factory", results);
        return results.All(result => result.Ok) ? 0 : 1;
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

    private static void WriteNextSteps(IAnsiConsole console, IReadOnlyList<AgentClient> clients)
    {
        console.WriteLine();
        console.MarkupLine($"[{KuggTheme.GoodHex}]Ready![/] Next steps:");
        console.MarkupLine($"  [{KuggTheme.MutedHex}]•[/] Reopen {string.Join(" / ", clients.Select(client => client.Name))} and type [{KuggTheme.CyanHex}]/factory <your task>[/]");
        console.MarkupLine($"  [{KuggTheme.MutedHex}]•[/] Stream live at 0 tokens: [{KuggTheme.CyanHex}]kugg run \"<your task>\"[/] or [{KuggTheme.CyanHex}]kugg watch[/]");
        console.MarkupLine($"  [{KuggTheme.MutedHex}]•[/] Open board UI: [{KuggTheme.CyanHex}]kugg dashboard[/]");
        console.MarkupLine($"  [{KuggTheme.MutedHex}]•[/] Use the local container: [{KuggTheme.CyanHex}]kugg connect local[/]");
    }
}
