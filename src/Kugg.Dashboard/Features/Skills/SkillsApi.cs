using System.Text.Json;
using Kugg.Dashboard.Features.Agents;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using Microsoft.AspNetCore.Http;
using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;
using static Kugg.Dashboard.Features.Skills.SkillPaths;

namespace Kugg.Dashboard.Features.Skills;

/// <summary>Board, workspace and global skill library API (<c>/api/skills</c>): browse global and workspace skills
/// grouped by folder, read/edit <c>SKILL.md</c> and companion files, and upload files into folders
/// or skills. All writes are same-origin protected and confined to their skill root.</summary>
internal sealed class SkillsApi(DashboardContext context, bool shared = false, RunnerQueue? queue = null, Func<string?>? owner = null)
{
    private const long MaxRequestBytes = 2 * 1024 * 1024;
    private const int MaxScanBytes = 4 * 1024;
    private const int MaxDeleteBytes = 64 * 1024;
    private const int MaxUploadFiles = 50;
    private static readonly string[] DefaultFolders = ["workflow", "experts", "review", "docs", "guidelines"];
    private sealed record SaveSkillRequest(string Scope, string? Workspace, string? Board, string Id, string? File, string Content, string? Original, string? CopyFrom);
    private sealed record UploadFileItem(string Name, string Content);
    private sealed record UploadSkillsRequest(string Scope, string? Workspace, string? Board, string? Folder, string? Skill, List<UploadFileItem> Files);
    private sealed record DeleteSkillRequest(string Scope, string? Workspace, string? Board, string Id, string? File = null);

    public (int, string, byte[]) List(string? workspaceId, string? boardId)
    {
        SkillCatalog.EnsureGlobalSkills();
        var (wsInfo, boardFolder) = ResolveContext(workspaceId, boardId);
        if (wsInfo?.RepositoryError is { } problem) return Text(409, problem);
        var workspaceRoot = wsInfo == null ? null : Workspaces.SkillsFolder(wsInfo);
        var boardRoot = boardFolder == null ? null : Path.Combine(boardFolder, "skills");
        var globalSkills = SkillCatalog.ReadRoot(HomeLayout.Skills, SkillCatalog.GlobalScope);
        var workspaceSkills = workspaceRoot == null ? [] : SkillCatalog.ReadRoot(workspaceRoot, SkillCatalog.WorkspaceScope);
        var boardSkills = boardRoot == null ? [] : SkillCatalog.ReadRoot(boardRoot, SkillCatalog.BoardScope);
        var visible = SkillCatalog.Merge(globalSkills, workspaceSkills, boardSkills);
        var folders = visible.Values.Select(entry => entry.Folder).OfType<string>().Union(DefaultFolders, StringComparer.Ordinal);
        var checkout = wsInfo?.RepositoryRoot;
        var installed = SkillScanner.Command(shared) != null;
        var scanners = installed ? [] : Scanners(wsInfo);

        return Json(new
        {
            WorkspaceId = wsInfo?.Id,
            WorkspaceName = wsInfo?.Name,
            Roots = new
            {
                Global = DisplayPath(HomeLayout.Skills),
                Workspace = DisplayPath(workspaceRoot, checkout),
                Board = DisplayPath(boardRoot, checkout),
            },
            GeneratedInRepository = checkout != null && boardFolder != null
                && Path.GetFileName(Path.GetDirectoryName(boardFolder)) == Workspaces.BoardsFolderName,
            WorkspaceTemplateFiles = wsInfo != null && SkillProposals.InheritsSkills(wsInfo)
                ? KuggSkills.GlobalFiles().Concat(KuggSkills.WorkspaceFiles()).Select(f => f.RelativePath).ToArray() : [],
            Folders = folders.Order(StringComparer.Ordinal).ToArray(),
            Scanner = installed || scanners.Length > 0,
            ScanRunners = scanners.Select(m => new { m.Id, m.Name }),
            Shared = shared,
            ScannerVersion = SkillScanner.Version,
            Global = globalSkills.Select(s => Describe(s, visible)),
            Workspace = workspaceSkills.Select(s => Describe(s, visible)),
            Board = boardSkills.Select(s => Describe(s, visible)),
        });
    }

    // Shared dashboards must not disclose absolute server paths.
    private string? DisplayPath(string? folder, string? checkout = null)
    {
        if (folder == null) return null;
        if (!shared) return folder.Replace('\\', '/');
        var prefix = checkout == null ? "Kugg home/" : "Repository/";
        return prefix + Path.GetRelativePath(checkout ?? KuggHome.Directory, folder).Replace('\\', '/');
    }

    public (int, string, byte[]) ReadFile(string? scope, string? workspaceId, string? boardId, string? id, string? file)
    {
        if (!SkillCatalog.IsSkillId(id)) return Text(400, "Invalid skill ID.");
        var root = ResolveRoot(scope, workspaceId, boardId, out var error);
        if (root == null) return Text(404, error ?? "Skill scope not found.");
        var relative = string.IsNullOrWhiteSpace(file) ? "SKILL.md" : file.Trim().Replace('\\', '/');
        if (!IsSafeCompanionPath(relative)) return Text(400, "Invalid file path.");
        var target = ConfinedFile.ResolveTarget(root, $"{id}/{relative}");
        if (target == null) return Text(400, "Invalid file path.");
        try
        {
            if (!File.Exists(target)) return Text(404, "File not found.");
            return (200, "text/plain", File.ReadAllBytes(target));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        { return Text(400, e.Message); }
    }

    private AgentMachine[] Scanners(WorkspaceInfo? ws) => ws == null || queue == null ? []
        : [.. queue.PersonalMachines(ws.Id, owner?.Invoke()).Where(m => m.SkillScan && m.Clis.Any(AgentCli.IsToolId))];

    private sealed record ScanRequest(string Scope, string? Workspace, string? Board, string Id, bool Run, string? Runner = null);

    internal async Task<(int, string, byte[])> ScanAsync(HttpRequest request, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > MaxScanBytes) return Text(400, "Invalid scan request size.");
        ScanRequest? input;
        try { input = await JsonSerializer.DeserializeAsync<ScanRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid scan request."); }
        if (input == null || !SkillCatalog.IsSkillId(input.Id)) return Text(400, "Invalid skill ID.");
        var root = ResolveRoot(input.Scope, input.Workspace, input.Board, out var error);
        if (root == null) return Text(404, error ?? "Unknown scope.");
        try
        {
            if (ConfinedFile.Resolve(root, input.Id + "/SKILL.md") is not { } main) return Text(404, "Skill not found.");
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(request.HttpContext.RequestAborted, token);
            var directory = Path.GetDirectoryName(main)!;
            if (input.Runner == null && SkillScanner.Command(shared) is { } command)
                return Json(await SkillScanner.InspectAsync(command, directory, input.Run, cancel.Token));
            var (ws, _) = ResolveContext(input.Workspace, input.Board);
            if (ws == null || queue == null || Scanners(ws).FirstOrDefault(m => m.Id == input.Runner) is not { } machine)
                return Json(new { state = "unavailable" });
            cancel.CancelAfter(TimeSpan.FromMinutes(3));
            var execution = new AgentExecution(queue, null, false);
            return Json(await SkillScanner.InspectAsync("", directory, input.Run, cancel.Token, machine.Id,
                bundle => execution.ScanAsync(ws, machine, owner?.Invoke(), bundle, cancel.Token)));
        }
        catch (OperationCanceledException) { return Text(408, "Scan cancelled or timed out."); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { return Text(422, ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or JsonException or KeyNotFoundException or FormatException)
        { return Text(422, "Could not read the skill or scanner report. Check SkillSpector and try again."); }
    }

    public async Task<(int, string, byte[])> SaveAsync(HttpRequest request, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > MaxRequestBytes) return Text(413, "The skill is too large to save.");
        SaveSkillRequest? edit;
        try { edit = await JsonSerializer.DeserializeAsync<SaveSkillRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid skill request."); }
        if (edit == null || !SkillCatalog.IsSkillId(edit.Id) || string.IsNullOrWhiteSpace(edit.Content))
            return Text(400, $"Enter a valid skill ID (name or folder/name, up to {SkillCatalog.MaxSkillIdLength} characters) and content.");
        var relative = string.IsNullOrWhiteSpace(edit.File) ? "SKILL.md" : edit.File.Trim().Replace('\\', '/');
        if (!IsSafeCompanionPath(relative)) return Text(400, "Invalid file name.");

        if (relative.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
        {
            relative = "SKILL.md";
            try { SkillProfile.Parse(edit.Content); }
            catch (InvalidDataException e) { return Text(400, e.Message); }
        }

        try
        {
            return await Workspaces.ExclusiveAsync(() => Save(edit, relative), token);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        { return Text(422, e.Message); }
    }

    private (int, string, byte[]) Save(SaveSkillRequest edit, string relative)
    {
        var root = ResolveRoot(edit.Scope, edit.Workspace, edit.Board, out var error, writing: true);
        if (root == null) return Text(404, error ?? "Skill scope not found.");
        CheckSkillSlot(root, edit.Id, create: relative == "SKILL.md" || edit.CopyFrom != null);
        if (edit.CopyFrom != null) return SaveCopy(edit, relative, root);
        Directory.CreateDirectory(root);
        var path = ConfinedFile.ResolveTarget(root, $"{edit.Id}/{relative}")
            ?? throw new InvalidDataException("Invalid skill file path.");
        var exists = File.Exists(path);
        if (edit.Original == null ? exists : !exists || File.ReadAllText(path) != edit.Original)
            return Text(409, "The skill already exists or has changed. Reopen the latest version.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.Write(path, edit.Content, overwrite: edit.Original != null);
        return Json(new { Id = edit.Id, File = relative, Scope = edit.Scope });
    }

    // Publish the whole skill in one move. Cancelling an edit never creates an override.
    private (int, string, byte[]) SaveCopy(SaveSkillRequest edit, string relative, string root)
    {
        if (edit.Original == null || (edit.CopyFrom, edit.Scope) is not
            ((SkillCatalog.GlobalScope, SkillCatalog.WorkspaceScope or SkillCatalog.BoardScope) or
             (SkillCatalog.WorkspaceScope, SkillCatalog.BoardScope)))
            return Text(400, "Choose a more specific destination for this skill.");
        var sourceRoot = ResolveRoot(edit.CopyFrom, edit.Workspace, edit.Board, out var error);
        if (sourceRoot == null) return Text(404, error ?? "Skill source not found.");
        var main = ConfinedFile.Resolve(sourceRoot, edit.Id + "/SKILL.md");
        var target = ConfinedFile.ResolveTarget(root, edit.Id);
        var folder = SkillCatalog.SplitId(edit.Id).Folder;
        var nestedInSkill = folder != null && ConfinedFile.Resolve(sourceRoot, folder + "/SKILL.md") != null;
        if (main == null || target == null || nestedInSkill)
            return Text(400, "Invalid source or destination.");
        if (Directory.Exists(target) || File.Exists(target))
            return Text(409, "A skill already exists here. Reopen the latest version.");
        var parent = Path.GetDirectoryName(target)!;
        var staging = Path.Combine(parent, ".copy-" + Guid.NewGuid().ToString("N"));
        try
        {
            BoardFolders.Snapshot(Path.GetDirectoryName(main)!, staging);
            var file = ConfinedFile.Resolve(staging, relative);
            if (file == null || File.ReadAllText(file) != edit.Original)
                return Text(409, "The original file has changed. Reopen the latest version.");
            File.WriteAllText(file, edit.Content);
            Directory.Move(staging, target);
            return Json(new { edit.Id, File = relative, edit.Scope });
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }

    public async Task<(int, string, byte[])> UploadAsync(HttpRequest request, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > MaxRequestBytes) return Text(413, "Uploaded files exceed the 2 MiB limit.");
        UploadSkillsRequest? upload;
        try { upload = await JsonSerializer.DeserializeAsync<UploadSkillsRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid upload request."); }
        if (upload == null || upload.Files is not { Count: > 0 })
            return Text(400, "Choose at least one file to upload.");
        if (upload.Files.Count > MaxUploadFiles) return Text(400, $"Upload at most {MaxUploadFiles} files at a time.");

        var folder = string.IsNullOrWhiteSpace(upload.Folder) ? null : upload.Folder.Trim().ToLowerInvariant();
        if (folder != null && (!BoardDefinition.IsId(folder) || HasReservedSegment(folder)))
            return Text(400, "Folder name must use letters, digits, '-' or '_'.");

        var targetSkill = string.IsNullOrWhiteSpace(upload.Skill) ? null : upload.Skill.Trim();
        if (targetSkill != null && !SkillCatalog.IsSkillId(targetSkill))
            return Text(400, "Invalid target skill ID.");

        try
        {
            return await Workspaces.ExclusiveAsync(() => Upload(upload, folder, targetSkill), token);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        { return Text(400, e.Message); }
    }

    private (int, string, byte[]) Upload(UploadSkillsRequest upload, string? folder, string? targetSkill)
    {
        var root = ResolveRoot(upload.Scope, upload.Workspace, upload.Board, out var error, writing: true);
        if (root == null) return Text(404, error ?? "Skill scope not found.");

        // Compare final targets: distinct names can collapse to one slug or companion basename.
        var files = upload.Files.Select(item => PlanUpload(root, folder, targetSkill, item)).ToList();
        var paths = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
            if (!paths.Add(file.Path)) return Text(400, $"Multiple uploads target '{file.Id}/{file.File}'.");
        foreach (var group in files.GroupBy(file => file.Id))
            CheckSkillSlot(root, group.Key, create: group.Any(file => file.File == "SKILL.md"));

        foreach (var file in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file.Path)!);
            AtomicFile.Write(file.Path, file.Content);
        }
        return Json(new { Uploaded = files.Select(file => new { file.Id, file.File }) });
    }

    private sealed record PlannedUpload(string Id, string File, string Path, string Content);

    private static PlannedUpload PlanUpload(string root, string? folder, string? targetSkill, UploadFileItem item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.Name) || item.Content == null)
            throw new InvalidDataException("Every uploaded file needs a name and text content.");
        var cleanName = Path.GetFileName(item.Name.Replace('\\', '/')).Trim();
        if (!IsSafeCompanionPath(cleanName))
            throw new InvalidDataException($"Invalid file name '{item.Name}'.");

        var skillId = targetSkill ?? UploadedSkillId(folder, cleanName, item.Content);
        var relFile = targetSkill == null ? "SKILL.md" : cleanName;
        if (targetSkill != null && cleanName.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
        {
            relFile = "SKILL.md";
            SkillProfile.Parse(item.Content);
        }

        var path = ConfinedFile.ResolveTarget(root, $"{skillId}/{relFile}")
            ?? throw new InvalidDataException($"Invalid target path for '{cleanName}'.");
        return new(skillId, relFile, path, item.Content);
    }

    private static string UploadedSkillId(string? folder, string name, string content)
    {
        if (!name.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Upload '{name}' into an existing skill, or upload Markdown (.md) files into a folder.");
        if (name.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Rename 'SKILL.md' to '<skill-name>.md' when uploading to a folder, or upload it into a specific skill.");
        var profile = SkillProfile.Parse(content);
        var slug = DeriveSkillSlug(profile.Name, Path.GetFileNameWithoutExtension(name))
            ?? throw new InvalidDataException($"Could not derive a skill ID from '{name}'.");
        var id = SkillCatalog.CombineId(folder, slug);
        if (!SkillCatalog.IsSkillId(id))
            throw new InvalidDataException($"Skill IDs can contain at most {SkillCatalog.MaxSkillIdLength} characters.");
        return id;
    }

    public async Task<(int, string, byte[])> DeleteAsync(HttpRequest request, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > MaxDeleteBytes) return Text(400, "Invalid request size.");
        DeleteSkillRequest? delete;
        try { delete = await JsonSerializer.DeserializeAsync<DeleteSkillRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid delete request."); }
        if (delete == null || !SkillCatalog.IsSkillId(delete.Id)) return Text(400, "Invalid skill ID.");

        try
        {
            return await Workspaces.ExclusiveAsync(() => Delete(delete), token);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        { return Text(422, e.Message); }
    }

    private (int, string, byte[]) Delete(DeleteSkillRequest delete)
    {
        var root = ResolveRoot(delete.Scope, delete.Workspace, delete.Board, out var error, writing: true);
        if (root == null) return Text(404, error ?? "Skill scope not found.");
        if (ConfinedFile.Resolve(root, delete.Id + "/SKILL.md") == null)
            return Text(404, "Skill not found.");
        CheckSkillSlot(root, delete.Id);
        var skillDir = ConfinedFile.ResolveTarget(root, delete.Id)
            ?? throw new InvalidDataException("Invalid skill path.");
        var file = delete.File?.Trim().Replace('\\', '/');
        if (!string.IsNullOrEmpty(file) && !file.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
            return DeleteCompanion(skillDir, file);

        Directory.Delete(skillDir, recursive: true);
        if (delete.Id.Contains('/'))
        {
            var parent = Path.GetDirectoryName(skillDir);
            if (parent != null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                Directory.Delete(parent);
        }
        return Text(200, "Skill deleted.");
    }

    private static (int, string, byte[]) DeleteCompanion(string skillDir, string file)
    {
        if (!IsSafeCompanionPath(file)) return Text(400, "Invalid file name.");
        var target = ConfinedFile.ResolveTarget(skillDir, file)
            ?? throw new InvalidDataException("Invalid file path.");
        if (!File.Exists(target)) return Text(404, "File not found.");
        File.Delete(target);
        return Text(200, "File deleted.");
    }

    private (WorkspaceInfo? Workspace, string? BoardFolder) ResolveContext(string? workspaceId, string? boardId)
    {
        WorkspaceInfo? ws = null;
        string? boardFolder = null;
        if (!string.IsNullOrWhiteSpace(boardId) && context.FindBoard(boardId) is { } board)
        {
            ws = board.Workspace;
            boardFolder = BoardFolders.DirectoryFor(board.Repo.Path, board.BoardKey);
        }
        if (ws == null && !string.IsNullOrWhiteSpace(workspaceId))
            ws = context.Index.Workspaces().FirstOrDefault(w => w.Id == workspaceId)
                ?? (context.Index.VisibilityConfigured ? null : Workspaces.All().FirstOrDefault(w => w.Id == workspaceId));
        return (ws, boardFolder);
    }

    private string? ResolveRoot(string? scope, string? workspaceId, string? boardId, out string? error, bool writing = false)
    {
        error = null;
        switch (scope?.Trim().ToLowerInvariant())
        {
            case SkillCatalog.GlobalScope:
                if (writing && context.Index.VisibleWorkspaces != null)
                {
                    error = "Only administrators can change global skills.";
                    return null;
                }
                return HomeLayout.Skills;
            case SkillCatalog.WorkspaceScope:
            {
                var (ws, _) = ResolveContext(workspaceId, boardId);
                if (ws == null) { error = "Workspace not found."; return null; }
                if (ws.RepositoryError != null) { error = ws.RepositoryError; return null; }
                return Workspaces.SkillsFolder(ws);
            }
            case SkillCatalog.BoardScope:
            {
                var (_, boardFolder) = ResolveContext(workspaceId, boardId);
                if (boardFolder == null) { error = "Board not found."; return null; }
                return Path.Combine(boardFolder, "skills");
            }
            default:
                error = "Scope must be 'global', 'workspace' or 'board'.";
                return null;
        }
    }

    private static object Describe(SkillEntry entry, IReadOnlyDictionary<string, SkillEntry> visible) => new
    {
        entry.Id,
        entry.HeaderError,
        entry.Folder,
        entry.Name,
        Title = entry.Profile.Name,
        entry.Profile.Description,
        entry.Profile.Icon,
        entry.Profile.Access,
        entry.Profile.Models,
        entry.Profile.Effort,
        Tools = entry.Profile.AllowedTools,
        entry.Profile.Skills,
        IsSubagent = entry.Profile.AllowedTools.Count > 0 || entry.Profile.Models.Count > 0 || entry.Profile.Skills.Count > 0 || entry.Profile.Access != null || entry.Profile.Effort != null,
        entry.Scope,
        Files = entry.Files.Where(f => f != "SKILL.md"),
        Quality = SkillQuality.Check(entry, visible),
    };
}
