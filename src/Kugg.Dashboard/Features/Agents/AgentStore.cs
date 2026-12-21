using Kugg.Dashboard.Features.Skills;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using System.Text.Json;

namespace Kugg.Dashboard.Features.Agents;

internal sealed record AgentRun(string Id, DateTimeOffset Started, string Trigger, string Status,
    DateTimeOffset? Ended = null, string? Report = null, JobOwner? Owner = null, SkillProposal? Proposal = null,
    string? Input = null, bool UsesRunLock = false);
internal sealed record PersonalTarget(string Id, string? Owner);
internal sealed record AgentState(string? Revision, DateTimeOffset? Next, List<AgentRun> Runs, PersonalTarget? ScheduledRunner = null)
{
    internal AgentRun? Active => Runs.FirstOrDefault() is { Ended: null } run ? run : null;
}

// Authorizations and schedules belong to this machine. A checkout can never register an unattended job.
internal sealed class AgentStore(WorkspaceInfo workspace)
{
    internal static string Root => AgentExamples.Root;
    internal string Folder => AgentExamples.Folder(workspace);
    private static string Safe(string path) => ConfinedFile.ResolveTarget(Root, path)
        ?? throw new InvalidDataException("Agent files cannot use symbolic links.");

    private string FileOf(string id, string name)
    {
        AgentDefinition.CheckId(id);
        return Safe(Path.Combine(Path.GetFileName(Folder), id, name));
    }

    internal IEnumerable<string> Ids() => Directory.Exists(Folder)
        ? Directory.EnumerateDirectories(Folder).Select(Path.GetFileName).OfType<string>()
            .Where(id => !id.StartsWith('.')).Order(StringComparer.Ordinal)
        : [];

    internal AgentDocument Get(string id)
    {
        var yaml = File.ReadAllText(FileOf(id, "agent.yaml"));
        var md = FileOf(id, "AGENT.md");
        var doc = AgentDocument.Read(yaml, File.Exists(md) ? File.ReadAllText(md) : "");
        if (doc.Definition.Id != id) throw new InvalidDataException("Agent folder and ID do not match.");
        return doc;
    }

    internal FileStream LockRun(string id) =>
        new(FileOf(id, "execution.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private bool Interrupted(string id, AgentRun run)
    {
        if (!run.UsesRunLock) return run.Owner?.Inspect() == false;
        // A container can restart with a new hostname or reuse the same PID.
        // Only a successful exclusive open proves that no scheduler still holds this run.
        try
        {
            using var lease = LockRun(id);
            return true;
        }
        catch (IOException) { return false; }
    }

    // Callers hold Workspaces.Exclusive across each read-modify-write, including competing servers.
    internal AgentState State(string id)
    {
        var path = FileOf(id, "state.json");
        if (!File.Exists(path)) return new(null, null, []);
        var state = JsonSerializer.Deserialize<AgentState>(File.ReadAllText(path), BoardJson.Options);
        if (state?.Runs == null) throw new InvalidDataException("Invalid agent run history.");
        if (state.Active is { } active && Interrupted(id, active))
        {
            state.Runs[0] = active with { Ended = DateTimeOffset.UtcNow, Status = "interrupted", Owner = null };
            Write(id, state);
        }
        return state;
    }

    internal void Write(string id, AgentState state) =>
        AtomicFile.Write(FileOf(id, "state.json"), JsonSerializer.Serialize(state, BoardJson.Options));

    private void Check(string id, string? revision)
    {
        if (State(id).Active != null) throw new InvalidOperationException("Stop the current run first.");
        if (revision == null ? Directory.Exists(FileOf(id, "")) : Get(id).Revision != revision)
            throw new InvalidOperationException("Agent already exists or was changed elsewhere. Reload before saving.");
    }

    internal void Save(AgentDocument doc, string? revision, DateTimeOffset now, PersonalTarget? scheduledRunner = null)
    {
        var (id, spec) = (doc.Definition.Id, doc.Definition.Spec);
        Check(id, revision);
        var next = spec.Schedule is { Enabled: true } schedule ? schedule.Next(now) : (DateTimeOffset?)null;
        if (next != null && spec.Execution == "personal" && scheduledRunner == null)
            throw new InvalidOperationException("Choose a personal runner before enabling the schedule.");
        var state = State(id) with { Revision = doc.Revision, Next = next, ScheduledRunner = scheduledRunner };
        var live = workspace with { Folder = FileOf(id, ""), RepositoryRoot = null };
        var stage = live with { Folder = Path.Combine(Folder, ".save-" + Guid.NewGuid().ToString("N")) };
        Directory.CreateDirectory(stage.Folder);
        try
        {
            File.WriteAllText(Path.Combine(stage.Folder, "agent.yaml"), doc.Yaml);
            if (doc.Markdown.Length > 0) File.WriteAllText(Path.Combine(stage.Folder, "AGENT.md"), doc.Markdown);
            File.WriteAllText(Path.Combine(stage.Folder, "state.json"), JsonSerializer.Serialize(state, BoardJson.Options));
            WorkspaceFiles.Publish(live, stage, ["agent.yaml", "AGENT.md", "state.json"]);
        }
        finally { Directory.Delete(stage.Folder, true); }
    }

    internal void Delete(string id, string revision)
    {
        Check(id, revision);
        var path = FileOf(id, "");
        if (Directory.EnumerateFileSystemEntries(path).Any(p => Path.GetFileName(p) is not ("agent.yaml" or "AGENT.md" or "state.json" or "execution.lock")))
            throw new InvalidOperationException("Move extra files out of the agent folder before deleting it.");
        Directory.Move(path, Path.Combine(Folder, $".removed-{id}.{Guid.NewGuid():N}"));
    }

    internal void PauseForDisconnect()
    {
        var known = Ids().Select(id => (Id: id, State: State(id))).ToArray();
        if (known.Any(entry => entry.State.Active != null))
            throw new InvalidOperationException("Stop running agents before disconnecting this workspace.");
        foreach (var (id, state) in known)
            if (state.Next != null) Write(id, state with { Next = null, Revision = null });
    }
}
