using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.Actions;
using Kugg.Features.Connections;
using Kugg.Features.Repositories;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.Boards.Drafts;

/// <summary>A board as the editor shows it: its settings, its columns with the IDs of their steps, each
/// step with the file it lives in, and the text of the task files its members use.
/// <see cref="Instructions"/> names the file with what the board is for; its text is in <see cref="Texts"/>.</summary>
internal sealed record BoardModel(string Id, string Name, string Start, int MaxVisits, decimal? MaxCostUsd,
    List<BoardColumn> Columns, List<BoardStep> Steps, Dictionary<string, string> Texts, string? Instructions = null,
    Dictionary<string, CardTypeDefinition>? CardTypes = null, string? ResumeAfterQuestion = null, string? QuestionColumn = null, string? Color = null,
    List<string>? RemovedInstructions = null);

/// <summary>A step and the board-relative file it lives in. A new step has no file yet.</summary>
internal sealed record BoardStep(string? File, StepDefinition Step);

/// <summary>A file publishing would add, change or remove.</summary>
internal sealed record BoardChange(string Path, string Kind);

/// <summary>A file of the board as publishing would leave it: its text, and whether it is added,
/// changed, removed or unchanged.</summary>
internal sealed record BoardFile(string Path, string Text, string Kind);

/// <summary>What the editor opens: the draft if there is one, otherwise the board as it is.
/// <see cref="Base"/> identifies this exact draft, or the live files before the first save.
/// <see cref="Problem"/> is the first rule the board breaks. <see cref="Stale"/> says the board's files
/// changed after the draft was started, so the draft cannot be published over them.</summary>
internal sealed record BoardEditorState(string Base, bool Drafted, bool Stale, DateTimeOffset? SavedAt, BoardModel Model,
    string? Problem, IReadOnlyList<BoardChange> Changes, IReadOnlyList<BoardFile> Files,
    IReadOnlyDictionary<string, string> StepFiles, IReadOnlyList<long> ColumnLines);

/// <summary>
/// The board editor's side of a workspace folder. It reads the YAML the engine reads, keeps changes as a
/// draft outside the checkout, and writes them into the folder only when the whole board loads, so a
/// half-done board never reaches a new card. A card that runs keeps its own snapshot either way.
/// </summary>
internal sealed class BoardDraft(string repo, string key)
{
    /// <summary>The editor's JSON both ways: every field is written, nulls included, and a request that
    /// leaves out a field or sends null where none is allowed is refused.</summary>
    public static readonly JsonSerializerOptions Json = new(BoardJson.Options)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
    };
    private static readonly Regex TaskFile = new(@"\A\./(?:agents|instructions)/[A-Za-z][A-Za-z0-9_-]*\.md\z");
    private static readonly Regex BoardTextFile = new(@"\A\./[A-Za-z][A-Za-z0-9_-]*\.md\z");
    private static readonly HashSet<string> OwnedFiles = new(["./config.md", "./README.md", "./presentation.md"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Where a new board, or one that gets its first instructions in the editor, keeps what it is for.</summary>
    public const string InstructionsFile = "./instructions.md";
    private const int MaxTaskText = 200_000;
    // Keep the live fingerprint across saves. Hash the actual draft text so existing drafts
    // also have a stable revision after a restart, independent of timestamp resolution.
    private sealed record Stored(string Base, DateTimeOffset SavedAt, BoardModel Model)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public string Revision { get; init; } = "";

        public Stored WithRevision(string text) => this with
        {
            Revision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))
        };
    }

    /// <summary>The board as it is in the folder. Each file is also rendered the way the editor would
    /// write it, so a file the draft leaves as it was is recognised and keeps its own text.</summary>
    private sealed record Live(BoardModel Model, string Board, Dictionary<string, string> Columns, Dictionary<string, string> Steps, Dictionary<string, string> Originals, List<string> LegacyEndings);

    private string Folder => BoardFolders.DirectoryFor(repo, key);
    private string DraftPath => Path.Combine(BoardFolders.StateFolder(repo, key), "board-draft.json");

    public BoardEditorState Open()
    {
        using var hold = Workspaces.Exclusive();
        var live = ReadLive();
        var stored = ReadDraft();
        var fingerprint = Fingerprint(live);
        var model = stored?.Model ?? live.Model;
        return State(stored, fingerprint,
            model with { CardTypes = model.CardTypes ?? live.Model.CardTypes }, live);
    }

    /// <summary>Keep <paramref name="model"/> as the draft, whatever rules it breaks.</summary>
    public BoardEditorState Save(string @base, BoardModel model) => SaveEdit(@base, model, null);

    /// <summary>Take the text of one of the board's YAML files, as the code view edits it, into
    /// <paramref name="model"/> and keep the result as the draft. Text the engine's parser cannot read
    /// changes nothing: the answer names the file and the line, and the draft stays as it was.</summary>
    public BoardEditorState SaveText(string @base, BoardModel model, string path, string text) =>
        SaveEdit(@base, model, (path, text));

    private BoardEditorState SaveEdit(string revision, BoardModel model, (string Path, string Text)? edit)
    {
        using var hold = Workspaces.Exclusive();
        var previous = ReadDraft();
        var (live, fingerprint) = ReadForEdit();
        RequireRevision(revision, previous?.Revision ?? fingerprint);
        if (edit is { } file)
        {
            try { model = WithText(model, file.Path, file.Text, live); }
            catch (InvalidDataException e) { return State(previous, fingerprint, model, live) with { Problem = Plain(e) }; }
        }
        var stored = new Stored(previous?.Base ?? fingerprint, DateTimeOffset.Now, model);
        var text = JsonSerializer.Serialize(stored, Json);
        WriteAtomically(DraftPath, text);
        return State(stored.WithRevision(text), fingerprint, model, live);
    }

    private static void RequireRevision(string expected, string? current)
    {
        if (current == null || current != expected)
            throw new InvalidOperationException("The board or draft changed in another editor. Copy your changes before reloading.");
    }

    private Stored ReviewedDraft(string revision)
    {
        var stored = ReadDraft();
        RequireRevision(revision, stored?.Revision);
        return stored!;
    }

    /// <summary>The model with one file's text in place of what it says now: <c>board.yaml</c>, a column,
    /// card type or step file. A step whose ID changes takes its references along.</summary>
    private BoardModel WithText(BoardModel model, string path, string text, Live live)
    {
        var files = StepFiles(model, live);
        if (path == "./board.yaml")
        {
            var manifest = BoardDefinition.Parse<BoardDefinition.Manifest>(Folder, path, text);
            if (manifest.LegacyEndings.Except(live.LegacyEndings).Any())
                throw new InvalidDataException("Use done or merged as the destination of a successful route.");
            return WithBoard(model, manifest, files);
        }
        if (model.Columns.FindIndex(c => c.File == path) is var index and >= 0) return WithColumnText(model, index, path, text, files);
        var types = model.CardTypes ?? live.Model.CardTypes!;
        var typeId = Path.GetFileNameWithoutExtension(path);
        if (types.ContainsKey(typeId) && path == $"./card-types/{typeId}.yaml") return WithCardTypeText(model, types, typeId, path, text);
        if (files.FirstOrDefault(f => f.Value == path).Key is { } id) return WithStep(model, id, BoardDefinition.Parse<StepDefinition>(Folder, path, text));
        throw new InvalidDataException($"{path} is not one of this board's YAML files.");
    }

    /// <summary>A column file edited as text. A renamed column takes its questions with it.</summary>
    private BoardModel WithColumnText(BoardModel model, int index, string path, string text, Dictionary<string, string> files)
    {
        var column = BoardDefinition.ColumnDefinition(Folder, path, text);
        ColumnStepIds(column, files);
        var columns = model.Columns.ToList();
        var oldName = columns[index].Name;
        if (column.Name != oldName)
        {
            if (model.QuestionColumn == oldName) model = model with { QuestionColumn = column.Name };
            foreach (var entry in model.Steps.Where(s => s.Step.QuestionColumn == oldName))
                entry.Step.QuestionColumn = column.Name;
        }
        columns[index] = column;
        return model with { Columns = columns };
    }

    /// <summary>A card type edited as text; its ID is its file name and stays.</summary>
    private BoardModel WithCardTypeText(BoardModel model, Dictionary<string, CardTypeDefinition> types, string typeId, string path, string text)
    {
        var type = BoardDefinition.Parse<CardTypeDefinition>(Folder, path, text);
        if (type.Id != typeId) throw new InvalidDataException($"Keep the type ID '{typeId}' in {path}.");
        return model with { CardTypes = new(types) { [typeId] = type } };
    }

    private static BoardModel WithBoard(BoardModel model, BoardDefinition.Manifest manifest, Dictionary<string, string> files)
    {
        var columns = BoardDefinition.ReadColumns(manifest, path => model.Columns.FirstOrDefault(c => c.File == path)
            ?? throw new InvalidDataException($"Unknown column file '{path}'. Add the column in the Board view."));
        foreach (var column in columns.Where(c => c.File == null)) ColumnStepIds(column, files);
        return model with { Id = manifest.Id, Name = manifest.Name, Start = manifest.Start, MaxVisits = manifest.MaxVisits, MaxCostUsd = manifest.MaxCostUsd, Instructions = manifest.Instructions, ResumeAfterQuestion = manifest.ResumeAfterQuestion, QuestionColumn = manifest.QuestionColumn, Color = manifest.Color, Columns = columns };
    }

    private static void ColumnStepIds(BoardColumn column, Dictionary<string, string> files)
    {
        var ids = files.ToDictionary(f => f.Value, f => f.Key, StringComparer.Ordinal);
        column.Steps = [.. column.Steps.Select(file => ids.TryGetValue(file ?? "", out var id) ? id
            : throw new InvalidDataException($"{column.File ?? "./board.yaml"}: {file} is not a step of this board. Add a step in the Board view."))];
    }

    private static BoardModel WithStep(BoardModel model, string id, StepDefinition step)
    {
        var steps = model.Steps.Select(entry => entry.Step.Id == id ? entry with { Step = step } : entry).ToList();
        var previous = model.Steps.Single(entry => entry.Step.Id == id).Step;
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var member in step.Agents.Where(m => m?.Output != null))
        {
            var old = previous.Agents.Find(m => m.Id == member.Id && (m.Id != "" || m.Skill == member.Skill));
            if (old?.Output is { } name && name != member.Output) renamed["result:" + name] = "result:" + member.Output;
        }
        if (renamed.Count > 0)
            foreach (var entry in steps.Where(e => e.Step != step))
                entry.Step.Inputs = [.. entry.Step.Inputs.Select(key => renamed.GetValueOrDefault(key, key))];
        if (step.Id == id) return model with { Steps = steps };
        RenameStep(model, steps, id, step.Id);
        if (model.ResumeAfterQuestion == id) model = model with { ResumeAfterQuestion = step.Id };
        return model with { Steps = steps, Start = model.Start == id ? step.Id : model.Start };
    }

    /// <summary>Point everything that names step <paramref name="from"/> at <paramref name="to"/>:
    /// columns, routes, rework destinations, card fields and the steps a question resumes.</summary>
    private static void RenameStep(BoardModel model, List<BoardStep> steps, string from, string to)
    {
        foreach (var column in model.Columns) column.Steps = [.. column.Steps.Select(s => s == from ? to : s)];
        foreach (var route in steps.SelectMany(entry => entry.Step.Routes).Where(route => route is not null))
        {
            if (route.To == from) route.To = to;
            if (route.Approval?.OnRework == from) route.Approval.OnRework = to;
        }
        foreach (var type in model.CardTypes?.Values.AsEnumerable() ?? [])
            foreach (var field in type.Fields.Where(f => f.FillAt == from)) field.FillAt = to;
        foreach (var entry in steps) entry.Step.Inputs = [.. entry.Step.Inputs.Select(id => id == from ? to : id)];
        foreach (var entry in steps.Where(e => e.Step.ResumeAfterQuestion == from)) entry.Step.ResumeAfterQuestion = to;
    }

    /// <summary>Write the draft into the board's folder and drop it. Refused while the draft breaks a
    /// rule, and when the board's files changed after the draft was started.</summary>
    public IReadOnlyList<BoardChange> Publish(string revision)
    {
        using var hold = Workspaces.Exclusive();
        var (changes, _) = Reviewed(revision);
        var published = Describe(changes);
        WorkspaceDocuments.Export(WorkspaceRepos.Join(repo), key, changes);
        File.Delete(DraftPath);
        return published;
    }

    /// <summary>The board as <see cref="Publish"/> would leave it, once the draft passes every check.</summary>
    public BoardDefinition Review(string revision)
    {
        using var hold = Workspaces.Exclusive();
        return Reviewed(revision).Board;
    }

    private (Dictionary<string, string?> Changes, BoardDefinition Board) Reviewed(string revision)
    {
        var stored = ReviewedDraft(revision);
        var (live, fingerprint) = ReadForEdit();
        if (stored.Base != fingerprint)
            throw new InvalidOperationException("The board's files changed after this draft was started. Discard the draft to edit the board as it is now.");
        var changes = Render(stored.Model, live);
        return (changes, Validate(changes, live.Model));
    }

    public void Discard(string revision)
    {
        using var hold = Workspaces.Exclusive();
        ReviewedDraft(revision);
        File.Delete(DraftPath);
    }

    /// <summary>Create workspace <paramref name="key"/> with one step and its end states: the smallest board that loads.
    /// <paramref name="instructions"/>, when given, is what the board is for, kept in <see cref="InstructionsFile"/>.</summary>
    public static void CreateEmpty(string repo, string key, string name, string? instructions = null)
    {
        SkillCatalog.EnsureGlobalSkills();
        var folder = NewFolder(repo, key);
        var staging = Path.Combine(Path.GetDirectoryName(folder) ?? repo, $".creating-{Guid.NewGuid():N}");
        try
        {
            var work = new StepDefinition
            {
                Id = "work", Name = "Work", Repository = StepDefinition.RepositoryNone, Agents = [new StepMember { Id = "worker", Instructions = "./instructions/work-task.md" }],
                Routes = [new RouteDefinition { Outcome = BoardDefinition.Completed, To = RouteDefinition.NextStep }],
            };
            List<BoardColumn> columns =
            [
                new() { File = "./columns/needs-you.yaml", Name = "Needs you", Icon = "human", Color = "var(--attn)", Highlight = true, States = ["needs-human", "failed", "stopped"] },
                new() { File = "./columns/work.yaml", Instructions = "./instructions/work.md", Name = "Work", Icon = "build", Color = "var(--accent)", Steps = ["work"] },
                new() { File = "./columns/done.yaml", Name = "Done", Icon = "done", Color = "var(--done)", States = ["done", "rejected"] },
            ];
            var intent = BoardText(instructions) ?? BoardTemplate.Files().Single(f => f.Path == "instructions.md").Text;
            var board = new BoardModel(key, name, work.Id, BoardDefinition.DefaultMaxVisits, null, columns, [], [], InstructionsFile);
            WriteAtomically(Path.Combine(staging, "board.yaml"), BoardYamlWriter.Board(board, column => column.Steps.Select(id => $"./steps/{id}.yaml")));
            foreach (var column in columns)
                WriteAtomically(Path.Combine(staging, column.File![2..]), BoardYamlWriter.Column(column, column.Steps.Select(id => $"./steps/{id}.yaml")));
            WriteAtomically(Path.Combine(staging, "instructions", "work.md"), "Use the card’s request and the owner’s answers as the scope of the work.\n");
            WriteAtomically(Path.Combine(staging, InstructionsFile[2..]), intent);
            WriteAtomically(Path.Combine(staging, "steps", "work.yaml"), BoardYamlWriter.Step(work));
            WriteAtomically(Path.Combine(staging, "instructions", "work-task.md"), "Say what this step does, what to read first and what to deliver.\n");
            WriteAtomically(Path.Combine(staging, "config.md"), RepoConfig.BoardDefaults);
            BoardDefinition.Load(staging);
            BoardFolders.MoveDirectory(staging, folder);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }

    /// <summary>Create workspace <paramref name="key"/> from the Dark Factory template, named <paramref name="name"/>,
    /// with <paramref name="instructions"/> as what the board is for when given.</summary>
    public static bool CreateFromTemplate(string repo, string key, string name, string? instructions = null, string template = BoardTemplate.Default)
    {
        var intent = BoardText(instructions);
        NewFolder(repo, key);
        BoardInstaller.Create(repo, key, template);
        var draft = new BoardDraft(repo, key);
        var live = draft.ReadLive();
        if (live.Model.Name == name && intent == null) return false;
        var model = live.Model with { Name = name };
        if (intent != null)
        {
            var path = model.Instructions ?? InstructionsFile;
            model = model with { Instructions = path, Texts = new(model.Texts) { [path] = intent } };
        }
        var changes = draft.Render(model, live);
        draft.Validate(changes, live.Model);
        WorkspaceDocuments.Export(WorkspaceRepos.Join(repo), key, changes);
        return true;
    }

    /// <summary>The text of a board's instructions as it is written to its file, or null when there is none.</summary>
    private static string? BoardText(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null
        : text.Length > MaxTaskText ? throw new InvalidDataException("The board's instructions are too long.")
        : text.Trim().ReplaceLineEndings("\n") + "\n";

    private static string NewFolder(string repo, string key)
    {
        var folder = BoardFolders.DirectoryFor(repo, key);
        BoardFolders.CheckTarget(repo, folder);
        return Directory.Exists(folder) ? throw new InvalidOperationException($"There is already a board named {key}.") : folder;
    }

    private BoardEditorState State(Stored? stored, string fingerprint, BoardModel model, Live live)
    {
        string? problem = null;
        Dictionary<string, string?> rendered = [];
        Dictionary<string, string> stepFiles = [];
        try
        {
            stepFiles = StepFiles(model, live);
            rendered = Render(model, live, stepFiles);
            Validate(rendered, live.Model);
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            problem = Plain(e);
        }
        var files = Files(live, rendered);
        var lines = model.Columns.Any(c => c.File == null) ? ColumnLines(files.Single(f => f.Path == "./board.yaml").Text) : [];
        return new(stored?.Revision ?? fingerprint, stored != null, stored != null && stored.Base != fingerprint,
            stored?.SavedAt, model, problem, Describe(rendered), files, stepFiles, lines);
    }

    // Inline columns share board.yaml. Use the actual file shown, including any original comments.
    private static long[] ColumnLines(string text)
    {
        var yaml = new YamlStream();
        yaml.Load(new StringReader(text));
        return yaml.Documents[0].RootNode is YamlMappingNode root &&
            root.Children.TryGetValue("columns", out var node) && node is YamlSequenceNode columns
            ? [.. columns.Children.Select(column => column.Start.Line)] : [];
    }

    private string Plain(Exception e) => e.Message.Replace(Folder + ": ", "").Replace(Folder, ".");

    private BoardDefinition Validate(Dictionary<string, string?> changes, BoardModel published)
    {
        var board = BoardDefinition.LoadChanged(Folder, changes);
        if (board.Board.Id != key) throw new InvalidDataException($"Board ID must match '{key}'.");
        board.CheckPlaces();
        // Keep published board-only routes readable without offering that shorthand for new routes.
        foreach (var step in board.Steps.Values)
            foreach (var route in step.Routes)
                if (RouteDefinition.Handoff(route.To) is { Step: null } target &&
                    !published.Steps.Any(s => s.Step.Id == step.Id &&
                        s.Step.Routes.Any(r => r.Outcome == route.Outcome && r.To == route.To)))
                    throw new InvalidDataException($"Choose a board and step for '{step.Name}' → '{route.Outcome}'. Use workspace/{target.Board}/<step>.");
        foreach (var handoff in BoardHandoffs.Into(repo, key, published.Start))
            if (!board.Steps.ContainsKey(handoff.Target))
                throw new InvalidDataException($"The step '{handoff.StepName}' on the board {handoff.BoardName} sends jobs to '{handoff.Target}', which this board no longer has.");
        ConnectionStore? store = null;
        ConnectionStore Resources() => store ??= ConnectionStore.Read(WorkspaceRepos.WorkspaceOf(repo)
            ?? throw new InvalidDataException("A linked trigger needs a workspace."));
        ConnectionRule.ValidateReferences(board.Board.Columns, () => Resources().Items.Select(i => i.Definition));
        if (TriggerDefinition.References(board.Board.Columns).Any())
            Resources().ValidateBindings(key, board.Board.Columns);
        return board;
    }

    /// <summary>The board as the editor would write it, when the draft loads. Without a draft it is the board as it is.</summary>
    public BoardDefinition DraftDefinition()
    {
        var stored = ReadDraft();
        return stored == null ? BoardDefinition.Load(Folder) : BoardDefinition.LoadChanged(Folder, Render(stored.Model, ReadLive()));
    }

    private IReadOnlyList<BoardFile> Files(Live live, Dictionary<string, string?> changes) =>
        [.. live.Originals.Keys.Union(changes.Keys).Order(StringComparer.Ordinal).Select(path => !changes.TryGetValue(path, out var text)
            ? new BoardFile(path, live.Originals[path], "unchanged")
            : new BoardFile(path, text ?? "", text == null ? "removed" : File.Exists(Path.Combine(Folder, path[2..])) ? "changed" : "added"))];

    private IReadOnlyList<BoardChange> Describe(Dictionary<string, string?> changes) =>
        [.. changes.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => new BoardChange(c.Key,
            c.Value == null ? "removed" : File.Exists(Path.Combine(Folder, c.Key[2..])) ? "changed" : "added"))];

    /// <summary>The files the model changes: board-relative path and new text, or null for a file it removes.</summary>
    private Dictionary<string, string?> Render(BoardModel model, Live live, Dictionary<string, string>? files = null)
    {
        if (model.Steps.Any(s => s.Step.Agents.Any(a => a is null) || s.Step.Routes.Any(r => r is null)))
            throw new InvalidDataException("A step has an empty member or route.");
        var changes = new Dictionary<string, string?>(StringComparer.Ordinal);
        files ??= StepFiles(model, live);
        RenderSteps(model, live, files, changes);
        RenderColumns(model, live, files, changes);
        // Only carry forward names from the published board, never from an editor request.
        var retained = live.LegacyEndings.Intersect(model.Columns.SelectMany(column => column.States)).ToList();
        var board = BoardYamlWriter.Board(model, column => StepPaths(column, files), retained);
        if (board != live.Board) changes["./board.yaml"] = board;
        RenderCardTypes(model, live, changes);
        foreach (var path in model.RemovedInstructions ?? [])
        {
            if (string.IsNullOrEmpty(path) || model.Texts.ContainsKey(path) ||
                !(path.StartsWith("./instructions/", StringComparison.Ordinal) && TaskFile.IsMatch(path) ||
                  path == live.Model.Instructions && IsBoardTextFile(path)))
                throw new InvalidDataException("Only a board instruction file can be removed.");
            var file = BoardDefinition.Resolve(Folder, path);
            BoardFolders.CheckTarget(Folder, file);
            if (BoardDefinition.ReadText(file).StartsWith("---", StringComparison.Ordinal))
                throw new InvalidDataException("Remove skills in Settings.");
            changes[path] = null;
        }
        foreach (var (path, text) in model.Texts.Where(t => live.Model.Texts.GetValueOrDefault(t.Key) != t.Value))
        {
            CheckTaskText(path, text, model.Instructions);
            changes[path] = text;
        }
        return changes;
    }

    private static IEnumerable<string> StepPaths(BoardColumn column, Dictionary<string, string> files) =>
        column.Steps.Select(id => files.TryGetValue(id, out var path) ? path
            : throw new InvalidDataException($"Column '{column.Name}' lists a step '{id}' that does not exist."));

    /// <summary>Each step file that changed, and a removed step's file as null.</summary>
    private static void RenderSteps(BoardModel model, Live live, Dictionary<string, string> files, Dictionary<string, string?> changes)
    {
        foreach (var (id, path) in files)
        {
            var text = BoardYamlWriter.Step(model.Steps.First(s => s.Step.Id == id).Step);
            if (live.Steps.GetValueOrDefault(path) != text) changes[path] = text;
        }
        foreach (var path in live.Steps.Keys.Where(path => !files.ContainsValue(path))) changes[path] = null;
    }

    /// <summary>Each column file that changed, and a removed column's file as null. A new column may
    /// not take the name of a file that already exists.</summary>
    private void RenderColumns(BoardModel model, Live live, Dictionary<string, string> files, Dictionary<string, string?> changes)
    {
        var columnPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in model.Columns.Where(c => c.File != null))
        {
            var path = column.File!;
            BoardDefinition.CheckColumnFile(path);
            if (!columnPaths.Add(path)) throw new InvalidDataException($"Duplicate column file '{path}'.");
            if (!live.Columns.ContainsKey(path) && File.Exists(Path.Combine(Folder, path[2..])))
                throw new InvalidDataException($"Column file already exists: {path}.");
            var text = BoardYamlWriter.Column(column, StepPaths(column, files));
            if (live.Columns.GetValueOrDefault(path) != text) changes[path] = text;
        }
        foreach (var path in live.Columns.Keys.Where(path => !columnPaths.Contains(path))) changes[path] = null;
    }

    /// <summary>Each card type that changed; a card type the board does not have is refused.</summary>
    private static void RenderCardTypes(BoardModel model, Live live, Dictionary<string, string?> changes)
    {
        foreach (var (id, type) in model.CardTypes ?? [])
        {
            if (type == null || !live.Model.CardTypes!.TryGetValue(id, out var original))
                throw new InvalidDataException($"Unknown card type '{id}'.");
            if (JsonSerializer.Serialize(type, Json) != JsonSerializer.Serialize(original, Json))
                changes[$"./card-types/{id}.yaml"] = BoardYamlWriter.CardType(type);
        }
    }

    /// <summary>The file of each step a column lists. A step keeps the file it came from; a new step gets
    /// <c>./steps/&lt;id&gt;.yaml</c>, numbered when that name is taken.</summary>
    private Dictionary<string, string> StepFiles(BoardModel model, Live live)
    {
        var listed = model.Columns.SelectMany(c => c.Steps).ToHashSet(StringComparer.Ordinal);
        var steps = model.Steps.Where(s => listed.Contains(s.Step.Id)).ToList();
        if (steps.DistinctBy(s => s.Step.Id).Count() != steps.Count) throw new InvalidDataException("Two steps have the same ID.");
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var step in steps)
            if (step.File is { } file && live.Steps.ContainsKey(file) && !files.ContainsValue(file)) files[step.Step.Id] = file;
        foreach (var step in steps.Where(s => !files.ContainsKey(s.Step.Id)))
            files[step.Step.Id] = NewStepFile(step.Step.Id, files.Values, live);
        return files;
    }

    private string NewStepFile(string id, IEnumerable<string> taken, Live live)
    {
        var name = BoardDefinition.IsId(id) ? id : "step";
        for (var n = 1; ; n++)
        {
            var path = n == 1 ? $"./steps/{name}.yaml" : $"./steps/{name}-{n}.yaml";
            if (!taken.Contains(path) && (live.Steps.ContainsKey(path) || !File.Exists(Path.Combine(Folder, path[2..])))) return path;
        }
    }

    private void CheckTaskText(string path, string text, string? boardInstructions)
    {
        if (!TaskFile.IsMatch(path) && !(path == boardInstructions && IsBoardTextFile(path)))
            throw new InvalidDataException($"A task text is kept in ./instructions/<name>.md, and the board's instructions in ./<name>.md, not in {path}.");
        if (text.Length > MaxTaskText) throw new InvalidDataException($"{path} is too long.");
    }

    /// <summary>A Markdown file next to <c>board.yaml</c> that the editor may write as the board's instructions:
    /// not one the engine owns.</summary>
    private static bool IsBoardTextFile(string path) => BoardTextFile.IsMatch(path) && !OwnedFiles.Contains(path);

    private Live ReadLive()
    {
        var folder = Folder;
        var originals = new Dictionary<string, string>(StringComparer.Ordinal);
        string Text(string path) => originals[path] = File.ReadAllText(BoardDefinition.Resolve(folder, path));
        var manifest = BoardDefinition.Parse<BoardDefinition.Manifest>(folder, "./board.yaml", Text("./board.yaml"));
        var steps = new List<BoardStep>();
        var stepYaml = new Dictionary<string, string>(StringComparer.Ordinal);
        var columns = new List<BoardColumn>();
        var columnYaml = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var column in BoardDefinition.ReadColumns(manifest, file => BoardDefinition.ColumnDefinition(folder, file, Text(file))))
        {
            if (column.File is { } file) columnYaml.Add(file, BoardYamlWriter.Column(column, column.Steps));
            var ids = new List<string>();
            foreach (var path in column.Steps)
            {
                var step = BoardDefinition.Parse<StepDefinition>(folder, path, Text(path));
                steps.Add(new(path, step));
                stepYaml[path] = BoardYamlWriter.Step(step);
                ids.Add(step.Id);
            }
            columns.Add(new()
            {
                File = column.File, Name = column.Name, Description = column.Description, Icon = column.Icon, Color = column.Color, Background = column.Background, EmptyText = column.EmptyText,
                Instructions = column.Instructions, Highlight = column.Highlight, Compact = column.Compact, Steps = ids, States = column.States,
                Triggers = column.Triggers,
            });
        }
        var types = CardTypeDefinition.Files(folder).ToDictionary(path => Path.GetFileNameWithoutExtension(path),
            path => BoardDefinition.Parse<CardTypeDefinition>(folder, path, Text(path)), StringComparer.Ordinal);
        var model = new BoardModel(manifest.Id, manifest.Name, manifest.Start, manifest.MaxVisits, manifest.MaxCostUsd, columns, steps,
            TaskTexts(folder, steps, columns, manifest.Instructions), manifest.Instructions, types, manifest.ResumeAfterQuestion, manifest.QuestionColumn, manifest.Color);
        var paths = steps.DistinctBy(s => s.Step.Id).ToDictionary(s => s.Step.Id, s => s.File ?? "", StringComparer.Ordinal);
        return new(model, BoardYamlWriter.Board(model, column => column.Steps.Select(id => paths[id]), manifest.LegacyEndings), columnYaml, stepYaml, originals, manifest.LegacyEndings);
    }

    /// <summary>The task files the board's members point at that the editor may change: plain text in
    /// <c>instructions/</c> and the board's own instructions next to <c>board.yaml</c>.</summary>
    private static Dictionary<string, string> TaskTexts(string folder, IEnumerable<BoardStep> steps, IEnumerable<BoardColumn> columns, string? boardInstructions)
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var paths = steps.SelectMany(s => s.Step.Agents.Select(a => a?.Instructions).Append(s.Step.Instructions)).Concat(columns.Select(c => c.Instructions))
            .OfType<string>().Where(path => TaskFile.IsMatch(path));
        if (boardInstructions is { } board && (TaskFile.IsMatch(board) || IsBoardTextFile(board))) paths = paths.Prepend(board);
        foreach (var path in paths.Distinct(StringComparer.Ordinal))
        {
            try { texts[path] = File.ReadAllText(BoardDefinition.Resolve(folder, path)); }
            catch (FileNotFoundException) { }
        }
        return texts;
    }

    internal List<BoardColumn>? PendingColumns() => ReadDraft()?.Model.Columns;

    private Stored? ReadDraft()
    {
        if (!File.Exists(DraftPath)) return null;
        try
        {
            var text = File.ReadAllText(DraftPath);
            return (JsonSerializer.Deserialize<Stored>(text, Json) ?? throw new JsonException()).WithRevision(text);
        }
        catch (JsonException e) { throw new InvalidDataException("The draft of this board cannot be read. Discard it to start again.", e); }
    }

    // A previously opened board can become unreadable before we can even enumerate
    // its references. Treat a deleted or malformed source as a conflict too.
    private (Live Live, string Fingerprint) ReadForEdit()
    {
        try
        {
            var live = ReadLive();
            return (live, Fingerprint(live));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or InvalidDataException)
        {
            throw new InvalidOperationException("The board's files changed and can no longer be read. " + Plain(e), e);
        }
    }

    /// <summary>A hash of the files the editor writes, to tell whether they changed under a draft.</summary>
    private string Fingerprint(Live live)
    {
        var folder = Folder;
        IEnumerable<string> Yamls(string sub, SearchOption depth) =>
            Directory.Exists(Path.Combine(folder, sub)) ? Directory.EnumerateFiles(Path.Combine(folder, sub), "*.yaml", depth) : [];
        // Include exactly what the live board referenced, even a step outside steps/
        // or with another extension. Also guard the destinations of newly added files.
        var files = live.Originals.Keys.Select(path => BoardDefinition.Resolve(folder, path))
            .Concat(Yamls("columns", SearchOption.TopDirectoryOnly)).Concat(Yamls("steps", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(folder, "*.md").Where(path => IsBoardTextFile("./" + Path.GetFileName(path))))
            .Concat(new[] { "instructions", "agents" }.Select(sub => Path.Combine(folder, sub)).Where(Directory.Exists)
                .SelectMany(directory => Directory.EnumerateFiles(directory, "*.md")))
            .Where(File.Exists).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(folder, file) + "\n"));
            BoardFolders.CheckTarget(folder, file);
            hash.AppendData(File.ReadAllBytes(file));
        }
        var workspace = WorkspaceRepos.WorkspaceOf(repo) ?? throw new InvalidOperationException("The board has no workspace.");
        foreach (var (path, documents) in WorkspaceResources.Files(workspace.Folder).OrderBy(entry => entry.Key, StringComparer.Ordinal))
            foreach (var document in documents.Where(d => WorkspaceResources.BoardIdOf(d) == key))
                hash.AppendData(Encoding.UTF8.GetBytes($"{Path.GetFileName(path)}\n{document}\0"));
        return Convert.ToHexStringLower(hash.GetHashAndReset())[..16];
    }

    private static void WriteAtomically(string path, string text)
    {
        var directory = Path.GetDirectoryName(path) ?? ".";
        Directory.CreateDirectory(directory);
        AtomicFile.Write(path, text);
    }
}
