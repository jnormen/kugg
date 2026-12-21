using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Infrastructure.Ui;
using Kugg.Features.Runners;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Kugg.Cli.Features.Recovery;

public sealed class RecoverySettings : CommandSettings;

/// <summary>Pair personal runners out of band. Never pass the key as an argument or send it to the server.</summary>
public sealed class RecoveryCommand : Command<RecoverySettings>
{
    public override int Execute(CommandContext context, RecoverySettings settings, CancellationToken cancellationToken)
    {
        var console = AnsiConsole.Console;
        var url = KuggConfig.Load().ResolveServerUrl();
        if (!KuggConfig.IsLocal(url) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            KuggTheme.Error(console, "Choose an HTTPS server or Local in kugg server first.");
            return 1;
        }
        var key = RecoveryKey.Load(url);
        var name = Markup.Escape(KuggConfig.DisplayUrl(url));
        KuggTheme.Info(console, $"Recovery on {name} · " + (key == null ? "off" : $"enabled · key {key.Id[..10]}"));
        if (!console.Profile.Capabilities.Interactive || Console.IsInputRedirected || Console.IsOutputRedirected) return 0;
        const string create = "Enable recovery", import = "Use key from another computer";
        const string show = "Show pairing key", disable = "Disable recovery on this computer";
        var choice = console.Prompt(new SelectionPrompt<string>().Title("Encrypted worktree recovery")
            .AddChoices(key == null ? [create, import, "Cancel"] : new[] { "Cancel", show, disable }));
        if (choice == "Cancel") return 0;
        if (choice == disable)
        {
            if (console.Confirm("Remove the local key? Saved copies need this key. Keep a backup first. Active steps may finish.", false))
            {
                File.Delete(RecoveryKey.FilePath(url));
                KuggTheme.Success(console, "Recovery disabled for new steps. No remote data was deleted.");
            }
            return 0;
        }
        if (choice == show && key != null)
        {
            if (console.Confirm("Reveal the key in this terminal? Anyone with it and the encrypted data can read your edits.", false))
                console.WriteLine(key.Export());
            return 0;
        }
        KuggTheme.Warn(console, "Personal Git jobs will send encrypted drafts to this server about every five minutes. Filters cannot detect every secret. Only pair your own trusted computers.");
        if (!console.Confirm($"Enable recovery for new steps on {name}?", false)) return 0;
        try
        {
            key = choice == import ? RecoveryKey.Parse(console.Prompt(new TextPrompt<string>("Pairing key").Secret())) : RecoveryKey.Generate();
            key.Save(url);
            KuggTheme.Success(console, $"Recovery enabled · key {key.Id[..10]}. Applies on the next runner poll.");
            if (choice == create)
                KuggTheme.Info(console, "Use Show pairing key in kugg recovery. Back it up privately and import it on your other computer before an outage.");
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            KuggTheme.Error(console, "Could not save this recovery key. Check the key and local permissions. Existing keys are preserved.");
            return 1;
        }
    }
}
