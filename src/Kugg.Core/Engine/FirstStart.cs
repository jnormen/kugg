using System.Collections.Concurrent;
using Kugg.Boards;

namespace Kugg.Engine;

/// <summary>Prepares the demo workspace, refreshes followed templates and loads local board documents at startup.</summary>
public static class FirstStart
{
    public const string DefaultBoard = "dark-factory";

    private static readonly ConcurrentDictionary<string, string> Errors = new();
    internal static string? LoadError(WorkspaceInfo workspace) => Errors.GetValueOrDefault(workspace.Id);

    /// <param name="repoRoot">The repository Kugg starts in, or null outside one.</param>
    public static WorkspaceInfo? Prepare(string? repoRoot)
    {
        using var hold = Workspaces.Exclusive();
        if (!Workspaces.WasDeleted(Workspaces.DemoId)) Workspaces.Demo();
        if (Workspaces.All().Count == 0) return null;
        var workspace = repoRoot == null ? Workspaces.Default(null) : WorkspaceRepos.Join(repoRoot);
        foreach (var ws in Workspaces.All())
        {
            if (!Directory.Exists(ws.Folder)) continue;
            try
            {
                var settings = Workspaces.Settings(ws);
                Workspaces.ValidateMode(settings.Mode, settings.Templates);
                if (settings.Mode == Workspaces.FollowTemplateMode) Refresh(ws, settings.Templates);
                else WorkspaceDocuments.LoadLocal(ws);
                Errors.TryRemove(ws.Id, out _);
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

    internal static void Refresh(WorkspaceInfo ws, List<string> templates)
    {
        Workspaces.ValidateMode(Workspaces.FollowTemplateMode, templates);
        using var hold = Workspaces.Exclusive();
        BoardFolders.CheckTarget(Workspaces.Root, ws.Folder);
        var image = ws with { Folder = Path.Combine(Workspaces.Root, ".template-" + Guid.NewGuid().ToString("N")) };
        Directory.CreateDirectory(image.Folder);
        try
        {
            SkillCatalog.SeedWorkspaceSkills(image.Folder);
            var manifest = Workspaces.ManifestPath(ws.Folder);
            var workspaceFile = Path.Combine(image.Folder, Path.GetFileName(manifest));
            File.WriteAllText(workspaceFile, WorkspaceResources.Split(BoardDefinition.ReadText(manifest)).Single(WorkspaceResources.IsWorkspace));
            Workspaces.ReplaceBoards(image, [.. templates.Distinct()]);
            foreach (var template in templates.Distinct())
            {
                var name = ws.Id == Workspaces.DemoId ? $"demo-{template}" : null;
                WorkspaceDocuments.Install(image, template, BoardTemplate.Files(template, name).ToDictionary(f => f.Path, f => f.Text));
                WorkspaceDocuments.Export(image, template);
            }
            // Decisions saved by a card are runtime data, including on a board no longer followed.
            var liveBoards = Path.GetDirectoryName(Workspaces.BoardFolder(ws, DefaultBoard))!;
            if (Directory.Exists(liveBoards))
            {
                foreach (var board in Directory.EnumerateDirectories(liveBoards))
                {
                    var key = Path.GetFileName(board);
                    var memory = Path.Combine(board, "memory");
                    if (!BoardDefinition.IsId(key) || !Directory.Exists(memory)) continue;
                    BoardFolders.CheckTarget(ws.Folder, memory);
                    BoardFolders.Snapshot(memory, Path.Combine(Workspaces.BoardFolder(image, key), "memory"));
                }
            }
            var paths = Directory.EnumerateFileSystemEntries(image.Folder).Select(Path.GetFileName).OfType<string>()
                .Concat(WorkspaceResources.YamlFiles(ws.Folder).Select(Path.GetFileName).OfType<string>())
                .Append("boards").Distinct();
            WorkspaceFiles.Publish(ws, image, paths);
        }
        finally { Directory.Delete(image.Folder, true); }
    }
}
