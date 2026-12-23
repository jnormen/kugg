using Kugg.Cli.Infrastructure.Client;
using Kugg.Features.Repositories;

namespace Kugg.Cli.Features.Checkouts;

/// <summary>The person's own work as a file to upload, removed again afterwards.</summary>
internal sealed class OwnWorkPatch : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("kugg-own-work-").FullName;

    internal string File { get; private set; } = "";

    /// <summary>What the job is told, so the first step that changes code puts the work in place.</summary>
    internal const string Note = "The attached " + CheckoutState.PatchName + " is my own unfinished work. Before changing code, apply it in the worktree with git apply --3way and commit it on its own. Ask me if it conflicts.";

    /// <summary>Changed files that stay behind because the workspace never pushes them.</summary>
    internal IReadOnlyList<string> LeftOut { get; private set; } = [];

    internal static async Task<OwnWorkPatch> CreateAsync(string directory, KuggServerClient client, CancellationToken token)
    {
        var root = (await KuggServerClient.DetectGitContextAsync(directory, token)).Root ?? throw new InvalidOperationException("This folder is not in a Git repository.");
        var work = new OwnWorkPatch();
        try
        {
            var never = await client.GetNeverPushAsync(RepoRegistry.Describe(root).Identity, token);
            work.LeftOut = (await CheckoutState.ReadAsync(root, token, never)).OwnWork?.LeftOut ?? [];
            work.File = await CheckoutState.SaveOwnWorkAsync(root, work._folder, token, never);
        }
        catch { work.Dispose(); throw; }
        return work;
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
