using System.ComponentModel;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Infrastructure.Mcp;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Kugg.Dashboard.Features.WorkspaceFolders;

/// <summary>Workspaces and their attached Git repositories over MCP: inspect what is wired up and
/// attach or detach server checkouts and runner identities.</summary>
[McpServerToolType]
internal sealed class WorkspaceTools(BoardIndex index, RunnerQueue queue)
{
    [McpServerTool(Name = "list_workspaces", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Visible workspaces with ID, name, mode, boards, repositories and load errors. Choose the only workspace or ask the user which one first. Runner links have no server path. Check identity before creating a card.")]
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
                WorkspaceLoadErrors.Get(workspace));
        })];

    [McpServerTool(Name = "attach_repository", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Ask permission naming the repository and workspace first. After an explicit yes, attach exactly one server checkout or online runner identity. Cancel before creating the card on refusal. Use detach_repository to undo.")]
    public Task<AttachedRepository> AttachRepository(
        [Description("Workspace ID from list_workspaces.")] string workspace,
        [Description("True only after the user approved adding this repository to this workspace.")] bool confirmed = false,
        [Description("Folder inside a Git checkout on the server only.")] string? path = null,
        [Description("Exact identity from runner_status for external runners. Never send a runner folder as path.")] string? runnerRepository = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.ExplainedAsync(() => AttachAsync(workspace, confirmed, path, runnerRepository, cancellationToken));

    private async Task<AttachedRepository> AttachAsync(string workspaceId, bool confirmed, string? path, string? runnerRepository, CancellationToken token)
    {
        if (index.VisibleWorkspaces != null) throw new McpException("Managing workspace repositories requires an administrator.");
        var workspace = FindWorkspace(workspaceId);
        if (!confirmed) throw new McpException($"Ask the user before adding a repository to {workspace.Name}. Only pass confirmed after approval.");
        if ((path == null) == (runnerRepository == null))
            throw new McpException("Specify either path on this server or runnerRepository from runner_status.");
        if (runnerRepository != null)
        {
            var link = await Workspaces.ExclusiveAsync(() => queue.AttachRepository(workspace, runnerRepository), token);
            return new(workspace.Id, link.Identity, link.Name, link.Path);
        }
        if (string.IsNullOrWhiteSpace(path))
            throw new McpException("Enter the repository's folder path on this machine.");
        var typed = path.Trim();
        if (typed == "~" || typed.StartsWith("~/", StringComparison.Ordinal) || typed.StartsWith("~\\", StringComparison.Ordinal))
            typed = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + typed[1..];
        var folder = Path.GetFullPath(typed);
        if (!Directory.Exists(folder))
            throw new McpException(queue.ExternalRunnersOnly
                ? $"{folder} does not exist on this Kugg server (running with external runners). Run 'kugg checkout --register' inside your project for a personal runner. For a standalone runner use 'kugg-runner register \"{typed}\"'."
                : $"{folder} does not exist on this machine.");
        var processes = new ProcessRunner();
        if (processes.Locate("git") is null)
            throw new McpException("Git is not installed on this Kugg server: register repositories on the machine running kugg-runner with 'kugg-runner register <path>'.");
        var root = await new GitCli(processes).MainCheckoutAsync(folder, token);
        if (root == null)
            throw new McpException($"{folder} is not inside a Git repository with a checkout.");
        var repo = await Workspaces.ExclusiveAsync(() =>
        {
            if (WorkspaceRepos.WorkspaceOf(root) is { } owner && owner.Id != workspace.Id)
                throw new McpException($"This checkout already belongs to {owner.Name}. Disconnect it there first.");
            return WorkspaceRepos.Add(workspace, root);
        }, token);
        RepoRegistry.Remember(root);
        return new(workspace.Id, repo.Identity, repo.Name, repo.Path);
    }

    [McpServerTool(Name = "detach_repository", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Detach a repository from a global workspace by its path, identity or name from list_workspaces. For a repo workspace use Disconnect in the dashboard.")]
    public Task<DetachedRepository> DetachRepository(
        [Description("The workspace's ID from list_workspaces.")] string workspace,
        [Description("The repository's path, remote identity or unique name from list_workspaces.")] string repository,
        CancellationToken cancellationToken = default) =>
        McpErrors.ExplainedAsync(() => Workspaces.ExclusiveAsync(() => Detach(workspace, repository), cancellationToken));

    private DetachedRepository Detach(string workspaceId, string repository)
    {
        if (index.VisibleWorkspaces != null) throw new McpException("Managing workspace repositories requires an administrator.");
        var workspace = FindWorkspace(workspaceId);
        var wanted = repository.Trim();
        if (string.IsNullOrWhiteSpace(wanted))
            throw new McpException("Specify the repository path, identity or name to detach.");
        var normalized = RepoAddress.Normalize(wanted);
        var repos = WorkspaceRepos.Of(workspace);
        var matches = repos.Where(r =>
            string.Equals(r.Path, wanted, StringComparison.OrdinalIgnoreCase)
            || string.Equals(r.Identity, wanted, StringComparison.OrdinalIgnoreCase)
            || string.Equals(r.Identity, normalized, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0)
            matches = repos.Where(r => string.Equals(r.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count > 1)
            throw new McpException($"Multiple repositories match '{wanted}'. Specify a unique path or identity from list_workspaces.");
        if (matches.Count == 0)
            throw new McpException($"No repository '{wanted}' attached to workspace '{workspace.Id}'. Ask list_workspaces for attached repositories.");
        var found = matches[0];
        if (found.RunnerOnly) WorkspaceRepos.DetachRunner(workspace, found.Identity);
        else WorkspaceRepos.Remove(workspace, found.Path);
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
