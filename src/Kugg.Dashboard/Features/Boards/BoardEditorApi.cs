using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Kugg.Dashboard.Features.WorkspaceFolders;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.Boards.Installation;
using Kugg.Features.Boards.Removal;
using Kugg.Features.Actions;
using Kugg.Features.Repositories;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Boards;

/// <summary>The board editor's requests: <c>/api/board-editor</c>.</summary>
internal sealed class BoardEditorApi(DashboardContext context)
{
    /// <param name="Archive">The jobs the owner agreed to archive because the published board has no place for them.</param>
    private sealed record BoardEditorRequest(string Id, string Base, BoardModel? Model, string[]? Archive = null);
    /// <param name="Repository">The board's owner: a workspace's checkout here, or its folder. Unused with <paramref name="NewWorkspace"/>.</param>
    /// <param name="NewWorkspace">The name of a workspace to make for the board, instead of an existing owner.</param>
    private sealed record NewBoardRequest(string Repository, string Id, string Name, bool Template, string? Instructions = null, string? NewWorkspace = null, string? TemplateId = null);
    private sealed record BoardTextRequest(string Id, string Base, BoardModel Model, string Path, string Text);
    private sealed record DeleteBoardRequest(string Id, string Name, string? RepositoryRoot = null);

    private const long MaxBoardRequest = 4 * 1024 * 1024;

    /// <summary>The board <paramref name="id"/> for the editor: its draft or its files, and what can be
    /// chosen in it (agents, skills, task files, other boards to hand a card to).</summary>
    public (int, string, byte[]) OpenBoardEditor(string? id)
    {
        if (EditableBoard(id) is not { } board) return Text(404, "Workspace not found.");
        try
        {
            var state = new BoardDraft(board.Repo.Path, board.Key).Open();
            return EditorJson(new { State = state, Choices = BoardChoices(board.Repo.Path, board.Key, state.Model.Start) });
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or YamlDotNet.Core.YamlException) { return Text(422, e.Message); }
    }

    private static object BoardChoices(string repo, string key, string legacyStart)
    {
        SkillCatalog.EnsureGlobalSkills();
        var folder = BoardFolders.DirectoryFor(repo, key);
        var catalog = SkillCatalog.VisibleForBoard(folder);
        var visibleSkills = catalog.Values.OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
        var skillDetails = visibleSkills.Select(s => new
        {
            s.Id, s.Folder, s.Name, Title = s.Profile.Name, s.Profile.Description, s.Profile.Icon,
            Alias = s.Folder != null && SkillCatalog.ResolveInMap(s.Name, catalog) == s ? s.Name : null,
            s.Profile.Access, s.Profile.Effort, Tools = s.Profile.AllowedTools, s.Profile.Skills, s.Scope,
        });
        var taskTexts = new Dictionary<string, string>(StringComparer.Ordinal);
        var directory = new DirectoryInfo(Path.Combine(folder, "instructions"));
        if (directory.Exists && !directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            foreach (var file in directory.EnumerateFiles("*.md"))
            {
                if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) || !BoardDefinition.IsId(Path.GetFileNameWithoutExtension(file.Name))) continue;
                var text = BoardDefinition.ReadText(file.FullName);
                if (!text.StartsWith("---", StringComparison.Ordinal)) taskTexts[$"./instructions/{file.Name}"] = text;
            }
        }
        return new
        {
            Actions = Kugg.Features.Actions.StepActions.Choices,
            Skills = visibleSkills.Select(s => s.Id).ToArray(),
            SkillDetails = skillDetails,
            TaskTexts = taskTexts,
            BoardDefinition.States,
            Boards = BoardFolders.List(repo).Where(b => b != key).Select(b => "workspace/" + b),
            Incoming = BoardHandoffs.Into(repo, key, legacyStart),
        };
    }

    /// <summary>Save, publish or discard the draft of a board, or create a board. Every change comes
    /// as JSON from this dashboard; the YAML is written by a serializer.</summary>
    public Task<(int, string, byte[])> CreateAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync<NewBoardRequest>(request, CreateBoard, token);

    public Task<(int, string, byte[])> DeleteAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync<DeleteBoardRequest>(request, edit =>
        {
            if (string.IsNullOrEmpty(edit?.Name)) return Text(400, "Confirm the board name.");
            if (context.FindBoard(edit.Id) is not { } board) return Text(404, "Board not found.");
            if (edit.RepositoryRoot != board.Workspace.RepositoryRoot) return Text(409, "The workspace changed. Refresh and try again.");
            try { BoardRemoval.Archive(board.Workspace, board.BoardKey, edit.Name); }
            catch (JsonException) { return Text(409, "The card store could not be read. Repair it before deleting this board."); }
            WorkspaceActivity.Record(board.Workspace, "Board removed", board.BoardKey);
            return Text(200, "Board deleted.");
        }, token);

    public Task<(int, string, byte[])> TextAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync<BoardTextRequest>(request, SaveText, token);

    public Task<(int, string, byte[])> SaveAsync(HttpRequest request, CancellationToken token) =>
        EditAsync(request, (draft, edit) => edit.Model is { } model
            ? EditorJson(draft.Save(edit.Base, model)) : Text(400, "Unknown board editor request."), token);

    public Task<(int, string, byte[])> PublishAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync<BoardEditorRequest>(request, edit =>
        {
            if (edit == null || context.FindBoard(edit.Id) is not { } board || board.Id != edit.Id)
                return Text(404, "Workspace not found.");
            var draft = new BoardDraft(board.Repo.Path, board.BoardKey);
            ArchiveDisplaced(Displaced(board, draft, edit.Base), edit.Archive ?? []);
            var published = draft.Publish(edit.Base);
            WorkspaceActivity.Record(board.Workspace, "Board published", board.BoardKey);
            return EditorJson(new { Published = published });
        }, token);

    /// <summary>The jobs that publishing this draft would leave without a column.</summary>
    public Task<(int, string, byte[])> DisplacedAsync(HttpRequest request, CancellationToken token) =>
        ReadAsync<BoardEditorRequest>(request, edit =>
        {
            if (edit == null || context.FindBoard(edit.Id) is not { } board || board.Id != edit.Id)
                return Text(404, "Workspace not found.");
            var jobs = Displaced(board, new BoardDraft(board.Repo.Path, board.BoardKey), edit.Base);
            return EditorJson(jobs.Select(job => new { job.Reference, job.Card.Title, job.Place, job.Next, job.Running }));
        }, token);

    private static IReadOnlyList<DisplacedCard> Displaced(BoardSource board, BoardDraft draft, string revision) =>
        DisplacedCards.Find(board.Workspace, board.Repo.Path, board.BoardKey, draft.Review(revision));

    private static void ArchiveDisplaced(IReadOnlyList<DisplacedCard> jobs, string[] confirmed)
    {
        if (jobs.Any(job => !confirmed.Contains(job.Reference)))
            throw new InvalidOperationException("More jobs are affected now. Review the list and publish again.");
        if (jobs.Where(job => job.Running).Select(job => job.Reference).ToList() is { Count: > 0 } running)
            throw new InvalidOperationException($"An agent is working on {string.Join(", ", running)}. Stop it or wait, then publish again.");
        foreach (var job in jobs)
            CardArchive.Add(job.Store, job.Card.Id, "Archived: the board no longer has the column for this job.", _ => { });
    }

    public Task<(int, string, byte[])> DiscardAsync(HttpRequest request, CancellationToken token) =>
        EditAsync(request, (draft, edit) => Discarded(draft, edit.Base), token);

    private Task<(int, string, byte[])> EditAsync(HttpRequest request,
        Func<BoardDraft, BoardEditorRequest, (int, string, byte[])> apply, CancellationToken token) =>
        ReadAsync<BoardEditorRequest>(request, edit => edit != null && EditableBoard(edit.Id) is { } board
            ? apply(new BoardDraft(board.Repo.Path, board.Key), edit) : Text(404, "Workspace not found."), token);

    private async Task<(int, string, byte[])> ReadAsync<T>(HttpRequest request, Func<T?, (int, string, byte[])> apply,
        CancellationToken token) where T : class
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > MaxBoardRequest) return Text(413, "The board is too large to save.");
        try
        {
            var edit = await JsonSerializer.DeserializeAsync<T>(request.Body, BoardDraft.Json, token);
            return await Cards.EditMembershipAsync(() => apply(edit), token);
        }
        catch (JsonException) { return Text(400, "Invalid board editor request."); }
        catch (InvalidOperationException e) { return Text(409, e.Message); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or YamlDotNet.Core.YamlException) { return Text(422, e.Message); }
    }

    private (int, string, byte[]) SaveText(BoardTextRequest? edit) =>
        EditableBoard(edit?.Id) is { } board && edit != null
            ? EditorJson(new BoardDraft(board.Repo.Path, board.Key).SaveText(edit.Base, edit.Model, edit.Path, edit.Text))
            : Text(404, "Workspace not found.");

    private static (int, string, byte[]) EditorJson(object value) => (200, "application/json", JsonSerializer.SerializeToUtf8Bytes(value, BoardDraft.Json));

    private static (int, string, byte[]) Discarded(BoardDraft draft, string revision)
    {
        draft.Discard(revision);
        return Text(200, "Discarded.");
    }

    private (int, string, byte[]) CreateBoard(NewBoardRequest? request)
    {
        if (request == null || !BoardDefinition.IsId(request.Id) || request.Id.Length > 60 || string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 100)
            return Text(400, "Give the board a name and an ID of letters, digits, '-' or '_'.");
        if (request.TemplateId != null && (!request.Template || !BoardTemplate.Ids.Contains(request.TemplateId)))
            return Text(400, "Choose a standalone board template.");
        if (request.NewWorkspace is { } workspaceName && (string.IsNullOrWhiteSpace(workspaceName) || workspaceName.Length > 100))
            return Text(400, "Give the workspace a name of at most 100 characters.");
        if (request.NewWorkspace != null && context.Index.VisibleWorkspaces != null)
            return Text(403, "Creating a workspace requires an administrator.");
        var repo = FindOwner(request);
        if (repo == null) return Text(404, "Workspace or repository not found.");
        var workspace = WorkspaceRepos.Join(repo.Path);
        try
        {
            InstallBoard(request, repo, workspace);
            WorkspaceActivity.Record(workspace, "Board created", request.Id);
            return Json(new { Id = new BoardSource(repo, request.Id, workspace).Id });
        }
        catch
        {
            if (request.NewWorkspace != null) Directory.Delete(workspace.Folder, recursive: true);
            throw;
        }
    }

    private static void InstallBoard(NewBoardRequest request, RegisteredRepo repo, WorkspaceInfo workspace)
    {
        RepositoryWorkspace.ValidateFiles(workspace);
        var folder = Workspaces.BoardFolder(workspace, request.Id);
        BoardFolders.CheckTarget(workspace.Folder, folder);
        if (Directory.Exists(folder) || WorkspaceResources.Files(workspace.Folder).Values.SelectMany(d => d)
            .Any(document => WorkspaceResources.BoardIdOf(document) == request.Id))
            throw new InvalidOperationException($"There is already a board named {request.Id}.");
        var manifest = Workspaces.ManifestPath(workspace.Folder);
        BoardFolders.CheckTarget(workspace.Folder, manifest);
        var backup = manifest + "." + Guid.NewGuid().ToString("N") + ".bak";
        File.Copy(manifest, backup);
        try
        {
            var name = request.Name.Trim();
            var exported = request.Template && BoardDraft.CreateFromTemplate(repo.Path, request.Id, name, request.Instructions,
                request.TemplateId ?? BoardTemplate.Default);
            if (!request.Template)
            {
                BoardDraft.CreateEmpty(repo.Path, request.Id, name, request.Instructions);
                Workspaces.AddBoard(workspace, request.Id);
            }
            if (!exported) WorkspaceDocuments.Export(workspace, request.Id);
        }
        catch
        {
            File.Move(backup, manifest, overwrite: true);
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            throw;
        }
        File.Delete(backup);
    }

    private RegisteredRepo? FindOwner(NewBoardRequest request)
    {
        const string prefix = "@workspace/";
        WorkspaceInfo? workspace;
        if (request.NewWorkspace is { } name) workspace = Workspaces.Create(name);
        else if (request.Repository?.StartsWith(prefix, StringComparison.Ordinal) == true)
            workspace = context.Index.Workspaces().FirstOrDefault(w => w.Id == request.Repository[prefix.Length..]);
        else return context.Boards().Select(b => b.Repo).FirstOrDefault(r => r.Id == request.Repository);
        return workspace == null ? null : new RegisteredRepo(workspace.Id, workspace.Name, workspace.Folder);
    }

    private sealed record EditableSource(RegisteredRepo Repo, string Key);

    private EditableSource? EditableBoard(string? id) =>
        context.FindBoard(id) is { } board && board.Id == id ? new(board.Repo, board.BoardKey) : null;
}
