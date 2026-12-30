using System.Text.Json;
using Kugg.Dashboard.Features.Agents;
using Kugg.Dashboard.Features.Skills;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Dashboard.Features.Improvements;

/// <summary>The suggestions of a workspace and what the owner decided. Callers hold <see cref="Workspaces.Exclusive"/>
/// when they write. Kept beside the agents, so deleting the agent keeps what was applied and can still be undone.</summary>
internal sealed class ImprovementStore(WorkspaceInfo ws)
{
    private const int MostDecided = 50;

    private string FilePath => ConfinedFile.ResolveTarget(AgentExamples.Folder(ws), ".improvements.json")
        ?? throw new InvalidDataException("Improvement files cannot use symbolic links.");

    internal List<Improvement> Read() => File.Exists(FilePath)
        ? JsonSerializer.Deserialize<List<Improvement>>(File.ReadAllText(FilePath), BoardJson.Options) ?? throw new InvalidDataException("Unreadable improvements.")
        : [];

    private void Write(IEnumerable<Improvement> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        AtomicFile.Write(FilePath, JsonSerializer.Serialize(all, BoardJson.Options));
    }

    /// <summary>New suggestions replace the ones nobody decided on, so at most a few ever wait.</summary>
    internal void Found(IReadOnlyCollection<Improvement> found)
    {
        if (found.Count == 0) return;
        var decided = Read().Where(i => i.Status != Improvement.Pending).ToList();
        var applied = decided.Where(i => i.Status == Improvement.Applied);
        var rest = decided.Where(i => i.Status != Improvement.Applied).OrderByDescending(i => i.Decided).Take(MostDecided);
        Write([.. found, .. applied, .. rest]);
    }

    private static List<Improvement> Pick(List<Improvement> all, IReadOnlyCollection<string> ids, string status)
    {
        var chosen = all.Where(i => ids.Contains(i.Id)).ToList();
        return chosen.Count > 0 && chosen.Count == ids.Distinct().Count() && chosen.All(i => i.Status == status)
            ? chosen : throw new InvalidOperationException("The suggestions changed. Refresh the page and choose again.");
    }

    internal void Dismiss(IReadOnlyCollection<string> ids, DateTimeOffset now)
    {
        var all = Read();
        foreach (var chosen in Pick(all, ids, Improvement.Pending))
            all[all.IndexOf(chosen)] = chosen with { Status = Improvement.Dismissed, Decided = now };
        Write(all);
    }

    private string Body(string? skill) =>
        FactoryOptimizer.Skills(ws).FirstOrDefault(s => s.Id == skill)?.Profile.Body
            ?? throw new InvalidOperationException($"The skill {skill} no longer exists.");

    internal void Apply(IReadOnlyCollection<string> ids, DateTimeOffset now)
    {
        var all = Read();
        var chosen = Pick(all, ids, Improvement.Pending);
        if (chosen.Any(i => i.Cause != Improvement.Instruction)) throw new InvalidOperationException("Only a change to an instruction can be applied.");
        // Try every change first, so that a stale one stops them all before anything is written.
        foreach (var group in chosen.GroupBy(i => i.Skill))
            if (Improvement.Change(Body(group.Key), group.SelectMany(i => i.Edits)) == null)
                throw new InvalidOperationException($"The skill {group.Key} no longer has the text these changes start from. Nothing was applied. Look for improvements again.");
        foreach (var change in chosen)
        {
            var body = Body(change.Skill);
            var written = SkillProposals.Apply(ws, new(change.Skill!, body, Improvement.Change(body, change.Edits)!));
            all[all.IndexOf(change)] = change with { Status = Improvement.Applied, Decided = now, Proposal = written };
            Write(all);
        }
    }

    /// <summary>Whether the skill still has the applied text. The owner can edit the skill or undo a version elsewhere.</summary>
    internal bool InPlace(Improvement change) =>
        FactoryOptimizer.Skills(ws).FirstOrDefault(s => s.Id == change.Skill) is { } skill
        && Improvement.Restore(skill.Profile.Body, change.Edits) != null;

    /// <summary>Take a change that is no longer in the skill off the list. The skill is left alone.</summary>
    internal void Forget(string id, DateTimeOffset now)
    {
        var all = Read();
        var change = Pick(all, [id], Improvement.Applied)[0];
        if (InPlace(change)) throw new InvalidOperationException("The change is still in the skill. Undo it instead.");
        all[all.IndexOf(change)] = change with { Status = Improvement.Undone, Decided = now, Proposal = null };
        Write(all);
    }

    internal void Undo(string id, DateTimeOffset now)
    {
        var all = Read();
        var change = Pick(all, [id], Improvement.Applied)[0];
        try { SkillProposals.Revert(ws, change.Proposal!); }
        catch (InvalidOperationException)
        {
            // The skill was edited since, or another improvement came on top. Take out only this change.
            var body = Body(change.Skill);
            var restored = Improvement.Restore(body, change.Edits)
                ?? throw new InvalidOperationException($"The changed text in {change.Skill} was edited afterwards. Change it in Skills.");
            SkillProposals.Apply(ws, new(change.Skill!, body, restored));
        }
        all[all.IndexOf(change)] = change with { Status = Improvement.Undone, Decided = now, Proposal = null };
        Write(all);
    }
}
