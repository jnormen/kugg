using Kugg.Features.WorkspaceFolders;

namespace Kugg.Infrastructure.Home;

/// <summary>
/// The factory folder's layout: <c>workspaces/&lt;id&gt;/</c> for each workspace (its
/// <c>workspace.yaml</c>, <c>boards/</c> and <c>repos.json</c>), <c>cards/&lt;hash&gt;/</c> for each
/// board's cards and <c>wt/</c> for the cards' worktrees.
/// </summary>
internal static class HomeLayout
{
    public const string WorkspaceFile = "workspace.yaml";

    /// <summary>The file in the workspaces folder that names the workspace a repository joins by itself.</summary>
    public const string DefaultWorkspaceFile = ".default";

    public static string Workspaces => Path.Combine(KuggHome.Directory, "workspaces");
    public static string Cards => Path.Combine(KuggHome.Directory, "cards");
    public static string RunnerCache => Path.Combine(KuggHome.Directory, "runner-cache");

    // Both card stores and private runner copies keep self-contained versions, including
    // staging folders while the version is being checked before publication.
    internal static bool IsBoardVersion(string folder)
    {
        var parent = new DirectoryInfo(folder).Parent;
        if (parent?.Name != "versions" || parent.Parent?.Parent is not { } root) return false;
        return WorkspaceRepos.SamePath(root.FullName, Cards) || WorkspaceRepos.SamePath(root.FullName, RunnerCache);
    }

    public static string Skills => Path.Combine(KuggHome.Directory, "skills");
}
