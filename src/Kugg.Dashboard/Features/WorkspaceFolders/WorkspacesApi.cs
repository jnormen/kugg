using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Kugg.Dashboard.Features.Agents;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;

using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.WorkspaceFolders;

/// <summary>The workspaces and the repositories each works in: <c>/api/workspaces</c> lists them, and
/// <c>/api/workspaces/repository</c> adds a checkout on this machine to a workspace or takes it off.
/// <c>/api/workspaces/never-push</c> saves the files no job pushes.</summary>
internal sealed class WorkspacesApi(DashboardContext context, RunnerQueue? queue = null)
{
    /// <param name="Path">The checkout on this machine: a folder inside a Git repository.</param>
    /// <param name="Remove">True to take the checkout off the workspace instead.</param>
    private sealed record RepositoryRequest(string Workspace, string? Path = null, bool Remove = false, string? RunnerRepository = null);

    private (int, string, byte[])? ManagementError(HttpRequest request)
    {
        if (context.Index.VisibleWorkspaces != null) return Text(403, "Managing workspaces requires an administrator.");
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        return null;
    }

    // Creation publishes the manifest before all boards are installed.
    public Task<(int, string, byte[])> ListAsync(CancellationToken token) =>
        Workspaces.ExclusiveAsync(() => Json(context.Index.Workspaces().Select(Describe)), token);

    private static object Describe(WorkspaceInfo workspace)
    {
        (string Mode, List<string> Templates) settings;
        string[] inherited = [];
        var problem = WorkspaceLoadErrors.Get(workspace);
        try
        {
            settings = Workspaces.Settings(workspace);
            if (settings.Mode == Workspaces.FollowTemplateMode) inherited = [.. Workspaces.Inheritance(workspace).Keys];
        }
        catch (Exception e) when (e is YamlDotNet.Core.YamlException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            settings = ("invalid", []);
            problem = e.Message;
        }
        var (neverPush, neverPushProblem) = NeverPushSettings(workspace);
        return new
        {
            workspace.Id, workspace.Name, settings.Mode, settings.Templates, AvailableTemplates = BoardTemplate.Ids,
            Activity = WorkspaceActivity.Recent(workspace),
            TemplateSets = BoardTemplate.Sets, InheritedBoards = inherited,
            LoadError = problem, Boards = Workspaces.Boards(workspace),
            workspace.RepositoryRoot, WorkspaceFolder = workspace.RepositoryRoot == null ? null : workspace.Folder,
            Repositories = WorkspaceRepos.Of(workspace).Select(r => new
            {
                r.Identity, r.Name, r.Path, Present = Directory.Exists(r.Path),
                NeverPush = neverPush?.Additions.GetValueOrDefault(r.Identity) ?? [],
            }),
            neverPush?.NeverPush, NeverPushProblem = neverPushProblem,
        };
    }

    private static (RepositorySettings? Settings, string? Problem) NeverPushSettings(WorkspaceInfo workspace)
    {
        try { return (RepositorySettings.Of(workspace), null); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return (null, e.Message); }
    }

    /// <param name="Repository">The repository that adds to the workspace's list, or null for the workspace's own list.</param>
    private sealed record NeverPushRequest(string Workspace, string[]? Patterns, string? Repository = null);

    public async Task<(int, string, byte[])> NeverPushAsync(HttpRequest request, CancellationToken token)
    {
        if (ManagementError(request) is { } denied) return denied;
        if (BodyLength(request) is < 1 or > 65536) return Text(400, "Invalid request size.");
        NeverPushRequest? edit;
        try { edit = await JsonSerializer.DeserializeAsync<NeverPushRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid request."); }
        if (edit?.Patterns == null || edit.Patterns.Contains(null)) return Text(400, "Send the list of files.");
        if (context.Index.Workspaces().FirstOrDefault(w => w.Id == edit.Workspace) is not { } workspace) return Text(404, "Workspace not found.");
        string[] patterns = [.. edit.Patterns.Select(pattern => pattern.Trim()).Where(pattern => pattern.Length > 0).Distinct()];
        try
        {
            return await Workspaces.ExclusiveAsync(() =>
            {
                var settings = RepositorySettings.Of(workspace);
                if (edit.Repository == null) settings = settings with { NeverPush = patterns };
                else if (WorkspaceRepos.Of(workspace).All(r => r.Identity != edit.Repository)) return Text(404, "The workspace does not have this repository.");
                else
                {
                    var additions = new Dictionary<string, IReadOnlyList<string>>(settings.Additions) { [edit.Repository] = patterns };
                    if (patterns.Length == 0) additions.Remove(edit.Repository);
                    settings = settings with { Additions = additions };
                }
                RepositorySettings.Save(workspace, settings);
                WorkspaceActivity.Record(workspace, "Never pushed files changed", edit.Repository ?? workspace.Id);
                return Text(200, "Saved.");
            }, token);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return Text(422, e.Message); }
    }

    // Older dashboards send Preset for a copy or Mode and Templates for automatic updates.
    private sealed record CreateRequest(string Name, string? CopyFrom = null, string Mode = Workspaces.LocalMode, bool Empty = false, List<string>? Templates = null,
        string? RepositoryFolder = null, bool OpenExisting = false, string? Preset = null, string? Template = null, bool Inherit = false);

    public async Task<(int, string, byte[])> CreateAsync(HttpRequest request, CancellationToken token)
    {
        if (ManagementError(request) is { } denied) return denied;
        if (BodyLength(request) is < 1 or > 65536) return Text(400, "Invalid request size.");
        CreateRequest? create;
        try { create = await JsonSerializer.DeserializeAsync<CreateRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid request."); }
        if (create == null || !create.OpenExisting && (string.IsNullOrWhiteSpace(create.Name) || create.Name.Length > 100)) return Text(400, "Give the workspace a name of at most 100 characters.");
        WorkspaceInfo? source = null;
        if (create.CopyFrom is { Length: > 0 } from && (source = context.Index.Workspaces().FirstOrDefault(w => w.Id == from)) == null)
            return Text(404, "The workspace to copy was not found.");
        try
        {
            string? root = null;
            if (create.RepositoryFolder != null || create.OpenExisting)
            {
                var typed = create.RepositoryFolder?.Trim() ?? "";
                if (typed.StartsWith("~/", StringComparison.Ordinal))
                    typed = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + typed[1..];
                if (!Path.IsPathFullyQualified(typed) || !Directory.Exists(typed))
                    return Text(422, "Enter an existing absolute folder on the Kugg server.");
                var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(typed));
                var processes = new ProcessRunner();
                if (processes.Locate("git") == null) return Text(422, "Repo workspaces require Git on the Kugg server.");
                root = await new GitCli(processes).MainCheckoutAsync(folder, token);
                if (root == null || !Directory.Exists(Path.Combine(root, ".git")))
                    return Text(422, "Choose a Git repository with a main checkout.");
                if (create.OpenExisting)
                    return Json(await Workspaces.ExclusiveAsync(() => RepositoryWorkspace.Open(root, folder), token));
                if (!WorkspaceRepos.SamePath(folder, root)) return Text(422, $"Select the root of the main Git checkout ({root}).");
            }
            var legacy = create.Mode == Workspaces.FollowTemplateMode;
            if (create.Mode is not (Workspaces.LocalMode or Workspaces.FollowTemplateMode) ||
                legacy && (create.Templates?.Count != 1 || create.Template != null || create.Preset != null || root != null) ||
                create.Preset != null && (create.Template != null || create.Inherit || !BoardTemplate.Sets.ContainsKey(create.Preset)))
                return Text(422, "Choose one template and whether to inherit updates.");
            var template = legacy ? create.Templates![0] : create.Template ?? create.Preset;
            var workspace = await Workspaces.ExclusiveAsync(() =>
                WorkspaceSetup.Create(create.Name, source, create.Empty, root, template, create.Inherit || legacy), token);
            return Json(workspace);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException or YamlDotNet.Core.YamlException) { return Text(422, e.Message); }
    }

    private sealed record MoveRequest(string Workspace, string Target, bool After, string? Board = null);

    public async Task<(int, string, byte[])> MoveAsync(HttpRequest request, CancellationToken token)
    {
        if (ManagementError(request) is { } denied) return denied;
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
                return await Workspaces.ExclusiveAsync(() => Workspaces.MoveBoard(workspace, move.Board, move.Target, move.After), token)
                    ? Text(200, "Board moved.") : Text(409, "Choose two boards in the same workspace.");
            return await Workspaces.ExclusiveAsync(() => Workspaces.Move(move.Workspace, move.Target, move.After), token)
                ? Text(200, "Workspace moved.") : Text(409, "The workspace order changed. Refresh and try again.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Text(422, e.Message); }
    }

    private sealed record DeleteRequest(string Name, string? RepositoryRoot = null);

    public async Task<(int, string, byte[])> DeleteAsync(HttpRequest request, string id, CancellationToken token)
    {
        if (ManagementError(request) is { } denied) return denied;
        if (BodyLength(request) is < 1 or > 65536) return Text(400, "Confirm the workspace name.");
        DeleteRequest? confirmation;
        try { confirmation = await JsonSerializer.DeserializeAsync<DeleteRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid request."); }
        if (string.IsNullOrEmpty(confirmation?.Name)) return Text(400, "Confirm the workspace name.");
        return await Workspaces.ExclusiveAsync(() => Delete(id, confirmation), token);
    }

    private (int, string, byte[]) Delete(string id, DeleteRequest confirmation)
    {
        if (!context.Index.Workspaces().Any(w => w.Id == id) || Workspaces.Find(id) is not { } workspace) return Text(404, "Workspace not found.");
        if (confirmation.Name != workspace.Name || confirmation.RepositoryRoot != workspace.RepositoryRoot)
            return Text(409, "The workspace name or location does not match. Refresh and try again.");
        try
        {
            foreach (var source in context.Index.All().Where(b => b.Workspace.Id == id))
                if (source.Open().Board.Read().Jobs.Any(card => card.Assignment != null || card.IsWorking && card.Owner?.IsAlive() == true))
                    return Text(409, "Stop the running cards before deleting this workspace.");
            new AgentStore(workspace).PauseForDisconnect();
            Workspaces.Delete(workspace);
            WorkspaceLoadErrors.Clear(workspace);
            return Text(200, workspace.RepositoryRoot == null ? "Workspace deleted." : "Workspace disconnected.");
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return Text(409, e.Message);
        }
    }

    private sealed record RenameRequest(string Workspace, string Name, string? Mode = null, List<string>? Templates = null, string? ImportBoard = null,
        List<string>? InheritedBoards = null);

    public async Task<(int, string, byte[])> RenameAsync(HttpRequest request, CancellationToken token)
    {
        if (ManagementError(request) is { } denied) return denied;
        if (BodyLength(request) is < 1 or > 65536) return Text(400, "Invalid request size.");
        RenameRequest? edit;
        try { edit = await JsonSerializer.DeserializeAsync<RenameRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid request."); }
        if (edit == null || string.IsNullOrWhiteSpace(edit.Name) || edit.Name.Length > 100) return Text(400, "Give the workspace a name of at most 100 characters.");
        if (context.Index.Workspaces().FirstOrDefault(w => w.Id == edit.Workspace) is not { } workspace) return Text(404, "Workspace not found.");
        try
        {
            return Json(await Workspaces.ExclusiveAsync(() =>
                WorkspaceSetup.Edit(workspace, edit.Name, edit.Mode, edit.Templates, edit.ImportBoard, edit.InheritedBoards), token));
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException or JsonException) { return Text(422, e.Message); }
        catch (YamlDotNet.Core.YamlException) { return Text(422, $"{workspace.Id}'s workspace.yaml does not load: fix the file first."); }
    }

    public async Task<(int, string, byte[])> RepositoryAsync(HttpRequest request, CancellationToken token)
    {
        if (ManagementError(request) is { } denied) return denied;
        if (BodyLength(request) is < 1 or > 65536) return Text(400, "Invalid request size.");
        RepositoryRequest? edit;
        try { edit = await JsonSerializer.DeserializeAsync<RepositoryRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid request."); }
        if (edit == null || string.IsNullOrWhiteSpace(edit.Path) == string.IsNullOrWhiteSpace(edit.RunnerRepository))
            return Text(400, "Choose one server folder or runner repository.");
        if (context.Index.Workspaces().FirstOrDefault(w => w.Id == edit.Workspace) is not { } workspace) return Text(404, "Workspace not found.");
        if (workspace.RepositoryRoot != null) return Text(409, "This workspace is locked to its repository.");
        if (!string.IsNullOrWhiteSpace(edit.RunnerRepository))
        {
            try
            {
                return await Workspaces.ExclusiveAsync(() =>
                {
                    if (!edit.Remove)
                        return queue == null ? Text(409, "No runner queue available.") : Json(queue.AttachRepository(workspace, edit.RunnerRepository));
                    WorkspaceRepos.DetachRunner(workspace, edit.RunnerRepository);
                    return Text(200, "Removed.");
                }, token);
            }
            catch (InvalidOperationException e) { return Text(409, e.Message); }
        }
        if (string.IsNullOrWhiteSpace(edit.Path)) return Text(400, "Enter a checkout folder.");
        if (edit.Remove)
        {
            return await Workspaces.ExclusiveAsync(() =>
            {
                WorkspaceRepos.Remove(workspace, edit.Path);
                return Text(200, "Removed.");
            }, token);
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
        var root = await new GitCli(processes).MainCheckoutAsync(folder, token);
        if (root == null) return Text(422, $"{folder} is not inside a Git repository with a checkout.");
        try { await Workspaces.ExclusiveAsync(() => WorkspaceRepos.Assign(workspace, root), token); }
        catch (InvalidOperationException e) { return Text(409, e.Message); }
        RepoRegistry.Remember(root);
        return Json(WorkspaceRepo.At(root));
    }
}
