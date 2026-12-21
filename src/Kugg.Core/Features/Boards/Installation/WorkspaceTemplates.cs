using System.Security.Cryptography;
using System.Text.Json;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Boards.Installation;

/// <summary>Install a template copy or publish changes to inherited boards and their manifest together.</summary>
internal static class WorkspaceTemplates
{
    internal static void InstallCopy(WorkspaceInfo ws, string template)
    {
        using var hold = Workspaces.Exclusive();
        if (Workspaces.ListedBoards(ws.Folder).Count != 0)
            throw new InvalidOperationException("A template copy requires a new workspace.");
        Apply(ws, [template], null);
    }

    // The edit is still private. Publish its manifest together with all validated board files.
    internal static void ApplySelection(WorkspaceInfo ws, WorkspaceInfo edit)
    {
        var revisions = Workspaces.Inheritance(edit);
        if (!revisions.Values.Any(string.IsNullOrEmpty))
        {
            WorkspaceFiles.Publish(ws, edit, [Path.GetFileName(Workspaces.ManifestPath(edit.Folder))]);
            return;
        }
        foreach (var key in Workspaces.Boards(ws))
        {
            var state = Workspaces.StateFolderOf(Workspaces.BoardFolder(ws, key));
            BoardFolders.CheckTarget(KuggHome.Directory, state);
            if (revisions.TryGetValue(key, out var version) && string.IsNullOrEmpty(version)
                && File.Exists(Path.Combine(state, "board-draft.json")))
                throw new InvalidOperationException($"Publish or discard the draft on '{key}' before replacing the board.");
            if (new BoardStore(state).Read().Jobs.Any(card => card.Assignment != null || card.Owner?.IsAlive() == true))
                throw new InvalidOperationException("Stop running cards before changing the workspace template.");
        }
        Apply(ws, Workspaces.Settings(edit).Templates, revisions, edit);
        WorkspaceLoadErrors.Clear(ws);
    }

    private static Dictionary<string, Dictionary<string, string>> ChangedBoards(
        WorkspaceInfo ws, List<string> templates, Dictionary<string, string>? revisions)
    {
        var updates = new Dictionary<string, Dictionary<string, string>>();
        foreach (var (board, files) in templates.Distinct().SelectMany(id => BoardTemplate.Materialize(id, ws.Id == Workspaces.DemoId)))
        {
            if (revisions != null)
            {
                if (!revisions.TryGetValue(board, out var previous)) continue;
                var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(files.OrderBy(f => f.Key, StringComparer.Ordinal)));
                var revision = Convert.ToHexStringLower(hash);
                if (previous == revision) continue;
                revisions[board] = revision;
            }
            updates.Add(board, files);
        }
        return updates;
    }

    internal static void Apply(WorkspaceInfo ws, List<string> templates, Dictionary<string, string>? revisions,
        WorkspaceInfo? edit = null)
    {
        var updates = ChangedBoards(ws, templates, revisions);
        // A release can change only a skill or guideline. Shared files in a mixed workspace
        // may also be used by independent boards, so only fill missing defaults there.
        var inheritsAll = revisions != null && Workspaces.ListedBoards(ws.Folder).All(revisions.ContainsKey);
        var skills = Workspaces.SkillsFolder(ws);
        var refreshSkills = inheritsAll ? SkillPackage.Workspace.NeedsUpdate(skills) : SkillPackage.Workspace.MissingFiles(skills);
        if (updates.Count == 0 && !refreshSkills)
        {
            WorkspaceDocuments.LoadLocal(ws);
            return;
        }

        // Stage beside the target, including local boards, shared YAML files and owner decisions.
        // Only a changed, explicitly linked board gets a new definition.
        BoardFolders.CheckTarget(ws.RepositoryRoot ?? Workspaces.Root, ws.Folder);
        var image = ws with { Folder = Path.Combine(ws.Folder, ".staging-" + Guid.NewGuid().ToString("N")) };
        Directory.CreateDirectory(image.Folder);
        try
        {
            var documents = StageWorkspace(ws, image, edit);
            if (inheritsAll && refreshSkills) SkillPackage.Workspace.Sync(Workspaces.SkillsFolder(image));
            else if (refreshSkills) SkillCatalog.SeedWorkspaceSkills(image.Folder);
            Workspaces.IncludeTemplateBoards(image, templates.SelectMany(BoardTemplate.BoardsOf).ToList(), updates.Keys);
            foreach (var (board, files) in updates) ReplaceDefinition(image, board, files);
            if (revisions != null && updates.Count > 0) Workspaces.RecordRevisions(image, revisions);
            WorkspaceDocuments.LoadLocal(image);
            var paths = Directory.EnumerateFileSystemEntries(image.Folder).Concat(documents)
                .Select(Path.GetFileName).OfType<string>();
            WorkspaceFiles.Publish(ws, image, paths);
        }
        finally { Directory.Delete(image.Folder, true); }
    }

    private static List<string> StageWorkspace(WorkspaceInfo ws, WorkspaceInfo image, WorkspaceInfo? edit)
    {
        var documents = WorkspaceResources.YamlFiles(ws.Folder).ToList();
        var manifest = Workspaces.ManifestPath(ws.Folder);
        foreach (var file in documents)
        {
            BoardFolders.CheckTarget(ws.Folder, file);
            var source = edit != null && file == manifest ? Workspaces.ManifestPath(edit.Folder) : file;
            File.Copy(source, Path.Combine(image.Folder, Path.GetFileName(file)));
        }
        foreach (var folder in new[] { Workspaces.BoardsRoot(ws), Workspaces.SkillsFolder(ws) })
        {
            BoardFolders.CheckTarget(ws.Folder, folder);
            if (Directory.Exists(folder)) BoardFolders.Snapshot(folder, Path.Combine(image.Folder, Path.GetFileName(folder)));
        }
        return documents;
    }

    // Keep files outside the compiled board inventory (memory, board skills and owner assets).
    // Restore them after exporting so they don't become template-owned on the next refresh.
    private static void ReplaceDefinition(WorkspaceInfo image, string board, Dictionary<string, string> files)
    {
        var folder = Workspaces.BoardFolder(image, board);
        var inventory = WorkspaceDocuments.InventoryPath(folder);
        var owned = File.Exists(inventory) ? File.ReadLines(inventory) :
            WorkspaceResources.Files(image.Folder).Values.SelectMany(docs => docs)
                .Where(doc => WorkspaceResources.BoardIdOf(doc) == board).Select(doc => WorkspaceResources.Parse(doc).Path);
        var managed = owned.ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var previous = folder + ".previous-" + Guid.NewGuid().ToString("N");
        if (Directory.Exists(folder)) BoardFolders.MoveDirectory(folder, previous);
        WorkspaceDocuments.Install(image, board, files);
        WorkspaceDocuments.Export(image, board);
        if (!Directory.Exists(previous)) return;
        foreach (var source in Directory.EnumerateFiles(previous, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(previous, source).Replace('\\', '/');
            if (managed.Contains(relative)) continue;
            var target = Path.Combine(folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(source, target);
        }
        Directory.Delete(previous, true);
    }
}
