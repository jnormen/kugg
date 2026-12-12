using Kugg.Boards;

namespace Kugg.Engine;

/// <summary>Where a board's cards live while they run: their store, the lease a runner holds on one,
/// and the board definition a card runs on when it moves to another board. What a board is
/// (its folder in the repo) is <see cref="BoardFolders"/>.</summary>
internal static class CardStore
{
    /// <summary>The card store of board <paramref name="key"/>, with the board's own settings.</summary>
    /// <param name="home">A folder of the board's workspace: the board and its cards are found through it.</param>
    /// <param name="checkout">The checkout the card works in, when it is another folder.</param>
    public static BoardRuntime Runtime(string home, string key, string? checkout = null) =>
        new(checkout ?? home, BoardFolders.StateFolder(home, key), Path.Combine(BoardFolders.DirectoryFor(home, key), "config.md"), home);
    // A moved card stays in its original store. Its qualified reference is unique even
    // when two workspaces allocated the same job number and slug independently.
    internal static (string Home, Card Job)? FindCard(string repo, string current, string reference)
    {
        var separator = reference.LastIndexOf('~');
        var id = separator < 0 ? reference : reference[..separator];
        var homes = separator < 0 ? BoardFolders.List(repo).Prepend(current).Distinct(StringComparer.Ordinal) : [reference[(separator + 1)..]];
        (string Home, Card Job)? found = null;
        foreach (var home in homes)
        {
            if (!BoardDefinition.IsId(home)) continue;
            var job = Runtime(repo, home).Board.Find(id);
            if (job == null || (job.Workflow?.CurrentWorkspace ?? home) != current) continue;
            if (separator < 0 && home == current) return (home, job);
            if (found != null)
                throw new InvalidOperationException($"Several cards match '{id}'. Use {id}~<origin-workspace> from the dashboard.");
            found = (home, job);
        }
        return found;
    }
    /// <summary>The lease a runner holds on a card for as long as it works on it. A process crash
    /// releases it, and two runners can never advance the same visit.</summary>
    internal static FileStream RunnerLease(string jobDirectory)
    {
        try { return new FileStream(Path.Combine(jobDirectory, "runner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException e) when (e is not DirectoryNotFoundException)
        {
            throw new InvalidOperationException("Another runner is working on this card. Stop it first.", e);
        }
    }
    /// <summary>The folder of the version of <paramref name="board"/> the card runs on.</summary>
    internal static string DefinitionFolder(string repo, Card job, string board) =>
        job.BoardVersions.TryGetValue(board, out var version) ? BoardVersions.FolderOf(repo, board, version)
            : throw new InvalidDataException($"Card {job.Id} has no version of board '{board}'.");

    /// <summary>The board a route sends the card to, at the version it runs on there: the one it has,
    /// else the board as it is now.</summary>
    internal static (BoardDefinition Definition, string Version) Destination(string repo, Card job, string target)
    {
        if (job.BoardVersions.TryGetValue(target, out var known))
            return (BoardDefinition.Load(BoardVersions.FolderOf(repo, target, known)), known);
        if (!BoardFolders.List(repo).Contains(target, StringComparer.Ordinal))
            throw new InvalidDataException($"Destination board '{target}' has no board.yaml in this workspace. Restore it and resume the card.");
        var version = BoardVersions.Save(repo, target);
        return (BoardDefinition.Load(BoardVersions.FolderOf(repo, target, version)), version);
    }
    /// <summary>The <c>config.md</c> a running card reads: the one in the workspace folder in the checkout, so a
    /// corrected test command or time limit reaches a resumed card. The process itself (board, steps,
    /// agents, skills) stays as the card's snapshot has it. A workspace that is gone falls back to the snapshot.</summary>

    /// <summary>Move the card to the board a route sent it to. It starts there with that board's
    /// definition as it is now, that board's settings and a fresh allowance.</summary>
    internal static (Card Job, BoardDefinition Definition) Transfer(BoardRuntime workspace, Card job, string from, string target)
    {
        var (definition, version) = CardStore.Destination(workspace.Home, job, target);
        var entry = job.Progress.PendingStep ?? definition.Board.Start;
        if (!definition.Steps.ContainsKey(entry))
            throw new InvalidDataException($"Destination board '{target}' has no step '{entry}' in the version used by this card.");
        var moved = workspace.Board.UpdateJob(job.Id, j =>
        {
            var progress = j.Progress;
            progress.CurrentWorkspace = target;
            progress.PendingWorkspace = null;
            progress.PendingStep = null;
            j.BoardVersions[target] = version;
            (progress.VisitLimit, progress.CostLimit) = Workflow.FreshAllowance(j, definition.Board);
            j.Log($"Transferred from {from} to {target}", workspace: target);
            // What the card changed on the previous board is that board's history.
            j.MergeCommit = null;
            Workflow.Enter(j, definition, target, entry);
        });
        return (moved, definition);
    }
}
