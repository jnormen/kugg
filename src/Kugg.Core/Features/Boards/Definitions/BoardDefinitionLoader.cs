using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Kugg.Features.Actions;
using Kugg.Features.Skills;

namespace Kugg.Features.Boards.Definitions;

internal sealed partial class BoardDefinition
{
    /// <summary>Keys of the built-in operations boards had before steps ran tools.</summary>
    /// <summary>A colour as a board file may give it: a hex colour or one of the theme's own.</summary>
    private static readonly Regex ColorValue = new(@"\A(?:#[0-9a-fA-F]{3}|#[0-9a-fA-F]{6}|var\(--[a-z][a-z0-9-]*\))\z");

    // Built once: the dashboard loads every board every few seconds.
    private static readonly IDeserializer Yaml = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking().WithEnforceNullability().Build();

    /// <summary>Read one board file, <paramref name="path"/> in <paramref name="folder"/>, as the loader
    /// does: a YAML error names the file and the line.</summary>
    internal static T Parse<T>(string folder, string path, string text)
    {
        try { return Yaml.Deserialize<T>(text) ?? throw new InvalidDataException($"{folder}: Empty document: {path}"); }
        catch (YamlException e)
        {
            var reason = e.InnerException?.Message ?? e.Message;
            // The parser names .NET types when a value has the wrong shape: say it in the board's words.
            if (reason.StartsWith("No node deserializer", StringComparison.Ordinal) || reason.Contains("System.", StringComparison.Ordinal))
                throw new InvalidDataException($"{folder}: {path}, line {e.Start.Line}, column {e.Start.Column}: this value does not fit the field there. Check its brackets, quotes and indentation.", e);
            // A key the board's files do not have: name the key, not the type that lacks it.
            if (Regex.Match(reason, @"^Property '([^']+)' not found on type") is { Success: true } unknown)
            {
                if (typeof(T) == typeof(Manifest) && unknown.Groups[1].Value == "repository")
                    throw new InvalidDataException($"{folder}: {path}, line {e.Start.Line}: 'repository' is not a key here. Move it to the spec of each affected Step.", e);
                throw new InvalidDataException($"{folder}: {path}, line {e.Start.Line}: '{unknown.Groups[1].Value}' is not a key here. Remove the line, or check its spelling and indentation.", e);
            }
            throw new InvalidDataException($"{folder}: {path}, line {e.Start.Line}: {reason}", e);
        }
    }

    internal static void CheckColumnFile(string path)
    {
        if (!Regex.IsMatch(path, @"\A\./columns/[A-Za-z][A-Za-z0-9_-]*\.yaml\z"))
            throw new InvalidDataException($"Invalid column file '{path}'. Use ./columns/<id>.yaml.");
    }

    internal static BoardColumn ColumnDefinition(string folder, string file, string text)
    {
        CheckColumnFile(file);
        var column = Parse<BoardColumn>(folder, file, text);
        if (column.File != null) throw new InvalidDataException($"Define the column in {file}; a column file cannot reference another column.");
        column.File = file;
        return column;
    }

    internal static List<BoardColumn> ReadColumns(Manifest manifest, Func<string, BoardColumn> fromFile)
    {
        var result = new List<BoardColumn>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in manifest.Columns)
        {
            if (column == null) throw new InvalidDataException("board.yaml has an empty column.");
            if (column.File is not { } path) { result.Add(column); continue; }
            CheckColumnFile(path);
            if (!paths.Add(path)) throw new InvalidDataException($"Duplicate column file '{path}'.");
            if (column.Name.Length != 0 || column.Instructions != null || column.Description != null || column.Icon != null ||
                column.Color != null || column.Background != null || column.EmptyText != null || column.Highlight || column.Compact || column.Steps.Count != 0 || column.States.Count != 0
                || column.Triggers.Count != 0)
                throw new InvalidDataException($"Put the column settings in {path}. The board entry contains only its file.");
            result.Add(fromFile(path));
        }
        return result;
    }

    /// <summary>
    /// Reads one board and applies every load-time rule to it. <c>read</c> gives the text of a
    /// board-relative file. <c>checkInstructions</c> is called with every file an agent is pointed
    /// at, so a caller that has the files can refuse a missing one.
    /// </summary>
    private sealed class Loader(string folder, Func<string, string> read, Action<string> checkInstructions, Func<string, SkillEntry?>? resolveSkill)
    {
        private readonly Dictionary<string, StepDefinition> _steps = new(StringComparer.Ordinal);
        private readonly HashSet<string> _columnNames = [];
        private readonly HashSet<string> _declaredStates = [];

        public BoardDefinition LoadWithCardTypes()
        {
            var definition = Load();
            _ = definition.CardTypes;
            return definition;
        }

        private readonly HashSet<string> _success = [];

        public BoardDefinition Load()
        {
            var board = ReadBoard();
            foreach (var state in board.SuccessfulStates)
                Check(IsId(state) && (!States.Contains(state) || Succeeded(state)) && _success.Add(state),
                    $"Invalid or duplicate successful state '{state}'.");
            foreach (var column in board.Columns) ReadColumn(column);
            // Resolve only in this loaded version. Drafts and snapshots keep the original YAML.
            var next = "done";
            foreach (var id in board.Columns.SelectMany(c => c.Steps).Reverse())
            {
                foreach (var route in _steps[id].Routes)
                    if (route.To == RouteDefinition.NextStep) route.To = next;
                next = id;
            }
            var outputs = CheckResults();
            foreach (var state in _success)
                Check(_declaredStates.Contains(state) && !_steps.ContainsKey(state),
                    $"Successful state '{state}' must be in a state column and cannot also be a step.");
            if (board.SyncCheckoutOn is { } sync && sync != "none")
                Check(_declaredStates.Contains(sync) && (_success.Contains(sync) || Succeeded(sync)),
                    $"Unknown successful state '{sync}' for syncCheckoutOn.");
            CheckTriggers(board);
            Check(_steps.ContainsKey(board.Start), $"Unknown start '{board.Start}'.");
            foreach (var target in _steps.Values.Select(s => s.ResumeAfterQuestion).Append(board.ResumeAfterQuestion))
                Check(target is null or "@current" || _steps.ContainsKey(target), $"Unknown step '{target}' for resumeAfterQuestion.");
            foreach (var column in _steps.Values.Select(s => s.QuestionColumn).Append(board.QuestionColumn).OfType<string>())
                Check(board.Columns.Any(c => c.Name == column), $"Unknown column '{column}' for questionColumn.");
            CheckDestinations();
            CheckDisabledSteps();
            return new BoardDefinition { Folder = folder, Board = board, Steps = _steps, Outputs = outputs, ReadSource = read, _resolveSkill = resolveSkill };
        }

        private BoardLayout ReadBoard()
        {
            var board = Read<Manifest>("./board.yaml");
            Check(IsId(board.Id) && !string.IsNullOrWhiteSpace(board.Name), "Invalid board id or name.");
            Check(board.MaxVisits > 0, "maxVisits must be positive.");
            Check(board.MaxCostUsd is null or > 0, "maxCostUsd must be positive.");
            if (board.Instructions is { } instructions)
            {
                Check(instructions.EndsWith(".md", StringComparison.Ordinal), $"instructions must name a Markdown file, not {instructions}.");
                checkInstructions(instructions);
            }
            var columns = ReadColumns(board, file => ColumnDefinition(folder, file, read(file)));
            Check(board.Color == null || ColorValue.IsMatch(board.Color), "Invalid color on the board. Use a hex color or var(--theme-color).");
            return new(board.Id, board.Name, board.Start, columns, board.MaxVisits, board.MaxCostUsd, board.Instructions, board.ResumeAfterQuestion, board.QuestionColumn) { Color = board.Color, SuccessfulStates = board.SuccessfulStates, SyncCheckoutOn = board.SyncCheckoutOn };
        }

        private void ReadColumn(BoardColumn column)
        {
            if (column is null) throw new InvalidDataException($"{folder}: Empty column in board.yaml.");
            Check(column.Color == null || ColorValue.IsMatch(column.Color),
                $"Invalid color on column '{column.Name}'. Use a hex color or var(--theme-color).");
            Check(column.Background == null || ColorValue.IsMatch(column.Background),
                $"Invalid background on column '{column.Name}'. Use a hex color or var(--theme-color).");
            Check(!string.IsNullOrWhiteSpace(column.Name), $"Invalid column '{column.Name}'.");
            Check(_columnNames.Add(column.Name), $"Duplicate column '{column.Name}'.");
            Check((column.Steps.Count > 0) != (column.States.Count > 0), $"{column.Name} requires steps or states.");
            foreach (var state in column.States)
            {
                Check(States.Contains(state) || _success.Contains(state), $"Invalid state '{state}'.");
                Check(_declaredStates.Add(state), $"Duplicate state '{state}'.");
            }
            if (column.Instructions is { } shared)
            {
                Check(shared.EndsWith(".md", StringComparison.Ordinal), $"Column instructions must name a Markdown file in {column.Name}.");
                checkInstructions(shared);
            }
            // Use the step ID in the dashboard, independent of its filename.
            for (var i = 0; i < column.Steps.Count; i++)
            {
                var step = ReadStep(column.Steps[i], column.Instructions);
                column.Steps[i] = step.Id;
            }
        }

        /// <summary>Each trigger names a known source, and each source reaches one column: a new card
        /// must always know where it enters.</summary>
        private void CheckTriggers(BoardLayout board)
        {
            var receivers = new Dictionary<(string, string?), string>();
            foreach (var column in board.Columns)
                foreach (var trigger in column.Triggers)
                {
                    CheckTrigger(column, trigger);
                    var key = (trigger.Source, trigger.Settings);
                    if (receivers.TryGetValue(key, out var other)) Check(false, other == column.Name
                        ? $"Column '{column.Name}' lists trigger '{trigger.Source}' twice."
                        : $"Columns '{other}' and '{column.Name}' both receive cards from {trigger.Source}. Keep the trigger on one of them.");
                    receivers[key] = column.Name;
                }
        }

        private void CheckTrigger(BoardColumn column, ColumnTrigger? trigger)
        {
            if (trigger is null) throw new InvalidDataException($"{folder}: Empty trigger on column '{column.Name}'.");
            var reference = trigger.Source == ColumnTrigger.Reference;
            Check(!reference || TriggerDefinition.ValidId(trigger.Settings), "Use trigger: followed by a workspace trigger ID.");
            var active = ColumnTrigger.Active.Contains(trigger.Source);
            Check(active || reference || ColumnTrigger.Reserved.Contains(trigger.Source),
                $"Unknown trigger '{trigger.Source}' on column '{column.Name}'. Use {string.Join(", ", ColumnTrigger.Active.Concat(ColumnTrigger.Reserved))}.");
            Check(!active || trigger.Settings == null, $"Trigger '{trigger.Source}' on column '{column.Name}' takes no settings.");
            Check(column.Steps.Count > 0, $"Column '{column.Name}' has triggers but no step for a new card to enter.");
        }

        private StepDefinition ReadStep(string path, string? columnInstructions)
        {
            var step = Read<StepDefinition>(path);
            step.SourceFile = path;
            step.Repository = step.Repository.Trim().ToLowerInvariant();
            Check(step.Repository is StepDefinition.RepositoryRequired or StepDefinition.RepositoryOptional or StepDefinition.RepositoryNone,
                $"Invalid repository mode '{step.Repository}' in {path}. Use required, optional or none.");
            Check(step.Publication == null || (step.Repository != StepDefinition.RepositoryNone && step.Publication is "local" or "origin"),
                $"Invalid publication on '{step.Id}'. Choose local or origin on a Git step.");
            Check(IsId(step.Id) && !States.Contains(step.Id) && !string.IsNullOrWhiteSpace(step.Name), $"Invalid step '{step.Id}'.");
            Check(_steps.TryAdd(step.Id, step), $"Duplicate step '{step.Id}'.");
            if (step.Instructions is { } instructions)
            {
                Check(instructions.EndsWith(".md", StringComparison.Ordinal), $"instructions must name a Markdown file in {path}.");
                checkInstructions(instructions);
            }
            Check(step.Marker == null || !string.IsNullOrWhiteSpace(step.Marker.Label), $"Missing marker label in {path}.");
            Check(step.AskAfterVisits is null or > 0, $"askAfterVisits must be positive in {path}.");
            Check(step.MaxReworkAttempts is null or >= 0, $"maxReworkAttempts cannot be negative in {path}.");
            Check(step.MaxReworkAttempts == null || step.AskAfterVisits == null,
                $"Use maxReworkAttempts or the older askAfterVisits, not both in {path}.");
            Check(step.Execution is "parallel" or "sequential", $"Invalid execution mode in {path}.");
            Check(step.Agents.Count > 0, $"{path} has no work: list at least one member.");
            Check(step.Skills.All(SkillCatalog.IsSkillId) && step.Skills.Distinct(StringComparer.Ordinal).Count() == step.Skills.Count,
                $"Invalid or repeated shared skill in {path}.");
            Check(ValidModels(step.Models), $"Invalid model in {path}.");
            step.Harness = HarnessId(step.Harness, path);
            step.Effort = SkillProfile.NormalizeEffort(step.Effort);
            Check(step.Routes.Count > 0, $"{path} has no routes.");
            CheckMembers(step, path, columnInstructions);
            CheckRoutes(step, path);
            return step;
        }

        private Dictionary<string, (StepDefinition Step, StepMember Member)> CheckResults()
        {
            var outputs = new Dictionary<string, (StepDefinition Step, StepMember Member)>(StringComparer.Ordinal);
            foreach (var step in _steps.Values)
            foreach (var member in step.Agents)
            {
                Check(member.Format is null or "text" or "object" && (member.Format == null || member.Output != null),
                    $"Name the result on '{step.Id}' and choose text or object.");
                if (member.Output is not { } name) continue;
                Check(name.Length is > 0 and <= 80 && name == name.Trim() &&
                      name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_') &&
                      outputs.TryAdd("result:" + name, (step, member)),
                    $"Invalid or repeated result name '{name}' on '{step.Id}'. Use a unique name with letters, digits, spaces, - or _.");
            }
            foreach (var step in _steps.Values)
            {
                HashSet<string> inputs = [];
                foreach (var source in step.Inputs ?? throw new InvalidDataException($"Missing inputs on '{step.Id}'."))
                {
                    var producer = source == null ? null : outputs.TryGetValue(source, out var result)
                        ? result.Step : _steps.GetValueOrDefault(source);
                    Check(producer is { Disabled: false } && producer != step && inputs.Add(source!),
                        $"Invalid input '{source}' on '{step.Id}'. Choose a result from another enabled step once.");
                }
                StepActions.ValidateInputs(step, outputs);
            }
            return outputs;
        }

        private void CheckMembers(StepDefinition step, string path, string? columnInstructions)
        {
            HashSet<string> ids = [];
            foreach (var member in step.Agents)
            {
                if (member is null) throw new InvalidDataException($"Empty member in {path}.");
                Check(member.Skill == null || SkillCatalog.IsSkillId(member.Skill), $"Invalid skill '{member.Skill}' in {path}.");
                if (member.Id.Length == 0 && member.Skill is { Length: > 0 } primary)
                    member.Id = SkillCatalog.SplitId(primary).Name;
                Check(IsId(member.Id), $"Invalid member '{member.Id}' in {path}.");
                Check(ids.Add(member.Id), $"Repeated member '{member.Id}' in {path}.");
                Check(ValidModels(member.Models), $"Invalid model on '{member.Id}' in {path}.");
                member.Harness = HarnessId(member.Harness, path);
                member.Effort = SkillProfile.NormalizeEffort(member.Effort);
                if (member.Action != null)
                {
                    StepActions.Validate(step, member);
                    member.Access = SkillProfile.ReadOnly;
                    continue;
                }
                member.ColumnInstructions = columnInstructions;
                CheckAgentMember(step, member, path);
            }
        }

        private void CheckAgentMember(StepDefinition step, StepMember member, string path)
        {
            Check(member.Skills.All(SkillCatalog.IsSkillId), $"Invalid skill on '{member.Id}' in {path}.");
            Check(member.Skills.Distinct(StringComparer.Ordinal).Count() == member.Skills.Count, $"Repeated skill on '{member.Id}' in {path}.");
            member.StepInstructions = step.Instructions;
            member.SharedSkills = step.Skills;
            if ((member.Skill ?? member.InstructionsSkill()) is { Length: > 0 } primary && resolveSkill != null)
            {
                var entry = resolveSkill(primary) ?? throw new InvalidDataException($"{folder}: Unknown skill '{primary}' on '{member.Id}' in {path}.");
                // A header that cannot be read declares nothing that is known: running the member with
                // the defaults would give write access and every tool to a skill that may have asked for less.
                Check(entry.HeaderError == null, $"The header of skill '{primary}' on '{member.Id}' in {path} cannot be read, so its access and tools are unknown: {entry.HeaderError}");
                member.Apply(entry);
                member.Pushes = entry.Profile.Pushes;
            }
            Check(member.Access is null or SkillProfile.ReadOnly or SkillProfile.Write, $"Invalid access on '{member.Id}' in {path}.");
            Check(member.Skill != null || member.Instructions.Length > 0 || step.Instructions != null || member.ColumnInstructions != null,
                $"'{member.Id}' in {path} needs a skill, or member, step or column instructions.");
            if (member.Instructions.Length > 0) checkInstructions(member.Instructions);
            if (resolveSkill != null)
            {
                foreach (var skill in member.SharedSkills.Concat(member.Skills))
                    member.Pushes |= (resolveSkill(skill)
                        ?? throw new InvalidDataException($"{folder}: Unknown skill '{skill}' on '{member.Id}' in {path}.")).Profile.Pushes;
            }
        }

        private void CheckRoutes(StepDefinition step, string path)
        {
            HashSet<string> outcomes = [];
            foreach (var route in step.Routes)
            {
                if (route is null) throw new InvalidDataException($"Empty route in {path}.");
                Check(IsId(route.Outcome), $"Invalid outcome '{route.Outcome}' in {path}.");
                Check(outcomes.Add(route.Outcome), $"Duplicate outcome '{route.Outcome}' in {path}.");
                Check(route.Outcome == Completed ? step.Routes.Count == 1 && route.When == null : !string.IsNullOrWhiteSpace(route.When), $"Invalid outcome description in {path}.");
                Check(route.DelaySeconds == null || route.DelaySeconds is >= 1 and <= 86400,
                    $"delaySeconds requires 1 to 86400 seconds in {path}.");
                Check(route.Approval?.Mode is null or "always" or "trial" or "unless-auto", $"Invalid approval mode in {path}.");
                if (route.Measurement is { } measurement)
                {
                    Check(measurement.Result is null or "passed" or "failed" or "neutral" or "unknown",
                        $"Invalid measurement result in {path}. Use passed, failed, neutral or unknown.");
                    Check(measurement.Delivery is null or "delivered" or "declined",
                        $"Invalid measurement delivery in {path}. Use delivered or declined.");
                    Check(measurement.Question is null or "approval" or "clarification" or "missing-input" or "quality" or "technical" or "unknown",
                        $"Invalid measurement question in {path}.");
                }
            }
            Check(step.WhenDisabled == null || outcomes.Contains(step.WhenDisabled),
                $"Unknown outcome '{step.WhenDisabled}' for whenDisabled in {path}. Use one of the step's routes: {string.Join(", ", outcomes)}.");
            Check(!step.Disabled || step.WhenDisabled != null || step.Routes.Count == 1,
                $"{path} is off and has several routes. Name the outcome its cards follow in whenDisabled: {string.Join(", ", outcomes)}.");
        }

        private void CheckDestinations()
        {
            foreach (var step in _steps.Values)
            foreach (var route in step.Routes)
            {
                Check(route.DelaySeconds == null || _steps.ContainsKey(route.To),
                    $"{step.SourceFile}: A delayed route must lead to a step on this board. Unknown step '{route.To}'.");
                Check(route.To is not ("stopped" or "failed"), $"{step.SourceFile}: Stopped and failed are runtime states, not route destinations.");
                Check(_steps.ContainsKey(route.To) || _declaredStates.Contains(route.To) || RouteDefinition.Handoff(route.To) != null,
                    $"{step.SourceFile}: Unknown destination '{route.To}'. Use a step, a declared state or workspace/<board>/<step>.");
                Check(route.Approval?.OnRework is not { } rework || _steps.ContainsKey(rework), $"{step.SourceFile}: Unknown rework step.");
            }
        }

        /// <summary>A step that is off passes its cards on, so a chain of them must reach a step that
        /// runs, a state or another board. One that leads back to itself would hold a card forever.</summary>
        private void CheckDisabledSteps()
        {
            foreach (var start in _steps.Values.Where(s => s.Disabled))
            {
                var seen = new List<string>();
                for (var step = start; step is { Disabled: true }; )
                {
                    Check(!seen.Contains(step.Id),
                        $"Steps that are off lead only to each other: {string.Join(", ", seen)}. Turn one on, or point its whenDisabled at an outcome that leaves them.");
                    seen.Add(step.Id);
                    step = _steps.GetValueOrDefault(step.Routes.First(r => r.Outcome == step.SkipOutcome).To);
                }
            }
        }

        private T Read<T>(string path) => Parse<T>(folder, path, read(path));

        private static bool ValidModels(List<string> models)
        {
            if (models is ["inherit"]) models.Clear();
            return models.All(m => ModelId(m) && m != "inherit");
        }

        /// <summary>A harness is named by its ID. `inherit` and no value both inherit; a harness Kugg cannot run
        /// is allowed here, as the job falls back from it with a warning.</summary>
        private string? HarnessId(string? harness, string path)
        {
            if (harness is null || harness == InheritHarness) return null;
            Check(IsId(harness) && !IsAutomaticModel(harness), $"Invalid harness '{harness}' in {path}.");
            return harness;
        }

        private void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidDataException($"{folder}: {reason}");
        }
    }
}
