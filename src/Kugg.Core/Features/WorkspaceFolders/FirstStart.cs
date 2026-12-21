using Kugg.Features.Agents;
using Kugg.Features.Boards.Installation;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.WorkspaceFolders;

/// <summary>Prepares the demo workspace, refreshes followed templates and loads local board documents at startup.</summary>
public static class FirstStart
{
    public const string DefaultBoard = BoardTemplate.Default;

    /// <param name="repoRoot">The repository Kugg starts in, or null outside one.</param>
    public static WorkspaceInfo? Prepare(string? repoRoot)
    {
        using var hold = Workspaces.Exclusive();
        SkillCatalog.RefreshGlobalSkills();
        if (!Workspaces.WasDeleted(Workspaces.DemoId)) Workspaces.Demo();
        var workspaces = Workspaces.All();
        if (workspaces.Count == 0) return null;
        // A server with only repository workspaces has no default for unrelated checkouts.
        var member = repoRoot == null ? null : WorkspaceRepos.WorkspaceOf(repoRoot);
        var workspace = member ?? (workspaces.All(ws => ws.RepositoryRoot != null)
            ? Workspaces.InDisplayOrder(workspaces).First() : Workspaces.Default(null));
        foreach (var ws in workspaces)
        {
            if (!Directory.Exists(ws.Folder)) continue;
            try
            {
                Refresh(ws);
                WorkspaceLoadErrors.Clear(ws);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or YamlDotNet.Core.YamlException)
            {
                WorkspaceLoadErrors.Record(ws, e.Message);
                Console.Error.WriteLine($"Workspace {ws.Id} could not be loaded: {e.Message}");
                Console.Error.WriteLine($"Check the workspace files with kugg lint \"{ws.Folder}\" and restart the server after correcting them.");
            }
        }
        if (member != null && repoRoot != null) BoardInstaller.PrepareCheckout(repoRoot);
        return workspace;
    }

    internal static void Refresh(WorkspaceInfo ws)
    {
        using var hold = Workspaces.Exclusive();
        var (mode, templates) = Workspaces.Settings(ws);
        Workspaces.ValidateMode(mode, templates);
        if (mode == Workspaces.LocalMode)
        {
            WorkspaceDocuments.LoadLocal(ws);
            return;
        }
        var revisions = Workspaces.Inheritance(ws);
        if (Workspaces.IsOriginalDemo(ws))
        {
            if (CanUpgradeDemo(ws))
            {
                WorkspaceSetup.Edit(ws, ws.Name, Workspaces.FollowTemplateMode, [BoardTemplate.Enterprise], null);
                return;
            }
            // Pre-revision installations may have local edits. Don't reset them to establish a baseline.
            if (revisions.Values.All(string.IsNullOrEmpty) && Directory.Exists(Workspaces.BoardFolder(ws, DefaultBoard)))
            {
                WorkspaceDocuments.LoadLocal(ws);
                return;
            }
        }
        BoardTemplate.UpgradeLinks(ws, templates, revisions);
        WorkspaceTemplates.Apply(ws, templates, revisions);
        AgentExamples.Install(ws, templates);
    }

    // A previous installer chose standalone Dark Factory for everyone. Only migrate the
    // untouched sample. Keep the user's choice if they have cards, drafts or edited content.
    private static bool CanUpgradeDemo(WorkspaceInfo ws)
    {
        var folder = Workspaces.BoardFolder(ws, DefaultBoard);
        foreach (var board in BoardTemplate.BoardsOf(BoardTemplate.Enterprise))
        {
            var target = Workspaces.BoardFolder(ws, board);
            BoardFolders.CheckTarget(ws.Folder, target);
            if (board != DefaultBoard && Directory.Exists(target)) return false;
            var state = Workspaces.StateFolderOf(target);
            if (Directory.Exists(state) && Directory.EnumerateFileSystemEntries(state).Any()) return false;
        }
        return HasOriginalDocuments(ws, folder) && HasOriginalSkills(ws);
    }

    private static bool HasOriginalDocuments(WorkspaceInfo ws, string folder)
    {
        var files = BoardTemplate.Materialize(DefaultBoard, demo: true).Single().Files;
        var documents = WorkspaceResources.Files(ws.Folder).Values.SelectMany(d => d)
            .Where(d => !WorkspaceResources.IsWorkspace(d)).Select(d => d.ReplaceLineEndings("\n").TrimEnd()).ToList();
        if (documents.Count == 0) return !Directory.Exists(folder);
        var expected = files.Select(f => WorkspaceResources.FromFile(DefaultBoard, f.Key, f.Value).Document.TrimEnd());
        return documents.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal));
    }

    private static bool HasOriginalSkills(WorkspaceInfo ws)
    {
        foreach (var file in KuggSkills.GlobalFiles().Concat(KuggSkills.WorkspaceFiles()))
        {
            var path = Path.Combine(Workspaces.SkillsFolder(ws), file.RelativePath);
            BoardFolders.CheckTarget(ws.Folder, path);
            if (File.Exists(path) && !File.ReadAllBytes(path).AsSpan().SequenceEqual(file.Content)) return false;
        }
        return true;
    }
}
