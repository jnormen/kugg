namespace Kugg.Boards;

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
    public static string Skills => Path.Combine(KuggHome.Directory, "skills");
}
