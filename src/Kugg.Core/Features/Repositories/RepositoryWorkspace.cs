using Kugg.Features.Boards.Definitions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.Repositories;

/// <summary>A machine-local registration of an explicitly chosen Git workspace.
/// The checkout contains the editable definitions. It cannot redirect the registration.</summary>
internal static class RepositoryWorkspace
{
    internal const string Link = ".repository";

    internal static string WorkspacesFolder(string root) => Path.Combine(root, ".kugg", "workspaces");

    internal static string Folder(string root, string id)
    {
        if (!Path.IsPathFullyQualified(root) || !BoardDefinition.IsId(id))
            throw new InvalidDataException("Invalid repository workspace path.");
        return Path.Combine(WorkspacesFolder(root), id);
    }

    internal static void RequireFreeCheckout(string root)
    {
        if (!Directory.Exists(Path.Combine(root, ".git"))) throw new InvalidDataException("Choose the root of a Git checkout.");
        foreach (var ws in Workspaces.All())
            if (WorkspaceRepos.Known(ws).Any(r => WorkspaceRepos.SamePath(r.Path, root)))
                throw new InvalidOperationException($"This checkout already belongs to {ws.Name}. Disconnect it there before adding a workspace.");
    }

    internal static WorkspaceInfo Open(string root, string folder)
    {
        using var hold = Workspaces.Exclusive();
        var id = Path.GetFileName(folder);
        if (!WorkspaceRepos.SamePath(Folder(root, id), folder))
            throw new InvalidDataException("Choose the workspace folder inside .kugg/workspaces/.");
        var registration = Path.Combine(Workspaces.Root, id);
        if (Directory.Exists(registration) || Workspaces.WasDeleted(id))
            throw new InvalidOperationException($"Workspace ID '{id}' is already in use on this machine.");
        RequireFreeCheckout(root);
        var workspace = new WorkspaceInfo(id, id, folder) { RepositoryRoot = root };
        _ = Workspaces.Settings(workspace);
        WorkspaceDocuments.LoadLocal(workspace);
        Register(registration, root);
        return Workspaces.Find(id) ?? throw new InvalidDataException("The workspace could not be opened.");
    }

    // Only the fresh workspace assembled by WorkspaceSetup is moved. Never replace
    // existing checkout content, even when two machines create the same ID.
    internal static WorkspaceInfo Install(WorkspaceInfo created, string root)
    {
        var target = Folder(root, created.Id);
        BoardFolders.CheckTarget(root, target);
        if (Directory.Exists(target) || File.Exists(target))
            throw new InvalidOperationException("This workspace folder already exists. Choose Open existing.");
        var staging = Path.Combine(Path.GetDirectoryName(target)!, ".creating-" + Guid.NewGuid().ToString("N"));
        try
        {
            BoardFolders.Snapshot(created.Folder, staging);
            File.WriteAllText(Path.Combine(staging, ".gitignore"), "/.boards/\n/.display-order\n/.staging-*\n/.editing-*\n");
            BoardFolders.MoveDirectory(staging, target);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
        var previous = Path.Combine(Workspaces.Root, ".created-" + Guid.NewGuid().ToString("N"));
        BoardFolders.MoveDirectory(created.Folder, previous);
        try { Register(created.Folder, root); }
        finally { Directory.Delete(previous, true); }
        return created with { Folder = target, RepositoryRoot = root };
    }

    private static void Register(string registration, string root)
    {
        var staging = Path.Combine(Workspaces.Root, ".register-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            AtomicFile.Write(Path.Combine(staging, Link), root);
            BoardFolders.MoveDirectory(staging, registration);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }

    internal static void ValidateFiles(WorkspaceInfo workspace)
    {
        if (workspace.RepositoryRoot == null) return;
        BoardFolders.CheckTarget(workspace.RepositoryRoot, workspace.Folder);
        if (!Directory.Exists(Path.Combine(workspace.RepositoryRoot, ".git")) || !Directory.Exists(workspace.Folder))
            throw new InvalidDataException("The registered Git checkout or workspace folder is unavailable.");
        foreach (var file in WorkspaceResources.YamlFiles(workspace.Folder))
            BoardFolders.CheckTarget(workspace.Folder, file);
        BoardFolders.CheckTarget(workspace.Folder, Path.Combine(workspace.Folder, "boards"));
        BoardFolders.CheckTarget(workspace.Folder, Workspaces.SkillsFolder(workspace));
        BoardFolders.CheckTarget(workspace.Folder, Path.Combine(workspace.Folder, Workspaces.BoardsFolderName));
    }
}
