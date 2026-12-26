using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.EventEmitters;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.Actions;
using Kugg.Features.Skills;

namespace Kugg.Features.Boards.Definitions;

/// <summary>Serializes board definitions in the format shared by the installer and the editor.</summary>
internal static class BoardYamlWriter
{
    private static readonly ISerializer Yaml = new SerializerBuilder().WithIndentedSequences().WithQuotingNecessaryStrings()
        .WithEventEmitter(next => new FlowStringLists(next)).Build();

    private static string ToYaml(object value) => Yaml.Serialize(value).ReplaceLineEndings("\n");

    internal static string Board(BoardModel board, Func<BoardColumn, IEnumerable<string>> stepFiles, List<string>? legacyEndings = null) => ToYaml(BoardYaml(board, stepFiles, legacyEndings));
    internal static string Column(BoardColumn column, IEnumerable<string> steps) => ToYaml(ColumnYaml(column, steps));
    internal static string Step(StepDefinition step) => ToYaml(StepYaml(step));
    internal static string CardType(CardTypeDefinition type) => ToYaml(CardTypeYaml(type));

    /// <summary>A list of plain values is written on one line, as the template writes it: <c>[a, b]</c>.</summary>
    private sealed class FlowStringLists(IEventEmitter next) : ChainedEventEmitter(next)
    {
        public override void Emit(SequenceStartEventInfo eventInfo, IEmitter emitter)
        {
            if (eventInfo.Source.Type == typeof(List<string>)) eventInfo.Style = SequenceStyle.Flow;
            base.Emit(eventInfo, emitter);
        }
    }

    // Missing and false (or empty) have different meanings for some optional settings.
    private readonly record struct Explicit(object Value);

    private static OrderedDictionary<string, object> Fields(params (string Key, object? Value)[] fields)
    {
        var map = new OrderedDictionary<string, object>();
        foreach (var (name, value) in fields)
            if (value is Explicit setting) map[name] = setting.Value;
            else if (value is not (null or "" or false) && value is not System.Collections.ICollection { Count: 0 }) map[name] = value;
        return map;
    }

    private static OrderedDictionary<string, object> BoardYaml(BoardModel board, Func<BoardColumn, IEnumerable<string>> stepFiles, List<string>? legacyEndings) => Fields(
        ("id", board.Id), ("name", board.Name), ("color", board.Color), ("start", board.Start),
        ("successfulStates", legacyEndings),
        ("maxVisits", board.MaxVisits == BoardDefinition.DefaultMaxVisits ? null : board.MaxVisits),
        ("maxCostUsd", board.MaxCostUsd), ("instructions", board.Instructions), ("resumeAfterQuestion", board.ResumeAfterQuestion), ("questionColumn", board.QuestionColumn),
        ("columns", board.Columns.Select(column => column.File is { } path ? Fields(("file", path)) : ColumnYaml(column, stepFiles(column))).ToList()));

    private static OrderedDictionary<string, object> ColumnYaml(BoardColumn column, IEnumerable<string> steps) => Fields(("name", column.Name), ("instructions", column.Instructions), ("compact", column.Compact), ("description", column.Description),
            ("icon", column.Icon), ("color", column.Color), ("background", column.Background), ("emptyText", column.EmptyText), ("highlight", column.Highlight),
            ("steps", steps.ToList()), ("states", column.States), ("triggers", Triggers(column.Triggers)));

    /// <summary>A column's triggers as its YAML lists them: on one line when none has settings.</summary>
    private static object Triggers(List<ColumnTrigger> triggers) =>
        triggers.All(t => t?.Settings == null) ? triggers.Select(t => t?.Source ?? "").ToList()
            : triggers.Select(t => t?.ToYaml()).ToList();

    private static OrderedDictionary<string, object> StepYaml(StepDefinition step) => Fields(
        ("id", step.Id), ("name", step.Name), ("instructions", step.Instructions), ("resumeAfterQuestion", step.ResumeAfterQuestion), ("questionColumn", step.QuestionColumn),
        ("marker", step.Marker == null ? null : Fields(("label", step.Marker.Label), ("icon", step.Marker.Icon))),
        ("inputs", step.Inputs), ("skills", step.Skills), ("harness", step.Harness), ("models", step.Models),
        ("effort", step.Effort),
        ("execution", step.Execution == "parallel" ? null : step.Execution),
        ("repository", step.Repository == StepDefinition.RepositoryRequired ? null : step.Repository), ("publication", step.Publication),
        ("disabled", step.Disabled), ("whenDisabled", step.WhenDisabled), ("retainBranch", new Explicit(step.RetainBranch)),
        ("exclusiveTarget", step.ExclusiveTarget), ("askAfterVisits", step.AskAfterVisits),
        ("maxReworkAttempts", step.MaxReworkAttempts),
        ("agents", step.Agents.Select(member => Fields(
            ("id", member.Skill != null && member.Id == SkillCatalog.SplitId(member.Skill).Name ? null : member.Id),
            ("action", member.Action), ("output", member.Output), ("format", member.Format), ("skill", member.Skill),
            ("name", member.Name), ("description", member.Description), ("access", member.Access),
            ("instructions", member.Instructions), ("skills", member.Skills), ("harness", member.Harness), ("models", member.Models), ("effort", member.Effort), ("icon", member.Icon))).ToList()),
        ("routes", step.Routes.Select(route => Fields(("outcome", route.Outcome), ("when", route.When), ("to", route.To), ("delaySeconds", route.DelaySeconds),
            ("measurement", route.Measurement is not { } m ? null :
                Fields(("result", m.Result), ("rework", m.Rework), ("question", m.Question), ("delivery", m.Delivery))),
            ("approval", route.Approval is not { } approval ? null
                : Fields(("mode", approval.Mode), ("question", approval.Question), ("onRework", approval.OnRework))))).ToList()));

    private static OrderedDictionary<string, object> CardTypeYaml(CardTypeDefinition type) => Fields(
        ("id", type.Id), ("name", type.Name), ("aliases", new Explicit(type.Aliases)), ("starter", type.Starter),
        ("fields", type.Fields.Select(f => f == null ? throw new InvalidDataException("A card field is empty.") :
            Fields(("id", f.Id), ("label", f.Label), ("type", f.Type), ("icon", f.Icon), ("description", f.Description), ("instructions", f.Instructions), ("fillAt", f.FillAt), ("writer", f.Writer))).ToList()));
}
