using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;
using Kugg.Features.Boards.Installation;
using Kugg.Features.Actions;
using Kugg.Features.Skills;

namespace Kugg.Features.Boards.Definitions;

/// <param name="Instructions">The board-relative Markdown file that says what the board is for, which every
/// agent on it reads before its own instructions. Null when the board has none.</param>
internal sealed record BoardLayout(string Id, string Name, string Start, IReadOnlyList<BoardColumn> Columns,
    int MaxVisits, decimal? MaxCostUsd, string? Instructions = null, string? ResumeAfterQuestion = null, string? QuestionColumn = null)
{
    /// <summary>The board's own colour: what its row is tinted with when several boards are shown together.</summary>
    public string? Color { get; init; }
}

public sealed class BoardColumn
{
    public string? File { get; set; }
    public string? Instructions { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? Icon { get; set; }
    public string? Color { get; set; }

    /// <summary>The colour the column's background is tinted with. Without one it takes the board's.</summary>
    public string? Background { get; set; }
    public string? EmptyText { get; set; }
    public bool Highlight { get; set; }
    public bool Compact { get; set; }
    public List<string> Steps { get; set; } = [];
    public List<string> States { get; set; } = [];

    /// <summary>Where this column receives new cards from. A column without any is an ordinary column:
    /// cards reach it only by a route.</summary>
    public List<ColumnTrigger> Triggers { get; set; } = [];
}

/// <summary>
/// A source of new cards from outside the board, on the column that receives them: <c>- mcp</c>, or a
/// source with its settings, <c>- jira: { project: UNI }</c>. A new card from a source enters the first
/// step of the column that lists it. Where a card goes after a step is the step's routes, never a trigger.
/// </summary>
public sealed class ColumnTrigger : IYamlConvertible
{
    /// <summary>A card started by <c>/factory</c> in an agent CLI, over MCP.</summary>
    public const string Mcp = "mcp";

    /// <summary>A card started on the dashboard: Start under Jobs, or New card on the board.</summary>
    public const string Dashboard = "dashboard";

    public const string Reference = "trigger";

    /// <summary>The sources that start cards today. They take no settings.</summary>
    public static readonly string[] Active = [Mcp, Dashboard];

    /// <summary>Sources a board may already name: they load and are kept, but start no cards yet.</summary>
    public static readonly string[] Reserved = ["jira", "azure-devops", "github", "webhook", "agent"];

    public string Source { get; set; } = "";

    /// <summary>The source's settings as YAML, or null for a source without any.</summary>
    public string? Settings { get; set; }

    private static readonly ISerializer SettingsYaml = new SerializerBuilder().Build();
    private static readonly IDeserializer SettingsReader = new DeserializerBuilder().Build();

    /// <summary>The trigger as the column's YAML writes it: the source, or the source with its settings.</summary>
    internal object ToYaml() => Settings == null ? Source
        : new Dictionary<string, object?> { [Source] = Source == Reference ? Settings : SettingsReader.Deserialize<object?>(Settings) };

    void IYamlConvertible.Read(IParser parser, Type expectedType, ObjectDeserializer nestedObjectDeserializer)
    {
        if (parser.TryConsume<Scalar>(out var scalar)) { Source = scalar.Value; return; }
        var start = parser.Consume<MappingStart>();
        Source = parser.Consume<Scalar>().Value;
        var settings = Source == Reference ? parser.Consume<Scalar>().Value : nestedObjectDeserializer(typeof(object));
        if (!parser.TryConsume<MappingEnd>(out _))
            throw new YamlException(start.Start, start.End,
                $"Trigger '{Source}' has more than one key. Write a source, or one source with its settings: '- {Source}: {{ key: value }}'.");
        Settings = Source == Reference ? (string?)settings : settings == null ? null : SettingsYaml.Serialize(settings).Trim();
    }

    void IYamlConvertible.Write(IEmitter emitter, ObjectSerializer nestedObjectSerializer) => nestedObjectSerializer(ToYaml());
}

public sealed class StepMarker
{
    public string Label { get; set; } = "";
    public string? Icon { get; set; }
}

public sealed class StepDefinition
{
    internal string? SourceFile { get; set; }
    // Retain legacy YAML when editing older definitions. New questions belong to their asking step.
    public string? QuestionColumn { get; set; }
    public string? ResumeAfterQuestion { get; set; }
    internal string? WaitingColumn(BoardLayout board) =>
        board.Columns.FirstOrDefault(c => c.States.Contains("needs-human"))?.Name
        ?? board.QuestionColumn
        ?? board.Columns.FirstOrDefault(c => c.Steps.Contains(Id))?.Name;
    // Older workflows used ASK as an ordinary outcome. @ cannot occur in a route ID.
    internal string QuestionOutcome => BoardDefinition.OwnerQuestion(Routes.Select(r => r.Outcome));
    public string? Instructions { get; set; }
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public StepMarker? Marker { get; set; }
    public string Execution { get; set; } = "parallel";

    public const string RepositoryRequired = "required";
    public const string RepositoryOptional = "optional";
    public const string RepositoryNone = "none";

    /// <summary>Only a required step waits for the owner when the card lacks a repository.</summary>
    public string Repository { get; set; } = RepositoryRequired;

    /// <summary>Optional requirement on how a Git step hands off commits. Null keeps the existing runner behaviour.</summary>
    public string? Publication { get; set; }

    internal bool UsesRepository(string? repository) =>
        Repository == RepositoryRequired || (Repository == RepositoryOptional && !string.IsNullOrEmpty(repository));

    /// <summary>True for a step that is switched off. It runs no members: a card that reaches it
    /// follows the route of <see cref="SkipOutcome"/> at once.</summary>
    public bool Disabled { get; set; }

    /// <summary>Only an explicit false marks this step's branch as disposable. Older boards may
    /// already have shared their branch before a report was saved.</summary>
    public bool RetainBranch { get; set; } = true;

    /// <summary>Share a single runner slot across opted-in steps for this repository and base branch.</summary>
    public bool ExclusiveTarget { get; set; }

    /// <summary>Ask the owner before routing here again after this many visits on this board.</summary>
    public int? AskAfterVisits { get; set; }

    /// <summary>How many marked returns to this step may proceed automatically on one card.</summary>
    public int? MaxReworkAttempts { get; set; }

    /// <summary>The outcome a card follows through this step while it is off. A step with a single
    /// route needs none.</summary>
    public string? WhenDisabled { get; set; }

    /// <summary>The outcome whose route a card follows instead of running this step while it is off.</summary>
    internal string SkipOutcome => WhenDisabled ?? Routes[0].Outcome;
    public List<string> Inputs { get; set; } = [];
    public List<string> Skills { get; set; } = [];
    public List<StepMember> Agents { get; set; } = [];

    /// <summary>The harness (agent CLI) the step's members run on. Null inherits the job's.</summary>
    public string? Harness { get; set; }
    public List<string> Models { get; set; } = [];
    public string? Effort { get; set; }
    public List<RouteDefinition> Routes { get; set; } = [];
}

/// <summary>One member of a step: a subagent driven by a skill and/or Markdown instructions.</summary>
public sealed class StepMember
{
    public string? Action { get; set; }
    public string? Output { get; set; }
    public string? Format { get; set; }
    public string Id { get; set; } = "";

    /// <summary>Primary skill or Markdown subagent ID (e.g. <c>workflow/build</c>, <c>review/security-review</c>).</summary>
    public string? Skill { get; set; }

    /// <summary>Optional extra instruction file. A step or column may also supply shared instructions.</summary>
    public string Instructions { get; set; } = "";
    public List<string> Skills { get; set; } = [];

    /// <summary>The harness this member runs on. Null inherits the step's, then the job's.</summary>
    public string? Harness { get; set; }
    public List<string> Models { get; set; } = [];
    public string? Effort { get; set; }
    public string? Icon { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Access { get; set; }

    [JsonIgnore, YamlIgnore] internal string? RevisionHeading { get; private set; }
    [JsonIgnore, YamlIgnore] internal string? ReportProcessor { get; private set; }
    [JsonIgnore, YamlIgnore] internal string? Observer { get; private set; }
    /// <summary>The card's branch must be on origin before this member starts: a skill or action it uses says so.</summary>
    [JsonIgnore, YamlIgnore] internal bool Pushes { get; set; }
    [JsonIgnore, YamlIgnore] internal string? PrimarySkillFile { get; private set; }
    [JsonIgnore, YamlIgnore] internal IReadOnlyList<string> AllowedTools { get; private set; } = [];
    [JsonIgnore, YamlIgnore] internal IReadOnlyList<string> SharedSkills { get; set; } = [];
    [JsonIgnore, YamlIgnore] internal string? StepInstructions { get; set; }
    internal string? ColumnInstructions { get; set; }

    /// <summary>Take defaults left unset on the step member from its primary skill's header.</summary>
    internal void Apply(SkillEntry entry)
    {
        var profile = entry.Profile;
        if (Access == null && profile.Access == null && profile.AllowedTools.Count > 0)
            throw new InvalidDataException($"Skill '{entry.Id}' on '{Id}' declares tools with unknown access. Set access: read-only or access: write on the skill or member.");
        PrimarySkillFile = entry.SkillFile;
        Observer = profile.Observer;
        ReportProcessor = profile.ReportProcessor;
        RevisionHeading = profile.RevisionHeading;
        Name ??= profile.Name;
        Description ??= profile.Description;
        Access ??= profile.Access;
        Effort ??= profile.Effort;
        Icon ??= profile.Icon;
        Skills = [.. profile.Skills.Concat(Skills).Distinct(StringComparer.Ordinal)];
        AllowedTools = profile.AllowedTools;
    }

    /// <summary>The skill whose <c>SKILL.md</c> the instructions point straight at, or null.</summary>
    internal string? InstructionsSkill() =>
        Instructions.Replace('\\', '/').Split('/') switch
        {
            [".", "skills", var name, "SKILL.md"] => name,
            [".", "skills", var folder, var name, "SKILL.md"] => $"{folder}/{name}",
            _ => null
        };

    internal IEnumerable<string> AssignedSkills()
    {
        var all = new List<string>();
        if (Skill is { Length: > 0 } primary) all.Add(primary);
        if (InstructionsSkill() is { } inline) all.Add(inline);
        all.AddRange(SharedSkills);
        all.AddRange(Skills);
        return all.Distinct(StringComparer.Ordinal);
    }

    /// <summary>Supporting skills to pass as references (excluding the primary skill whose body is already inlined).</summary>
    internal IEnumerable<string> SupportingSkills() =>
        SharedSkills.Concat(Skills).Where(s => s != Skill && s != InstructionsSkill()).Distinct(StringComparer.Ordinal);
}

public sealed class RouteDefinition
{
    internal const string NextStep = "@next";

    internal static (string Board, string? Step)? Handoff(string destination) => destination.Split('/') switch
    {
        ["workspace", var board] when BoardDefinition.IsId(board) => (board, null),
        ["workspace", var board, var step] when BoardDefinition.IsId(board) && BoardDefinition.IsId(step) => (board, step),
        _ => null
    };
    public string Outcome { get; set; } = "";
    public string? When { get; set; }
    public string To { get; set; } = "";
    public RouteApproval? Approval { get; set; }
    public int? DelaySeconds { get; set; }
    public RouteMeasurement? Measurement { get; set; }
}

/// <summary>Optional observations for analytics. Never used to select a route.</summary>
public sealed record RouteMeasurement
{
    public string? Result { get; set; }
    public bool Rework { get; set; }
    public string? Question { get; set; }
    public string? Delivery { get; set; }
}

public sealed class RouteApproval
{
    public string Mode { get; set; } = "";
    public string? Question { get; set; }
    public string? OnRework { get; set; }
}

public sealed class WorkflowProgress
{
    public string Workspace { get; set; } = "";
    public string? CurrentWorkspace { get; set; }

    /// <summary>The board the card is on: the one it started on until it moves to another.</summary>
    [JsonIgnore]
    public string Board => CurrentWorkspace ?? Workspace;
    /// <summary>Earliest start for the next visit, retained across navigator restarts.</summary>
    public DateTimeOffset? NotBefore { get; set; }
    public string? PendingWorkspace { get; set; }
    public string? PendingStep { get; set; }
    public string? StepName { get; set; }
    public string? StartingModel { get; set; }

    /// <summary>The model the card's owner named last. Runners from before <see cref="ChosenModels"/> read it.</summary>
    public string? ChosenModel { get; set; }

    /// <summary>By agent CLI: the model the card's owner named when it started on none of an agent's own.</summary>
    public Dictionary<string, string>? ChosenModels { get; set; }

    /// <summary>The owner's model for agents on <paramref name="cli"/> to fall back on. A card answered
    /// before the CLI was recorded has one model for all of them.</summary>
    internal string? ReserveModel(string cli) => ChosenModels == null ? ChosenModel : ChosenModels.GetValueOrDefault(cli);
    public int Visit { get; set; } = 1;
    public string? Destination { get; set; }
    public string? Rework { get; set; }
    public string? QuestionColumn { get; set; }
    public string? PausedAt { get; set; }

    /// <summary>The visit at which the card next stops for a human. Older cards inherit the board limit on entry.</summary>
    public int? VisitLimit { get; set; }

    /// <summary>Board/step to automatic returns used. Zero means the step has run once.</summary>
    public Dictionary<string, int>? ReworkAttempts { get; set; }

    /// <summary>The reported spend, in USD, at which the card next stops for a human.</summary>
    public decimal? CostLimit { get; set; }
    public int ApprovedUnknownCosts { get; set; }
    public int? PendingUnknownCosts { get; set; }
    public Dictionary<string, string> Activities { get; set; } = [];
    public Dictionary<string, string?> Icons { get; set; } = [];
}

/// <summary>
/// What a workspace folder says a card should go through: columns to draw, steps to run and where
/// each outcome leads. The runner follows it and knows nothing else about the work.
/// </summary>
internal sealed partial class BoardDefinition
{
    /// <summary><c>board.yaml</c> as it is written: its columns name the files of their steps.</summary>
    internal sealed class Manifest
    {
        // Old routes and cards refer to these names. Keep them only when reading a saved board.
        [YamlMember(Alias = "successfulStates")]
        public List<string> LegacyEndings { get; set; } = [];
        // Accept old board snapshots without exposing or persisting their retired setting.
        public string? SyncCheckoutOn { set { } }
        public string? QuestionColumn { get; set; }
        public string? ResumeAfterQuestion { get; set; }
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Start { get; set; } = "";
        public string? Color { get; set; }
        public int MaxVisits { get; set; } = DefaultMaxVisits;
        public decimal? MaxCostUsd { get; set; }

        /// <summary>The Markdown file with what the board is for: <c>./instructions.md</c> as the editor writes it.</summary>
        public string? Instructions { get; set; }
        public List<BoardColumn> Columns { get; set; } = [];
    }

    /// <summary>Step visits a card may make before it stops for a human, unless the board says otherwise.</summary>
    public const int DefaultMaxVisits = 60;

    /// <summary>The outcome for a single-route step that needs no agent choice.</summary>
    public const string Completed = "completed";

    /// <summary>The outcome every agent can return without a route: it has a question for the owner.</summary>
    public const string Ask = "ASK";
    internal const string ExplicitAsk = "@ask";
    // Legacy ASK reports can also contain a question instead of the member's structured result.
    internal static bool IsQuestionReport(string outcome) => outcome is Ask or ExplicitAsk;
    internal static string OwnerQuestion(IEnumerable<string> outcomes) =>
        outcomes.Contains(Ask, StringComparer.OrdinalIgnoreCase) ? ExplicitAsk : Ask;

    // A saved route must still end in its original column, even after an approval or restart.
    private IReadOnlySet<string>? LegacyEndings { get; init; }
    internal bool EndsSuccessfully(string stage) => Succeeded(stage) || LegacyEndings?.Contains(stage) == true;

    // A successful terminal state says nothing about repository changes.
    internal static bool Succeeded(string stage) => BoardCompatibility.Defaults.SuccessfulStates.Contains(stage);

    /// <summary>The end and waiting states a column can show and a route can lead to.</summary>
    public static readonly string[] States = ["needs-human", "failed", "stopped", "rejected", .. BoardCompatibility.Defaults.SuccessfulStates];

    /// <summary>The states the engine puts a card in by itself. No route leads there, so a board that shows
    /// none of them loses the card. A question also has a place when the board names its questionColumn.</summary>
    private static readonly (string State, string When)[] EngineStates =
        [("needs-human", "wait for you"), ("failed", "fail"), ("stopped", "stop"), ("rejected", "are cancelled")];

    /// <summary>Refuse a board that has no column for a state every card can end up in. Checked when a board is
    /// published or linted, so a board that is already in use keeps running.</summary>
    internal void CheckPlaces()
    {
        foreach (var (state, when) in EngineStates)
            if (!Board.Columns.Any(column => column.States.Contains(state)) && !(state == "needs-human" && Board.QuestionColumn != null))
                throw new InvalidDataException($"No column shows jobs that {when}. Add the state '{state}' to a column.");
    }

    private static readonly Regex Identifier = new(@"\A[A-Za-z][A-Za-z0-9_-]*\z");
    private static readonly Regex Model = new(@"\A[A-Za-z0-9][A-Za-z0-9._:/-]*\z");
    public static bool IsId(string value) => value != null && Identifier.IsMatch(value);
    internal const string InheritHarness = "inherit";
    public static bool ModelId(string value) => value != null && Model.IsMatch(value);

    /// <summary>The model name that leaves the choice to the AI CLI: Copilot picks one itself, Claude
    /// and Codex run their own default. <c>auto</c> means the same.</summary>
    public const string AutomaticModel = "automatic";

    public static bool IsAutomaticModel(string? value) =>
        AutomaticModel.Equals(value, StringComparison.OrdinalIgnoreCase) || "auto".Equals(value, StringComparison.OrdinalIgnoreCase);

    private Func<string, SkillEntry?>? _resolveSkill;
    internal SkillEntry? ResolveSkill(string id) => (_resolveSkill ??= SkillCatalog.Resolver(Folder))(id);

    public required BoardLayout Board { get; init; }
    public required Dictionary<string, StepDefinition> Steps { get; init; }
    internal Dictionary<string, (StepDefinition Step, StepMember Member)> Outputs { get; init; } = [];
    public required string Folder { get; init; }

    /// <summary>The board says where a push belongs, so earlier commits stay on the computer that made them.
    /// A board where no active step says so keeps the push after each writing step.</summary>
    internal bool PushesOnRequest => Steps.Values.Any(step => !step.Disabled && step.Agents.Any(member => member.Pushes));
    internal required Func<string, string> ReadSource { get; init; }

    // A runner works from one immutable snapshot. Resolve its types once, before running members in parallel.
    private Dictionary<string, CardTypeDefinition>? _cardTypes;
    internal IReadOnlyDictionary<string, CardTypeDefinition> CardTypes => _cardTypes ??= CardTypeDefinition.LoadAll(this);

    /// <summary>An addressed MCP job starts at the named step or the first work step in board order.</summary>
    internal string McpEntryStep(string? step = null)
    {
        if (step == null) return Board.Columns.SelectMany(c => c.Steps).First();
        if (Steps.ContainsKey(step)) return step;
        throw new InvalidDataException($"No step '{step}' on board '{Board.Id}'. Choose a step ID from list_boards.");
    }

    /// <summary>The first step of the column that receives a trigger.</summary>
    public string EntryStep(string source, string? triggerId = null) =>
        Board.Columns.FirstOrDefault(c => c.Triggers.Any(t => t.Source == source &&
            (source != ColumnTrigger.Reference || t.Settings == triggerId)))?.Steps[0]
        ?? throw new InvalidDataException($"Board '{Board.Name}' has no column that receives cards from {source}. "
            + $"Add \"triggers: [{source}]\" to the column that should.");

    /// <summary>True for a step a card can begin at: the board's start, where a route from another
    /// board lands, and the first step of a column with triggers.</summary>
    public bool IsEntry(string step) =>
        step == Board.Start || Board.Columns.Any(c => c.Triggers.Count > 0 && c.Steps[0] == step);

    public IEnumerable<CardTypeDefinition> TypesToClassify(StepDefinition step)
    {
        if (!IsEntry(step.Id) || step.Agents.Count != 1) return [];
        return CardTypes.Values.Where(t => t.Fields.Any(f => f.FillAt == step.Id));
    }

    public CardTypeDefinition? CardTypeFor(string? type, string step)
    {
        if (CardTypes.Count == 0) return null;
        if (type != null)
            return CardTypes.TryGetValue(type, out var selected) ? selected
                : throw new InvalidDataException($"Missing card-types/{type}.yaml on board {Board.Id}.");
        if (CardTypes.Values.Any(t => t.Fields.Any(f => f.FillAt == step))
            && (!Steps.TryGetValue(step, out var current) || !TypesToClassify(current).Any()))
            throw new InvalidDataException($"Step {step} needs a card type. Classify the request before this step or set its type when starting the card.");
        return null;
    }

    private static void CheckReference(string reference)
    {
        if (string.IsNullOrEmpty(reference) || !reference.StartsWith("./", StringComparison.Ordinal) || reference[2..].Split('/', '\\').Any(p => p is "" or "." or ".." || p.Contains(':')))
            throw new InvalidDataException($"Expected a board-relative file path: {reference}");
    }

    public static string Resolve(string folder, string reference)
    {
        CheckReference(reference);
        var path = folder;
        foreach (var segment in reference[2..].Split('/', '\\'))
        {
            path = Path.Combine(path, segment);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Linked workspace path: {reference}");
        }
        if (!File.Exists(path)) throw new FileNotFoundException(reference);
        return path;
    }

    public static BoardDefinition Load(string folder) => LoadFiles(folder, path => Resolve(folder, path), SkillCatalog.Resolver(folder));

    /// <summary>Read a workspace file as the dashboard does on every poll. It shares write and delete
    /// access: on Windows a plain read refuses the owner's editor, which saves the file while the
    /// dashboard has it open, so the save fails instead of the read seeing the old text.</summary>
    public static string ReadText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal static BoardDefinition LoadFiles(string folder, Action<string> checkInstructions, Func<string, SkillEntry?>? resolveSkill = null) =>
        new Loader(folder, path => ReadText(Resolve(folder, path)), checkInstructions, resolveSkill).LoadWithCardTypes();

    /// <summary>Load the board in <paramref name="folder"/> as it would be with <paramref name="changes"/>
    /// applied: board-relative paths with their new text, or null for a file that is removed.</summary>
    internal static BoardDefinition LoadChanged(string folder, IReadOnlyDictionary<string, string?> changes)
    {
        string Read(string path)
        {
            if (!changes.TryGetValue(path.Replace('\\', '/'), out var text)) return ReadText(Resolve(folder, path));
            CheckReference(path);
            return text ?? throw new InvalidDataException($"{folder}: {path} is removed but still used.");
        }
        return new Loader(folder, Read, path => Read(path), SkillCatalog.Resolver(folder)).LoadWithCardTypes();
    }


    // The shipped template as a board definition, read from the packaged YAML.
    internal static readonly Lazy<BoardDefinition> Default = new(() => Embedded(BoardTemplate.Files()));

    internal static BoardDefinition Embedded(IEnumerable<(string Path, string Text)> documents)
    {
        var files = documents.ToDictionary(file => "./" + file.Path, file => file.Text);
        return new Loader("Packaged template", path => files[path], _ => { }, null).Load();
    }

}
