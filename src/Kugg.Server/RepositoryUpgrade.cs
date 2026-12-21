using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using Kugg.Postgres;
using YamlDotNet.RepresentationModel;

namespace Kugg.Server;

// Inspect the frozen YAML directly. The runtime deliberately rejects the old board field.
internal static class RepositoryUpgrade
{
    internal static int Check()
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__kugg");
        if (!Directory.Exists(Workspaces.Root) || File.Exists(BoardStorage.Marker) != (connection != null)
            || connection != null && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KUGG_FACTORY_HOME")))
        {
            Console.Error.WriteLine("Select the existing KUGG_FACTORY_HOME and its matching database, if any.");
            return 2;
        }
        try
        {
            var teams = Workspaces.All().ToDictionary(w => w.Id);
            var cards = connection == null ? Files(teams.Values) : PostgresStorage.InspectCards(connection);
            var checkedVersions = new Dictionary<string, bool>();
            var result = 0;
            foreach (var (workspace, home, job) in cards)
            {
                if (job.Ended != null) continue;
                var label = $"{workspace}/{home} {job.Id}";
                if (!teams.TryGetValue(workspace, out var team) || job.BoardVersions.Count == 0)
                {
                    Console.Error.WriteLine($"{label} cannot locate workspace or saved versions");
                    result = 2;
                    continue;
                }
                foreach (var (key, version) in job.BoardVersions)
                {
                    try
                    {
                        if (!BoardDefinition.IsId(key) || version.Length != 12 || !version.All(char.IsAsciiHexDigit))
                            throw new InvalidDataException();
                        var store = Workspaces.StateFolderOf(Workspaces.BoardFolder(team, key));
                        var path = Path.Combine(store, "versions", version, "board.yaml");
                        if (!checkedVersions.TryGetValue(path, out var affected))
                        {
                            BoardFolders.CheckTarget(KuggHome.Directory, path);
                            using var reader = File.OpenText(path);
                            var yaml = new YamlStream();
                            yaml.Load(reader);
                            if (yaml.Documents.Single().RootNode is not YamlMappingNode board) throw new InvalidDataException();
                            checkedVersions[path] = affected = board.Children.ContainsKey("repository");
                        }
                        if (!affected) continue;
                        Console.WriteLine($"{label} {key}@{version} uses board-level repository");
                        result = Math.Max(result, 1);
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
                        or YamlDotNet.Core.YamlException or InvalidOperationException)
                    {
                        Console.Error.WriteLine($"{label} could not check {key}@{version} ({e.GetType().Name})");
                        result = 2;
                    }
                }
            }
            if (result == 0) Console.WriteLine("No active card uses board-level repository.");
            return result;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"Card inspection incomplete ({e.GetType().Name}). Check the factory home and storage.");
            return 2;
        }
    }

    private static IEnumerable<(string Workspace, string Board, Card Job)> Files(IEnumerable<WorkspaceInfo> teams)
    {
        if (!Directory.Exists(HomeLayout.Cards)) yield break;
        var stores = (from team in teams
                      from key in Workspaces.ListedBoards(team.Folder).Distinct()
                      select (team.Id, key, path: Workspaces.StateFolderOf(Workspaces.BoardFolder(team, key))))
            .ToDictionary(s => s.path);
        foreach (var folder in Directory.EnumerateDirectories(HomeLayout.Cards))
        {
            BoardFolders.CheckTarget(KuggHome.Directory, Path.Combine(folder, "board.json"));
            foreach (var job in new FileBoardStorage(folder).Read().Jobs)
            {
                if (job.Ended != null) continue;
                yield return stores.TryGetValue(folder, out var store)
                    ? (store.Id, store.key, job) : ("?", Path.GetFileName(folder), job);
            }
        }
    }
}
