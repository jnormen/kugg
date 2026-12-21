using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.Repositories;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.WorkspaceFolders;

/// <param name="Folder">The workspace's directory containing its YAML definitions and repository list.</param>
public sealed record WorkspaceInfo(string Id, string Name, string Folder)
{
    public string? RepositoryRoot { get; init; }
    internal string? RepositoryError { get; init; }
}

/// <summary>
/// The Workspace document names the workspace and lists its boards. <see cref="WorkspaceRepos"/>
/// tracks the repositories where its cards can run.
/// </summary>
public static class Workspaces
{
    public const string LocalMode = "local";
    public const string FollowTemplateMode = "follow-template";
    internal const string DemoId = "demo-workspace";
    private const string WorkspaceFileName = HomeLayout.WorkspaceFile;
    internal const string BoardsFolderName = ".boards";
    private const string DefaultFileName = HomeLayout.DefaultWorkspaceFile;

    /// <summary><c>workspace.yaml</c>: the workspace's name and its boards, in the order they are shown.</summary>
    private sealed class WorkspaceYaml
    {
        public string Kind { get; set; } = "Workspace";
        public string Mode { get; set; } = LocalMode;
        public List<string> Templates { get; set; } = [];
        // Distinguish an explicit selection on the demo from the old installation default.
        [YamlMember(DefaultValuesHandling = DefaultValuesHandling.OmitDefaults)]
        public bool TemplateSelected { get; set; }
        // The last packaged revision installed on each linked board. A missing map is a legacy workspace.
        [YamlMember(DefaultValuesHandling = DefaultValuesHandling.OmitNull)]
        public Dictionary<string, string>? InheritedBoards { get; set; }
        public string Name { get; set; } = "";
        public List<string> Boards { get; set; } = [];
    }

    private static readonly IDeserializer Reader = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking().WithEnforceNullability().Build();
    private static readonly ISerializer Writer = new SerializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build();

    private static readonly Lock Gate = new();

    [ThreadStatic] private static int _held;

    /// <summary>Hold the workspaces' files for a change: one writer at a time, across threads and across
    /// processes (the CLI and the dashboard write the same files). Nested holds on a thread are one hold.</summary>
    internal static IDisposable Exclusive()
    {
        Gate.Enter();
        return HoldEntered(retry: true);
    }

    private static Hold HoldEntered(bool retry)
    {
        try
        {
            return new Hold(_held++ == 0 ? OpenExclusiveFile(retry) : null);
        }
        catch
        {
            _held--;
            Gate.Exit();
            throw;
        }
    }

    // The callback stays synchronous so the thread-local nested holds used by workspace operations
    // remain valid. Waiting dashboard requests don't occupy a thread or hold Gate between attempts.
    internal static async Task<T> ExclusiveAsync<T>(Func<T> change, CancellationToken token)
    {
        for (var attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (TryHold(attempt) is { } hold)
                using (hold) return change();
            await Task.Delay(25, token);
        }
    }

    private static Hold? TryHold(int attempt)
    {
        if (!Gate.TryEnter()) return null;
        try { return HoldEntered(retry: false); }
        catch (IOException) when (attempt < 200) { return null; }
    }

    private static FileStream OpenExclusiveFile(bool retry)
    {
        Directory.CreateDirectory(Root);
        var path = Path.Combine(Root, ".lock");
        for (var attempt = 1; ; attempt++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (retry && attempt < 200) { Thread.Sleep(25); }
        }
    }

    private sealed class Hold(FileStream? file) : IDisposable
    {
        public void Dispose()
        {
            file?.Dispose();
            _held--;
            Gate.Exit();
        }
    }

    public static string Root => HomeLayout.Workspaces;

    public static IReadOnlyList<WorkspaceInfo> All() =>
        !Directory.Exists(Root) ? []
            : [.. Directory.EnumerateDirectories(Root).Where(d => !Path.GetFileName(d).StartsWith('.')).Select(Read).OfType<WorkspaceInfo>().OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];

    private static string OrderFile => Path.Combine(Root, ".display-order");

    internal static IEnumerable<WorkspaceInfo> InDisplayOrder(IEnumerable<WorkspaceInfo> workspaces)
    {
        var ranks = Ranks(OrderFile);
        return workspaces.OrderBy(w => ranks.GetValueOrDefault(w.Id, int.MaxValue))
            .ThenBy(w => w.Name, StringComparer.OrdinalIgnoreCase).ThenBy(w => w.Id, StringComparer.Ordinal);
    }

    internal static bool Move(string workspace, string target, bool after)
    {
        using var hold = Exclusive();
        var ids = InDisplayOrder(All()).Select(w => w.Id).ToList();
        return MoveEntry(OrderFile, ids, workspace, target, after);
    }

    private static Dictionary<string, int> Ranks(string file) =>
        (File.Exists(file) ? File.ReadAllLines(file) : []).Distinct().Index().ToDictionary(item => item.Item, item => item.Index);

    internal static bool MoveBoard(WorkspaceInfo workspace, string board, string target, bool after)
    {
        using var hold = Exclusive();
        RepositoryWorkspace.ValidateFiles(workspace);
        return MoveEntry(Path.Combine(workspace.Folder, ".display-order"), Boards(workspace).ToList(), board, target, after);
    }

    private static bool MoveEntry(string file, List<string> ids, string item, string target, bool after)
    {
        if (item == target || !ids.Contains(target) || !ids.Remove(item)) return false;
        ids.Insert(ids.IndexOf(target) + (after ? 1 : 0), item);
        AtomicFile.Write(file, string.Join(Environment.NewLine, ids));
        return true;
    }

    internal static bool WasDeleted(string id) => Directory.Exists(Path.Combine(Root, ".deleted-" + id));

    internal static void Delete(WorkspaceInfo workspace)
    {
        using var hold = Exclusive();
        var current = Find(workspace.Id) ?? throw new InvalidOperationException("Workspace no longer exists.");
        if (current.RepositoryRoot != null)
        {
            // Detach only the local registration. Files in Git are owned by the checkout.
            var registration = Path.Combine(Root, current.Id);
            BoardFolders.CheckTarget(Root, registration);
            BoardFolders.MoveDirectory(registration, Path.Combine(Root, ".detached-" + Guid.NewGuid().ToString("N")));
            return;
        }
        BoardFolders.CheckTarget(Root, current.Folder);
        foreach (var repo in All().SelectMany(WorkspaceRepos.Of))
        {
            if (repo.RunnerOnly) continue;
            var relative = Path.GetRelativePath(current.Folder, repo.Path);
            if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidOperationException("Move the Git checkout outside the workspace folder before deleting this workspace.");
        }
        // One rename withdraws the whole workspace. Reserve its ID because card stores use it.
        BoardFolders.MoveDirectory(current.Folder, Path.Combine(Root, ".deleted-" + current.Id));
    }

    public static WorkspaceInfo? Find(string id) =>
        BoardDefinition.IsId(id) ? Read(Path.Combine(Root, id)) : null;

    /// <summary>Make a workspace. Its ID comes from its name, made unique.</summary>
    public static WorkspaceInfo Create(string name)
    {
        var slug = Slug(name, "workspace");
        using (Exclusive())
        {
            var id = slug;
            for (var n = 2; Directory.Exists(Path.Combine(Root, id)) || WasDeleted(id); n++) id = $"{slug}-{n}";
            var folder = Path.Combine(Root, id);
            Directory.CreateDirectory(Path.Combine(folder, BoardsFolderName));
            Save(folder, new WorkspaceYaml { Name = name.Trim() });
            return new(id, name.Trim(), folder);
        }
    }

    /// <summary>The workspace with this ID, made when this machine does not have it: a runner works
    /// on cards of a workspace that was made on the server.</summary>
    public static WorkspaceInfo Ensure(string id, string name)
    {
        if (!BoardDefinition.IsId(id)) throw new InvalidDataException($"Invalid workspace '{id}'.");
        using (Exclusive())
        {
            if (Find(id) is { } known) return known;
            if (File.Exists(Path.Combine(Root, id, RepositoryWorkspace.Link)))
                throw new InvalidOperationException("The registered workspace is unavailable. Check its repository folder.");
            if (WasDeleted(id)) throw new InvalidOperationException("This workspace was deleted.");
            var folder = Path.Combine(Root, id);
            Directory.CreateDirectory(Path.Combine(folder, BoardsFolderName));
            Save(folder, new WorkspaceYaml { Name = name.Trim() });
            return new(id, name.Trim(), folder);
        }
    }

    /// <summary>Give the workspace another name. Its ID and folder stay: boards and cards are found by them.</summary>
    public static WorkspaceInfo Rename(WorkspaceInfo workspace, string name)
    {
        using (Exclusive())
        {
            var model = ReadFile(workspace.Folder);
            model.Name = name.Trim();
            Save(workspace.Folder, model);
            return workspace with { Name = model.Name };
        }
    }

    /// <summary>The workspace a new repository joins. A new installation defaults to Demo Workspace.</summary>
    public static WorkspaceInfo Default(string? repoRoot)
    {
        using (Exclusive())
        {
            if (DefaultWorkspace() is { } known) return known;
            var workspace = WasDeleted(DemoId) ? InDisplayOrder(All()).FirstOrDefault(w => w.RepositoryRoot == null) ?? throw new InvalidOperationException("Create a workspace first.") : Demo();
            File.WriteAllText(Path.Combine(Root, DefaultFileName), workspace.Id);
            return workspace;
        }
    }

    internal static WorkspaceInfo Demo()
    {
        using (Exclusive())
        {
            if (Find(DemoId) is { } existing) return existing;
            var demo = Ensure(DemoId, "Demo Workspace");
            SetMode(demo, FollowTemplateMode, [BoardTemplate.Enterprise]);
            return demo;
        }
    }

    internal static (string Mode, List<string> Templates) Settings(WorkspaceInfo ws)
    {
        RepositoryWorkspace.ValidateFiles(ws);
        var model = ReadFile(ws.Folder);
        if (ws.RepositoryRoot != null && model.Mode != LocalMode && model.InheritedBoards == null)
            throw new InvalidDataException("Choose the boards that may receive template updates in this repository.");
        return (model.Mode, model.Templates);
    }

    internal static Dictionary<string, string> Inheritance(WorkspaceInfo ws)
    {
        var model = ReadFile(ws.Folder);
        if (model.Mode != FollowTemplateMode) return [];
        ValidateMode(model.Mode, model.Templates);
        var keys = model.Templates.Distinct().SelectMany(BoardTemplate.BoardsOf).ToHashSet();
        if (model.InheritedBoards == null) return keys.ToDictionary(key => key, _ => "");
        if (model.InheritedBoards.Count == 0 || !keys.IsSupersetOf(model.InheritedBoards.Keys))
            throw new InvalidDataException("Select boards that belong to the chosen template.");
        return model.InheritedBoards;
    }

    internal static bool IsOriginalDemo(WorkspaceInfo ws)
    {
        if (ws.Id != DemoId || ws.RepositoryRoot != null) return false;
        var model = ReadFile(ws.Folder);
        return !model.TemplateSelected && model.Name == "Demo Workspace" &&
            model.Mode == FollowTemplateMode && model.Templates is ["dark-factory"] && model.Boards is ["dark-factory"];
    }

    internal static void RecordRevisions(WorkspaceInfo workspace, Dictionary<string, string> revisions)
    {
        var model = ReadFile(workspace.Folder);
        model.InheritedBoards = revisions;
        Save(workspace.Folder, model);
    }

    // Insert missing boards in the template's order, preserving existing boards and any explicit display order.
    internal static void IncludeTemplateBoards(WorkspaceInfo workspace, List<string> order, IEnumerable<string> installing)
    {
        var model = ReadFile(workspace.Folder);
        var changed = false;
        foreach (var key in installing)
        {
            if (model.Boards.Any(entry => Path.GetFileName(entry.TrimEnd('/')) == key)) continue;
            var index = model.Boards.FindIndex(entry => order.IndexOf(Path.GetFileName(entry.TrimEnd('/'))) > order.IndexOf(key));
            model.Boards.Insert(index < 0 ? model.Boards.Count : index, key);
            changed = true;
        }
        if (changed) Save(workspace.Folder, model);
    }

    internal static void ValidateMode(string mode, List<string> templates)
    {
        if (mode is not (LocalMode or FollowTemplateMode) ||
            mode == FollowTemplateMode && (templates.Count == 0 || templates.Any(id => string.IsNullOrEmpty(id) ||
                !BoardTemplate.Sets.ContainsKey(id) && !BoardTemplate.Ids.Contains(id))))
            throw new InvalidDataException("Choose local, or follow a known template.");
        if (mode == FollowTemplateMode && templates.Distinct().SelectMany(BoardTemplate.BoardsOf).GroupBy(id => id).Any(g => g.Count() > 1))
            throw new InvalidDataException("Choose templates that do not contain the same board.");
    }

    internal static void SetMode(WorkspaceInfo ws, string mode, List<string> templates, List<string>? inheritedBoards = null)
    {
        ValidateMode(mode, templates);
        using (Exclusive())
        {
            var model = ReadFile(ws.Folder);
            if (mode == FollowTemplateMode)
            {
                var available = templates.Distinct().SelectMany(BoardTemplate.BoardsOf).ToList();
                var previous = model.Mode == mode && templates.SequenceEqual(model.Templates) ? model.InheritedBoards : null;
                var selected = inheritedBoards ?? previous?.Keys.ToList() ?? available;
                if (selected.Count == 0 || selected.Any(key => !available.Contains(key)))
                    throw new InvalidDataException("Select at least one board from the template.");
                model.InheritedBoards = selected.Distinct().ToDictionary(key => key, key => previous?.GetValueOrDefault(key) ?? "");
            }
            else model.InheritedBoards = null;
            model.Mode = mode;
            model.TemplateSelected = ws.Id == DemoId && mode == FollowTemplateMode;
            model.Templates = mode == LocalMode ? [] : templates.Distinct().ToList();
            Save(ws.Folder, model);
        }
    }

    internal static string ManifestWithoutBoard(WorkspaceInfo workspace, string key)
    {
        var model = ReadFile(workspace.Folder);
        if (model.Boards.RemoveAll(entry => Path.GetFileName(entry.TrimEnd('/')) == key) == 0)
            throw new InvalidOperationException("The board is no longer listed in this workspace.");
        if (model.Mode == FollowTemplateMode)
        {
            var inherited = Inheritance(workspace);
            inherited.Remove(key);
            model.InheritedBoards = inherited.Count == 0 ? null : inherited;
            if (inherited.Count == 0)
            {
                model.Mode = LocalMode;
                model.Templates.Clear();
            }
        }
        return Writer.Serialize(model).ReplaceLineEndings("\n");
    }

    public static WorkspaceInfo? DefaultWorkspace()
    {
        var file = Path.Combine(Root, DefaultFileName);
        return File.Exists(file) && Find(File.ReadAllText(file).Trim()) is { RepositoryRoot: null } workspace ? workspace : null;
    }

    /// <summary>The workspace's boards that exist, in display order, defaulting to the manifest order.</summary>
    public static IReadOnlyList<string> Boards(WorkspaceInfo workspace)
    {
        if (workspace.RepositoryError != null) return [];
        if (workspace.RepositoryRoot != null)
        {
            try { if (!File.Exists(ManifestPath(workspace.Folder))) return []; }
            catch (YamlDotNet.Core.YamlException) { return []; }
        }
        var ranks = Ranks(Path.Combine(workspace.Folder, ".display-order"));
        return [.. ListedBoards(workspace.Folder)
            .Where(key => File.Exists(Path.Combine(BoardFolder(workspace, key), "board.yaml"))).Distinct().OrderBy(key => ranks.GetValueOrDefault(key, int.MaxValue))];
    }

    public static string BoardFolder(WorkspaceInfo workspace, string key) => Path.Combine(BoardsRoot(workspace), key);

    internal static string BoardsRoot(WorkspaceInfo workspace)
    {
        var legacy = Path.Combine(workspace.Folder, "boards");
        var generated = Path.Combine(workspace.Folder, BoardsFolderName);
        return Directory.Exists(legacy) && !Directory.Exists(generated) ? legacy : generated;
    }

    public static string SkillsFolder(WorkspaceInfo workspace) => Path.Combine(workspace.Folder, "skills");

    /// <summary>List a board in <c>workspace.yaml</c>, after the others.</summary>
    public static void AddBoard(WorkspaceInfo workspace, string key)
    {
        using (Exclusive())
        {
            var model = ReadFile(workspace.Folder);
            var entry = key;
            if (model.Boards.Any(b => Path.GetFileName(b) == key)) return;
            model.Boards.Add(entry);
            Save(workspace.Folder, model);
        }
    }

    /// <summary>Where the cards of the board in <paramref name="boardFolder"/> are kept.</summary>
    public static string StateFolderOf(string boardFolder)
    {
        var full = Path.GetFullPath(boardFolder);
        var parent = Path.GetDirectoryName(full)!;
        if (Path.GetFileName(parent) == BoardsFolderName)
            full = Path.Combine(Path.GetDirectoryName(parent)!, "boards", Path.GetFileName(full));
        return Path.Combine(HomeLayout.Cards, KuggHome.ShortHash(full));
    }

    /// <summary>An ID from a name: lower-case letters and digits, the rest as '-', starting with a letter.</summary>
    internal static string Slug(string name, string fallback)
    {
        var slug = new string([.. name.Trim().ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]).Trim('-');
        return slug.Length == 0 ? fallback : char.IsAsciiLetter(slug[0]) ? slug : $"{fallback}-{slug}";
    }

    internal static string ManifestPath(string folder)
    {
        var standard = Path.Combine(folder, WorkspaceFileName);
        if (!Directory.Exists(folder)) return standard;
        static bool ContainsManifest(string path) => WorkspaceResources.Sources(path).Any(d => d.Read(WorkspaceResources.IsWorkspace));
        if (File.Exists(standard) && ContainsManifest(standard)) return standard;
        return WorkspaceResources.YamlFiles(folder).FirstOrDefault(p => p != standard && ContainsManifest(p)) ?? standard;
    }

    private static WorkspaceInfo? Read(string folder)
    {
        var id = Path.GetFileName(folder);
        string? repository = null;
        // A workspace removed while it is read is not there.
        try
        {
            var link = Path.Combine(folder, RepositoryWorkspace.Link);
            if (File.Exists(link))
            {
                try
                {
                    BoardFolders.CheckTarget(Root, link);
                    repository = BoardDefinition.ReadText(link);
                    _ = Path.GetFullPath(repository);
                    folder = RepositoryWorkspace.Folder(repository, id);
                }
                catch (Exception e) when (e is InvalidDataException or ArgumentException or NotSupportedException)
                {
                    // The registration still reserves its ID. Never open it as a local workspace.
                    return null;
                }
                var registered = new WorkspaceInfo(id, id, folder) { RepositoryRoot = repository };
                // Keep the checkout reserved and allow Disconnect even if a branch
                // removed the workspace or replaced it with a symbolic link.
                try { RepositoryWorkspace.ValidateFiles(registered); }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    return registered with { RepositoryError = e.Message };
                }
            }
            if (!File.Exists(ManifestPath(folder))) return repository == null ? null : new(id, id, folder) { RepositoryRoot = repository };
            var name = ReadFile(folder).Name;
            return new(id, string.IsNullOrWhiteSpace(name) ? id : name, folder) { RepositoryRoot = repository };
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) when (!File.Exists(Path.Combine(folder, WorkspaceFileName))) { return null; }
        // One workspace's broken file must not hide the others: it is listed, and says what is wrong.
        catch (YamlDotNet.Core.YamlException) { return new(id, $"{id} (workspace does not load)", folder) { RepositoryRoot = repository }; }
    }

    internal static List<string> ListedBoards(string folder)
    {
        try { return [.. ReadFile(folder).Boards.Select(entry => Path.GetFileName(entry.TrimEnd('/'))).Where(BoardDefinition.IsId)]; }
        catch (YamlDotNet.Core.YamlException) { return []; }
    }

    private static WorkspaceYaml ReadFile(string folder)
    {
        var path = ManifestPath(folder);
        var matches = WorkspaceResources.Sources(path).Where(d => d.Read(WorkspaceResources.IsWorkspace)).ToArray();
        if (matches.Length != 1) throw new YamlDotNet.Core.YamlException($"{Path.GetFileName(path)}: Expected one Workspace document. Check kind: Workspace.");
        var workspace = matches[0].Read(text => Reader.Deserialize<WorkspaceYaml>(text)) ?? throw new YamlDotNet.Core.YamlException("Missing Workspace.");
        if (workspace.Boards.Any(string.IsNullOrWhiteSpace))
            throw new YamlDotNet.Core.YamlException($"{matches[0].File}: Use a board ID for each item in boards.");
        if (workspace.Kind != "Workspace") throw new YamlDotNet.Core.YamlException("Expected kind: Workspace.");
        return workspace;
    }

    private static void Save(string folder, WorkspaceYaml model)
    {
        var path = ManifestPath(folder);
        var metadata = Writer.Serialize(model).ReplaceLineEndings("\n");
        var documents = File.Exists(path) ? WorkspaceResources.Split(BoardDefinition.ReadText(path)) : [];
        AtomicFile.Write(path, documents.Length == 0 ? metadata :
            WorkspaceResources.Join(documents.Select(document => WorkspaceResources.IsWorkspace(document) ? metadata : document)));
    }
}
