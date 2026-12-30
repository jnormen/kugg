using System.Text.Json;
using Kugg.Dashboard.Features.Agents;
using Kugg.Dashboard.Features.Skills;
using Kugg.Dashboard.Features.WorkspaceFolders;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.WorkspaceFolders;
using Microsoft.AspNetCore.Http;
using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Improvements;

internal sealed class ImprovementsApi(DashboardContext context, TimeProvider clock)
{
    private sealed record Request(string Workspace, string[]? Ids, bool Confirm = false);

    private WorkspaceInfo Workspace(string? id)
    {
        var ws = context.Index.Workspaces().SingleOrDefault(w => w.Id == id) ?? throw new InvalidDataException("Workspace not found.");
        return ws.RepositoryError == null ? ws : throw new InvalidDataException(ws.RepositoryError);
    }

    private static bool Expected(Exception error) => error is InvalidDataException or IOException or UnauthorizedAccessException
        or InvalidOperationException or JsonException or ArgumentException or YamlDotNet.Core.YamlException;

    internal async Task<(int, string, byte[])> ListAsync(string? workspace, CancellationToken token)
    {
        try
        {
            var ws = Workspace(workspace);
            var (all, changed, run) = await Workspaces.ExclusiveAsync(() =>
            {
                var store = new ImprovementStore(ws);
                var saved = store.Read();
                return (saved, saved.Where(i => i.Status == Improvement.Applied && !store.InPlace(i)).Select(i => i.Id).ToHashSet(), LastRun(ws));
            }, token);
            var jobs = all.Any(i => i.Status == Improvement.Applied)
                ? (await ImprovementEvidence.FinishedAsync(ws, token)).Select(c => (c.Card.Job, c.Good)).ToArray() : [];
            return Json(new
            {
                run,
                warning = SkillProposals.InheritsSkills(ws) ? SkillProposals.TemplateWarning : null,
                pending = all.Where(i => i.Status == Improvement.Pending).Select(i =>
                    new { i.Id, i.Title, i.Why, i.Cause, i.Skill, i.Seen, i.Of, i.Edits, i.Advice, i.Weakens }),
                applied = all.Where(i => i.Status == Improvement.Applied).OrderByDescending(i => i.Decided).Select(i =>
                    new { i.Id, i.Title, i.Skill, i.Decided, i.Edits, changed = changed.Contains(i.Id), effect = ImprovementEffect.Measure(i, jobs), fewest = ImprovementEffect.Fewest })
            });
        }
        catch (Exception e) when (Expected(e)) { return Text(400, e.Message); }
    }

    private static object? LastRun(WorkspaceInfo ws)
    {
        var agents = new AgentStore(ws);
        return agents.Ids().Contains(ImprovementEvidence.Agent) && agents.State(ImprovementEvidence.Agent).Runs.FirstOrDefault() is { } run
            ? new { run.Status, run.Started, run.Ended, run.Report } : null;
    }

    internal async Task<(int, string, byte[])> ActionAsync(HttpRequest request, string action, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > 16384) return Text(413, "Invalid request size.");
        try
        {
            var input = await JsonSerializer.DeserializeAsync<Request>(request.Body, BoardJson.Options, token) ?? throw new InvalidDataException("Missing request.");
            if (input.Ids is not { Length: > 0 and <= 20 } ids) return Text(400, "Choose at least one suggestion.");
            return await Workspaces.ExclusiveAsync(() => Edit(Workspace(input.Workspace), action, ids, input.Confirm), token);
        }
        catch (Exception e) when (Expected(e)) { return Text(e is InvalidOperationException ? 409 : 400, e.Message); }
    }

    private (int, string, byte[]) Edit(WorkspaceInfo ws, string action, string[] ids, bool confirm)
    {
        var store = new ImprovementStore(ws);
        var now = clock.GetUtcNow();
        switch (action)
        {
            case "apply" when !confirm: return Text(400, "Confirm the change to the skill.");
            case "apply": store.Apply(ids, now); break;
            case "dismiss": store.Dismiss(ids, now); break;
            case "undo" when ids.Length == 1: store.Undo(ids[0], now); break;
            case "forget" when ids.Length == 1: store.Forget(ids[0], now); break;
            default: return Text(404, "Unknown action.");
        }
        return Json(new { ok = true });
    }
}
