using System.Text;
using System.Text.Json;
using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Processes;

namespace Kugg.Features.Agents;

/// <summary>Configuration help lists possible IDs, including models the account cannot run.
/// Read the signed-in SDK catalog only when native Auto would reject an effort flag.</summary>
internal static class CopilotModels
{
    internal static async Task<IReadOnlyList<string>> ForEffortAsync(ProcessRunner runner, string effort, CancellationToken token)
    {
        const string request = """{"jsonrpc":"2.0","id":1,"method":"models.list","params":{}}""";
        // CaptureAsync appends a newline. Count it in the JSON-RPC payload.
        var length = Encoding.UTF8.GetByteCount(request + Environment.NewLine);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var result = await runner.CaptureAsync("copilot", "--headless --no-auto-update --stdio",
                Path.GetTempPath(), limit.Token, maxCharsPerStream: 1024 * 1024, outputEncoding: Encoding.UTF8,
                unset: AgentCli.PrivateVariables(), inputLine: $"Content-Length: {length}\r\n\r\n{request}");
            var frame = result.Output.Split("\r\n\r\n", 2);
            if (result.Succeeded && frame.Length == 2 &&
                frame[0] == $"Content-Length: {Encoding.UTF8.GetByteCount(frame[1])}")
                return Supporting(frame[1], effort);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (IOException) { }
        return [];
    }

    internal static IReadOnlyList<string> Supporting(string json, string effort)
    {
        try
        {
            var root = JsonElement.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (!root.TryGetProperty("id", out var id) || id.GetInt32() != 1 ||
                !root.TryGetProperty("result", out var result) || !result.TryGetProperty("models", out var models)) return [];
            List<string> available = [];
            foreach (var model in models.EnumerateArray())
            {
                if (model.TryGetProperty("policy", out var policy) &&
                    (!policy.TryGetProperty("state", out var state) || !state.ValueEquals("enabled"))) continue;
                if (model.TryGetProperty("id", out var value) && value.GetString() is { } name &&
                    BoardDefinition.ModelId(name) && !BoardDefinition.IsAutomaticModel(name) &&
                    model.TryGetProperty("supportedReasoningEfforts", out var levels) &&
                    levels.EnumerateArray().Any(level => level.ValueEquals(effort))) available.Add(name);
            }
            return available;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return []; }
    }
}
