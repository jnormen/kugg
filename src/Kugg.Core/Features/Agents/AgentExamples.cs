using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Agents;

// Only embedded examples can be seeded. They never bring local permissions, history or a next run.
internal static class AgentExamples
{
    internal static string Root => Path.Combine(Workspaces.Root, ".agents");
    internal static string Folder(WorkspaceInfo ws) =>
        ConfinedFile.ResolveTarget(Root, ws.Id + "-" + KuggHome.ShortHash(ws.Folder))
        ?? throw new InvalidDataException("Agent files cannot use symbolic links.");

    // Held under the workspace writer lock. Keep edits and deletions across template refreshes.
    internal static void Install(WorkspaceInfo ws, IEnumerable<string> templates)
    {
        // The workspace is already published. A missing optional example must not turn a
        // successful checkout link or template update into a failed workspace operation.
        try { Seed(ws, templates); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.Error.WriteLine($"Workspace {ws.Id} is ready, but agent examples could not be installed. Check {Root} and reapply the template. {e.Message}");
        }
    }

    private static void Seed(WorkspaceInfo ws, IEnumerable<string> templates)
    {
        var assembly = typeof(AgentExamples).Assembly;
        foreach (var template in templates.Distinct())
        {
            var prefix = $"AgentExamples/{template}/";
            var files = assembly.GetManifestResourceNames()
                .Select(name => (Name: name, Path: name.Replace('\\', '/')))
                .Where(f => f.Path.StartsWith(prefix, StringComparison.Ordinal));
            foreach (var group in files.GroupBy(f => f.Path[prefix.Length..].Split('/')[0]))
            {
                var root = Folder(ws);
                var target = Path.Combine(root, group.Key);
                if (Directory.Exists(target) || File.Exists(target)) continue;
                Directory.CreateDirectory(root);
                if (Directory.EnumerateDirectories(root, $".removed-{group.Key}.*").Any()) continue;
                var stage = Directory.CreateDirectory(Path.Combine(root, ".seed-" + Guid.NewGuid().ToString("N")));
                try
                {
                    foreach (var file in group)
                    {
                        using var data = assembly.GetManifestResourceStream(file.Name)!;
                        using var output = File.Create(Path.Combine(stage.FullName, Path.GetFileName(file.Path)));
                        data.CopyTo(output);
                    }
                    Directory.Move(stage.FullName, target);
                }
                finally { if (Directory.Exists(stage.FullName)) Directory.Delete(stage.FullName, true); }
            }
        }
    }
}
