using System.Text.Json;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Harnesses;
using Microsoft.AspNetCore.Http;
using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Harnesses;

internal sealed class HarnessesApi(DashboardContext context, string file)
{
    private static readonly Lock Gate = new();

    private sealed record Request(string Harness, string? Model = null);

    internal (int, string, byte[]) List()
    {
        try
        {
            lock (Gate) return Json(View(HarnessSettings.Load(file)));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return Text(500, e.Message); }
    }

    internal async Task<(int, string, byte[])> ActionAsync(HttpRequest request, string action, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > 4096) return Text(413, "Invalid harness request size.");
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
                    "add-model" => settings.AddModel(input.Harness, input.Model ?? ""),
                    "remove-model" => settings.RemoveModel(input.Harness, input.Model ?? ""),
                    _ => throw new InvalidDataException("Unknown harness action."),
                };
                next.Save(file);
                return Json(View(next));
            }
        }
        catch (Exception e) when (e is InvalidDataException or JsonException) { return Text(400, e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Text(500, e.Message); }
    }

    private static object View(HarnessSettings settings) => new
    {
        harnesses = AgentCli.Supported.Select(id => new
        {
            id, label = AgentCli.Label(id), added = settings.Added.Contains(id),
            models = settings.ModelsOf(id), own = settings.OwnModels(id),
        }),
    };
}
