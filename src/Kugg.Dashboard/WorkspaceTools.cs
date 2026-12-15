using System.ComponentModel;
using Kugg.Boards;
using Kugg.Engine;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Kugg.Dashboard;

/// <summary>Workspaces and their attached Git repositories over MCP: inspect what is wired up and
/// attach or detach local checkouts on this machine.</summary>
[McpServerToolType]
internal sealed class WorkspaceTools(BoardIndex index, RunnerQueue queue)
{
    [McpServerTool(Name = "list_workspaces", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Every workspace on this server: its ID, name, mode, board keys, attached Git repositories (identity, name, path, whether the folder exists here) and any load error.")]
    public IReadOnlyList<WorkspaceSummary> ListWorkspaces() => McpErrors.Explained(WorkspacesList);

    private IReadOnlyList<WorkspaceSummary> WorkspacesList() =>
        [.. index.Workspaces().Select(workspace =>
        {
            string mode;
            try { mode = Workspaces.Settings(workspace).Mode; }
            catch (Exception e) when (e is YamlDotNet.Core.YamlException or InvalidDataException or IOException or UnauthorizedAccessException) { mode = "invalid"; }
            return new WorkspaceSummary(
                workspace.Id, workspace.Name, mode, [.. Workspaces.Boards(workspace)],
                [.. WorkspaceRepos.Of(workspace).Select(r => new WorkspaceRepositorySummary(r.Identity, r.Name, r.Path, Directory.Exists(r.Path)))],
                FirstStart.LoadError(workspace));
        })];

    [McpServerTool(Name = "attach_repository", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Attach a local Git repository checkout on this server's machine to a global workspace so its boards can run cards in it. On a headless/container server using external runners, register local checkouts on the host with 'kugg-runner register <path>' instead.")]
    public Task<AttachedRepository> AttachRepository(
        [Description("The workspace's ID from list_workspaces.")] string workspace,
        [Description("Folder path inside a Git repository checkout on this machine.")] string path,
        CancellationToken cancellationToken = default) =>
        McpErrors.ExplainedAsync(() => AttachAsync(workspace, path, cancellationToken));

    private async Task<AttachedRepository> AttachAsync(string workspaceId, string path, CancellationToken token)
    {
        if (index.VisibleWorkspaces != null) throw new McpException("Managing server checkouts requires an administrator.");
        var workspace = FindWorkspace(workspaceId);
        if (string.IsNullOrWhiteSpace(path))
            throw new McpException("Enter the repository's folder path on this machine.");
        var typed = path.Trim();
        if (typed == "~" || typed.StartsWith("~/", StringComparison.Ordinal) || typed.StartsWith("~\\", StringComparison.Ordinal))
            typed = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + typed[1..];
        var folder = Path.GetFullPath(typed);
        if (!Directory.Exists(folder))
            throw new McpException(queue.ExternalRunnersOnly
                ? $"{folder} does not exist on this Kugg server (running with external runners). Register local checkouts on your machine with 'kugg-runner register \"{typed}\"'."
                : $"{folder} does not exist on this machine.");
        var processes = new ProcessRunner();
        if (processes.Locate("git") is null)
            throw new McpException("Git is not installed on this Kugg server: register repositories on the machine running kugg-runner with 'kugg-runner register <path>'.");
        var root = await new GitCli(processes).MainCheckoutAsync(folder, token);
        if (root == null)
            throw new McpException($"{folder} is not inside a Git repository with a checkout.");
        WorkspaceRepos.Assign(workspace, root);
        RepoRegistry.Register(root);
        var repo = WorkspaceRepo.At(root);
        return new(workspace.Id, repo.Identity, repo.Name, repo.Path);
    }

    [McpServerTool(Name = "detach_repository", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Detach a repository from a global workspace by its path, identity or name from list_workspaces. For a repo workspace use Disconnect in the dashboard.")]
    public DetachedRepository DetachRepository(
        [Description("The workspace's ID from list_workspaces.")] string workspace,
        [Description("The repository's path, remote identity or name from list_workspaces.")] string repository) =>
        McpErrors.Explained(() => Detach(workspace, repository));

    private DetachedRepository Detach(string workspaceId, string repository)
    {
        if (index.VisibleWorkspaces != null) throw new McpException("Managing server checkouts requires an administrator.");
        var workspace = FindWorkspace(workspaceId);
        var wanted = repository.Trim();
        if (string.IsNullOrWhiteSpace(wanted))
            throw new McpException("Specify the repository path, identity or name to detach.");
        var normalized = RepoAddress.Normalize(wanted);
        var found = WorkspaceRepos.Of(workspace).FirstOrDefault(r =>
            string.Equals(r.Path, wanted, StringComparison.OrdinalIgnoreCase)
            || string.Equals(r.Identity, wanted, StringComparison.OrdinalIgnoreCase)
            || string.Equals(r.Identity, normalized, StringComparison.OrdinalIgnoreCase)
            || string.Equals(r.Name, wanted, StringComparison.OrdinalIgnoreCase));
        if (found == null)
            throw new McpException($"No repository '{wanted}' attached to workspace '{workspace.Id}'. Ask list_workspaces for attached repositories.");
        WorkspaceRepos.Remove(workspace, found.Path);
        return new(workspace.Id, found.Identity, found.Name, found.Path);
    }

    private WorkspaceInfo FindWorkspace(string workspaceId) =>
        index.Workspaces().FirstOrDefault(w => string.Equals(w.Id, workspaceId.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new McpException($"No workspace '{workspaceId}'. Ask list_workspaces for the IDs.");
}

internal sealed record WorkspaceSummary(string Id, string Name, string Mode, IReadOnlyList<string> Boards,
    IReadOnlyList<WorkspaceRepositorySummary> Repositories, string? LoadError);

internal sealed record WorkspaceRepositorySummary(string Identity, string Name, string Path, bool Present);

internal sealed record AttachedRepository(string Workspace, string Identity, string Name, string Path);

internal sealed record DetachedRepository(string Workspace, string Identity, string Name, string Path);
