using System.Text;
using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Features.Mcp;
using Kugg.Cli.Features.Skills;
using Kugg.Cli.Features.Updates;
using Kugg.Cli.Infrastructure.Ui;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Kugg.Cli.Infrastructure.Shell;

/// <summary>
/// Interactive shell started when running bare <c>kugg</c> with no arguments: draws the animated
/// banner and version, runs the startup auto-update check, ensures <c>/factory</c> and MCP are
/// configured on first run, and opens the command palette (<c>↓</c> / <c>/</c>).
/// </summary>
public sealed class KuggInteractiveShell(Func<CommandApp> appFactory)
{
    public async Task<int> RunAsync()
    {
        var console = AnsiConsole.Console;
        KuggConfig config;
        try { config = KuggConfig.Load(); }
        catch (InvalidOperationException ex)
        {
            KuggTheme.Error(console, Markup.Escape(ex.Message));
            return 1;
        }
        var serverLabel = KuggConfig.DisplayUrl(config.ResolveServerUrl());

        KuggBanner.Write(console, serverLabel);

        // Running from source or an isolated tool path must not update a different, global installation.
        if (KuggUpdater.IsGlobalTool)
        {
            var gate = await KuggUpdateGate.EnsureLatestAsync(console, cancellationToken: CancellationToken.None);
            if (gate == KuggUpdateGateResult.Updated) return 0;
        }

        await Kugg.Cli.Features.Skills.SkillOptCommand.ReportAsync(false, CancellationToken.None);
        await EnsureFirstRunSetupAsync(console);

        console.WriteLine();
        KuggTheme.InShell = true;

        while (true)
        {
            var target = ServerCommand.Summary(KuggConfig.Load());
            var entries = KuggCommandsIndex.Commands.Select(entry => entry.Name == "server"
                ? entry with { Description = target + " · Change" } : entry).ToArray();
            var pick = KuggPalette.Read(console, entries);
            if (pick.ShouldExit) break;

            var tokens = Tokenize(pick.Line);
            if (tokens.Length == 0) continue;

            var head = tokens[0].ToLowerInvariant();
            if (head is "exit" or "quit") break;
            if (head is "help" or "?")
            {
                PrintHelp(console);
                continue;
            }

            console.WriteLine();
            try
            {
                var exitCode = await appFactory().RunAsync(tokens);
                if (KuggTheme.RestartRequired) return exitCode;
            }
            catch (OperationCanceledException)
            {
                KuggTheme.Info(console, "Cancelled.");
            }
            catch (Exception ex)
            {
                KuggTheme.Error(console, Markup.Escape(ex.Message));
            }
            console.WriteLine();
        }

        KuggTheme.Info(console, "See you at the factory.");
        return 0;
    }

    internal static async Task EnsureFirstRunSetupAsync(IAnsiConsole console)
    {
        if (KuggUpdater.IsGlobalTool)
            foreach (var skill in FactoryLauncher.Apply(KuggConfig.DefaultHome, LauncherMode.Refresh).Where(s => !s.Ok))
                KuggTheme.Warn(console, Markup.Escape(skill.Detail));

        var home = KuggConfig.DefaultHome;
        var saved = KuggConfig.Load().McpClients;
        var states = KuggMcpSetup.Inspect(home);
        var clients = ClientSelection.NeedsRepair(saved, states, client => FactoryLauncher.IsInstalled(home, client));
        if (ClientSelection.ShouldAsk(saved, states))
        {
            if (!ClientMenu.IsAvailable(console))
            {
                KuggTheme.Info(console, "Run 'kugg init' in a terminal to choose which agent CLIs to connect.");
                return;
            }
            if (ClientMenu.Read(console, states) is not { } chosen) return;
            KuggConfig.Save(KuggConfig.Load() with { McpClients = ClientSelection.Add(saved, states, chosen) });
            clients = [.. clients.Union(chosen)];
        }
        if (clients.Count == 0) return;

        var results = await KuggUpdateGate.RunWithSpinnerAsync(console, "Connecting kugg MCP and /factory...", async () =>
        {
            var skills = FactoryLauncher.Apply(home, LauncherMode.FirstRun, clients);
            return skills.Concat(await KuggMcpSetup.RegisterClientsAsync(home, clients, null, CancellationToken.None, preserveEdits: true)).ToArray();
        });
        foreach (var failure in results.Where(result => !result.Ok))
            KuggTheme.Warn(console, Markup.Escape($"{failure.Target} — {failure.Detail}"));
        if (results.All(result => result.Ok))
            KuggTheme.Success(console, $"Connected {string.Join(", ", clients.Select(client => client.Name))} to kugg MCP and /factory.");
        else
            KuggTheme.Warn(console, "Setup incomplete. Run 'kugg status' for details or 'kugg init --no-start' to retry offline.");
    }

    private static void PrintHelp(IAnsiConsole console)
    {
        console.WriteLine();
        console.MarkupLine($"[bold {KuggTheme.PurpleHex}]Kugg commands[/]");
        var width = KuggCommandsIndex.Commands.Max(c => c.Name.Length);
        foreach (var cmd in KuggCommandsIndex.Commands)
            console.MarkupLine($"  [{KuggTheme.SkyHex}]{Markup.Escape(cmd.Name.PadRight(width))}[/]  [{KuggTheme.MutedHex}]{Markup.Escape(cmd.Description)}[/]");
        console.WriteLine();
    }

    internal static string[] Tokenize(string line)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        char? quote = null;

        foreach (var ch in line)
        {
            if (quote.HasValue)
            {
                if (ch == quote.Value) { quote = null; continue; }
                current.Append(ch);
                continue;
            }
            if (ch is '"' or '\'')
            {
                quote = ch;
                continue;
            }
            if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0) { tokens.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(ch);
        }
        if (current.Length > 0) tokens.Add(current.ToString());
        // Accept commands pasted from terminal instructions, including the executable name.
        if (tokens.Count > 1 && tokens[0].Equals("kugg", StringComparison.OrdinalIgnoreCase))
            tokens.RemoveAt(0);
        return [.. tokens];
    }
}
