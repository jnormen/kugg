using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.Repositories;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.WorkspaceFolders;

/// <summary>Creates workspaces and imports their editable board definitions.</summary>
internal static class WorkspaceSetup
{
    public static WorkspaceInfo Create(string name, WorkspaceInfo? copyFrom = null, bool empty = false,
        string? repositoryRoot = null, string? template = null, bool inherit = false, List<string>? templates = null)
    {
        if (template != null && templates != null)
            throw new InvalidDataException("Choose a single template or a list of templates.");
        if (template != null) templates = [template];
        if (inherit && templates == null)
            throw new InvalidDataException("Choose a template to inherit.");
        if (copyFrom != null && empty || templates != null && (copyFrom != null || empty))
            throw new InvalidDataException("Choose a template, an empty workspace or a copy.");
        if (templates != null)
        {
            Workspaces.ValidateMode(Workspaces.FollowTemplateMode, templates);
            if (templates.Distinct().Count() != templates.Count || templates.Count > 1 && templates.Any(BoardTemplate.Sets.ContainsKey))
                throw new InvalidDataException("Choose a linked set or individual factories, once each.");
        }
        using var hold = Workspaces.Exclusive();
        if (repositoryRoot != null) RepositoryWorkspace.RequireFreeCheckout(repositoryRoot);
        var workspace = Workspaces.Create(name);
        try
        {
            if (templates != null)
            {
                if (inherit)
                {
                    Workspaces.SetMode(workspace, Workspaces.FollowTemplateMode, templates);
                    WorkspaceTemplates.Apply(workspace, templates, Workspaces.Inheritance(workspace));
                }
                else WorkspaceTemplates.InstallCopy(workspace, templates);
            }
            else if (copyFrom != null) CopyBoards(copyFrom, workspace);
            else if (!empty)
            {
                BoardInstaller.Create(workspace.Folder, BoardTemplate.Default);
                WorkspaceDocuments.Export(workspace, BoardTemplate.Default);
            }
            var created = repositoryRoot == null ? workspace : RepositoryWorkspace.Install(workspace, repositoryRoot);
            if (templates != null) AgentExamples.Install(created, templates);
            return created;
        }
        catch
        {
            if (Directory.Exists(workspace.Folder) && !File.Exists(Path.Combine(workspace.Folder, RepositoryWorkspace.Link))) Directory.Delete(workspace.Folder, recursive: true);
            throw;
        }
    }

    private static void CopyBoards(WorkspaceInfo source, WorkspaceInfo workspace)
    {
        RepositoryWorkspace.ValidateFiles(source);
        var skills = Workspaces.SkillsFolder(source);
        if (Directory.Exists(skills))
        {
            BoardFolders.CheckTarget(source.Folder, skills);
            BoardFolders.Snapshot(skills, Workspaces.SkillsFolder(workspace));
        }
        var keys = Workspaces.Boards(source);
        foreach (var key in keys)
        {
            var board = Workspaces.BoardFolder(source, key);
            BoardFolders.CheckTarget(source.Folder, board);
            var target = Workspaces.BoardFolder(workspace, key);
            BoardFolders.Snapshot(board, target);
            var inventory = WorkspaceDocuments.InventoryPath(board);
            if (File.Exists(inventory)) File.Copy(inventory, WorkspaceDocuments.InventoryPath(target));
            Workspaces.AddBoard(workspace, key);
        }

        // Copy the authored documents, including edits picked up by the next startup and assets
        // such as scripts. A legacy board with only its execution folder is exported once.
        var copied = new HashSet<string>();
        foreach (var (file, documents) in WorkspaceResources.Files(source.Folder))
        {
            var portable = new List<string>();
            foreach (var document in documents)
            {
                // Connection and trigger documents contain only portable settings. Credentials never travel with a copy.
                if (WorkspaceResources.IsConnection(document) || WorkspaceResources.IsTrigger(document))
                {
                    portable.Add(document);
                    continue;
                }
                if (WorkspaceResources.BoardIdOf(document) is not { } board || !keys.Contains(board)) continue;
                portable.Add(document);
                copied.Add(board);
            }
            if (portable.Count == 0) continue;
            var target = Path.Combine(workspace.Folder, Path.GetFileName(file));
            if (File.Exists(target)) portable.Insert(0, BoardDefinition.ReadText(target));
            AtomicFile.Write(target, WorkspaceResources.Join(portable));
        }
        if (copied.Count > 0) WorkspaceDocuments.LoadLocal(workspace);
        foreach (var key in keys.Where(key => !copied.Contains(key)))
        {
            BoardDefinition.Load(Workspaces.BoardFolder(workspace, key));
            WorkspaceDocuments.Export(workspace, key);
        }
    }

    public static WorkspaceInfo Edit(WorkspaceInfo workspace, string name, string? mode, List<string>? templates, string? importBoard,
        List<string>? inheritedBoards = null)
    {
        using var hold = Workspaces.Exclusive();
        RepositoryWorkspace.ValidateFiles(workspace);
        if (workspace.RepositoryRoot != null && mode == Workspaces.FollowTemplateMode && inheritedBoards == null)
            throw new InvalidDataException("Select the boards that may receive updates in this repository.");
        if (mode != null) Workspaces.ValidateMode(mode, templates ?? []);
        var manifest = Workspaces.ManifestPath(workspace.Folder);
        var manifestName = Path.GetFileName(manifest);
        var image = workspace with { Folder = Path.Combine(workspace.RepositoryRoot == null ? Workspaces.Root : workspace.Folder, ".editing-" + Guid.NewGuid().ToString("N")) };
        Directory.CreateDirectory(image.Folder);
        try
        {
            File.Copy(manifest, Path.Combine(image.Folder, manifestName));
            var paths = new List<string>();
            if (!string.IsNullOrEmpty(importBoard))
            {
                if ((mode ?? Workspaces.Settings(workspace).Mode) != Workspaces.LocalMode)
                    throw new InvalidDataException("Turn off template updates to import a board here.");
                if (!BoardTemplate.Ids.Contains(importBoard) || File.Exists(Path.Combine(Workspaces.BoardFolder(workspace, importBoard), "board.yaml")))
                    throw new InvalidDataException("Choose a template that has not been imported.");
                StageImport(workspace, image, importBoard, manifest, paths);
            }
            if (mode != null) Workspaces.SetMode(image, mode, templates ?? [], inheritedBoards);
            var edited = Workspaces.Rename(image, name);
            paths.Add(manifestName);
            if (mode == Workspaces.FollowTemplateMode)
            {
                WorkspaceTemplates.ApplySelection(workspace, image);
                AgentExamples.Install(workspace, templates!);
            }
            else
            {
                if (mode == Workspaces.LocalMode) paths.AddRange(WorkspaceTemplates.PreserveDetachedSkills(workspace, image));
                WorkspaceFiles.Publish(workspace, image, paths);
            }
            return workspace with { Name = edited.Name };
        }
        finally { Directory.Delete(image.Folder, true); }
    }

    private static void StageImport(WorkspaceInfo workspace, WorkspaceInfo image, string board, string manifest, List<string> paths)
    {
        var documents = WorkspaceResources.Files(workspace.Folder);
        if (documents.Values.SelectMany(d => d).Where(d => !WorkspaceResources.IsWorkspace(d) && !WorkspaceResources.IsConnection(d) && !WorkspaceResources.IsTrigger(d))
            .Select(WorkspaceResources.Parse).Any(r => r.Board == board))
            throw new InvalidDataException($"The workspace already contains documents for '{board}'.");
        foreach (var file in documents.Keys.Where(p => p != manifest))
            File.Copy(file, Path.Combine(image.Folder, Path.GetFileName(file)));

        var liveSkills = Workspaces.SkillsFolder(workspace);
        var stagedSkills = Workspaces.SkillsFolder(image);
        if (Directory.Exists(liveSkills))
        {
            BoardFolders.CheckTarget(workspace.Folder, liveSkills);
            BoardFolders.Snapshot(liveSkills, stagedSkills);
        }
        SkillCatalog.EnsureGlobalSkills();

        var relativeBoard = Path.GetRelativePath(workspace.Folder, Workspaces.BoardFolder(workspace, board));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(image.Folder, relativeBoard))!);
        WorkspaceDocuments.Install(image, board, BoardTemplate.Files(board).ToDictionary(f => f.Path, f => f.Text));
        var memory = Path.Combine(workspace.Folder, relativeBoard, "memory");
        if (Directory.Exists(memory))
        {
            BoardFolders.CheckTarget(workspace.Folder, memory);
            BoardFolders.Snapshot(memory, Path.Combine(image.Folder, relativeBoard, "memory"));
        }
        Workspaces.AddBoard(image, board);
        WorkspaceDocuments.Export(image, board);
        paths.Add(relativeBoard);
        paths.Add(Path.GetRelativePath(image.Folder, WorkspaceDocuments.InventoryPath(Workspaces.BoardFolder(image, board))));
        paths.Add($"board-{board}.yaml");
    }
}
