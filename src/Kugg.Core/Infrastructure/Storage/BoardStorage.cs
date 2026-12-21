using Kugg.Domain.Cards;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;

namespace Kugg.Infrastructure.Storage;

internal interface ISharedStorage
{
    IBoardStorage Open(string workspace, string board);
    Task<Guid[]> PendingChangesAsync(CancellationToken token);
    Task AcknowledgeAsync(Guid[] changes, CancellationToken token);
}

internal static class BoardStorage
{
    // One server process owns one factory home. A standalone runner uses its own file store.
    internal static ISharedStorage? Shared { get; set; }
    internal static string Marker => Path.Combine(KuggHome.Directory, ".postgres");

    internal static IBoardStorage Open(string directory, string? workspace = null, string? board = null)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(directory)) != HomeLayout.Cards)
            return new FileBoardStorage(directory);

        if (Shared is not { } shared)
        {
            if (File.Exists(Marker))
                throw new InvalidOperationException("This home uses PostgreSQL. Connect to its server or select a separate local home.");
            return new FileBoardStorage(directory);
        }
        if (workspace != null && board != null) return shared.Open(workspace, board);

        // Older cleanup records carry only the directory. Never use its short hash as a database key.
        var matches = (from team in Workspaces.All()
                       from key in Workspaces.Boards(team)
                       where Workspaces.StateFolderOf(Workspaces.BoardFolder(team, key)) == directory
                       select (team.Id, key)).Take(2).ToList();
        if (matches.Count != 1) throw new InvalidOperationException("The card store does not identify a unique board.");
        return shared.Open(matches[0].Id, matches[0].key);
    }
}
