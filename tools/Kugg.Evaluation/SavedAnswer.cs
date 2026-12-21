using System.Text.Json;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;

namespace Kugg.Evaluation;

/// <summary>Replay data only. No command, executable, path or expected outcome comes from an archive.</summary>
internal sealed record SavedAnswer(string Mode, string Scenario, string Template, int Attempt,
    string Version, string Baseline, string Revision, string Outcome, string Report, List<Observation> Observations, string Variant = "shipped")
{
    public static Dictionary<string, SavedAnswer> Load(string path)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("Archive too large.");
        var rows = JsonSerializer.Deserialize<SavedAnswer[]>(File.ReadAllText(path), CodexProbe.Json);
        if (rows is not { Length: > 0 } || rows.Any(row => row is not
            { Mode: "live", Attempt: >= 1 and <= 10, Scenario.Length: > 0, Template.Length: > 0,
              Variant: "shipped" or "focused", Report.Length: > 0, Outcome.Length: > 0, Observations: not null }))
            throw new InvalidDataException("Only complete live results can be replayed.");
        return rows.ToDictionary(r => $"{r.Attempt}-{r.Template}-{r.Scenario}");
    }

    public Response Restore(Fixture fixture, Assignment assignment, CodexProbe probe)
    {
        if (Version != assignment.Version || Baseline != fixture.Base || Revision != fixture.Head)
            throw new InvalidDataException("Template or Git revision has changed since this evaluation.");
        probe.Observations.AddRange(Observations);
        return new(Outcome, Report);
    }
}
