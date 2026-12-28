using System.Text.Json;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Harnesses;
using Kugg.Features.WorkspaceFolders;
using Microsoft.AspNetCore.Http;
using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Harnesses;

internal sealed class HarnessesApi(DashboardContext context, string file, RunnerQueue runners)
{
    private static readonly Lock Gate = new();

    private sealed record Request(string Harness);

    /// <summary>A step or member of a published board that pins a harness.</summary>
    private sealed record Pin(string Workspace, string Board, string Step, string? Member, string Harness);

    internal (int, string, byte[]) List()
    {
        HarnessSettings settings;
        try
        {
            lock (Gate) settings = HarnessSettings.Load(file);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return Text(500, e.Message); }
        return Json(View(settings));
    }

    internal async Task<(int, string, byte[])> ActionAsync(HttpRequest request, string action, CancellationToken token)
    {
        // The list is shared by every workspace on the server, so one team cannot change it for the others.
        if (context.Index.VisibleWorkspaces != null) return Text(403, "Managing harnesses requires an administrator.");
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > 4096) return Text(413, "Invalid harness request size.");
        HarnessSettings saved;
        try
        {
            var input = await JsonSerializer.DeserializeAsync<Request>(request.Body, BoardJson.Options, token)
                ?? throw new InvalidDataException("Missing request.");
            lock (Gate)
            {
                var settings = HarnessSettings.Load(file);
                var next = action switch
                {
                    "add" => settings.Add(input.Harness),
                    "remove" => settings.Remove(input.Harness),
                    _ => throw new InvalidDataException("Unknown harness action."),
                };
                next.Save(file);
                saved = next;
            }
        }
        catch (Exception e) when (e is InvalidDataException or JsonException) { return Text(400, e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Text(500, e.Message); }
        return Json(View(saved));
    }

    private IEnumerable<Pin> Pins() =>
        from workspace in context.Index.Workspaces()
        from key in Workspaces.Boards(workspace)
        let definition = TryLoad(Workspaces.BoardFolder(workspace, key))
        where definition != null
        from step in definition.Steps.Values
        from pin in StepPins(step)
        select new Pin(workspace.Name, definition.Board.Name, step.Name, pin.Member, pin.Harness);

    private static IEnumerable<(string? Member, string Harness)> StepPins(StepDefinition step)
    {
        if (step.Harness is { } harness) yield return (null, harness);
        foreach (var member in step.Agents)
            if (member.Harness is { } own) yield return (member.Id, own);
    }

    /// <summary>A board that does not load pins nothing here; the board editor shows its error.</summary>
    private static BoardDefinition? TryLoad(string folder)
    {
        try { return BoardDefinition.Load(folder); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or YamlDotNet.Core.YamlException) { return null; }
    }

    /// <summary>The models come from what online runners report, so a server without agent CLIs still lists them.</summary>
    private object View(HarnessSettings settings)
    {
        var reports = runners.HarnessReports();
        var pins = Pins().ToList();
        return new
        {
            harnesses = AgentCli.Supported.Select(id => new
            {
                id, label = AgentCli.Label(id), added = settings.Added.Contains(id),
                models = HarnessReport.Offered(id, reports, includeAliases: true),
                modelChoices = reports.Any(r => r.TryGetValue(id, out var h) && h.Aliases is { Count: > 0 })
                    ? HarnessReport.Offered(id, reports) : null,
                login = AgentCli.LoginCommand(id),
                usedBy = pins.Where(pin => pin.Harness == id).Select(pin => new { pin.Workspace, pin.Board, pin.Step, pin.Member }),
            }),
        };
    }
}
