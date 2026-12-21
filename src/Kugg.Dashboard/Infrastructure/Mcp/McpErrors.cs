using System.Text.Json;
using ModelContextProtocol;

namespace Kugg.Dashboard.Infrastructure.Mcp;

/// <summary>What the engine refuses (a board that does not load, a card in another state, a file it
/// cannot read or write) reaches the agent with the engine's own words, so it can tell the person.
/// Anything else stays an error of the server.</summary>
internal static class McpErrors
{
    public static T Explained<T>(Func<T> answer)
    {
        try { return answer(); }
        catch (Exception e) when (IsRefusal(e)) { throw new McpException(e.Message, e); }
    }

    public static async Task<T> ExplainedAsync<T>(Func<Task<T>> answer)
    {
        try { return await answer(); }
        catch (Exception e) when (IsRefusal(e)) { throw new McpException(e.Message, e); }
    }

    private static bool IsRefusal(Exception e) =>
        e is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException or JsonException or ArgumentException;
}
