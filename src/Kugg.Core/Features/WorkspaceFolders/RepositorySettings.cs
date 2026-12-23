using System.Text.Json;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Repositories;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.WorkspaceFolders;

/// <summary>How jobs may use a workspace's repositories. Kept beside the workspace's repository list.</summary>
/// <param name="NeverPush">Files no job pushes, in any of the repositories.</param>
/// <param name="Additions">More such files, by the repository's identity.</param>
public sealed record RepositorySettings(IReadOnlyList<string> NeverPush, Dictionary<string, IReadOnlyList<string>> Additions)
{
    internal const string FileName = "repository-settings.json";

    /// <summary>The list for one repository, or the workspace's own list for null.</summary>
    public IReadOnlyList<string> NeverPushFor(string? repository) =>
        repository != null && Additions.TryGetValue(repository, out var more) ? [.. NeverPush, .. more] : NeverPush;

    /// <summary>The saved settings, or the defaults. A file that cannot be read is not an empty list: it throws, so nothing is pushed on a guess.</summary>
    public static RepositorySettings Of(WorkspaceInfo workspace)
    {
        var file = Path.Combine(workspace.Folder, FileName);
        try
        {
            var saved = JsonSerializer.Deserialize<RepositorySettings>(BoardDefinition.ReadText(file), BoardJson.Options);
            if (saved?.NeverPush == null) throw new JsonException("Expected a neverPush list.");
            saved = saved with { Additions = saved.Additions ?? [] };
            Check(saved);
            return saved;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(Repositories.NeverPush.Defaults, []);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"The repository settings of workspace '{workspace.Name}' cannot be read: {file}. Fix or delete the file. {e.Message}", e);
        }
    }

    public static void Save(WorkspaceInfo workspace, RepositorySettings settings)
    {
        Check(settings);
        AtomicFile.Write(Path.Combine(workspace.Folder, FileName), JsonSerializer.Serialize(settings, BoardJson.Options));
    }

    private static void Check(RepositorySettings settings)
    {
        Repositories.NeverPush.Check(settings.NeverPush);
        foreach (var (repository, more) in settings.Additions)
        {
            Repositories.NeverPush.Check(more);
            if (more.FirstOrDefault(pattern => pattern.StartsWith('!')) is { } opened)
                throw new InvalidDataException($"'{opened}' would let a file through in {repository}. A repository can only add files. Change the workspace's list instead.");
        }
    }
}
