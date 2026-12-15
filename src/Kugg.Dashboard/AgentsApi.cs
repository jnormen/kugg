using System.Text.Json;
using Kugg.Boards;
using Microsoft.AspNetCore.Http;
using YamlDotNet.Core;
using static Kugg.Dashboard.DashboardHttp;

namespace Kugg.Dashboard;

internal sealed class AgentsApi(DashboardContext context, AgentScheduler scheduler, TimeProvider clock, bool local)
{
    private sealed record Request(string Workspace, string? Id = null, string? Revision = null, string? Yaml = null,
        AgentDefinition? Definition = null, string? Markdown = null, string? Run = null, bool Confirm = false, string? Name = null, string? SkillScope = null);

    private WorkspaceInfo Workspace(string? id)
    {
        var ws = context.Index.Workspaces().SingleOrDefault(w => w.Id == id)
            ?? throw new InvalidDataException("Workspace not found.");
        if (ws.RepositoryError != null) throw new InvalidDataException(ws.RepositoryError);
        return ws;
    }

    private static bool Expected(Exception e) => e is InvalidDataException or IOException or UnauthorizedAccessException
        or InvalidOperationException or JsonException or YamlException or ArgumentException;

    internal async Task<(int, string, byte[])> ListAsync(string? workspace, bool setup, CancellationToken token)
    {
        try
        {
            var ws = Workspace(workspace);
            var store = new AgentStore(ws);
            var agents = await Workspaces.ExclusiveAsync(() =>
            {
                List<object> summaries = [];
                foreach (var id in store.Ids())
                {
                    try
                    {
                        var doc = store.Get(id);
                        var state = store.State(id);
                        var stale = doc.Revision != state.Revision;
                        summaries.Add(new { id, doc.Definition.Spec, doc.Revision, stale, next = stale ? null : state.Next,
                            runs = state.Runs.Select(r => new { r.Id, r.Trigger, r.Started, r.Ended, r.Status, proposal = r.Proposal?.Status }) });
                    }
                    catch (Exception e) when (Expected(e)) { summaries.Add(new { id, error = e.Message }); }
                }
                return summaries;
            }, token);
            return Json(new
            {
                agents, folder = store.Folder, local, clis = AgentCli.Supported,
                skillOpt = new { SkillOpt.Installed, version = SkillOpt.Supported, SkillOpt.Latest },
                repositories = setup ? WorkspaceRepos.Of(ws).Where(r => Directory.Exists(r.Path)).Select(r => r.Path) : null,
                skills = setup ? SkillOpt.Skills(ws).Select(s => new { s.Id, s.Scope }) : null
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
            return await Workspaces.ExclusiveAsync(() => Edit(Workspace(input.Workspace), action, input), token);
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

    private (int, string, byte[]) Edit(WorkspaceInfo ws, string action, Request input)
    {
        var store = new AgentStore(ws);
        if (action is "save" or "preview") return Save(ws, store, input, action == "preview");
        var id = input.Id ?? "";
        var saved = store.Get(id);
        if (action == "open") return Open(ws, store, saved);
        if (input.Revision != saved.Revision) return Text(409, "Agent changed. Reload first.");
        switch (action)
        {
            case "delete":
                if (input.Name != saved.Definition.Spec.Name) return Text(409, "Confirm the current agent name.");
                store.Delete(id, input.Revision);
                break;
            case "run":
                return Run(ws, saved, input);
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
            warning = SkillProposals.RestoredByTemplate(ws) ? SkillProposals.TemplateWarning : null,
            runs = store.State(id).Runs.Select(r => new { r.Id, r.Trigger, r.Started, r.Ended, r.Status, r.Report,
                proposal = r.Proposal == null ? null : new { r.Proposal.Skill, r.Proposal.Status, r.Proposal.Base, r.Proposal.Body } }) });
    }

    private (int, string, byte[]) Run(WorkspaceInfo ws, AgentDocument saved, Request input)
    {
        if (saved.Definition.Spec.Task == "skillopt" && !input.Confirm) return Text(400, "Confirm transcript analysis.");
        if (input.SkillScope != null && saved.Definition.Spec.Task == "skillopt" &&
            SkillOpt.Target(ws, saved.Definition.Spec).Scope != input.SkillScope)
            return Text(409, "Skill source changed. Reopen Skills.");
        scheduler.Start(ws, saved, "manual");
        return Json(new { ok = true });
    }

    private (int, string, byte[]) Save(WorkspaceInfo ws, AgentStore store, Request input, bool preview)
    {
        var yaml = input.Yaml ?? input.Definition?.Yaml() ?? "";
        var doc = AgentDocument.Read(yaml, input.Markdown ?? "");
        var spec = doc.Definition.Spec;
        if (preview)
            return Json(new { doc.Definition, doc.Yaml, next = spec.Schedule?.Next(clock.GetUtcNow()) });
        if (input.Id != doc.Definition.Id) return Text(400, "The agent ID cannot change.");
        if (!local && spec.Execution == "local") return Text(400, "Choose a remote runner on this server.");
        var scheduled = spec.Schedule?.Enabled == true;
        if (spec.Task == "skillopt" && (input.Revision == null || scheduled))
        {
            var target = SkillOpt.Target(ws, spec);
            if (input.SkillScope != null && target.Scope != input.SkillScope) return Text(409, "Skill source changed. Reopen Skills.");
        }
        if (scheduled && !input.Confirm) return Text(400, "Confirm unattended execution.");
        if (scheduled && spec.Task == "skillopt" && !SkillOpt.Installed) return Text(400, "Install SkillOpt before scheduling.");
        store.Save(doc, input.Revision, clock.GetUtcNow());
        if (scheduled) scheduler.KeepScheduled();
        return Json(new { doc.Revision });
    }
}
