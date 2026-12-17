using System.Collections.Concurrent;
using Kugg.Boards;

namespace Kugg.Engine;

/// <summary>Startup failures stay visible until the workspace loads, is repaired or is removed.</summary>
internal static class WorkspaceLoadErrors
{
    private static readonly ConcurrentDictionary<string, string> Errors = new();

    internal static string? Get(WorkspaceInfo workspace) => workspace.RepositoryError ?? Errors.GetValueOrDefault(workspace.Id);
    internal static void Record(WorkspaceInfo workspace, string message) => Errors[workspace.Id] = message;
    internal static void Clear(WorkspaceInfo workspace) => Errors.TryRemove(workspace.Id, out _);
}
