using System.Text;
using System.Text.Json;

namespace Kugg.Cli.Infrastructure.Client;

/// <summary>
/// Spec-compliant SSE <c>data:</c> frame parser shared by <see cref="KuggServerClient"/>
/// and <see cref="Mcp.McpStdioBridge"/>. Accumulates multi-line <c>data:</c> fields per event
/// and normalizes each JSON-RPC payload onto a single line for stdio transport.
/// </summary>
internal static class SseJsonParser
{
    private const string DataPrefix = "data:";

    /// <summary>Extract all JSON-RPC payloads from either a plain JSON body or an SSE stream.</summary>
    public static IReadOnlyList<string> ExtractJsonLines(string body)
    {
        var trimmed = body.Trim();
        if (trimmed.Length == 0) return [];
        if (trimmed[0] is '{' or '[')
            return [ToSingleLine(trimmed)];

        var events = ExtractSseEvents(body);
        var results = new List<string>(events.Count);
        foreach (var payload in events)
        {
            if (payload.Length > 0 && payload[0] is '{' or '[')
                results.Add(ToSingleLine(payload));
        }
        return results;
    }

    /// <summary>Extract every non-empty <c>data:</c> event payload from an SSE response body.</summary>
    public static IReadOnlyList<string> ExtractSseEvents(string sseBody)
    {
        var results = new List<string>();
        var current = new StringBuilder();
        foreach (var raw in sseBody.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
            {
                Flush(current, results);
                continue;
            }
            if (!line.StartsWith(DataPrefix, StringComparison.Ordinal))
                continue;

            var value = line.Length > DataPrefix.Length && line[DataPrefix.Length] == ' '
                ? line[(DataPrefix.Length + 1)..]
                : line[DataPrefix.Length..];
            if (current.Length > 0) current.Append('\n');
            current.Append(value);
        }
        Flush(current, results);
        return results;
    }

    /// <summary>Extract the last JSON-RPC message from an MCP Streamable HTTP SSE body.</summary>
    public static string ExtractLastSseEvent(string sseBody)
    {
        var events = ExtractSseEvents(sseBody);
        return events.Count > 0
            ? events[^1]
            : throw new InvalidOperationException("Kugg MCP stream contained no JSON-RPC payload.");
    }

    private static void Flush(StringBuilder current, List<string> results)
    {
        if (current.Length == 0) return;
        var text = current.ToString().Trim();
        current.Clear();
        if (text.Length > 0) results.Add(text);
    }

    internal static string ToSingleLine(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(document.RootElement);
        }
        catch (JsonException)
        {
            return json.Replace("\r", "").Replace("\n", " ");
        }
    }
}
