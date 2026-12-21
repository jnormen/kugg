using System.Text.Json;
using Kugg.Features.Actions;

namespace Kugg.Evaluation;

/// <summary>Re-evaluate saved answers against a newly created local project and the installed template.</summary>
internal sealed record FlowReplay(string Model, int Seed, string Version, string Baseline,
    string Merged, List<FlowReplay.Call> Calls, string Mode = "live")
{
    internal sealed record Call(int Visit, string Step, string Member, Response Answer);

    internal static FlowReplay Read(string file)
    {
        if (new FileInfo(file).Length > 16 * 1024 * 1024) throw new InvalidDataException("Archive too large.");
        var saved = JsonSerializer.Deserialize<FlowReplay>(File.ReadAllText(file), CodexProbe.Json);
        if (saved is not { Mode: "live", Calls.Count: > 0 and <= 24, Merged.Length: > 0, Model.Length: > 0 }
            || saved.Calls.Any(c => c is not { Answer.Outcome.Length: > 0, Answer.Report.Length: > 0 }))
            throw new InvalidDataException("Expected a complete live card archive.");
        return saved;
    }

    internal Response At(int index, int visit, string step, string member)
    {
        var call = Calls[index];
        return (call.Visit, call.Step, call.Member) == (visit, step, member)
            ? call.Answer : throw new InvalidDataException("Recorded member or route differs.");
    }
}
