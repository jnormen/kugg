using System.ComponentModel;
using Kugg.Cli.Features.Skills;
using Kugg.Cli.Infrastructure.Ui;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Kugg.Cli.Features.Updates;

public sealed class UpdateSettings : CommandSettings
{
    [CommandOption("--check")]
    [Description("Only report whether a newer version of kugg is available; do not install anything.")]
    public bool CheckOnly { get; init; }

    [CommandOption("--source <SOURCE>")]
    [Description("Use github (default), a trusted NuGet v3 index or a local package folder.")]
    public string? Source { get; init; }
}

/// <summary>Checks the update source for a newer version of <c>Kugg.Cli</c> and installs it.</summary>
public sealed class UpdateCommand : AsyncCommand<UpdateSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, UpdateSettings settings, CancellationToken cancellationToken)
    {
        var console = AnsiConsole.Console;
        if (!KuggTheme.InShell) KuggBanner.WriteCompact(console);

        await SkillOptCommand.ReportAsync(true, cancellationToken);
        var updater = new KuggUpdater(feed: settings.Source);
        var latest = await KuggUpdateGate.RunWithSpinnerAsync(console, "Checking for Kugg updates...",
            () => updater.GetLatestStableAsync(cancellationToken));

        if (!latest.Ok)
        {
            KuggTheme.Warn(console, $"Update check skipped — {Markup.Escape(KuggUpdater.SkipReason(latest.Failure))} (installed v{updater.CurrentVersion}).");
            return 0;
        }

        if (latest.Version <= updater.CurrentVersion)
        {
            KuggTheme.Success(console, $"kugg v{updater.CurrentVersion} is up to date.");
            var aligned = await updater.SyncCompanionsAsync(console, updater.CurrentVersion, settings.CheckOnly, cancellationToken);
            return aligned || settings.CheckOnly ? 0 : 1;
        }

        console.MarkupLine($"  current [{KuggTheme.SkyHex}]v{updater.CurrentVersion}[/] → latest [{KuggTheme.GoodHex}]v{latest.Version}[/] [{KuggTheme.WarnHex}](update available)[/]");
        if (settings.CheckOnly)
        {
            await updater.SyncCompanionsAsync(console, updater.CurrentVersion, true, cancellationToken);
            return 0;
        }

        var result = await KuggUpdateGate.RunWithSpinnerAsync(console, $"Installing kugg v{latest.Version}...",
            () => updater.UpdateAsync(latest.Version!, cancellationToken));

        if (!result.Succeeded)
        {
            KuggTheme.Error(console, $"Update failed: {Markup.Escape(result.Combined)}");
            return 1;
        }

        KuggTheme.RestartRequired = true;
        KuggTheme.Success(console, $"kugg v{latest.Version} is installed. Run [{KuggTheme.CyanHex}]kugg[/] again to use it.");
        return await updater.SyncCompanionsAsync(console, latest.Version!, false, cancellationToken) ? 0 : 1;
    }
}
