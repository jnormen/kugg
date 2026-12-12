using System.Text.RegularExpressions;

namespace Kugg.Boards;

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
    /// it can be opened and mended, but what it declares (access, tools, models) is unknown: no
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

    private static readonly Lock SeedGate = new();
    private static readonly Regex ReservedWindowsName = new(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase);

    /// <summary>True for <c>&lt;name&gt;</c> or <c>&lt;folder&gt;/&lt;name&gt;</c> where each segment is a valid ID.</summary>
    public static bool IsSkillId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 140) return false;
        var parts = id.Split('/');
        return parts.Length is 1 or 2 && parts.All(p => BoardDefinition.IsId(p) && !ReservedWindowsName.IsMatch(p));
    }

    public static bool IsFolderName(string? folder) =>
        !string.IsNullOrWhiteSpace(folder) && folder.Length <= 60 && BoardDefinition.IsId(folder) && !ReservedWindowsName.IsMatch(folder);

    public static (string? Folder, string Name) SplitId(string id)
    {
        var slash = id.IndexOf('/');
        return slash < 0 ? (null, id) : (id[..slash], id[(slash + 1)..]);
    }

    public static string CombineId(string? folder, string name) =>
        string.IsNullOrWhiteSpace(folder) ? name : $"{folder}/{name}";

    /// <summary>Ensure Kugg's packaged global skills exist in <c>~/.kugg/skills/</c>. Never overwrites existing files.</summary>
    public static void EnsureGlobalSkills() => Seed(HomeLayout.Skills, KuggSkills.GlobalFiles());

    /// <summary>Copy packaged skills for a template import, preserving any local workspace overrides.</summary>
    public static void SeedWorkspaceSkills(string workspaceFolder) =>
        Seed(Path.Combine(workspaceFolder, "skills"), KuggSkills.GlobalFiles().Concat(KuggSkills.WorkspaceFiles()));

    private static void Seed(string root, IEnumerable<PackagedSkillFile> files)
    {
        lock (SeedGate)
        {
            foreach (var file in files)
            {
                var target = Path.Combine([root, .. file.RelativePath.Split('/')]);
                if (File.Exists(target)) continue;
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

        foreach (var dir in root.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint) || !BoardDefinition.IsId(dir.Name)) continue;
            var direct = Path.Combine(dir.FullName, "SKILL.md");
            if (IsPlainFile(direct))
            {
                entries.Add(ReadEntry(dir.Name, null, dir.Name, scope, dir.FullName, direct));
                continue;
            }
            // Category folder: skills/<folder>/<skill>/SKILL.md
            foreach (var child in dir.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.Ordinal))
            {
                if (child.Attributes.HasFlag(FileAttributes.ReparsePoint) || !BoardDefinition.IsId(child.Name)) continue;
                var nested = Path.Combine(child.FullName, "SKILL.md");
                if (!IsPlainFile(nested)) continue;
                var id = $"{dir.Name}/{child.Name}";
                entries.Add(ReadEntry(id, dir.Name, child.Name, scope, child.FullName, nested));
            }
        }
        return entries;
    }

    /// <summary>All skills visible to a board (board overrides workspace, which overrides global).</summary>
    public static IReadOnlyDictionary<string, SkillEntry> VisibleForBoard(string boardFolder, string? workspaceFolder = null, bool includeGlobal = true)
    {
        if (includeGlobal) EnsureGlobalSkills();
        var merged = new SortedDictionary<string, SkillEntry>(StringComparer.Ordinal);
        if (includeGlobal)
        {
            foreach (var entry in ReadRoot(HomeLayout.Skills, GlobalScope))
                merged[entry.Id] = entry;
        }
        var ws = workspaceFolder ?? WorkspaceFolderForBoard(boardFolder);
        if (ws != null)
        {
            foreach (var entry in ReadRoot(Path.Combine(ws, "skills"), WorkspaceScope))
                merged[entry.Id] = entry;
        }
        foreach (var entry in ReadRoot(Path.Combine(boardFolder, "skills"), BoardScope))
            merged[entry.Id] = entry;
        return merged;
    }

    /// <summary>Only the skills in the <c>experts/</c> folder visible to the board.</summary>
    public static IReadOnlyList<SkillEntry> ExpertsForBoard(string boardFolder, string? workspaceFolder = null, bool includeGlobal = true) =>
        [.. VisibleForBoard(boardFolder, workspaceFolder, includeGlobal).Values
            .Where(s => string.Equals(s.Folder, ExpertsFolder, StringComparison.OrdinalIgnoreCase))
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
        return id => IsSkillId(id) ? ResolveInMap(id, catalog ??= VisibleForBoard(folder, workspaceFolder)) : null;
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
        var all = VisibleForBoard(definition.Folder);
        var needed = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();

        void Enqueue(string id)
        {
            var resolved = ResolveInMap(id, all);
            if (resolved != null && needed.Add(resolved.Id)) queue.Enqueue(resolved.Id);
        }

        foreach (var step in definition.Steps.Values)
            foreach (var member in step.Agents)
            {
                foreach (var skill in member.AssignedSkills()) Enqueue(skill);
                foreach (var referenced in StepPrompts.ReferencedSkills(definition, member)) Enqueue(referenced);
            }
        foreach (var expert in all.Values.Where(s => string.Equals(s.Folder, ExpertsFolder, StringComparison.OrdinalIgnoreCase)))
            Enqueue(expert.Id);
        Enqueue(ConsultSkill);

        while (queue.TryDequeue(out var id))
        {
            var entry = all[id];
            foreach (var dep in entry.Profile.Skills) Enqueue(dep);
            var targetDir = Path.Combine([snapshotFolder, "skills", .. entry.Id.Split('/')]);
            if (Directory.Exists(targetDir)) continue;
            CopyDirectory(entry.Directory, targetDir);
        }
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

    private static SkillEntry ReadEntry(string id, string? folder, string name, string scope, string directory, string skillFile)
    {
        var text = BoardDefinition.ReadText(skillFile);
        SkillProfile profile;
        string? headerError = null;
        try { profile = SkillProfile.Parse(text); }
        catch (InvalidDataException e) { profile = new(null, null, null, [], null, null, [], [], text); headerError = e.Message; }
        var files = Directory.EnumerateFiles(directory, "*", new EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false })
            .Select(f => Path.GetRelativePath(directory, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
        return new(id, folder, name, scope, directory, skillFile, profile, files)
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
        var tmp = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(tmp, content);
            try { File.Move(tmp, path, overwrite: false); }
            catch (IOException) when (File.Exists(path)) { /* Another writer installed the skill first. */ }
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
