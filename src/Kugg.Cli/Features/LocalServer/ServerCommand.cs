using Kugg.Cli.Infrastructure.Shell;
using Kugg.Cli.Infrastructure.Ui;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Kugg.Cli.Features.LocalServer;

public sealed class ServerSettings : CommandSettings;

/// <summary>Interactive target selection. Dashboard, connect and init share the same verification and consent.</summary>
public sealed class ServerCommand : AsyncCommand<ServerSettings>
{
    private const string Local = "Local · Docker or Podman";
    private const string Remote = "Remote · Enter server address";
    private const string Enable = "Enable personal runner";
    private const string Disable = "Disable remote personal runner";
    private const string Cancel = "Cancel";

    public override Task<int> ExecuteAsync(CommandContext context, ServerSettings settings, CancellationToken ct)
    {
        var console = AnsiConsole.Console;
        var current = KuggConfig.Load();
        KuggTheme.Info(console, Markup.Escape(Summary(current)));
        if (!Interactive(console))
        {
            KuggTheme.Info(console, "Use kugg dashboard <URL> or kugg dashboard local to switch.");
            return Task.FromResult(0);
        }

        var choices = new List<string> { Local };
        var remembered = current.PersonalRunner;
        if (current.AutoStart() && remembered != null)
            choices.Add($"Remote · {Markup.Escape(remembered.Url)}");
        choices.Add(Remote);
        if (current.CanAskForRunner && remembered?.Enabled != true) choices.Add(Enable);
        if (remembered?.Enabled == true) choices.Add(Disable);
        choices.Add(Cancel);

        var pick = console.Prompt(new SelectionPrompt<string>()
            .Title("Server for Dashboard, CLI and MCP").AddChoices(choices));
        if (pick == Cancel) return Task.FromResult(0);
        if (pick == Disable)
        {
            // Revocation must also work offline and while Local is selected.
            if (console.Confirm($"Stop taking new steps from {Markup.Escape(remembered!.Url)}? Active steps will finish.", false))
            {
                KuggConfig.Save(current with { PersonalRunner = remembered with { Enabled = false } });
                KuggTheme.Success(console, "Personal runner disabled for this remote server.");
            }
            return Task.FromResult(0);
        }

        var target = pick switch
        {
            Local => "local",
            Enable => current.Server!,
            Remote => console.Prompt(new TextPrompt<string>("Server URL (https://kugg.example.internal, Enter to cancel)").AllowEmpty()).Trim(),
            _ => remembered!.Url
        };
        if (target.Length == 0) return Task.FromResult(0);
        return SelectAsync(console, current.WithTarget(target), ct, askAgain: pick == Enable);
    }

    private static bool Interactive(IAnsiConsole console) => console.Profile.Capabilities.Interactive && !Console.IsInputRedirected;

    internal static string Summary(KuggConfig config) => config.AutoStart()
        ? $"Local · Docker or Podman · port {config.Port}"
        : $"Remote · {config.Server} · personal runner {(config.AllowsRunner(config.ResolveServerUrl()) ? "enabled" : "off")}";

    internal static async Task<int> SelectAsync(IAnsiConsole console, KuggConfig config, CancellationToken ct,
        bool askAgain = false, bool save = true)
    {
        var url = config.ResolveServerUrl();
        using var http = ServerConnection.CreateHttpClient();
        var root = await KuggLocalHost.FindGitRootAsync(Environment.CurrentDirectory, ct);
        var result = await KuggLocalHost.EnsureRunningAsync(http, url, root, cancellationToken: ct,
            requireCurrentBuild: true, autoStart: config.AutoStart(), deferRunner: true);
        if (!result.Ready)
        {
            KuggTheme.Error(console, Markup.Escape(result.Error ?? $"Could not connect to {url}."));
            return 1;
        }

        if (config.CanAskForRunner && (askAgain || config.PersonalRunner?.Url != url) && Interactive(console))
        {
            KuggTheme.Warn(console, "Anyone with access to this server could run jobs on this computer using your Git and agent permissions. Only enable this on a trusted network.");
            config = config.WithRunner(console.Confirm($"Allow {Markup.Escape(url)} to run jobs here?", false));
            save = true;
        }

        if (save) KuggConfig.Save(config);
        if (result.LocalSession is Guid session)
        {
            await PersonalRunner.EnsureAsync(url, session, ct);
            KuggTheme.Info(console, Markup.Escape($"{result.Runtime} · local runner"));
        }
        else if (config.AllowsRunner(url))
            await PersonalRunner.EnsureRemoteAsync(url, root, ct);
        else if (!config.CanAskForRunner)
            KuggTheme.Info(console, "Automatic remote execution requires a root HTTPS address.");
        if (save || !config.AutoStart()) KuggTheme.Success(console, Markup.Escape(Summary(config)));
        return 0;
    }
}
