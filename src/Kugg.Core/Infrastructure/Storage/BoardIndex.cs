using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;

namespace Kugg.Infrastructure.Storage;

/// <summary>A board on this machine, owned by <paramref name="Workspace"/>.</summary>
/// <param name="Repo">The checkout the board's files and cards are read through: one of the workspace's
/// repositories here, or the workspace's own folder. A card works in its own (<see cref="Card.Repo"/>).</param>
internal sealed record BoardSource(RegisteredRepo Repo, string BoardKey, WorkspaceInfo Workspace)
{
    public string Id => IdOf(BoardKey);

    /// <summary>The ID of the board <paramref name="key"/> in the same workspace.</summary>
    public string IdOf(string key) => $"{Workspace.Id}/{key}";
    public BoardRuntime Open() => CardStore.Runtime(Repo.Path, BoardKey);
}

/// <summary>A card and the board whose store holds it: the one it started on.</summary>
internal sealed record StoredCard(BoardSource Source, BoardRuntime Store, Card Job)
{
    /// <summary>The ID of the board the card is on now.</summary>
    public string BoardId => Source.IdOf(Job.Workflow?.CurrentWorkspace ?? Source.BoardKey);
}

/// <summary>Every board this machine knows and the cards on them. The dashboard's page, its MCP
/// tools and anything else that reads boards ask here, so they agree on which boards exist, what a
/// board ID means and which board a card is on now.</summary>
/// <param name="homeRepo">The repository the host was started in: always listed.</param>
/// <param name="registered">The registered repositories.</param>
/// <param name="workspaces">Workspaces to show beside those of the checkouts here: every workspace, on a dashboard
/// that serves the whole factory folder. A workspace without a checkout is read through its own folder.</param>
internal sealed class BoardIndex(string homeRepo, Func<IReadOnlyList<RegisteredRepo>> registered, Func<IReadOnlyList<WorkspaceInfo>>? workspaces = null)
{
    // Resolve the caller on each request. Startup and recovery use an unrestricted index.
    internal Func<IReadOnlySet<string>?>? Visibility { private get; init; }
    internal IReadOnlySet<string>? VisibleWorkspaces => Visibility?.Invoke();
    internal bool VisibilityConfigured => Visibility != null;

    /// <summary>The workspaces shown: those of the repositories here, and <c>workspaces</c>.</summary>
    public IReadOnlyList<WorkspaceInfo> Workspaces() => [.. Checkouts().Workspaces];

    /// <summary>Every board of the workspaces shown.</summary>
    public IReadOnlyList<BoardSource> All()
    {
        var (shown, checkouts) = Checkouts();
        return [.. shown.SelectMany(workspace =>
        {
            // Anchor shared board reads to the authorized workspace even if an administrator moves a checkout.
            var through = workspace.RepositoryRoot is { } checkout ? RepoRegistry.Describe(checkout)
                : VisibilityConfigured ? new RegisteredRepo(workspace.Id, workspace.Name, workspace.Folder)
                : checkouts.GetValueOrDefault(workspace.Id) ?? new RegisteredRepo(workspace.Id, workspace.Name, workspace.Folder);
            return Kugg.Features.WorkspaceFolders.Workspaces.Boards(workspace).Select(key => new BoardSource(through, key, workspace));
        })];
    }

    /// <summary>The workspaces shown, in display order, and the checkout here each one's boards are read through.</summary>
    private (IEnumerable<WorkspaceInfo> Workspaces, Dictionary<string, RegisteredRepo> Through) Checkouts()
    {
        var allowed = VisibleWorkspaces;
        var home = RepoRegistry.Describe(homeRepo);
        var repos = registered().Append(home)
            .DistinctBy(r => r.Id).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(repo => (Repo: repo, Workspace: WorkspaceRepos.WorkspaceOf(repo.Path)))
            .Where(r => r.Workspace != null).ToList();
        var checkouts = repos.GroupBy(r => r.Workspace!.Id)
            .ToDictionary(g => g.Key, g => g.FirstOrDefault(r => r.Repo.Id == home.Id).Repo ?? g.First().Repo);
        var shown = repos.Select(r => r.Workspace!).Concat(workspaces?.Invoke() ?? []).DistinctBy(t => t.Id);
        if (allowed != null) shown = shown.Where(w => allowed.Contains(w.Id));
        return (Kugg.Features.WorkspaceFolders.Workspaces.InDisplayOrder(shown), checkouts);
    }

    /// <summary>The board with this ID, or null.</summary>
    public BoardSource? Find(string? id) => All().FirstOrDefault(b => b.Id == id);

    // A card stays in its original store after a handoff. A list or total needs every
    // possible origin in scope, even when only one destination is shown.
    public static ILookup<string, StoredCard> ReadAllCards(IEnumerable<BoardSource> boards, BoardSource? destination)
    {
        var errors = new Dictionary<string, string>();
        var sources = destination == null ? boards : boards.Where(b => b.Workspace.Id == destination.Workspace.Id);
        var cards = CardsByBoard(sources, errors);
        if (errors.Count != 0)
            throw new InvalidDataException(ReadError(string.Join(", ", errors.Keys)));
        return cards;
    }

    private static string ReadError(string boards) => $"Could not read cards from {boards}. Check the board storage and retry.";

    // The suffix identifies a visible origin in this workspace. The saved card
    // still has to be on the requested board when we read it.
    public StoredCard? CardOn(BoardSource board, string reference, out string? error)
    {
        error = null;
        var separator = reference.LastIndexOf('~');
        var origin = board;
        if (separator >= 0)
        {
            var key = reference[(separator + 1)..];
            if (key == board.BoardKey || Find(board.IdOf(key)) is not { } source) return null;
            origin = source;
        }
        var id = separator < 0 ? reference : reference[..separator];
        try
        {
            var store = origin.Open();
            var job = store.Board.Find(id);
            if (job == null || (job.Workflow?.CurrentWorkspace ?? origin.BoardKey) != board.BoardKey) return null;
            return new(origin, store, job);
        }
        catch (Exception e) when (IsReadError(e))
        {
            error = ReadError(origin.Id);
            return null;
        }
    }

    /// <summary>A card to read, on the board or in its archive.</summary>
    public StoredCard? RecordedCard(BoardSource board, string reference, out string? error)
    {
        var card = CardOn(board, reference, out error);
        return card != null || error != null ? card
            : Archived(All().Where(b => b.Workspace.Id == board.Workspace.Id))
                .FirstOrDefault(c => c.BoardId == board.Id && ReferenceOn(board, c) == reference);
    }

    private static string ReferenceOn(BoardSource board, StoredCard card) =>
        card.Source == board ? card.Job.Id : $"{card.Job.Id}~{card.Source.BoardKey}";

    /// <summary>The archived cards of these boards. What cannot be read is left out and named to
    /// <paramref name="unreadable"/>, so it hides neither the live cards nor the rest of the archive.</summary>
    public static IReadOnlyList<StoredCard> Archived(IEnumerable<BoardSource> boards, Action<string, Exception>? unreadable = null) =>
        [.. boards.SelectMany(source =>
        {
            try
            {
                var store = source.Open();
                return CardArchive.Read(store.StateDirectory, unreadable).Select(job => new StoredCard(source, store, job));
            }
            catch (Exception e) when (IsReadError(e))
            {
                unreadable?.Invoke(source.Id, e);
                return [];
            }
        })];

    internal static bool IsReadError(Exception error) =>
        error is JsonException or IOException or InvalidDataException or UnauthorizedAccessException;

    /// <summary>Every card under the ID of the board it is on now, which is not always the board
    /// whose store holds it. A store that cannot be read is noted in <paramref name="errors"/>.</summary>
    public static ILookup<string, StoredCard> CardsByBoard(IEnumerable<BoardSource> boards, IDictionary<string, string> errors) =>
        boards.SelectMany(source =>
        {
            try
            {
                var store = source.Open();
                return store.Board.Read().Jobs.Select(job =>
                {
                    var boardId = source.IdOf(job.Workflow?.CurrentWorkspace ?? source.BoardKey);
                    return (BoardId: boardId, Card: new StoredCard(source, store, job));
                });
            }
            catch (Exception e) when (IsReadError(e))
            {
                errors[source.Id] = $"Could not read the board: {e.Message}";
                return [];
            }
        }).ToLookup(c => c.BoardId, c => c.Card);

    internal static async Task<ILookup<string, StoredCard>> CardsByBoardAsync(IEnumerable<BoardSource> boards,
        IDictionary<string, string> errors, CancellationToken token)
    {
        var cards = new List<StoredCard>();
        foreach (var source in boards)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var store = source.Open();
                var state = await store.Board.ReadAsync(token);
                cards.AddRange(state.Jobs.Select(job => new StoredCard(source, store, job)));
            }
            catch (Exception e) when (IsReadError(e))
            {
                errors[source.Id] = $"Could not read the board: {e.Message}";
            }
        }
        return cards.ToLookup(card => card.Source.IdOf(card.Job.Workflow?.CurrentWorkspace ?? card.Source.BoardKey));
    }

    /// <summary>The cards on a board now, those that moved here from another board included.</summary>
    public IReadOnlyList<StoredCard> CardsOn(BoardSource board, out string? error)
    {
        var errors = new Dictionary<string, string>();
        var cards = CardsByBoard(All(), errors)[board.Id].ToList();
        error = errors.GetValueOrDefault(board.Id);
        return cards;
    }

    /// <summary>The board's definition, from its YAML. A board whose YAML does not load has none,
    /// and <paramref name="error"/> says why.</summary>
    public static BoardDefinition? Definition(BoardSource board, out string? error)
    {
        error = null;
        try { return BoardDefinition.Load(BoardFolders.DirectoryFor(board.Repo.Path, board.BoardKey)); }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            error = e.Message;
            return null;
        }
    }
}
