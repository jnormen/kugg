using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Kugg.Boards;

namespace Kugg.Engine;

/// <summary>Prepares the demo workspace, refreshes followed templates and loads local board documents at startup.</summary>
public static class FirstStart
{
    public const string DefaultBoard = "dark-factory";

    private static readonly ConcurrentDictionary<string, string> Errors = new();
    internal static string? LoadError(WorkspaceInfo workspace) => workspace.RepositoryError ?? Errors.GetValueOrDefault(workspace.Id);
    internal static void ClearError(WorkspaceInfo workspace) => Errors.TryRemove(workspace.Id, out _);

    /// <param name="repoRoot">The repository Kugg starts in, or null outside one.</param>
    public static WorkspaceInfo? Prepare(string? repoRoot)
    {
        using var hold = Workspaces.Exclusive();
        if (!Workspaces.WasDeleted(Workspaces.DemoId)) Workspaces.Demo();
        var workspaces = Workspaces.All();
        if (workspaces.Count == 0) return null;
        // A server with only repository workspaces has no default for unrelated checkouts.
        var workspace = repoRoot != null ? WorkspaceRepos.Join(repoRoot)
            : workspaces.All(ws => ws.RepositoryRoot != null) ? Workspaces.InDisplayOrder(workspaces).First()
            : Workspaces.Default(null);
        foreach (var ws in workspaces)
        {
            if (!Directory.Exists(ws.Folder)) continue;
            try
            {
                Refresh(ws);
                ClearError(ws);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or YamlDotNet.Core.YamlException)
            {
                Errors[ws.Id] = e.Message;
                Console.Error.WriteLine($"Workspace {ws.Id} could not be loaded: {e.Message}");
            }
        }
        if (repoRoot != null) BoardInstaller.PrepareCheckout(repoRoot);
        return workspace;
    }

    internal static void Refresh(WorkspaceInfo ws)
    {
        using var hold = Workspaces.Exclusive();
        var (mode, templates) = Workspaces.Settings(ws);
        Workspaces.ValidateMode(mode, templates);
        if (mode == Workspaces.LocalMode) WorkspaceDocuments.LoadLocal(ws);
        else Apply(ws, templates, Workspaces.Inheritance(ws));
    }

    internal static void InstallCopy(WorkspaceInfo ws, string template)
    {
        using var hold = Workspaces.Exclusive();
        if (Workspaces.ListedBoards(ws.Folder).Count != 0)
            throw new InvalidOperationException("A template copy requires a new workspace.");
        Apply(ws, [template], null);
    }

    private static void Apply(WorkspaceInfo ws, List<string> templates, Dictionary<string, string>? revisions)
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
            foreach (var file in documents)
            {
                BoardFolders.CheckTarget(ws.Folder, file);
                File.Copy(file, Path.Combine(image.Folder, Path.GetFileName(file)));
            }
            var boardRoot = Path.GetDirectoryName(Workspaces.BoardFolder(ws, DefaultBoard))!;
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
            foreach (var (board, files) in updates)
            {
                WorkspaceDocuments.Install(image, board, files);
                var memory = Path.Combine(Workspaces.BoardFolder(ws, board), "memory");
                if (Directory.Exists(memory))
                    BoardFolders.Snapshot(memory, Path.Combine(Workspaces.BoardFolder(image, board), "memory"));
                Workspaces.AddBoard(image, board);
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
