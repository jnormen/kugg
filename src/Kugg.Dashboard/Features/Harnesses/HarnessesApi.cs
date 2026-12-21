using System.Text.Json;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Harnesses;
using Microsoft.AspNetCore.Http;
using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Harnesses;

internal sealed class HarnessesApi(DashboardContext context, string file, AgentModels models)
{
    private static readonly Lock Gate = new();

    private sealed record Request(string Harness);

    internal async Task<(int, string, byte[])> ListAsync(CancellationToken token)
    {
        HarnessSettings settings;
        try
        {
            lock (Gate) settings = HarnessSettings.Load(file);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return Text(500, e.Message); }
        return Json(await ViewAsync(settings, token));
    }

    internal async Task<(int, string, byte[])> ActionAsync(HttpRequest request, string action, CancellationToken token)
    {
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
        return Json(await ViewAsync(saved, token));
    }

    /// <summary>Automatic first, then the models each CLI lists on this machine.</summary>
    private async Task<object> ViewAsync(HarnessSettings settings, CancellationToken token)
    {
        var offered = await Task.WhenAll(AgentCli.Supported.Select(id => models.ListAsync(id, token)));
        return new
        {
            harnesses = AgentCli.Supported.Select((id, i) => new
            {
                id, label = AgentCli.Label(id), added = settings.Added.Contains(id),
                models = (string[])[BoardDefinition.AutomaticModel, .. offered[i]],
            }),
        };
    }
}
