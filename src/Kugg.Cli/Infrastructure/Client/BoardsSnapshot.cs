namespace Kugg.Cli.Infrastructure.Client;

public sealed record BoardsSnapshot(DateTimeOffset Now, List<BoardSnapshot>? Repos, bool Workspaces, bool Runners)
{
    public IReadOnlyList<BoardSnapshot> SafeRepos => Repos ?? [];
}
