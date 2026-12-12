using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Boards;
using Kugg.Engine;
using Microsoft.AspNetCore.Http;
using static Kugg.Dashboard.DashboardHttp;

namespace Kugg.Dashboard;

/// <summary>Board, workspace and global skill library API (<c>/api/skills</c>): browse global and workspace skills
/// grouped by folder, read/edit <c>SKILL.md</c> and companion files, and upload files into folders
/// or skills. All writes are same-origin protected and confined to their skill root.</summary>
internal sealed class SkillsApi(DashboardContext context, bool shared = false)
{
    private const long MaxRequestBytes = 2 * 1024 * 1024;
    private static readonly string[] DefaultFolders = ["workflow", "experts", "review", "docs", "guidelines"];
    private static readonly Regex ReservedName = new(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SlugReplace = new(@"[^a-zA-Z0-9_-]+", RegexOptions.Compiled);
    private readonly Lock _writeLock = new();

    private sealed record SaveSkillRequest(string Scope, string? Workspace, string? Board, string Id, string? File, string Content, string? Original, string? CopyFrom);
    private sealed record UploadFileItem(string Name, string Content);
    private sealed record UploadSkillsRequest(string Scope, string? Workspace, string? Board, string? Folder, string? Skill, List<UploadFileItem> Files);
    private sealed record DeleteSkillRequest(string Scope, string? Workspace, string? Board, string Id, string? File = null);

    public (int, string, byte[]) List(string? workspaceId, string? boardId)
    {
        SkillCatalog.EnsureGlobalSkills();
        var (wsInfo, boardFolder) = ResolveContext(workspaceId, boardId);
        if (wsInfo?.RepositoryError is { } problem) return Text(409, problem);
        var globalSkills = SkillCatalog.ReadRoot(HomeLayout.Skills, SkillCatalog.GlobalScope);
        var workspaceSkills = wsInfo != null
            ? SkillCatalog.ReadRoot(Workspaces.SkillsFolder(wsInfo), SkillCatalog.WorkspaceScope)
            : [];
        var boardSkills = boardFolder != null
            ? SkillCatalog.ReadRoot(Path.Combine(boardFolder, "skills"), SkillCatalog.BoardScope)
            : [];

        var visible = boardSkills.Concat(workspaceSkills).Concat(globalSkills).DistinctBy(entry => entry.Id)
            .ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var folders = new HashSet<string>(DefaultFolders, StringComparer.Ordinal);
        foreach (var entry in globalSkills.Concat(workspaceSkills).Concat(boardSkills))
            if (entry.Folder is { Length: > 0 } folder) folders.Add(folder);

        // Show the actual storage layout, including legacy boards and repository workspaces.
        // Shared dashboards never need to disclose the server's absolute paths.
        string DisplayPath(string folder, string? checkout = null) => !shared ? folder.Replace('\\', '/')
            : (checkout == null ? "Kugg home/" : "Repository/") + Path.GetRelativePath(checkout ?? KuggHome.Directory, folder).Replace('\\', '/');
        var inherited = wsInfo == null ? [] : Workspaces.Inheritance(wsInfo);
        var resetsDefaults = wsInfo != null && inherited.Count > 0 && Workspaces.ListedBoards(wsInfo.Folder).All(inherited.ContainsKey);
        return Json(new
        {
            WorkspaceId = wsInfo?.Id,
            WorkspaceName = wsInfo?.Name,
            Roots = new
            {
                Global = DisplayPath(HomeLayout.Skills),
                Workspace = wsInfo == null ? null : DisplayPath(Workspaces.SkillsFolder(wsInfo), wsInfo.RepositoryRoot),
                Board = boardFolder == null ? null : DisplayPath(Path.Combine(boardFolder, "skills"), wsInfo?.RepositoryRoot),
            },
            BoardFollowsTemplate = boardFolder != null && inherited.ContainsKey(Path.GetFileName(boardFolder)),
            GeneratedInRepository = wsInfo?.RepositoryRoot != null && boardFolder != null
                && Path.GetFileName(Path.GetDirectoryName(boardFolder)) == Workspaces.BoardsFolderName,
            WorkspaceTemplateFiles = resetsDefaults
                ? KuggSkills.GlobalFiles().Concat(KuggSkills.WorkspaceFiles()).Select(f => f.RelativePath).ToArray() : [],
            Folders = folders.Order(StringComparer.Ordinal).ToArray(),
            Scanner = SkillScanner.Command(shared) != null,
            Shared = shared,
            ScannerVersion = SkillScanner.Version,
            Global = globalSkills.Select(s => Describe(s, visible)),
            Workspace = workspaceSkills.Select(s => Describe(s, visible)),
            Board = boardSkills.Select(s => Describe(s, visible)),
        });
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

    private sealed record ScanRequest(string Scope, string? Workspace, string? Board, string Id, bool Run);

    internal async Task<(int, string, byte[])> ScanAsync(HttpRequest request, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > 4096) return Text(400, "Invalid scan request size.");
        ScanRequest? input;
        try { input = await JsonSerializer.DeserializeAsync<ScanRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid scan request."); }
        if (input == null || !SkillCatalog.IsSkillId(input.Id)) return Text(400, "Invalid skill ID.");
        var root = ResolveRoot(input.Scope, input.Workspace, input.Board, out var error);
        if (root == null) return Text(404, error ?? "Unknown scope.");
        try
        {
            if (ConfinedFile.Resolve(root, input.Id + "/SKILL.md") is not { } main) return Text(404, "Skill not found.");
            if (SkillScanner.Command(shared) is not { } command) return Json(new { state = "unavailable" });
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(request.HttpContext.RequestAborted, token);
            return Json(await SkillScanner.InspectAsync(command, Path.GetDirectoryName(main)!, input.Run, cancel.Token));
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
        if (edit == null || !SkillCatalog.IsSkillId(edit.Id) || edit.Id.Length > 120 || string.IsNullOrWhiteSpace(edit.Content))
            return Text(400, "Enter a valid skill ID (name or folder/name) and content.");
        if (HasReservedSegment(edit.Id)) return Text(400, "That skill ID is reserved.");
        var relative = string.IsNullOrWhiteSpace(edit.File) ? "SKILL.md" : edit.File.Trim().Replace('\\', '/');
        if (!IsSafeCompanionPath(relative)) return Text(400, "Invalid file name.");

        if (relative.Equals("SKILL.md", StringComparison.Ordinal))
        {
            try { SkillProfile.Parse(edit.Content); }
            catch (InvalidDataException e) { return Text(400, e.Message); }
        }

        try
        {
            lock (_writeLock)
            {
                using var hold = Workspaces.Exclusive();
                var root = ResolveRoot(edit.Scope, edit.Workspace, edit.Board, out var error);
                if (root == null) return Text(404, error ?? "Skill scope not found.");
                if (edit.CopyFrom != null) return SaveCopy(edit, relative, root);
                Directory.CreateDirectory(root);
                var path = ConfinedFile.ResolveTarget(root, $"{edit.Id}/{relative}")
                    ?? throw new InvalidDataException("Invalid skill file path.");
                var exists = File.Exists(path);
                if (edit.Original == null ? exists : !exists || File.ReadAllText(path) != edit.Original)
                    return Text(409, "The skill already exists or has changed. Reopen the latest version.");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                WriteAtomic(path, edit.Content, overwrite: edit.Original != null);
            }
            return Json(new { Id = edit.Id, File = relative, Scope = edit.Scope });
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        { return Text(422, e.Message); }
    }

    // Publish the whole skill in one move. Cancelling an edit never creates an override.
    private (int, string, byte[]) SaveCopy(SaveSkillRequest edit, string relative, string root)
    {
        if (edit.Original == null || (edit.CopyFrom, edit.Scope) is not
            (("global", "workspace") or ("global", "board") or ("workspace", "board")))
            return Text(400, "Choose a more specific destination for this skill.");
        var sourceRoot = ResolveRoot(edit.CopyFrom, edit.Workspace, edit.Board, out var error);
        if (sourceRoot == null) return Text(404, error ?? "Skill source not found.");
        var main = ConfinedFile.Resolve(sourceRoot, edit.Id + "/SKILL.md");
        var target = ConfinedFile.ResolveTarget(root, edit.Id);
        var folder = SkillCatalog.SplitId(edit.Id).Folder;
        if (main == null || target == null || (folder != null && ConfinedFile.Resolve(sourceRoot, folder + "/SKILL.md") != null))
            return Text(400, "Invalid source or destination.");
        if (Directory.Exists(target) || File.Exists(target) || (folder != null && File.Exists(Path.Combine(root, folder, "SKILL.md"))))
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
        if (upload.Files.Count > 50) return Text(400, "Upload at most 50 files at a time.");

        var root = ResolveRoot(upload.Scope, upload.Workspace, upload.Board, out var error);
        if (root == null) return Text(404, error ?? "Skill scope not found.");

        var folder = string.IsNullOrWhiteSpace(upload.Folder) ? null : upload.Folder.Trim().ToLowerInvariant();
        if (folder != null && (!BoardDefinition.IsId(folder) || HasReservedSegment(folder)))
            return Text(400, "Folder name must use letters, digits, '-' or '_'.");

        var targetSkill = string.IsNullOrWhiteSpace(upload.Skill) ? null : upload.Skill.Trim();
        if (targetSkill != null && (!SkillCatalog.IsSkillId(targetSkill) || HasReservedSegment(targetSkill)))
            return Text(400, "Invalid target skill ID.");

        try
        {
            lock (_writeLock)
            {
                // Validate the full request before replacing any existing file.
                var files = upload.Files.Select(item => PlanUpload(root, folder, targetSkill, item)).ToList();
                foreach (var file in files)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file.Path)!);
                    WriteAtomic(file.Path, file.Content, overwrite: true);
                }
                return Json(new { Uploaded = files.Select(file => new { file.Id, file.File }) });
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        { return Text(400, e.Message); }
    }

    private sealed record PlannedUpload(string Id, string File, string Path, string Content);

    private static PlannedUpload PlanUpload(string root, string? folder, string? targetSkill, UploadFileItem item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.Name) || item.Content == null)
            throw new InvalidDataException("Every uploaded file needs a name and text content.");
        var cleanName = Path.GetFileName(item.Name.Replace('\\', '/')).Trim();
        if (!IsSafeCompanionPath(cleanName))
            throw new InvalidDataException($"Invalid file name '{item.Name}'.");

        string skillId;
        string relFile;
        if (targetSkill != null)
        {
            skillId = targetSkill;
            relFile = cleanName;
            if (relFile.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
            {
                relFile = "SKILL.md";
                SkillProfile.Parse(item.Content);
            }
        }
        else
        {
            if (!cleanName.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Upload '{cleanName}' into an existing skill, or upload Markdown (.md) files into a folder.");
            if (cleanName.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Rename 'SKILL.md' to '<skill-name>.md' when uploading to a folder, or upload it into a specific skill.");
            var profile = SkillProfile.Parse(item.Content);
            var slug = DeriveSkillSlug(profile.Name, Path.GetFileNameWithoutExtension(cleanName));
            if (slug == null) throw new InvalidDataException($"Could not derive a skill ID from '{cleanName}'.");
            skillId = folder != null ? $"{folder}/{slug}" : slug;
            relFile = "SKILL.md";
        }

        var path = ConfinedFile.ResolveTarget(root, $"{skillId}/{relFile}")
            ?? throw new InvalidDataException($"Invalid target path for '{cleanName}'.");
        return new(skillId, relFile, path, item.Content);
    }

    public async Task<(int, string, byte[])> DeleteAsync(HttpRequest request, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > 65536) return Text(400, "Invalid request size.");
        DeleteSkillRequest? delete;
        try { delete = await JsonSerializer.DeserializeAsync<DeleteSkillRequest>(request.Body, BoardJson.Options, token); }
        catch (JsonException) { return Text(400, "Invalid delete request."); }
        if (delete == null || !SkillCatalog.IsSkillId(delete.Id)) return Text(400, "Invalid skill ID.");

        var root = ResolveRoot(delete.Scope, delete.Workspace, delete.Board, out var error);
        if (root == null) return Text(404, error ?? "Skill scope not found.");

        try
        {
            lock (_writeLock)
            {
                var skillDir = ConfinedFile.ResolveTarget(root, delete.Id)
                    ?? throw new InvalidDataException("Invalid skill path.");
                if (!Directory.Exists(skillDir)) return Text(404, "Skill not found.");
                if (!string.IsNullOrWhiteSpace(delete.File) && !delete.File.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
                {
                    var rel = delete.File.Trim().Replace('\\', '/');
                    if (!IsSafeCompanionPath(rel)) return Text(400, "Invalid file name.");
                    var target = ConfinedFile.ResolveTarget(skillDir, rel)
                        ?? throw new InvalidDataException("Invalid file path.");
                    if (!File.Exists(target)) return Text(404, "File not found.");
                    File.Delete(target);
                    return Text(200, "File deleted.");
                }
                Directory.Delete(skillDir, recursive: true);
                if (delete.Id.Contains('/'))
                {
                    var parent = Path.GetDirectoryName(skillDir);
                    if (parent != null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                        Directory.Delete(parent);
                }
                return Text(200, "Skill deleted.");
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        { return Text(422, e.Message); }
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
            ws = context.Boards().Select(b => b.Workspace).FirstOrDefault(w => w.Id == workspaceId)
                ?? Workspaces.All().FirstOrDefault(w => w.Id == workspaceId);
        return (ws, boardFolder);
    }

    private string? ResolveRoot(string? scope, string? workspaceId, string? boardId, out string? error)
    {
        error = null;
        switch (scope?.Trim().ToLowerInvariant())
        {
            case SkillCatalog.GlobalScope:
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

    private static bool IsSafeCompanionPath(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Length > 180 || Path.IsPathRooted(relative)) return false;
        var parts = relative.Split('/');
        if (parts.Length > 3) return false;
        return parts.All(part =>
            part.Length is > 0 and <= 100 &&
            part is not ("." or "..") &&
            !part.StartsWith('.') &&
            !ReservedName.IsMatch(part) &&
            part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
            part.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.'));
    }

    private static bool HasReservedSegment(string skillId) =>
        skillId.Split('/').Any(seg => ReservedName.IsMatch(seg));

    private static string? DeriveSkillSlug(string? frontmatterName, string fileStem)
    {
        foreach (var raw in new[] { frontmatterName, fileStem })
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var slug = SlugReplace.Replace(raw.Trim().ToLowerInvariant(), "-").Trim('-');
            if (slug.Length > 60) slug = slug[..60].TrimEnd('-');
            if (BoardDefinition.IsId(slug) && !ReservedName.IsMatch(slug)) return slug;
        }
        return null;
    }

    private static void WriteAtomic(string path, string content, bool overwrite)
    {
        var dir = Path.GetDirectoryName(path)!;
        var temp = Path.Combine(dir, $".{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, content);
            File.Move(temp, path, overwrite: overwrite);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
