using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Kugg.Boards;
using Kugg.Engine;

using static Kugg.Dashboard.DashboardHttp;

namespace Kugg.Dashboard;

/// <summary>The workspaces and the repositories each works in: <c>/api/workspaces</c> lists them, and
/// <c>/api/workspaces/repository</c> adds a checkout on this machine to a workspace or takes it off.</summary>
internal sealed class WorkspacesApi(DashboardContext context)
{
    /// <param name="Path">The checkout on this machine: a folder inside a Git repository.</param>
    /// <param name="Remove">True to take the checkout off the workspace instead.</param>
    private sealed record RepositoryRequest(string Workspace, string Path, bool Remove = false);

    public (int, string, byte[]) List() => Json(context.Index.Workspaces().Select(workspace =>
    {
        (string Mode, List<string> Templates) settings;
        try { settings = Workspaces.Settings(workspace); }
        catch (YamlDotNet.Core.YamlException) { settings = ("invalid", []); }
        return new
        {
            workspace.Id, workspace.Name, settings.Mode, settings.Templates, AvailableTemplates = BoardTemplate.Ids,
            LoadError = FirstStart.LoadError(workspace), Boards = Workspaces.Boards(workspace),
            Repositories = WorkspaceRepos.Of(workspace).Select(r => new { r.Identity, r.Name, r.Path, Present = Directory.Exists(r.Path) }),
        };
    }));

    /// <param name="CopyFrom">The workspace whose boards the new one starts with, or null for a new
    /// Dark Factory board from the template. Repositories are never copied: one belongs to one workspace.</param>
    private sealed record CreateRequest(string Name, string? CopyFrom = null, string Mode = Workspaces.LocalMode, bool Empty = false, List<string>? Templates = null);

    public async Task<(int, string, byte[])> CreateAsync(HttpRequest request, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > 65536) return Text(400, "Invalid request size.");
        CreateRequest? create;
        try { create = await JsonSerializer.DeserializeAsync<CreateRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid request."); }
        if (create == null || string.IsNullOrWhiteSpace(create.Name) || create.Name.Length > 100) return Text(400, "Give the workspace a name of at most 100 characters.");
        WorkspaceInfo? source = null;
        if (create.CopyFrom is { Length: > 0 } from && (source = context.Index.Workspaces().FirstOrDefault(w => w.Id == from)) == null)
            return Text(404, "The workspace to copy was not found.");
        try
        {
            var workspace = WorkspaceSetup.Create(create.Name, source, create.Mode, create.Empty, create.Templates);
            return Json(workspace);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException or YamlDotNet.Core.YamlException) { return Text(422, e.Message); }
    }

    private sealed record MoveRequest(string Workspace, string Target, bool After, string? Board = null);

    public async Task<(int, string, byte[])> MoveAsync(HttpRequest request, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > 65536) return Text(400, "Invalid request size.");
        MoveRequest? move;
        try { move = await JsonSerializer.DeserializeAsync<MoveRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid request."); }
        var shown = context.Index.Workspaces().ToDictionary(w => w.Id);
        if (move == null || !shown.TryGetValue(move.Workspace, out var workspace) || (move.Board == null && !shown.ContainsKey(move.Target)))
            return Text(400, "Choose two visible workspaces.");
        try
        {
            if (move.Board != null)
                return Workspaces.MoveBoard(workspace, move.Board, move.Target, move.After)
                    ? Text(200, "Board moved.") : Text(409, "Choose two boards in the same workspace.");
            return Workspaces.Move(move.Workspace, move.Target, move.After)
                ? Text(200, "Workspace moved.") : Text(409, "The workspace order changed. Refresh and try again.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Text(422, e.Message); }
    }

    public (int, string, byte[]) Delete(HttpRequest request, string id)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        using var hold = Workspaces.Exclusive();
        if (context.Index.Workspaces().FirstOrDefault(w => w.Id == id) is not { } workspace) return Text(404, "Workspace not found.");
        try
        {
            foreach (var source in context.Index.All().Where(b => b.Workspace.Id == id))
                if (source.Open().Board.Read().Jobs.Any(card => card.Assignment != null || card.IsWorking && card.Owner?.IsAlive() == true))
                    return Text(409, "Stop the running cards before deleting this workspace.");
            Workspaces.Delete(workspace);
            return Text(200, "Workspace deleted.");
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return Text(409, e.Message);
        }
    }

    private sealed record RenameRequest(string Workspace, string Name, string? Mode = null, List<string>? Templates = null, string? ImportBoard = null);

    public async Task<(int, string, byte[])> RenameAsync(HttpRequest request, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > 65536) return Text(400, "Invalid request size.");
        RenameRequest? edit;
        try { edit = await JsonSerializer.DeserializeAsync<RenameRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid request."); }
        if (edit == null || string.IsNullOrWhiteSpace(edit.Name) || edit.Name.Length > 100) return Text(400, "Give the workspace a name of at most 100 characters.");
        if (context.Index.Workspaces().FirstOrDefault(w => w.Id == edit.Workspace) is not { } workspace) return Text(404, "Workspace not found.");
        try
        {
            return Json(WorkspaceSetup.Edit(workspace, edit.Name, edit.Mode, edit.Templates, edit.ImportBoard));
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException) { return Text(422, e.Message); }
        catch (YamlDotNet.Core.YamlException) { return Text(422, $"{workspace.Id}'s workspace.yaml does not load: fix the file first."); }
    }

    public async Task<(int, string, byte[])> RepositoryAsync(HttpRequest request, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > 65536) return Text(400, "Invalid request size.");
        RepositoryRequest? edit;
        try { edit = await JsonSerializer.DeserializeAsync<RepositoryRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid request."); }
        if (edit == null || string.IsNullOrWhiteSpace(edit.Path)) return Text(400, "Enter the repository's folder on this machine.");
        if (context.Index.Workspaces().FirstOrDefault(w => w.Id == edit.Workspace) is not { } workspace) return Text(404, "Workspace not found.");
        if (edit.Remove)
        {
            WorkspaceRepos.Remove(workspace, edit.Path);
            return Text(200, "Removed.");
        }
        var typed = edit.Path.Trim();
        if (typed == "~" || typed.StartsWith("~/", StringComparison.Ordinal))
            typed = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + typed[1..];
        var folder = Path.GetFullPath(typed);
        if (!Directory.Exists(folder)) return Text(422, $"{folder} does not exist on this machine.");
        var processes = new ProcessRunner();
        if (processes.Locate("git") is null)
            return Text(422, "Git is not installed on this Kugg server: repositories are checked out on the runners.");
        // The repository's main checkout, also when the folder is one of its worktrees (a card's own included).
        var common = await new GitCli(processes).RunAsync(folder, "rev-parse --path-format=absolute --git-common-dir", token);
        var root = common.Succeeded && Path.GetFileName(common.Output.Trim()) == ".git" ? Path.GetDirectoryName(common.Output.Trim()) : null;
        if (root == null) return Text(422, $"{folder} is not inside a Git repository with a checkout.");
        WorkspaceRepos.Assign(workspace, root);
        RepoRegistry.Register(root);
        return Json(WorkspaceRepo.At(root));
    }
}
