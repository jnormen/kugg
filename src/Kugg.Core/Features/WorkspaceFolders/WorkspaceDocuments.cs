using System.Text;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Connections;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Home;
using static Kugg.Features.WorkspaceFolders.WorkspaceResources;

namespace Kugg.Features.WorkspaceFolders;

/// <summary>Installs validated board definitions and publishes editor changes to their workspace documents.</summary>
internal static class WorkspaceDocuments
{
    internal static void Export(WorkspaceInfo workspace, string key, IReadOnlyDictionary<string, string?>? changes = null)
    {
        var board = Workspaces.BoardFolder(workspace, key);
        if (!Directory.Exists(board)) return;
        using var hold = Workspaces.Exclusive();
        BoardFolders.CheckTarget(workspace.Folder, board);
        var files = Files(workspace.Folder);
        bool BelongsToBoard(string doc) => BoardIdOf(doc) == key;
        var fullExport = changes == null || !files.Values.Any(docs => docs.Any(BelongsToBoard));
        var entries = fullExport ? ReadBoardFiles(key, board) : new Dictionary<string, Resource>(StringComparer.OrdinalIgnoreCase);
        var edits = new Dictionary<string, string?>();
        if (changes != null)
        {
            // Install referenced files before switching the manifest, then remove retired files.
            foreach (var (reference, text) in changes.OrderBy(c => c.Value == null ? 3 : c.Key == "./board.yaml" ? 2 : c.Key.StartsWith("./columns/") ? 1 : 0))
            {
                if (!reference.StartsWith("./", StringComparison.Ordinal) || !IsRelativePath(reference[2..]))
                    throw new InvalidDataException($"Invalid board-relative path '{reference}'.");
                var relative = reference[2..];
                var path = Path.Combine(board, relative);
                BoardFolders.CheckTarget(workspace.Folder, path);
                edits[path] = text != null && File.Exists(path) && BoardDefinition.ReadText(path).Contains("\r\n")
                    ? text.ReplaceLineEndings("\r\n") : text;
                if (text != null) entries[relative] = FromFile(key, relative, text);
                else entries.Remove(relative);
            }
        }
        PlanDocuments(workspace, key, files, entries, changes, edits);
        PublishEdits(workspace, edits);
    }

    private static Dictionary<string, Resource> ReadBoardFiles(string key, string board)
    {
        var entries = new Dictionary<string, Resource>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var path in Directory.EnumerateFiles(board, "*", options))
        {
            var relative = Path.GetRelativePath(board, path).Replace('\\', '/');
            if (relative.StartsWith("skills/", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("memory/", StringComparison.OrdinalIgnoreCase) ||
                relative.Equals("README.md", StringComparison.OrdinalIgnoreCase) || relative.Split('/').Any(s => s.StartsWith('.'))) continue;
            try
            {
                var text = File.ReadAllText(path, new UTF8Encoding(false, throwOnInvalidBytes: true));
                if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) continue;
                entries.Add(relative, FromFile(key, relative, text));
            }
            catch (DecoderFallbackException) { /* Binary assets remain in the board's directory. */ }
        }
        return entries;
    }

    private static void PlanDocuments(WorkspaceInfo workspace, string key, Dictionary<string, string[]> files,
        Dictionary<string, Resource> entries, IReadOnlyDictionary<string, string?>? changes, Dictionary<string, string?> edits)
    {
        var target = Path.Combine(workspace.Folder, $"board-{key}.yaml");
        files.TryAdd(target, []);
        var updates = new Dictionary<string, List<string>>(files.Comparer);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var managed = new List<string>();
        foreach (var (file, docs) in files)
        {
            updates[file] = docs.Select(UpdateDocument).OfType<string>().ToList();
        }
        foreach (var resource in entries.Values)
        {
            managed.Add(resource.Path);
            updates[target].Add(resource.Document);
        }
        foreach (var (file, docs) in updates)
        {
            if (docs.SequenceEqual(files[file])) continue;
            BoardFolders.CheckTarget(workspace.Folder, file);
            edits[file] = docs.Count == 0 ? null : Join(docs);
        }
        edits[InventoryPath(Workspaces.BoardFolder(workspace, key))] = Inventory(managed);

        string? UpdateDocument(string document)
        {
            if (BoardIdOf(document) != key) return document;
            var item = Parse(document);
            if (!seen.Add(item.Path)) throw new InvalidDataException($"Duplicate {item.Kind} '{item.Id}' on board '{key}'.");
            entries.Remove(item.Path, out var replacement);
            var keepOriginal = changes != null && !changes.ContainsKey("./" + item.Path);
            var text = keepOriginal ? document : replacement?.Document;
            if (text != null) managed.Add(item.Path);
            return text;
        }
    }

    // Kept beside the compiled board so card snapshots contain only the board's own files.
    internal static string InventoryPath(string board) => Path.Combine(Path.GetDirectoryName(board)!, "." + Path.GetFileName(board) + ".files");
    private static string Inventory(IEnumerable<string> paths) => string.Join('\n', paths.Order(StringComparer.Ordinal));

    private static WorkspaceInfo Staging(WorkspaceInfo workspace) => workspace with
    {
        Folder = Directory.CreateDirectory(Path.Combine(workspace.Folder, ".staging-" + Guid.NewGuid().ToString("N"))).FullName
    };

    // Keep an exact copy of the affected files, including any comments and unmanaged board assets.
    // The staged publish removes this board's documents even when several boards share a YAML file.
    internal static void RemoveBoard(WorkspaceInfo workspace, string key, string archive)
    {
        var board = Workspaces.BoardFolder(workspace, key);
        BoardFolders.CheckTarget(workspace.Folder, board);
        var manifest = Workspaces.ManifestPath(workspace.Folder);
        var replacement = Workspaces.ManifestWithoutBoard(workspace, key);
        var edits = new Dictionary<string, string?>();
        foreach (var (file, docs) in Files(workspace.Folder))
        {
            if (file != manifest && !docs.Any(d => BoardIdOf(d) == key)) continue;
            BoardFolders.CheckTarget(workspace.Folder, file);
            File.Copy(file, Path.Combine(archive, Path.GetFileName(file)));
            var keep = docs.Where(d => BoardIdOf(d) != key)
                .Select(d => file == manifest && IsWorkspace(d) ? replacement : d).ToArray();
            edits[file] = keep.Length == 0 ? null : Join(keep);
        }
        if (!edits.ContainsKey(manifest)) throw new InvalidDataException("The workspace manifest is missing.");
        var inventory = InventoryPath(board);
        BoardFolders.CheckTarget(workspace.Folder, inventory);
        if (File.Exists(inventory))
        {
            File.Copy(inventory, Path.Combine(archive, Path.GetFileName(inventory)));
            edits[inventory] = null;
        }
        var savedBoard = Path.Combine(archive, "board");
        BoardFolders.Snapshot(board, savedBoard);
        if (Directory.EnumerateFileSystemEntries(savedBoard, ".git", SearchOption.AllDirectories).Any())
            throw new InvalidOperationException("Move the Git checkout outside this board before deleting it.");
        edits[board] = null;
        PublishEdits(workspace, edits);
    }

    private static void PublishEdits(WorkspaceInfo workspace, Dictionary<string, string?> edits)
    {
        if (edits.Count == 0) return;
        var image = Staging(workspace);
        try
        {
            var paths = new List<string>();
            foreach (var (target, text) in edits)
            {
                var relative = Path.GetRelativePath(workspace.Folder, target);
                paths.Add(relative);
                if (text != null) WriteFile(image.Folder, relative, text);
            }
            WorkspaceFiles.Publish(workspace, image, paths);
        }
        finally { Directory.Delete(image.Folder, true); }
    }

    internal static void LoadLocal(WorkspaceInfo workspace)
    {
        using var hold = Workspaces.Exclusive();
        LoadDocuments(workspace, publish: true);
    }

    internal static void Lint(WorkspaceInfo workspace)
    {
        var (mode, templates) = Workspaces.Settings(workspace);
        Workspaces.ValidateMode(mode, templates);
        if (mode == Workspaces.FollowTemplateMode) Workspaces.Inheritance(workspace);
        LoadDocuments(workspace, publish: false);
    }

    private static void LoadDocuments(WorkspaceInfo workspace, bool publish)
    {
        var documents = YamlFiles(workspace.Folder).SelectMany(Sources).ToLookup(d => d.Read(IsWorkspace));
        if (documents[true].Count() != 1) throw new InvalidDataException("Expected one Workspace document in the workspace folder.");
        var boards = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var origins = new Dictionary<(string Board, string Path), Source>();
        var resources = documents[false].ToLookup(d => d.Read(IsConnection));
        var connections = ConnectionDefinition.ValidateAll(resources[true]);
        var remaining = resources[false].ToLookup(d => d.Read(IsTrigger));
        var triggers = TriggerDefinition.ValidateAll(remaining[true], connections);
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        void ValidateBindings(BoardDefinition definition)
        {
            ConnectionRule.ValidateReferences(definition.Board.Columns, () => connections);
            TriggerDefinition.ValidateBindings(definition.Board.Columns, triggers, assigned);
            if (!publish) definition.CheckPlaces();
        }
        foreach (var group in remaining[false].Select(d => (Source: d, Resource: d.Read(Parse))).GroupBy(d => d.Resource.Board))
        {
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (source, resource) in group)
            {
                var path = resource.Path;
                if (!files.TryAdd(path, resource.Text))
                    throw new InvalidDataException($"Duplicate {resource.Kind} '{resource.Id}' on board '{group.Key}'.");
                origins.Add((group.Key, path), source);
            }
            if (!group.Any(r => r.Resource.Kind == "Board")) throw new InvalidDataException($"Missing Board document for '{group.Key}'.");
            if (!boards.TryAdd(group.Key, files)) throw new InvalidDataException($"Duplicate board '{group.Key}'.");
        }
        if (!publish)
            foreach (var key in Workspaces.ListedBoards(workspace.Folder))
            {
                if (boards.ContainsKey(key)) continue;
                var folder = Workspaces.BoardFolder(workspace, key);
                BoardFolders.CheckTarget(workspace.Folder, folder);
                if (!File.Exists(Path.Combine(folder, "board.yaml")))
                    throw new InvalidDataException($"Missing Board document for '{key}' listed in boards.");
                try { ValidateBindings(BoardDefinition.Load(folder)); }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
                {
                    throw new InvalidDataException($"Board '{key}': {e.Message}", e);
                }
            }
        InstallBoards(workspace, boards, preserveAssets: true, ValidateBindings, publish, origins);
    }

    internal static void Install(WorkspaceInfo workspace, string key, Dictionary<string, string> files) =>
        InstallBoards(workspace, new() { [key] = files }, preserveAssets: false);

    private static void InstallBoards(WorkspaceInfo workspace, Dictionary<string, Dictionary<string, string>> boards,
        bool preserveAssets, Action<BoardDefinition>? validateBindings = null,
        bool publish = true, Dictionary<(string Board, string Path), Source>? origins = null)
    {
        if (boards.Count == 0) return; // Legacy workspaces have only board folders.
        var image = publish ? Staging(workspace) : workspace with { Folder = Directory.CreateTempSubdirectory("kugg-lint-").FullName };
        try
        {
            var paths = new List<string>();
            foreach (var (key, files) in boards)
            {
                var live = Workspaces.BoardFolder(workspace, key);
                BoardFolders.CheckTarget(workspace.Folder, live);
                var relative = Path.GetRelativePath(workspace.Folder, live);
                var staged = Path.Combine(image.Folder, relative);
                if (preserveAssets && Directory.Exists(live)) CopyUnmanagedFiles(workspace, live, staged, files);
                foreach (var (path, text) in files) WriteFile(staged, path, text);
                try
                {
                    var definition = BoardDefinition.LoadFiles(staged, path => BoardDefinition.Resolve(staged, path),
                        SkillCatalog.Resolver(staged, workspace.Folder));
                    if (definition.Board.Id != key) throw new InvalidDataException($"Board ID must match '{key}'.");
                    validateBindings?.Invoke(definition);
                }
                catch (Exception error) when (origins != null && error is InvalidDataException or FileNotFoundException or DirectoryNotFoundException)
                {
                    var problem = error.Message.Replace(staged + Path.DirectorySeparatorChar, "./").Replace(staged, $"Board '{key}'");
                    var path = files.Keys.FirstOrDefault(p => problem.Contains("./" + p, StringComparison.Ordinal));
                    var source = origins[(key, path ?? "board.yaml")];
                    throw new InvalidDataException($"{source.File}, document starting at line {source.Line}: {problem}", error);
                }
                if (!publish) continue;
                paths.Add(relative);
                var inventory = Path.GetRelativePath(workspace.Folder, InventoryPath(live));
                WriteFile(image.Folder, inventory, Inventory(files.Keys));
                paths.Add(inventory);
            }
            if (publish) WorkspaceFiles.Publish(workspace, image, paths);
        }
        finally { Directory.Delete(image.Folder, true); }
    }

    private static void CopyUnmanagedFiles(WorkspaceInfo workspace, string live, string staged, Dictionary<string, string> files)
    {
        BoardFolders.Snapshot(live, staged);
        var inventory = InventoryPath(live);
        BoardFolders.CheckTarget(workspace.Folder, inventory);
        // The first import of a legacy board knows its definition paths. Everything else may belong to its owner.
        var previous = File.Exists(inventory) ? File.ReadAllLines(inventory) :
            Directory.EnumerateFiles(staged, "*.yaml", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(staged, p).Replace('\\', '/')).Where(p => KindFor(p) != "File");
        foreach (var path in previous)
        {
            if (!IsRelativePath(path)) throw new InvalidDataException($"Invalid path in compiled board inventory: '{path}'.");
            var old = Path.Combine(staged, path);
            if (!files.ContainsKey(path) && File.Exists(old)) File.Delete(old);
        }
    }

    private static void WriteFile(string folder, string relative, string text)
    {
        var path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
