using System.ComponentModel;
using System.Text.Json;
using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Infrastructure.Client;
using Kugg.Features.Repositories;
using Kugg.Infrastructure.Home;
using Spectre.Console.Cli;

namespace Kugg.Cli.Features.Checkouts;

public sealed class CheckoutSettings : CommandSettings
{
    [CommandOption("--register")]
    [Description("Remember this checkout for the selected personal runner without changing workspace membership.")]
    public bool Register { get; init; }

    [CommandOption("--work-folder <PATH>")]
    [Description("Keep Kugg's own clones and all worktrees in this folder on this computer, such as a Dev Drive.")]
    public string? WorkFolder { get; init; }
}

/// <summary>Discover Git in the chat's working directory, which can differ from the MCP bridge's.</summary>
public sealed class CheckoutCommand : AsyncCommand<CheckoutSettings>
{
    internal sealed record Checkout(string? Repo, string? BaseBranch, string? StartedBy, bool CanRegister)
    {
        public string? DefaultBranch { get; init; }
        public OwnWork? OwnWork { get; init; }
        public string? PushProblem { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, CheckoutSettings settings, CancellationToken token)
    {
        try
        {
            if (settings.WorkFolder is { } folder)
            {
                KuggHome.SaveWorkFolder(KuggHome.Directory, Path.GetFullPath(folder));
                Console.WriteLine($"New jobs keep their code in {Path.GetFullPath(folder)}. Restart Kugg's runner on this computer to use it. Existing worktrees stay where they are.");
                return 0;
            }
            var checkout = await ReadAsync(Environment.CurrentDirectory, KuggConfig.Load(), KuggHome.Directory, settings.Register, token);
            Console.WriteLine(JsonSerializer.Serialize(checkout, JsonSerializerOptions.Web));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    internal static async Task<Checkout> ReadAsync(string folder, KuggConfig config, string home, bool register, CancellationToken token)
    {
        var git = await KuggServerClient.DetectGitContextAsync(folder, token);
        var url = config.ResolveServerUrl();
        var registry = config.AutoStart() ? home : config.AllowsRunner(url) ? PersonalRunner.RemoteHome(url, home) : null;
        if (git.Root == null || KuggHome.IsCardWorktree(git.Root) ||
            registry != null && git.Root.StartsWith(Path.Combine(registry, "wt") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            if (register) throw new InvalidOperationException("Run this in the original Git checkout.");
            return new(null, null, null, false);
        }

        if (register && registry == null) throw new InvalidOperationException("Enable your personal runner for this server first.");
        var repo = register ? RepoRegistry.TryRememberForRunner(git.Root, Path.Combine(registry!, "repos.json"))
            : RepoRegistry.Describe(git.Root);
        if (repo == null || !RepoRegistry.Shareable(repo.Address))
            throw new InvalidOperationException("Remove query parameters and fragments from the Git remote before sharing it.");
        var state = await CheckoutState.ReadAsync(git.Root, token);
        return new(repo.Identity, state.BaseBranch, git.UserName, registry != null)
            { DefaultBranch = state.DefaultBranch, OwnWork = state.OwnWork, PushProblem = state.PushProblem };
    }
}
