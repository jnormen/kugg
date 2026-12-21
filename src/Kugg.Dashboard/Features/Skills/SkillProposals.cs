using System.ComponentModel;
using Kugg.Dashboard.Features.Agents;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Infrastructure.Mcp;
using Kugg.Features.Memory;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using ModelContextProtocol.Server;

namespace Kugg.Dashboard.Features.Skills;

/// <summary>What an optimizer run suggests for one skill: the instructions it started from and the
/// instructions it proposes. Applying writes the workspace's own copy of the skill and remembers
/// what was there, so the change can be undone.</summary>
/// <param name="Base">The skill's instructions when the run read them.</param>
/// <param name="Body">The instructions the run proposes.</param>
/// <param name="Previous">The workspace copy as it was before applying, or null when applying made it.</param>
/// <param name="Written">The file as applying wrote it: undoing leaves a later edit alone.</param>
internal sealed record SkillProposal(string Skill, string Base, string Body, string Status = SkillProposal.Pending,
    string? Previous = null, string? Written = null, string? VersionId = null)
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

    internal const string TemplateWarning = "The next template update will keep your edited file. You will need to merge future changes to that file yourself.";

    internal static bool InheritsSkills(WorkspaceInfo ws)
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
    internal static SkillProposal Apply(WorkspaceInfo ws, SkillProposal proposal, string? agent = null, string? run = null)
    {
        if (proposal.Status != SkillProposal.Pending) throw new InvalidOperationException("This suggestion is already applied.");
        var current = FactoryOptimizer.Skills(ws).FirstOrDefault(s => s.Id == proposal.Skill)
            ?? throw new InvalidOperationException($"The skill {proposal.Skill} no longer exists.");
        if (Normal(current.Profile.Body) != Normal(proposal.Base))
            throw new InvalidOperationException("The skill changed after this suggestion was made. Run the optimizer again.");
        var raw = File.ReadAllText(current.SkillFile);
        var (header, _) = FrontMatter.Split(raw);
        var body = Normal(proposal.Body) + "\n";
        // A leading BOM would be consumed when the workspace reads SKILL.md again.
        if (header == null && FrontMatter.Split(body.TrimStart('\uFEFF')).Yaml != null)
            throw new InvalidOperationException("An optimizer may change instructions only. The suggestion adds a skill header.");
        var content = header == null ? body : $"---\n{header}\n---\n\n{body}";
        SkillProfile.Parse(content);

        var file = WorkspaceFile(ws, proposal.Skill);
        var own = current.Scope == SkillCatalog.WorkspaceScope;
        if (!own)
        {
            if (File.Exists(file)) throw new InvalidOperationException("The workspace copy of this skill cannot be read. Mend it in Skills first.");
            // A skill keeps the files it refers to beside it: the copy needs them too.
            CopyFolder(current.Directory, Path.GetDirectoryName(file)!);
        }
        var applied = proposal with { Status = SkillProposal.Applied, Previous = own ? raw : null, Written = content };
        if (agent != null && run != null)
        {
            var id = Guid.NewGuid().ToString("N");
            applied = applied with { VersionId = id };
            new SkillVersions(id, DateTimeOffset.UtcNow, agent, run, applied).Save(ws);
        }
        AtomicFile.Write(file, content);
        return applied;
    }

    /// <summary>Put the workspace's skill back as it was before the suggestion was applied.</summary>
    internal static SkillProposal Revert(WorkspaceInfo ws, SkillProposal proposal)
    {
        if (proposal.Status != SkillProposal.Applied) throw new InvalidOperationException("This suggestion is not applied.");
        var file = WorkspaceFile(ws, proposal.Skill);
        if (!File.Exists(file) || File.ReadAllText(file) != proposal.Written)
            throw new InvalidOperationException("The skill was edited after this suggestion was applied. Change it in Skills.");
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
                    throw new InvalidOperationException("The workspace copy of this skill holds files of its own. Remove the copy in Skills.");
            }
            Directory.Delete(folder, recursive: true);
            var parent = Path.GetDirectoryName(folder);
            if (parent != null && !WorkspaceRepos.SamePath(parent, Workspaces.SkillsFolder(ws)) && !Directory.EnumerateFileSystemEntries(parent).Any())
                Directory.Delete(parent);
        }
        return proposal with { Status = SkillProposal.Pending, Previous = null, Written = null, VersionId = null };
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
        state.Runs[at] = state.Runs[at] with { Proposal = apply ? Apply(ws, proposal, agent, run) : Revert(ws, proposal) };
        if (!apply && proposal.VersionId is { } version) SkillVersions.MarkUndone(ws, version);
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
internal sealed class SkillProposalTools(BoardIndex index, AgentHost host)
{
    private const string CardConsent = "Confirm sharing the skill instructions, assigned card metrics, evaluation scores and suggested improvements with the runner and model provider. A model call can cost money.";
    private const string Consent = "Tell the person first: SkillOpt reads up to five of their recent CLI sessions in this repository from the last 72 hours and may send excerpts, project context and the skill's instructions to the model provider, and the run makes several model calls that can cost money. Call again with confirmed: true after they agree.";

    [McpServerTool(Name = "optimize_skill", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Kugg proposes revised skill instructions using matching factory cards, metrics and evaluation feedback by default. Requires consent before sending data to the runner and model provider. For optional SkillOpt sessions specify a transcript source. Follow with get_skill_optimization and review the proposal before applying it.")]
    public SkillOptimization OptimizeSkill(
        [Description("The workspace's ID from list_workspaces.")] string workspace,
        [Description("The skill's ID, for example workflow/spec.")] string skill,
        [Description("The adapter offered by the chosen runner.")] string cli,
        [Description("True after consent to the selected data source and model costs.")] bool confirmed = false,
        [Description("The repository whose sessions are read: its name or path from list_workspaces. Leave out when the workspace has one.")] string? repository = null,
        [Description("Use cards by default. Select claude or codex only for optional SkillOpt transcript analysis.")] string? source = null,
        [Description("The model to evaluate with. Leave out for the runner default.")] string? model = null,
        [Description("Optional personal runner ID for a server with external runners.")] string? runner = null) =>
        McpErrors.Explained(() =>
        {
            var ws = Find(workspace);
            if (source is null or "cards")
            {
                if (!confirmed) throw new InvalidOperationException(CardConsent);
                if (repository != null) throw new InvalidDataException("Card analysis uses this workspace. Omit repository or specify a SkillOpt transcript source.");
                var key = "cards-" + System.Text.RegularExpressions.Regex.Replace(skill.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
                if (key.Length > 63) key = key[..63].TrimEnd('-');
                var native = new AgentSpec("Optimize " + skill, host.Local && runner == null ? "local" : "personal", cli,
                    string.IsNullOrWhiteSpace(model) ? "automatic" : model, "optimize", Skill: skill, Runner: runner);
                var doc = AgentDocument.Read(new AgentDefinition("Agent", key, native).Yaml(), "");
                var target = host.Queue.BindPersonal(ws.Id, native, host.Owner());
                using var writer = Workspaces.Exclusive();
                FactoryOptimizer.Target(ws, skill);
                var agents = new AgentStore(ws);
                SaveManualOptimizer(agents, doc, host.Clock.GetUtcNow());
                host.Scheduler().Start(ws, doc, "mcp", target);
                return Describe(ws, key, agents.State(key).Runs[0]);
            }
            if (!host.Local || runner != null) throw new InvalidOperationException("Use Agents to select a runner for optional SkillOpt sessions.");
            if (!SkillOpt.Installed) throw new InvalidOperationException("SkillOpt is not installed on the dashboard host. Run 'kugg skillopt install', or choose Install SkillOpt under Agents.");
            if (!confirmed) throw new InvalidOperationException(Consent);
            var present = WorkspaceRepos.Of(ws).Where(r => Directory.Exists(r.Path)).ToList();
            var checkout = repository == null
                ? present.Count == 1 ? present[0] : throw new InvalidDataException("Name the repository: " + string.Join(", ", present.Select(r => r.Name)) + ".")
                : present.FirstOrDefault(r => r.Path == repository || r.Identity == repository
                    || string.Equals(r.Name, repository, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileName(r.Path), repository, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"Repository '{repository}' is not attached to this workspace on this machine.");
            var id = "optimize-" + System.Text.RegularExpressions.Regex.Replace(skill.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            if (id.Length > 63) id = id[..63].TrimEnd('-');
            var spec = new AgentSpec("Optimize " + skill, "local", cli, string.IsNullOrWhiteSpace(model) ? "automatic" : model,
                "skillopt", Repository: checkout.Path, Skill: skill, Source: source);
            var document = AgentDocument.Read(new AgentDefinition("Agent", id, spec).Yaml(), "");
            SkillOpt.Target(ws, spec);

            using var hold = Workspaces.Exclusive();
            var store = new AgentStore(ws);
            SaveManualOptimizer(store, document, host.Clock.GetUtcNow());
            host.Scheduler().Start(ws, document, "mcp");
            return Describe(ws, id, store.State(id).Runs[0]);
        });

    // An MCP request may change the CLI or model of a local one-off optimizer.
    // The same generated ID can also belong to a user-configured agent.
    internal static void SaveManualOptimizer(AgentStore store, AgentDocument document, DateTimeOffset now)
    {
        var id = document.Definition.Id;
        var existing = store.Ids().Contains(id) ? store.Get(id) : null;
        if (existing?.Revision == document.Revision) return;
        if (existing?.Definition.Spec is { } saved && (saved.Skill != document.Definition.Spec.Skill ||
            saved.Schedule != null || saved.Task != document.Definition.Spec.Task || saved.Execution != "local" ||
            document.Definition.Spec.Execution != "local"))
            throw new InvalidOperationException($"Agent {id} has a separate configuration. Run it from Agents or use a different agent ID.");
        store.Save(document, existing?.Revision, now);
    }

    [McpServerTool(Name = "get_skill_optimization", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Follow an optimizer run: waits until it ends or the window elapses, then returns its status, its report with scores and proposed edits, and its suggestion when it made one. While status is running or queued, call again. Show a suggestion and any warning to the person before apply_skill_proposal.")]
    public Task<SkillOptimization> GetSkillOptimization(
        [Description("The workspace's ID from list_workspaces.")] string workspace,
        [Description("The agent's ID from optimize_skill.")] string agent,
        [Description("The run's ID from optimize_skill.")] string run,
        [Description("Maximum seconds to wait for the run to end (0-50, default 40).")] int seconds = 40,
        CancellationToken token = default) =>
        McpErrors.ExplainedAsync(async () =>
        {
            var ws = Find(workspace);
            var until = host.Clock.GetUtcNow() + TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 50));
            while (true)
            {
                var current = await Workspaces.ExclusiveAsync(() =>
                    new AgentStore(ws).State(agent).Runs.FirstOrDefault(r => r.Id == run)
                        ?? throw new InvalidOperationException("This run is no longer in the agent's history."), token);
                if (current.Ended != null || host.Clock.GetUtcNow() >= until) return Describe(ws, agent, current);
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
        });

    private static SkillOptimization Describe(WorkspaceInfo ws, string agent, AgentRun run) => new(agent, run.Id, run.Status,
        run.Ended != null, run.Report, run.Proposal?.Skill, run.Proposal?.Status, run.Proposal?.Body,
        run.Proposal == null ? null : Warning(ws));

    [McpServerTool(Name = "list_skill_proposals", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("List workspace skill suggestions from optimizer runs, newest first. Each includes the agent, run, skill, status, report, proposed instructions and any notice about merging future template changes. Show the person the report and any notice before applying anything.")]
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

    private static string? Warning(WorkspaceInfo ws) => SkillProposals.InheritsSkills(ws) ? SkillProposals.TemplateWarning : null;

    private WorkspaceInfo Find(string workspace)
    {
        var ws = index.Workspaces().SingleOrDefault(w => w.Id == workspace)
            ?? throw new InvalidDataException($"Workspace '{workspace}' not found. Call list_workspaces.");
        return ws.RepositoryError == null ? ws : throw new InvalidDataException(ws.RepositoryError);
    }
}

/// <summary>What the MCP tools need of the server that runs standalone agents.</summary>
internal sealed record AgentHost(Func<AgentScheduler> Scheduler, bool Local, TimeProvider Clock, RunnerQueue Queue, Func<string?> Owner);

internal sealed record SkillOptimization(string Agent, string Run, string Status, bool Ended, string? Report,
    string? Skill, string? ProposalStatus, string? ProposedInstructions, string? Warning);

internal sealed record SkillProposalSummary(string Agent, string AgentName, string Run, string Skill, string Status,
    DateTimeOffset Started, string Report, string ProposedInstructions, string? Warning);
