using System.Text.Json;
using Kugg.Dashboard.Features.Agents;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Dashboard.Features.Skills;

// Held under Workspaces.Exclusive. Stored beside agents so rotating or deleting
// an agent cannot remove the prior instructions. Never store evaluation input here.
internal sealed record SkillVersions(string Id, DateTimeOffset Saved, string Agent, string Run, SkillProposal Proposal, bool Undone = false)
{
    private static string DirectoryOf(WorkspaceInfo ws) =>
        ConfinedFile.ResolveTarget(AgentExamples.Folder(ws), ".versions")
        ?? throw new InvalidDataException("Invalid skill history directory.");

    private static string FileOf(WorkspaceInfo ws, string id) =>
        Guid.TryParseExact(id, "N", out _) && ConfinedFile.ResolveTarget(DirectoryOf(ws), id + ".json") is { } path
            ? path : throw new InvalidDataException("Invalid skill version.");

    internal static SkillVersions[] List(WorkspaceInfo ws)
    {
        var folder = DirectoryOf(ws);
        return !Directory.Exists(folder) ? [] : Directory.EnumerateFiles(folder, "*.json")
            .Select(f => Read(ws, Path.GetFileNameWithoutExtension(f))).OrderByDescending(v => v.Saved).ToArray();
    }

    private static SkillVersions Read(WorkspaceInfo ws, string id) =>
        JsonSerializer.Deserialize<SkillVersions>(File.ReadAllText(FileOf(ws, id)), BoardJson.Options)
        is { } version && version.Id == id ? version : throw new InvalidDataException("Invalid skill history.");

    internal void Save(WorkspaceInfo ws)
    {
        Directory.CreateDirectory(DirectoryOf(ws));
        AtomicFile.Write(FileOf(ws, Id), JsonSerializer.Serialize(this, BoardJson.Options));
    }

    internal static void MarkUndone(WorkspaceInfo ws, string id) =>
        (Read(ws, id) with { Undone = true }).Save(ws);

    internal static void Undo(WorkspaceInfo ws, string id)
    {
        var version = Read(ws, id);
        if (version.Undone) throw new InvalidOperationException("Already undone.");
        var store = new AgentStore(ws);
        if (store.Ids().Contains(version.Agent) && store.State(version.Agent).Runs
            .Any(r => r.Id == version.Run && r.Proposal?.VersionId == id))
        {
            SkillProposals.Change(ws, version.Agent, version.Run, false);
            return;
        }
        SkillProposals.Revert(ws, version.Proposal);
        MarkUndone(ws, id);
    }
}
