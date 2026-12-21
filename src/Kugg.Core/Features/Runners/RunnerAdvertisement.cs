using System.Buffers.Text;
using System.Text.Json;
using Kugg.Features.Boards.Definitions;

namespace Kugg.Features.Runners;

// An unverified token can only narrow what this machine advertises. The server
// authenticates the actual request and enforces every workspace and runner grant.
internal static class RunnerAdvertisement
{
    internal static readonly HttpRequestOptionsKey<RunnerCall> Poll = new("Kugg.RunnerAdvertisement");

    internal static void Narrow(HttpRequestMessage request, RunnerCall poll, string bearer)
    {
        if (bearer.Split('.') is not [_, var payload, _]) return;
        try
        {
            using var claims = JsonDocument.Parse(Base64Url.DecodeFromChars(payload));
            var root = claims.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !Values(root, "roles").Any(role => role is "Kugg.Runner" or "Kugg.TeamRunner")) return;
            var repos = Values(root, "kugg_repository").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var owners = Values(root, "kugg_owner").ToHashSet(StringComparer.Ordinal);
            var scoped = poll with
            {
                Repositories = poll.Repositories?.Where(repos.Contains).ToArray(),
                Owners = poll.Owners?.Where(owners.Contains).ToArray(),
                CheckoutOwners = poll.CheckoutOwners?.Where(pair => repos.Contains(pair.Key) && owners.Contains(pair.Value))
                    .ToDictionary()
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(scoped, BoardJson.Options);
            request.Content?.Dispose();
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            // Opaque credentials have no discoverable claims. Preserve normal polling.
        }
    }

    private static IEnumerable<string> Values(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var value)) yield break;
        if (value.ValueKind == JsonValueKind.String) yield return value.GetString()!;
        if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String) yield return item.GetString()!;
    }
}
