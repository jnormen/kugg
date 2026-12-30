using System.Text.Json;
using Kugg.Dashboard.Features.Access;
using Kugg.Dashboard.Features.Improvements;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Features.Skills;
using Kugg.Dashboard.Features.WorkspaceFolders;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Processes;
using Microsoft.AspNetCore.Http;
using YamlDotNet.Core;
using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Agents;

internal sealed class AgentsApi(DashboardContext context, AgentScheduler scheduler, TimeProvider clock, bool local, RunnerQueue queue)
{
    private sealed record Request(string Workspace, string? Id = null, string? Revision = null, string? Yaml = null,
        AgentDefinition? Definition = null, string? Markdown = null, string? Run = null, bool Confirm = false, string? Name = null,
        string? SkillScope = null, string? ExpectedRunner = null);

    private WorkspaceInfo Workspace(string? id)
    {
        var ws = context.Index.Workspaces().SingleOrDefault(w => w.Id == id)
            ?? throw new InvalidDataException("Workspace not found.");
        if (ws.RepositoryError != null) throw new InvalidDataException(ws.RepositoryError);
        return ws;
    }

    private static bool Expected(Exception error) => error is InvalidDataException or IOException or UnauthorizedAccessException
        or InvalidOperationException or JsonException or YamlException or ArgumentException;

    private static object Summary(AgentStore store, string id)
    {
        try
        {
            var doc = store.Get(id);
            var state = store.State(id);
            var stale = doc.Revision != state.Revision && (state.Revision != null || doc.Definition.Spec.Schedule?.Enabled == true);
            return new
            {
                id, doc.Definition.Spec, doc.Revision, stale, next = stale ? null : state.Next,
                scheduledRunner = stale ? null : state.ScheduledRunner?.Id,
                runs = state.Runs.Select(r => new { r.Id, r.Trigger, r.Started, r.Ended, r.Status, proposal = r.Proposal?.Status })
            };
        }
        catch (Exception e) when (Expected(e)) { return new { id, error = e.Message }; }
    }

    internal async Task<(int, string, byte[])> ListAsync(string? workspace, bool setup, string? owner, CancellationToken token)
    {
        try
        {
            var ws = Workspace(workspace);
            var store = new AgentStore(ws);
            var agents = await Workspaces.ExclusiveAsync(() => store.Ids().Select(id => Summary(store, id)).ToList(), token);
            var connected = setup ? WorkspaceRepos.Of(ws) : null;
            var runnerRepositories = connected?.Where(r => !RepoAddress.IsCheckoutPath(r.Identity)).Select(r => r.Identity).ToArray();
            var personal = queue.PersonalMachines(ws.Id, owner, runnerRepositories);
            var processes = new ProcessRunner();
            string[] localClis = local ? [.. AgentCli.Supported.Where(cli => processes.Locate(cli) != null)] : [];
            var teamClis = queue.TeamClis(ws.Id);
            var clis = localClis.Union(teamClis).Union(personal.SelectMany(machine => machine.Clis).Where(AgentCli.IsToolId)).ToArray();
            return Json(new
            {
                agents, folder = store.Folder, local,
                localClis, teamClis, clis,
                personal, runnerRepositories,
                skillOpt = new
                {
                    SkillOpt.Installed, version = SkillOpt.Supported, SkillOpt.Latest,
                    sources = RunnerOptimization.Sources.Where(clis.Contains)
                },
                repositories = connected?.Where(r => Directory.Exists(r.Path)).Select(r => r.Path),
                skills = setup ? FactoryOptimizer.Skills(ws).Select(s => new { s.Id, s.Scope }) : null
            });
        }
        catch (Exception e) when (Expected(e)) { return Text(400, e.Message); }
    }

    internal async Task<(int, string, byte[])> ActionAsync(HttpRequest request, string action, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > 524288) return Text(413, "Invalid agent request size.");
        try
        {
            var input = await JsonSerializer.DeserializeAsync<Request>(request.Body, BoardJson.Options, token)
                ?? throw new InvalidDataException("Missing request.");
            if (action is "install" or "check")
            {
                Workspace(input.Workspace);
                return await ToolAsync(action, input, token);
            }
            var owner = SharedIdentity.Starter(request.HttpContext);
            return await Workspaces.ExclusiveAsync(() => Edit(Workspace(input.Workspace), action, input, owner), token);
        }
        catch (Exception e) when (Expected(e)) { return Text(e is InvalidOperationException ? 409 : 400, e.Message); }
        catch (OperationCanceledException) { return Text(408, "Operation cancelled or timed out."); }
    }

    private async Task<(int, string, byte[])> ToolAsync(string action, Request input, CancellationToken token)
    {
        if (action == "check") return Json(new { latest = await SkillOpt.CheckAsync(true, token) });
        if (!local || !input.Confirm) return Text(403, "Confirm installation on a local server.");
        await SkillOpt.InstallAsync(token);
        return Json(new { installed = true });
    }

    private (int, string, byte[]) Edit(WorkspaceInfo ws, string action, Request input, string? owner)
    {
        if (action == "versions") return Json(SkillVersions.List(ws).Select(v =>
            new { v.Id, v.Saved, v.Proposal.Skill, v.Proposal.Body, v.Proposal.Base, v.Undone }));
        if (action == "undo-version")
        {
            if (!input.Confirm || input.Run == null) return Text(400, "Confirm restoring skill instructions.");
            SkillVersions.Undo(ws, input.Run);
            return Json(new { ok = true });
        }
        if (action is "save" or "preview")
        {
            var doc = AgentDocument.Read(input.Yaml ?? input.Definition?.Yaml() ?? "", input.Markdown ?? "");
            if (action == "preview")
                return Json(new { doc.Definition, doc.Yaml, next = doc.Definition.Spec.Schedule?.Next(clock.GetUtcNow()) });
            return Save(ws, doc, input, owner);
        }
        var store = new AgentStore(ws);
        var id = input.Id ?? "";
        var saved = store.Get(id);
        if (action == "open") return Open(ws, store, saved);
        if (input.Revision != saved.Revision) return Text(409, "Agent changed. Reload first.");
        switch (action)
        {
            case "delete":
                if (input.Name != saved.Definition.Spec.Name) return Text(409, "Confirm the current agent name.");
                store.Delete(id, input.Revision);
                WorkspaceActivity.Record(ws, "Agent removed", id);
                break;
            case "run":
                return Run(ws, saved, input, owner);
            case "stop":
                if (store.State(id).Active is not { } current || current.Id != input.Run) return Text(409, "Run has ended.");
                scheduler.Stop(current);
                break;
            case "apply":
                if (!input.Confirm) return Text(400, "Confirm the change to the skill.");
                SkillProposals.Change(ws, id, input.Run ?? "", apply: true);
                break;
            case "revert":
                SkillProposals.Change(ws, id, input.Run ?? "", apply: false);
                break;
            default: return Text(404, "Unknown agent action.");
        }
        return Json(new { ok = true });
    }

    private static (int, string, byte[]) Open(WorkspaceInfo ws, AgentStore store, AgentDocument saved)
    {
        var id = saved.Definition.Id;
        return Json(new { saved.Definition, saved.Yaml, saved.Markdown, saved.Revision,
            warning = SkillProposals.InheritsSkills(ws) ? SkillProposals.TemplateWarning : null,
            runs = store.State(id).Runs.Select(r => new { r.Id, r.Trigger, r.Started, r.Ended, r.Status, r.Report, r.Input,
                proposal = r.Proposal == null ? null : new { r.Proposal.Skill, r.Proposal.Status, r.Proposal.Base, r.Proposal.Body } }) });
    }

    private (int, string, byte[]) Run(WorkspaceInfo ws, AgentDocument saved, Request input, string? owner)
    {
        if (saved.Definition.Spec.Task == "optimize" && !input.Confirm) return Text(400, "Confirm sharing card data and evaluation suggestions.");
        if (saved.Definition.Spec.Task == ImprovementEvidence.Task && !input.Confirm) return Text(400, "Confirm sharing job reports and skill instructions.");
        if (saved.Definition.Spec.Task == "skillopt" && !input.Confirm) return Text(400, "Confirm transcript analysis.");
        if (saved.Definition.Spec.Input != null && !input.Confirm) return Text(400, "Confirm sharing workspace card metrics.");
        if (input.SkillScope != null && saved.Definition.Spec.Task is ("skillopt" or "optimize") &&
            FactoryOptimizer.Target(ws, saved.Definition.Spec).Scope != input.SkillScope)
            return Text(409, "Skill source changed. Reopen Skills.");
        var spec = saved.Definition.Spec;
        if (spec.Execution == "local" && !local) return Text(400, "Edit the agent and select a personal or team runner.");
        scheduler.Start(ws, saved, "manual", ConfirmedTarget(ws, spec, owner, input));
        return Json(new { ok = true });
    }

    private PersonalTarget? ConfirmedTarget(WorkspaceInfo ws, AgentSpec spec, string? owner, Request input)
    {
        var target = queue.BindPersonal(ws.Id, spec, owner);
        if (input.ExpectedRunner != null && target?.Id != input.ExpectedRunner)
            throw new InvalidOperationException("The selected runner changed. Refresh Agents and confirm the machine again.");
        return target;
    }

    private (int, string, byte[]) Save(WorkspaceInfo ws, AgentDocument doc, Request input, string? owner)
    {
        var spec = doc.Definition.Spec;
        if (input.Id != doc.Definition.Id) return Text(400, "The agent ID cannot change.");
        if (!local && spec.Execution == "local") return Text(400, "Choose a remote runner on this server.");
        var scheduled = spec.Schedule?.Enabled == true;
        if (spec.Task is ("skillopt" or "optimize") && (input.Revision == null || scheduled))
        {
            var target = FactoryOptimizer.Target(ws, spec);
            if (input.SkillScope != null && target.Scope != input.SkillScope) return Text(409, "Skill source changed. Reopen Skills.");
        }
        if (scheduled && !input.Confirm) return Text(400, "Confirm unattended execution.");
        if (scheduled && spec is { Task: "skillopt", Execution: "local" } && !SkillOpt.Installed)
            return Text(400, "Install SkillOpt before scheduling.");
        new AgentStore(ws).Save(doc, input.Revision, clock.GetUtcNow(), scheduled ? ConfirmedTarget(ws, spec, owner, input) : null);
        WorkspaceActivity.Record(ws, "Agent saved", doc.Definition.Id);
        if (scheduled) scheduler.KeepScheduled();
        return Json(new { doc.Revision });
    }
}
