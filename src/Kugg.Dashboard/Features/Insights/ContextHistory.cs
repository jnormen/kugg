using System.Text.Json;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Infrastructure.Storage;

namespace Kugg.Dashboard.Features.Insights;

internal static class ContextHistory
{
    private static bool SafeName(string name) =>
        name is not ("" or "." or "..") && name.IndexOfAny(['/', '\\', ':']) < 0;

    internal static ContextEvent[]? Read(string root, string id, StepRun run)
    {
        const string folder = "logs/";
        if (run.Context is not { Saved: true, Events: > 0 } || run.Log is not { } log) return null;
        if (!log.StartsWith(folder, StringComparison.Ordinal) || !log.EndsWith(".log", StringComparison.Ordinal)) return null;
        if (!SafeName(id) || !SafeName(log[folder.Length..])) return null;
        try
        {
            var path = ConfinedFile.Resolve(root, Path.Combine(id, Path.ChangeExtension(log, ".context.log")));
            if (path == null || new FileInfo(path).Length > ContextTrace.MaxLogBytes) return null;
            using var stream = File.OpenRead(path);
            var events = JsonSerializer.Deserialize<ContextEvent[]>(stream, BoardJson.Options);
            if (events == null || events.Any(e => e == null)) return null;
            return events;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { return null; }
    }
}
