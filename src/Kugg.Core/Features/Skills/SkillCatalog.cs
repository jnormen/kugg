using System.Text.RegularExpressions;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.Skills;

/// <summary>One skill discovered on disk (global, workspace or board/snapshot).</summary>
internal sealed record SkillEntry(
    string Id,
    string? Folder,
    string Name,
    string Scope,
    string Directory,
    string SkillFile,
    SkillProfile Profile,
    IReadOnlyList<string> Files)
{
    /// <summary>Why the skill's header could not be read, or null. Such a skill is still listed, so
    /// it can be opened and mended, but what it declares (access, tools) is unknown: no
    /// step may run it as if it declared nothing.</summary>
    public string? HeaderError { get; init; }
    public int HeaderLines { get; init; }
}

/// <summary>
/// Manages Kugg's two-tier skill library plus board-local overrides and card snapshots:
/// <list type="bullet">
/// <item><description><b>Global</b> (<c>~/.kugg/skills/</c>): shared across every workspace and board.</description></item>
/// <item><description><b>Workspace</b> (<c>~/.kugg/workspaces/&lt;ws&gt;/skills/</c>): team/stack guidelines and experts.</description></item>
/// <item><description><b>Board / Snapshot</b> (<c>&lt;board&gt;/skills/</c>): local overrides and frozen card snapshots.</description></item>
/// </list>
/// Skills live in optional category folders (<c>&lt;folder&gt;/&lt;name&gt;/SKILL.md</c>) or at the root
/// (<c>&lt;name&gt;/SKILL.md</c>). Skills in the <c>experts</c> folder are the ones offered when a card
/// waits in Needs you.
/// </summary>
internal static class SkillCatalog
{
    public const string GlobalScope = "global";
    public const string WorkspaceScope = "workspace";
    public const string BoardScope = "board";
    public const string ExpertsFolder = "experts";
    public const string ConsultSkill = "workflow/consult";

    private const string InheritedFolder = ".inherited";
    public const int MaxSkillIdLength = 140;

    private static readonly Lock SeedGate = new();
    private static readonly Regex ReservedWindowsName = new(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase);

    /// <summary>True for <c>&lt;name&gt;</c> or <c>&lt;folder&gt;/&lt;name&gt;</c> where each segment is a valid ID.</summary>
    public static bool IsSkillId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > MaxSkillIdLength) return false;
        var parts = id.Split('/');
        return parts.Length is 1 or 2 && parts.All(p => BoardDefinition.IsId(p) && !ReservedWindowsName.IsMatch(p));
    }

    public static (string? Folder, string Name) SplitId(string id)
    {
        var slash = id.IndexOf('/');
        return slash < 0 ? (null, id) : (id[..slash], id[(slash + 1)..]);
    }

    public static string CombineId(string? folder, string name) =>
        string.IsNullOrWhiteSpace(folder) ? name : $"{folder}/{name}";

    internal static void RefreshGlobalSkills()
    {
        lock (SeedGate)
            if (SkillPackage.Global.NeedsUpdate(HomeLayout.Skills)) SkillPackage.Global.Sync(HomeLayout.Skills);
    }

    /// <summary>Fill missing defaults on demand. Only server startup upgrades an existing global package.</summary>
    public static void EnsureGlobalSkills() => Seed(HomeLayout.Skills, KuggSkills.Defaults());

    private static void Seed(string root, IEnumerable<PackagedSkillFile> files)
    {
        lock (SeedGate)
        {
            foreach (var file in files)
            {
                var target = Path.Combine([root, .. file.RelativePath.Split('/')]);
                if (File.Exists(target)) continue;
                BoardFolders.CheckTarget(Path.GetDirectoryName(root)!, target);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                WriteAtomically(target, file.Content);
            }
        }
    }

    /// <summary>Derive the workspace folder from a board folder (<c>.../workspaces/&lt;ws&gt;/boards/&lt;board&gt;</c>), or null.</summary>
    public static string? WorkspaceFolderForBoard(string boardFolder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(boardFolder));
        var boardsDir = Path.GetDirectoryName(full);
        if (boardsDir == null || Path.GetFileName(boardsDir) is not ("boards" or Workspaces.BoardsFolderName)) return null;
        var workspaceDir = Path.GetDirectoryName(boardsDir);
        if (workspaceDir == null) return null;
        if (!File.Exists(Path.Combine(workspaceDir, HomeLayout.WorkspaceFile)) && !File.Exists(Workspaces.ManifestPath(workspaceDir))) return null;
        return workspaceDir;
    }

    /// <summary>List skills directly inside one <c>skills/</c> root directory (flat or 1-level grouped).</summary>
    public static IReadOnlyList<SkillEntry> ReadRoot(string skillsRoot, string scope)
    {
        var entries = new List<SkillEntry>();
        var root = new DirectoryInfo(skillsRoot);
        if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint)) return entries;

        foreach (var dir in SkillDirectories(root))
        {
            var direct = Path.Combine(dir.FullName, "SKILL.md");
            if (IsPlainFile(direct))
            {
                entries.Add(ReadEntry(dir, null, scope, direct));
                continue; // Subdirectories of a flat skill contain companions.
            }
            foreach (var child in SkillDirectories(dir))
            {
                var nested = Path.Combine(child.FullName, "SKILL.md");
                if (IsPlainFile(nested)) entries.Add(ReadEntry(child, dir.Name, scope, nested));
            }
        }
        return entries;
    }

    private static IEnumerable<DirectoryInfo> SkillDirectories(DirectoryInfo parent) =>
        parent.EnumerateDirectories()
            .Where(dir => !dir.Attributes.HasFlag(FileAttributes.ReparsePoint) && BoardDefinition.IsId(dir.Name))
            .OrderBy(dir => dir.Name, StringComparer.Ordinal);

    /// <summary>All skills visible to a board (board overrides workspace, which overrides global).</summary>
    public static IReadOnlyDictionary<string, SkillEntry> VisibleForBoard(string boardFolder, string? workspaceFolder = null, bool includeGlobal = true)
    {
        if (HomeLayout.IsBoardVersion(boardFolder))
        {
            var root = Path.Combine(boardFolder, "skills");
            var inherited = Path.Combine(root, InheritedFolder);
            return Merge(ReadRoot(Path.Combine(inherited, GlobalScope), BoardScope),
                ReadRoot(Path.Combine(inherited, WorkspaceScope), BoardScope), ReadRoot(root, BoardScope));
        }
        if (includeGlobal) EnsureGlobalSkills();
        var ws = workspaceFolder ?? WorkspaceFolderForBoard(boardFolder);
        return Merge(
            global: includeGlobal ? ReadRoot(HomeLayout.Skills, GlobalScope) : [],
            workspace: ws == null ? [] : ReadRoot(Path.Combine(ws, "skills"), WorkspaceScope),
            board: ReadRoot(Path.Combine(boardFolder, "skills"), BoardScope));
    }

    internal static IReadOnlyDictionary<string, SkillEntry> Merge(
        IEnumerable<SkillEntry> global, IEnumerable<SkillEntry> workspace, IEnumerable<SkillEntry> board)
    {
        var merged = new SortedDictionary<string, SkillEntry>(StringComparer.Ordinal);
        foreach (var entry in global.Concat(workspace).Concat(board))
            merged[entry.Id] = entry;
        return merged;
    }

    private static bool IsExpert(SkillEntry entry) =>
        string.Equals(entry.Folder, ExpertsFolder, StringComparison.OrdinalIgnoreCase);

    /// <summary>Only the skills in the <c>experts/</c> folder visible to the board.</summary>
    public static IReadOnlyList<SkillEntry> ExpertsForBoard(string boardFolder, string? workspaceFolder = null, bool includeGlobal = true) =>
        [.. VisibleForBoard(boardFolder, workspaceFolder, includeGlobal).Values
            .Where(IsExpert)
            .OrderBy(s => s.Profile.Name ?? s.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>Resolve a skill ID (exact <c>folder/name</c> or flat <c>name</c>, falling back to an unambiguous short name).</summary>
    public static SkillEntry? Resolve(string skillId, string boardFolder, string? workspaceFolder = null, bool includeGlobal = true)
    {
        if (!IsSkillId(skillId)) return null;
        return ResolveInMap(skillId, VisibleForBoard(boardFolder, workspaceFolder, includeGlobal));
    }

    internal static Func<string, SkillEntry?> Resolver(string folder, string? workspaceFolder = null)
    {
        IReadOnlyDictionary<string, SkillEntry>? catalog = null;
        return id =>
        {
            if (!IsSkillId(id)) return null;
            catalog ??= VisibleForBoard(folder, workspaceFolder);
            var entry = ResolveInMap(id, catalog);
            if (entry != null || HomeLayout.IsBoardVersion(folder)) return entry;

            // Only a live assignment can request a retired package. Keep its exact
            // capabilities and outcome contract instead of aliasing to a new role.
            if (!RestoreCompatibilitySkill(id, catalog)) return null;
            catalog = VisibleForBoard(folder, workspaceFolder);
            return ResolveInMap(id, catalog);
        };
    }

    private static bool RestoreCompatibilitySkill(string id, IReadOnlyDictionary<string, SkillEntry> catalog)
    {
        var shortId = !id.Contains('/');
        if (shortId && catalog.Values.Any(s => s.Name == id)) return false;
        var files = KuggSkills.CompatibilityFiles().Where(f => shortId
            ? f.RelativePath.Contains("/" + id + "/", StringComparison.Ordinal)
            : f.RelativePath.StartsWith(id + "/", StringComparison.Ordinal)).ToArray();
        if (files.Length == 0 || catalog.ContainsKey(files[0].RelativePath.Split('/')[0])) return false;
        Seed(HomeLayout.Skills, files);
        return true;
    }

    /// <summary>Resolve an expert in <c>experts/</c> by short name (<c>architect</c>) or full ID (<c>experts/architect</c>).</summary>
    public static SkillEntry? ResolveExpert(string expertId, string boardFolder, string? workspaceFolder = null, bool includeGlobal = true)
    {
        if (!IsSkillId(expertId)) return null;
        var fullId = expertId.Contains('/') ? expertId : $"{ExpertsFolder}/{expertId}";
        var (folder, _) = SplitId(fullId);
        if (!string.Equals(folder, ExpertsFolder, StringComparison.OrdinalIgnoreCase)) return null;
        return Resolve(fullId, boardFolder, workspaceFolder, includeGlobal);
    }

    /// <summary>Copy all skills needed by a board snapshot (step skills, referenced skills, transitive header skills,
    /// experts, and <see cref="ConsultSkill"/>) into <c>&lt;snapshotFolder&gt;/skills/</c>.</summary>
    public static void MaterializeSnapshotSkills(BoardDefinition definition, string snapshotFolder)
    {
        var skills = Path.Combine(snapshotFolder, "skills");
        var inherited = Path.Combine(skills, InheritedFolder);
        if (Directory.Exists(inherited))
            throw new InvalidDataException($"The skills/{InheritedFolder} directory is reserved for saved board versions.");
        foreach (var entry in RequiredSkills(definition))
        {
            if (entry.Scope == BoardScope) continue; // BoardFolders.Snapshot copied the whole local tree.
            // A flat skill owns every file below its directory, even companion SKILL.md
            // files. Never fold an inherited group into that directory, or vice versa.
            var path = Path.Combine(entry.Id.Split('/'));
            var conflict = Directory.Exists(Path.Combine(skills, path)) ||
                entry.Folder != null && File.Exists(Path.Combine(skills, entry.Folder, "SKILL.md"));
            var root = conflict ? Path.Combine(inherited, entry.Scope) : skills;
            CopyDirectory(entry.Directory, Path.Combine(root, path));
        }
    }

    internal static IEnumerable<SkillEntry> RequiredSkills(BoardDefinition definition)
    {
        var all = VisibleForBoard(definition.Folder);
        var needed = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<SkillEntry>();
        void Enqueue(string id)
        {
            var entry = ResolveInMap(id, all) ?? definition.ResolveSkill(id);
            if (entry != null && needed.Add(entry.Id)) queue.Enqueue(entry);
        }

        foreach (var id in SnapshotRoots(definition, all.Values)) Enqueue(id);
        while (queue.TryDequeue(out var entry))
        {
            foreach (var dependency in entry.Profile.Skills) Enqueue(dependency);
            yield return entry;
        }
    }

    private static IEnumerable<string> SnapshotRoots(BoardDefinition definition, IEnumerable<SkillEntry> visible)
    {
        var members = definition.Steps.Values.SelectMany(step => step.Agents);
        var assigned = members.SelectMany(member =>
            member.AssignedSkills().Concat(StepPrompts.ReferencedSkills(definition, member)));
        return assigned.Concat(visible.Where(IsExpert).Select(expert => expert.Id)).Append(ConsultSkill);
    }

    internal static SkillEntry? ResolveInMap(string skillId, IReadOnlyDictionary<string, SkillEntry> all)
    {
        if (all.TryGetValue(skillId, out var exact)) return exact;
        if (!skillId.Contains('/'))
        {
            var matches = all.Values.Where(s => s.Name.Equals(skillId, StringComparison.Ordinal)).ToList();
            if (matches.Count == 1) return matches[0];
        }
        return null;
    }

    private static SkillEntry ReadEntry(DirectoryInfo directory, string? folder, string scope, string skillFile)
    {
        var text = BoardDefinition.ReadText(skillFile);
        SkillProfile profile;
        string? headerError = null;
        try { profile = SkillProfile.Parse(text); }
        catch (InvalidDataException e) { profile = new(null, null, null, null, null, [], [], text); headerError = e.Message; }
        var files = Directory.EnumerateFiles(directory.FullName, "*", new EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false })
            .Select(f => Path.GetRelativePath(directory.FullName, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
        return new(CombineId(folder, directory.Name), folder, directory.Name, scope, directory.FullName, skillFile, profile, files)
        {
            HeaderError = headerError,
            HeaderLines = text.ReplaceLineEndings("\n").Count(c => c == '\n') - profile.Body.ReplaceLineEndings("\n").Count(c => c == '\n')
        };
    }

    private static bool IsPlainFile(string path) =>
        File.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var item in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            var target = Path.Combine(destination, item.Name);
            if (item is DirectoryInfo) CopyDirectory(item.FullName, target);
            else File.Copy(item.FullName, target, overwrite: true);
        }
    }

    private static void WriteAtomically(string path, byte[] content)
    {
        try { AtomicFile.Write(path, stream => stream.Write(content), overwrite: false); }
        catch (IOException) when (File.Exists(path)) { /* Another writer installed the skill first. */ }
    }
}
