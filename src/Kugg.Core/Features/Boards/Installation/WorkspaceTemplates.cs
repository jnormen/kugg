using System.Security.Cryptography;
using System.Text.Json;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Boards.Installation;

/// <summary>Install a template copy or publish changes to inherited boards and their manifest together.</summary>
internal static class WorkspaceTemplates
{
    internal static void InstallCopy(WorkspaceInfo ws, params List<string> templates)
    {
        using var hold = Workspaces.Exclusive();
        if (Workspaces.ListedBoards(ws.Folder).Count != 0)
            throw new InvalidOperationException("A template copy requires a new workspace.");
        Apply(ws, templates, null);
    }

    // When the owner explicitly stops following a board, keep the shared versions
    // it uses, including transitive helpers. Leave existing overrides in place.
    internal static List<string> PreserveDetachedSkills(WorkspaceInfo ws, WorkspaceInfo image)
    {
        var paths = new List<string>();
        var next = Workspaces.Inheritance(image);
        foreach (var key in Workspaces.Inheritance(ws).Keys.Except(next.Keys))
        {
            var board = Workspaces.BoardFolder(ws, key);
            BoardFolders.CheckTarget(ws.Folder, board);
            if (!File.Exists(Path.Combine(board, "board.yaml"))) continue;
            foreach (var skill in SkillCatalog.RequiredSkills(BoardDefinition.Load(board)))
            {
                if (skill.Scope != SkillCatalog.GlobalScope) continue;
                var target = Path.Combine(board, "skills", skill.Id);
                BoardFolders.CheckTarget(board, target);
                if (Directory.Exists(target) || File.Exists(target) ||
                    skill.Folder != null && File.Exists(Path.Combine(board, "skills", skill.Folder, "SKILL.md")))
                    throw new InvalidDataException($"Cannot preserve '{skill.Id}' over files on board '{key}'.");
                var path = Path.GetRelativePath(ws.Folder, target);
                BoardFolders.Snapshot(skill.Directory, Path.Combine(image.Folder, path));
                paths.Add(path);
            }
        }
        return paths;
    }

    // The edit is still private. Publish its manifest together with all validated board files.
    internal static void ApplySelection(WorkspaceInfo ws, WorkspaceInfo edit)
    {
        var revisions = Workspaces.Inheritance(edit);
        if (!revisions.Values.Any(string.IsNullOrEmpty))
        {
            var paths = PreserveDetachedSkills(ws, edit);
            paths.Add(Path.GetFileName(Workspaces.ManifestPath(edit.Folder)));
            WorkspaceFiles.Publish(ws, edit, paths);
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
                var revision = Revision(files);
                if (previous == revision) continue;
                revisions[board] = revision;
            }
            updates.Add(board, files);
        }
        return updates;
    }

    private static string Revision(Dictionary<string, string> files) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(files.OrderBy(f => f.Key, StringComparer.Ordinal))));

    // Recognize the exact earlier packages, including an upgrade that skips
    // the documentation cleanup. Never re-export unrelated owner YAML here.
    private static bool TryUpgradeAssignments(WorkspaceInfo image, string board, Dictionary<string, string> files, string? previous)
    {
        if (string.IsNullOrEmpty(previous)) return false;
        const string guide = "docs/documentation-workflow";
        const string placement = "docs/suggest-doc-modules";
        const string pair = guide + ", " + placement;
        const string shared = "skills: [workflow/acceptance]";
        const string decision = "workflow/acceptance, workflow/pr-approve";
        const string removed = "review/repository-health, review/design-review, review/security-review, review/test-mindset, review/observability-review, review/ui-review, review/ux-review";
        const string extended = decision + ", " + removed;
        var prior = files.ToDictionary();
        bool MatchPackage()
        {
            if (Revision(prior) == previous) return true;
            var withPlacement = prior.ToDictionary(f => f.Key, f => f.Value.Replace(guide, pair));
            if (Revision(withPlacement) != previous) return false;
            prior = withPlacement;
            return true;
        }

        if (!MatchPackage())
        {
            if (!files.TryGetValue("steps/specialists.yaml", out var panel) ||
                !files.TryGetValue("steps/review.yaml", out var review)) return false;
            prior["steps/specialists.yaml"] = panel.Replace("\nagents:", "\n" + shared + "\nagents:");
            prior["steps/review.yaml"] = review.Replace(decision + "]", extended + "]");
            if (!MatchPackage()) return false;
        }

        var catalog = SkillCatalog.VisibleForBoard(Workspaces.BoardFolder(image, board), image.Folder);
        bool Original(string id)
        {
            if (!catalog.TryGetValue(id, out var entry)) return id == placement;
            var package = id == placement ? KuggSkills.CompatibilityFiles() : KuggSkills.FilesFor(id);
            return entry.Scope == SkillCatalog.GlobalScope && File.ReadAllBytes(entry.SkillFile).AsSpan()
                .SequenceEqual(package.Single(f => f.RelativePath == id + "/SKILL.md").Content);
        }

        foreach (var (path, text) in prior.Where(f => files[f.Key] != f.Value))
        {
            var assignment = WorkspaceResources.FromFile(board, path, text).Document.Split('\n')
                .Single(line => line.Contains(pair) || line.Trim() == shared || line.Contains(extended));
            if (assignment.Contains(pair) && Original(guide) && Original(placement))
                ReplaceAssignment(image, board, path, assignment, assignment.Replace(pair, guide));
            if (assignment.Trim() == shared && Original("workflow/acceptance"))
                ReplaceAssignment(image, board, path, assignment, "");
            if (assignment.Contains(extended) && Original("review/delivery") && removed.Split(", ").All(Original))
                ReplaceAssignment(image, board, path, assignment, assignment.Replace(extended, decision));
        }
        return true;
    }

    // A linked template can still contain owner-edited steps. Identify the previous
    // package by its full revision and replace only unmodified step documents.
    private static bool TryUpgradeReviewDefaults(WorkspaceInfo image, string board, Dictionary<string, string> files, string? previous)
    {
        if (string.IsNullOrEmpty(previous)) return false;
        var prior = files.ToDictionary();
        foreach (var (key, text) in files)
            if (key.StartsWith("steps/", StringComparison.Ordinal))
                prior[key] = text.Replace("\nmodels: [automatic]\n", "\n")
                    .Replace("\n    models: [automatic]\n", "\n").Replace("\n    effort: high\n", "\n");
        var changes = prior.Where(f => files[f.Key] != f.Value).ToDictionary(
            f => WorkspaceResources.FromFile(board, f.Key, f.Value).Document.TrimEnd(),
            f => WorkspaceResources.FromFile(board, f.Key, files[f.Key]).Document.TrimEnd());
        if (changes.Count == 0 || !TryUpgradeAssignments(image, board, prior, previous)) return false;

        foreach (var file in WorkspaceResources.YamlFiles(image.Folder))
        {
            var source = BoardDefinition.ReadText(file);
            var updated = source;
            foreach (var (offset, document) in WorkspaceResources.Documents(source).Reverse())
            {
                var old = document.TrimEnd();
                if (!changes.TryGetValue(old.ReplaceLineEndings("\n"), out var replacement)) continue;
                if (old.Contains("\r\n")) replacement = replacement.ReplaceLineEndings("\r\n");
                updated = updated.Remove(offset, old.Length).Insert(offset, replacement);
            }
            if (updated != source) File.WriteAllText(file, updated);
        }
        return true;
    }

    private static void ReplaceAssignment(WorkspaceInfo image, string board, string path, string assignment, string replacement)
    {
        foreach (var file in WorkspaceResources.YamlFiles(image.Folder))
        {
            var source = BoardDefinition.ReadText(file);
            foreach (var doc in WorkspaceResources.Documents(source))
            {
                if (WorkspaceResources.BoardIdOf(doc.Text) != board || WorkspaceResources.Parse(doc.Text).Path != path) continue;
                var start = doc.Text.IndexOf("\n" + assignment, StringComparison.Ordinal) + 1;
                if (start == 0 || doc.Text.LastIndexOf(assignment, StringComparison.Ordinal) != start) continue;
                var end = start + assignment.Length;
                if (end < doc.Text.Length && doc.Text[end] is not ('\r' or '\n')) continue;
                if (replacement.Length == 0)
                {
                    if (end < doc.Text.Length && doc.Text[end] == '\r') end++;
                    if (end < doc.Text.Length && doc.Text[end] == '\n') end++;
                }
                var offset = doc.Offset + start;
                File.WriteAllText(file, source.Remove(offset, end - start).Insert(offset, replacement));
                return;
            }
        }
    }

    internal static void Apply(WorkspaceInfo ws, List<string> templates, Dictionary<string, string>? revisions,
        WorkspaceInfo? edit = null)
    {
        var before = revisions?.ToDictionary();
        var updates = ChangedBoards(ws, templates, revisions);
        SkillCatalog.EnsureGlobalSkills();
        // Existing independent boards can depend on the exact workspace versions.
        var inheritsAll = revisions != null && Workspaces.ListedBoards(ws.Folder).All(revisions.ContainsKey);
        var skills = Workspaces.SkillsFolder(ws);
        var migrate = inheritsAll && SkillPackage.Global.HasWorkspacePackage(skills);
        if (updates.Count == 0 && !migrate)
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
            if (edit != null) PreserveDetachedSkills(ws, image);
            if (migrate)
            {
                SkillPackage.Global.RemoveWorkspacePackage(Workspaces.SkillsFolder(image), HomeLayout.Skills);
                documents.Add(skills);
            }
            Workspaces.IncludeTemplateBoards(image, templates.SelectMany(BoardTemplate.BoardsOf).ToList(), updates.Keys);
            foreach (var (board, files) in updates)
                if (!TryUpgradeAssignments(image, board, files, before?.GetValueOrDefault(board))
                    && !TryUpgradeReviewDefaults(image, board, files, before?.GetValueOrDefault(board)))
                    ReplaceDefinition(image, board, files);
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
