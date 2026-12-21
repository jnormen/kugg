using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Infrastructure.Client;
using Kugg.Cli.Infrastructure.Ui;
using Spectre.Console;

namespace Kugg.Cli.Infrastructure.Shell;

internal static class ServerConnection
{
    public static HttpClient CreateHttpClient() => new(Kugg.Features.Runners.ServerAccess.Handler()) { Timeout = TimeSpan.FromMinutes(2) };

    public static async Task<(KuggServerClient? Client, string ServerUrl, GitContext Git)> ConnectAsync(
        IAnsiConsole console,
        HttpClient http,
        string? serverOverride = null,
        int? portOverride = null,
        CancellationToken ct = default,
        bool requireCurrentBuild = false)
    {
        var config = KuggConfig.Load();
        var serverUrl = config.ResolveServerUrl(serverOverride, portOverride);
        var git = await KuggServerClient.DetectGitContextAsync(Environment.CurrentDirectory, ct);

        var ensured = await KuggLocalHost.EnsureRunningAsync(http, serverUrl, git.Root, cancellationToken: ct, requireCurrentBuild: requireCurrentBuild, autoStart: config.AutoStart(serverOverride));
        if (!ensured.Ready)
        {
            KuggTheme.Error(console, Markup.Escape(ensured.Error ?? $"Cannot reach Kugg at {serverUrl}."));
            return (null, serverUrl, git);
        }

        if (serverOverride == null && config.AllowsRunner(serverUrl))
            await PersonalRunner.EnsureRemoteAsync(serverUrl, git.Root, ct);
        if (requireCurrentBuild && ensured.Runtime != null)
            KuggTheme.Info(console, Markup.Escape($"{ensured.Runtime} · local runner"));
        if (ensured.StartedNow)
            KuggTheme.Success(console, $"Started local Kugg server on [{KuggTheme.CyanHex}]{Markup.Escape(KuggConfig.DisplayUrl(serverUrl))}[/]");

        return (new KuggServerClient(http, serverUrl), serverUrl, git);
    }
}
