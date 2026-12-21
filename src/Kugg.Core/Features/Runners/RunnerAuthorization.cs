using System.Net.Http.Json;
using System.Text.Json;
using System.Text;
using Kugg.Features.Boards.Definitions;

namespace Kugg.Features.Runners;

/// <summary>A deterministic tool confirms the runner's lease before an irreversible remote operation.</summary>
internal sealed record RunnerAuthorization(string Server, RunnerCall Call)
{
    internal const string FileName = ".runner-authorization.json";

    internal static async Task DemandAsync(string directory, CancellationToken token)
    {
        var path = Path.Combine(directory, FileName);
        if (!File.Exists(path)) throw new InvalidOperationException("The runner has no current authorization for this remote operation. Resume the card through a runner.");
        var authorization = JsonSerializer.Deserialize<RunnerAuthorization>(await File.ReadAllTextAsync(path, token), BoardJson.Options)
            ?? throw new InvalidOperationException("The runner authorization is missing.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var content = new StringContent(JsonSerializer.Serialize(authorization.Call, BoardJson.Options), Encoding.UTF8, "application/json");
        using var http = ServerAccess.CreateClient(new Uri(authorization.Server));
        using var response = await http.PostAsync(authorization.Server + "api/runner/pulse", content, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (await response.Content.ReadFromJsonAsync<PulseAnswer>(BoardJson.Options, timeout.Token) is not { Stop: false })
            throw new InvalidOperationException("The card was stopped before the remote operation.");
    }
}
