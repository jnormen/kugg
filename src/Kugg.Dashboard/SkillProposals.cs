using System.ComponentModel;
using Kugg.Boards;
using ModelContextProtocol.Server;

namespace Kugg.Dashboard;

/// <summary>What an optimizer run suggests for one skill: the instructions it started from and the
/// instructions it proposes. Applying writes the workspace's own copy of the skill and remembers
/// what was there, so the change can be undone.</summary>
/// <param name="Base">The skill's instructions when the run read them.</param>
/// <param name="Body">The instructions the run proposes.</param>
/// <param name="Previous">The workspace copy as it was before applying, or null when applying made it.</param>
/// <param name="Written">The file as applying wrote it: undoing leaves a later edit alone.</param>
internal sealed record SkillProposal(string Skill, string Base, string Body, string Status = SkillProposal.Pending,
    string? Previous = null, string? Written = null)
{
    internal const string Pending = "pending";
    internal const string Applied = "applied";
}

internal static class SkillProposals
{
    private const string SkillFile = "SKILL.md";

    private static string Normal(string text) => text.ReplaceLineEndings("\n").Trim();

    private static string WorkspaceFile(WorkspaceInfo ws, string skill) =>
        ConfinedFile.ResolveTarget(Workspaces.SkillsFolder(ws), skill + "/" + SkillFile)
            ?? throw new InvalidDataException("Invalid skill path.");

    internal const string TemplateWarning = "Every board in this workspace inherits its template. The next template update restores the packaged skills and replaces this change. Turn off Inherit template updates for a board to keep it.";

    /// <summary>True when a template update would put the packaged skills back: a workspace whose
    /// boards all inherit has no instructions of its own to keep.</summary>
    internal static bool RestoredByTemplate(WorkspaceInfo ws)
    {
        try
        {
            if (Workspaces.Settings(ws).Mode != Workspaces.FollowTemplateMode) return false;
            var inherited = Workspaces.Inheritance(ws);
            return Workspaces.ListedBoards(ws.Folder).All(inherited.ContainsKey);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or YamlDotNet.Core.YamlException) { return false; }
    }

    /// <summary>Write the proposed instructions to the workspace's copy of the skill. The header
    /// (access, tools, models) stays as it is: an optimizer never sees or changes it.</summary>
    internal static SkillProposal Apply(WorkspaceInfo ws, SkillProposal proposal)
    {
        if (proposal.Status != SkillProposal.Pending) throw new InvalidOperationException("This suggestion is already applied.");
        var current = SkillOpt.Skills(ws).FirstOrDefault(s => s.Id == proposal.Skill)
            ?? throw new InvalidOperationException($"The skill {proposal.Skill} no longer exists.");
        if (Normal(current.Profile.Body) != Normal(proposal.Base))
            throw new InvalidOperationException("The skill changed after this suggestion was made. Run the optimizer again.");
        var raw = File.ReadAllText(current.SkillFile);
        var (header, _) = FrontMatter.Split(raw);
        var body = Normal(proposal.Body) + "\n";
        var content = header == null ? body : $"---\n{header}\n---\n\n{body}";
        SkillProfile.Parse(content);

        var file = WorkspaceFile(ws, proposal.Skill);
        var own = current.Scope == SkillCatalog.WorkspaceScope;
        if (!own)
        {
            if (File.Exists(file)) throw new InvalidOperationException("The workspace copy of this skill cannot be read. Mend it under Settings › Skills first.");
            // A skill keeps the files it refers to beside it: the copy needs them too.
            CopyFolder(current.Directory, Path.GetDirectoryName(file)!);
        }
        AtomicFile.Write(file, content);
        return proposal with { Status = SkillProposal.Applied, Previous = own ? raw : null, Written = content };
    }

    /// <summary>Put the workspace's skill back as it was before the suggestion was applied.</summary>
    internal static SkillProposal Revert(WorkspaceInfo ws, SkillProposal proposal)
    {
        if (proposal.Status != SkillProposal.Applied) throw new InvalidOperationException("This suggestion is not applied.");
        var file = WorkspaceFile(ws, proposal.Skill);
        if (!File.Exists(file) || File.ReadAllText(file) != proposal.Written)
            throw new InvalidOperationException("The skill was edited after this suggestion was applied. Change it under Settings › Skills.");
        if (proposal.Previous != null) AtomicFile.Write(file, proposal.Previous);
        else
        {
            var folder = Path.GetDirectoryName(file)!;
            var origin = SkillCatalog.ReadRoot(HomeLayout.Skills, SkillCatalog.GlobalScope).FirstOrDefault(s => s.Id == proposal.Skill)?.Directory;
            foreach (var extra in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(folder, extra);
                if (relative == SkillFile) continue;
                var source = origin == null ? null : Path.Combine(origin, relative);
                if (source == null || !File.Exists(source) || !File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(extra)))
                    throw new InvalidOperationException("The workspace copy of this skill holds files of its own. Remove the copy under Settings › Skills.");
            }
            Directory.Delete(folder, recursive: true);
            var parent = Path.GetDirectoryName(folder);
            if (parent != null && !WorkspaceRepos.SamePath(parent, Workspaces.SkillsFolder(ws)) && !Directory.EnumerateFileSystemEntries(parent).Any())
                Directory.Delete(parent);
        }
        return proposal with { Status = SkillProposal.Pending, Previous = null, Written = null };
    }

    /// <summary>Apply or undo the suggestion of one run and record it on the run. The caller holds
    /// <see cref="Workspaces.Exclusive"/>.</summary>
    internal static AgentRun Change(WorkspaceInfo ws, string agent, string run, bool apply)
    {
        var store = new AgentStore(ws);
        var state = store.State(agent);
        var at = state.Runs.FindIndex(r => r.Id == run);
        if (at < 0 || state.Runs[at].Proposal is not { } proposal)
            throw new InvalidOperationException("This run has no suggestion to apply.");
        state.Runs[at] = state.Runs[at] with { Proposal = apply ? Apply(ws, proposal) : Revert(ws, proposal) };
        store.Write(agent, state);
        return state.Runs[at];
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(from, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.'))) continue;
            var target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: false);
        }
        Directory.CreateDirectory(to);
    }
}

/// <summary>Optimizer suggestions over MCP: read what a run proposes for a skill, apply it to the
/// workspace's copy after the owner agrees, and undo it.</summary>
[McpServerToolType]
internal sealed class SkillProposalTools(BoardIndex index)
{
    [McpServerTool(Name = "list_skill_proposals", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The suggestions optimizer runs have made for skills in a workspace, newest first: the agent and run that made it, the skill, whether it is pending or applied, the run's report with scores and proposed edits, and the full proposed instructions, and a warning when a template update would replace an applied suggestion. Show the person the report and any warning before applying anything.")]
    public IReadOnlyList<SkillProposalSummary> ListSkillProposals(
        [Description("The workspace's ID from list_workspaces.")] string workspace) =>
        McpErrors.Explained(() =>
        {
            var ws = Find(workspace);
            using var hold = Workspaces.Exclusive();
            var store = new AgentStore(ws);
            return (IReadOnlyList<SkillProposalSummary>)[.. store.Ids().SelectMany(id =>
            {
                AgentState state;
                string name;
                try { (state, name) = (store.State(id), store.Get(id).Definition.Spec.Name); }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or YamlDotNet.Core.YamlException) { return []; }
                return state.Runs.Where(r => r.Proposal != null).Select(r => new SkillProposalSummary(
                    id, name, r.Id, r.Proposal!.Skill, r.Proposal.Status, r.Started, r.Report ?? "", r.Proposal.Body, Warning(ws)));
            }).OrderByDescending(p => p.Started)];
        });

    [McpServerTool(Name = "apply_skill_proposal", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Write a pending optimizer suggestion to the workspace's own copy of the skill. Call this only after the person has read the suggestion and explicitly agreed. The skill's header (access, tools, models) is kept. Global skills and other workspaces are not changed. revert_skill_proposal undoes it.")]
    public SkillProposalSummary ApplySkillProposal(
        [Description("The workspace's ID from list_workspaces.")] string workspace,
        [Description("The agent's ID from list_skill_proposals.")] string agent,
        [Description("The run's ID from list_skill_proposals.")] string run) => Change(workspace, agent, run, apply: true);

    [McpServerTool(Name = "revert_skill_proposal", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Undo an applied optimizer suggestion: the workspace's skill goes back to what it was before. Refused when the skill was edited after the suggestion was applied.")]
    public SkillProposalSummary RevertSkillProposal(
        [Description("The workspace's ID from list_workspaces.")] string workspace,
        [Description("The agent's ID from list_skill_proposals.")] string agent,
        [Description("The run's ID from list_skill_proposals.")] string run) => Change(workspace, agent, run, apply: false);

    private SkillProposalSummary Change(string workspace, string agent, string run, bool apply) =>
        McpErrors.Explained(() =>
        {
            var ws = Find(workspace);
            using var hold = Workspaces.Exclusive();
            var name = new AgentStore(ws).Get(agent).Definition.Spec.Name;
            var changed = SkillProposals.Change(ws, agent, run, apply);
            return new SkillProposalSummary(agent, name, changed.Id, changed.Proposal!.Skill, changed.Proposal.Status,
                changed.Started, changed.Report ?? "", changed.Proposal.Body, Warning(ws));
        });

    private static string? Warning(WorkspaceInfo ws) => SkillProposals.RestoredByTemplate(ws) ? SkillProposals.TemplateWarning : null;

    private WorkspaceInfo Find(string workspace)
    {
        var ws = index.Workspaces().SingleOrDefault(w => w.Id == workspace)
            ?? throw new InvalidDataException($"Workspace '{workspace}' not found. Call list_workspaces.");
        return ws.RepositoryError == null ? ws : throw new InvalidDataException(ws.RepositoryError);
    }
}

internal sealed record SkillProposalSummary(string Agent, string AgentName, string Run, string Skill, string Status,
    DateTimeOffset Started, string Report, string ProposedInstructions, string? Warning);
