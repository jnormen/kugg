using Kugg.Cli.Infrastructure.Ui;
using Kugg.Infrastructure.Processes;
using Spectre.Console;

namespace Kugg.Cli.Features.Updates;

public enum KuggUpdateGateResult
{
    Continue,
    Updated,
}

/// <summary>
/// Startup update check run by the interactive <c>kugg</c> shell:
/// checks GitHub Releases or the configured source for a newer <c>Kugg.Cli</c>, auto-installs it when available, or skips
/// cleanly when offline or not signed in.
/// </summary>
public static class KuggUpdateGate
{
    public static async Task<KuggUpdateGateResult> EnsureLatestAsync(
        IAnsiConsole console,
        string? source = null,
        KuggUpdater? updater = null,
        CancellationToken cancellationToken = default)
    {
        var tool = updater ?? new KuggUpdater(feed: source);
        if (tool.FeedUrl.Length == 0) return KuggUpdateGateResult.Continue;
        var latest = await tool.GetLatestStableAsync(cancellationToken);

        if (!latest.Ok)
        {
            console.MarkupLine($"[{KuggTheme.MutedHex}]Update check skipped — {Markup.Escape(KuggUpdater.SkipReason(latest.Failure))}; using installed v{tool.CurrentVersion}.[/]");
            return KuggUpdateGateResult.Continue;
        }

        if (latest.Version <= tool.CurrentVersion)
        {
            console.MarkupLine($"[{KuggTheme.MutedHex}]v{tool.CurrentVersion} is up to date.[/]");
            await tool.SyncCompanionsAsync(console, tool.CurrentVersion, false, cancellationToken);
            return KuggUpdateGateResult.Continue;
        }

        KuggTheme.Warn(console, $"A newer kugg is available: [{KuggTheme.CyanHex}]v{latest.Version}[/] [{KuggTheme.MutedHex}](you have v{tool.CurrentVersion})[/]. Updating...");

        var result = await RunWithSpinnerAsync(console, $"Installing kugg v{latest.Version}...",
            () => tool.UpdateAsync(latest.Version!, cancellationToken));

        if (result.Succeeded) await tool.SyncCompanionsAsync(console, latest.Version!, false, cancellationToken);
        return Finish(console, result, latest.Version!, tool.CurrentVersion);
    }

    internal static KuggUpdateGateResult Finish(IAnsiConsole console, Kugg.Infrastructure.Processes.ProcessResult result, Version target, Version running)
    {
        if (!result.Succeeded)
        {
            KuggTheme.Warn(console, $"Update failed: {Markup.Escape(result.Combined)}");
            KuggTheme.Info(console, $"Continuing this session on v{running}. Retry with kugg update.");
            return KuggUpdateGateResult.Continue;
        }

        KuggTheme.RestartRequired = true;
        KuggTheme.Success(console, $"Updated to kugg v{target}. Run [{KuggTheme.CyanHex}]kugg[/] again to use it.");
        return KuggUpdateGateResult.Updated;
    }

    internal static async Task<T> RunWithSpinnerAsync<T>(IAnsiConsole console, string status, Func<Task<T>> action)
    {
        if (!console.Profile.Capabilities.Interactive || !console.Profile.Capabilities.Ansi)
            return await action();

        return await console.Status()
            .Spinner(Spinner.Known.Dots)
            .SpinnerStyle(new Style(KuggTheme.BrandCyan))
            .StartAsync(status, _ => action());
    }
}
