using System.Security.Cryptography;
using System.Text.Json;
using Kugg.Boards;

namespace Kugg.Engine;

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
        FirstStart.ClearError(ws);
    }

    internal static void Apply(WorkspaceInfo ws, List<string> templates, Dictionary<string, string>? revisions,
        WorkspaceInfo? edit = null)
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
        if (updates.Count == 0)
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
            var documents = WorkspaceResources.YamlFiles(ws.Folder).ToList();
            var manifest = Workspaces.ManifestPath(ws.Folder);
            foreach (var file in documents)
            {
                BoardFolders.CheckTarget(ws.Folder, file);
                var source = edit != null && file == manifest ? Workspaces.ManifestPath(edit.Folder) : file;
                File.Copy(source, Path.Combine(image.Folder, Path.GetFileName(file)));
            }
            var boardRoot = Path.GetDirectoryName(Workspaces.BoardFolder(ws, FirstStart.DefaultBoard))!;
            foreach (var folder in new[] { boardRoot, Workspaces.SkillsFolder(ws) })
            {
                BoardFolders.CheckTarget(ws.Folder, folder);
                if (Directory.Exists(folder)) BoardFolders.Snapshot(folder, Path.Combine(image.Folder, Path.GetFileName(folder)));
            }
            SkillCatalog.SeedWorkspaceSkills(image.Folder);
            // Shared skills may also serve independent boards. Only restore packaged defaults
            // when the entire workspace inherits its definitions. Keep additional user skills.
            if (revisions != null && Workspaces.ListedBoards(ws.Folder).All(revisions.ContainsKey))
                foreach (var file in KuggSkills.GlobalFiles().Concat(KuggSkills.WorkspaceFiles()))
                    File.WriteAllBytes(Path.Combine(Workspaces.SkillsFolder(image), file.RelativePath), file.Content);
            Workspaces.IncludeTemplateBoards(image, templates.SelectMany(BoardTemplate.BoardsOf).ToList(), updates.Keys);
            foreach (var (board, files) in updates)
            {
                WorkspaceDocuments.Install(image, board, files);
                var memory = Path.Combine(Workspaces.BoardFolder(ws, board), "memory");
                if (Directory.Exists(memory))
                    BoardFolders.Snapshot(memory, Path.Combine(Workspaces.BoardFolder(image, board), "memory"));
                WorkspaceDocuments.Export(image, board);
            }
            if (revisions != null) Workspaces.RecordRevisions(image, revisions);
            WorkspaceDocuments.LoadLocal(image);
            var paths = Directory.EnumerateFileSystemEntries(image.Folder).Concat(documents)
                .Select(Path.GetFileName).OfType<string>();
            WorkspaceFiles.Publish(ws, image, paths);
        }
        finally { Directory.Delete(image.Folder, true); }
    }
}
