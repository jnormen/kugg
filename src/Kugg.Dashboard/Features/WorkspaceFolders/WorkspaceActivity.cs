using System.Text.Json;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;

namespace Kugg.Dashboard.Features.WorkspaceFolders;

// Record only the resource ID and operation, never a request, credential or document.
// Callers hold the workspace lock. Local registrations move with a disconnect or removal.
internal sealed record WorkspaceActivity(DateTimeOffset At, string Action, string Target)
{
    private static string FileFor(WorkspaceInfo ws)
    {
        if (ws.Id is "." or ".." || Path.GetFileName(ws.Id) != ws.Id)
            throw new InvalidDataException("Invalid registration.");
        var file = Path.Combine(Workspaces.Root, ws.Id, ".activity.json");
        BoardFolders.CheckTarget(Workspaces.Root, file);
        return file;
    }

    private static WorkspaceActivity[] Read(string path) => File.Exists(path)
        ? JsonSerializer.Deserialize<WorkspaceActivity[]>(File.ReadAllText(path)) ?? [] : [];

    internal static WorkspaceActivity[]? Recent(WorkspaceInfo ws)
    {
        try { return Read(FileFor(ws)); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { return null; }
    }

    internal static void Record(WorkspaceInfo ws, string action, string target)
    {
        try
        {
            var file = FileFor(ws);
            var events = Read(file).Prepend(new(DateTimeOffset.UtcNow, action, target)).Take(50);
            AtomicFile.Write(file, JsonSerializer.Serialize(events));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { /* Optional history cannot invalidate a successful save. */ }
    }
}
