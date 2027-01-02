using System.Text.RegularExpressions;
using YamlDotNet.Core;
using Kugg.Features.Connections;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Features.Boards.Definitions;

// A trigger says what must happen for a job to come in, never how Kugg hears about it. The receiving column owns the reference.
// No credentials, execution state or polling cursor belong in this document.
internal sealed record TriggerFilter(string? Status = null, string? Label = null, string? IssueType = null)
{
    public TriggerFilter() : this(null, null, null) { }
}

internal sealed record TriggerSpec(string Name, string Event, string Connection, string Interval,
    TriggerFilter? Filter = null,
    // Preserve the old YAML hint on disk only. It never participates in matching or job routing.
    [property: System.Text.Json.Serialization.JsonIgnore] string? Repository = null,
    // Triggers from before events said "type: polling". Read, never written.
    string? Type = null)
{
    internal const string IssueMatched = "issue-matched";

    public TriggerSpec() : this("", "", "", "") { }

    /// <summary>The interval as time. Valid only after <see cref="TriggerDefinition.Validate"/>.</summary>
    internal TimeSpan Every => TimeSpan.FromMinutes(Math.Min(long.Parse(Interval[..^1]) * (Interval[^1] == 'h' ? 60 : 1), 30 * 24 * 60));

    internal ConnectionRule PreviewRule() => new(Connection, Filter?.Status, Filter?.Label, IssueType: Filter?.IssueType);
}

internal sealed record TriggerDefinition(string Kind, string Id, TriggerSpec Spec)
{
    public TriggerDefinition() : this("", "", null!) { }

    /// <summary>The same trigger with an event in place of the retired type.</summary>
    internal TriggerDefinition Current() => Spec?.Type switch
    {
        null => this,
        "polling" when Spec.Event is null or "" or TriggerSpec.IssueMatched =>
            this with { Spec = Spec with { Event = TriggerSpec.IssueMatched, Type = null } },
        _ => throw new InvalidDataException($"Use event: {TriggerSpec.IssueMatched} in place of type.")
    };

    internal static bool ValidId(string? id) => Regex.IsMatch(id ?? "", @"\A[a-z][a-z0-9_-]{0,62}\z");

    internal static TriggerDefinition Parse(string yaml, bool draft = false)
    {
        try
        {
            if (WorkspaceResources.Split(yaml).Length != 1) throw new InvalidDataException("Enter one Trigger document.");
            var value = (draft ? ConnectionDefinition.DraftReader : ConnectionDefinition.Reader).Deserialize<TriggerDefinition>(yaml);
            value = value?.Current();
            if (value?.Kind != "Trigger" || value.Spec?.Event != TriggerSpec.IssueMatched)
                throw new InvalidDataException($"Expected kind Trigger with event: {TriggerSpec.IssueMatched}.");
            if (!draft) return value;
            var spec = value.Spec;
            return value with { Id = value.Id ?? "", Spec = spec with
                { Name = spec.Name ?? "", Connection = spec.Connection ?? "", Interval = spec.Interval ?? "" } };
        }
        catch (YamlException) { throw new InvalidDataException("Invalid Trigger YAML. Check the fields and keep credentials out of YAML."); }
    }

    internal void Validate(IEnumerable<ConnectionDefinition> connections)
    {
        if (Kind != "Trigger" || Spec is not { Event: TriggerSpec.IssueMatched, Type: null })
            throw new InvalidDataException($"Use a trigger with event: {TriggerSpec.IssueMatched}.");
        if (!ValidId(Id)) throw new InvalidDataException("Use a lowercase trigger ID starting with a letter, up to 63 letters, digits, - or _.");
        if (string.IsNullOrWhiteSpace(Spec.Name) || Spec.Name.Length > 90 || Spec.Name.Any(char.IsControl))
            throw new InvalidDataException("Enter a short trigger name.");
        if (!Regex.IsMatch(Spec.Interval ?? "", @"\A[1-9][0-9]*[mh]\z") || !int.TryParse(Spec.Interval![..^1], out _))
            throw new InvalidDataException("Enter an interval in whole minutes or hours, for example 5m or 1h.");
        if (Spec.Repository is { } repo && (string.IsNullOrWhiteSpace(repo) || repo.Any(char.IsControl)))
            throw new InvalidDataException("Choose a workspace repository or leave it empty.");
        var connection = connections.SingleOrDefault(c => c.Id == Spec.Connection)
            ?? throw new InvalidDataException("Choose an existing workspace connection for the trigger.");
        Spec.PreviewRule().Validate(connection);
    }

    internal static HashSet<string> ValidateAll(IEnumerable<WorkspaceResources.Source> documents, ConnectionDefinition[] connections)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            var definition = document.Read(text =>
            {
                var trigger = Parse(text);
                trigger.Validate(connections);
                return trigger;
            });
            if (!ids.Add(definition.Id)) throw new InvalidDataException("Duplicate trigger ID in this workspace.");
        }
        return ids;
    }

    internal static IEnumerable<string> References(IEnumerable<BoardColumn> columns) =>
        columns.SelectMany(c => c.Triggers).Where(t => t.Source == ColumnTrigger.Reference).Select(t => t.Settings!);

    internal static void ValidateBindings(IEnumerable<BoardColumn> columns, HashSet<string> ids, HashSet<string> assigned)
    {
        foreach (var id in References(columns))
        {
            if (!ids.Contains(id)) throw new InvalidDataException($"Unknown workspace trigger '{id}'.");
            if (!assigned.Add(id)) throw new InvalidDataException($"Trigger '{id}' already has a receiving column. Unlink it there and publish first.");
        }
    }
}
