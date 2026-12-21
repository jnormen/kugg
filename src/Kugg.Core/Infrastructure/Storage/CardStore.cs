using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;

namespace Kugg.Infrastructure.Storage;

/// <summary>Where a board's cards live while they run: their store, the lease a runner holds on one,
/// and the board definition a card runs on when it moves to another board. What a board is
/// (its folder in the repo) is <see cref="BoardFolders"/>.</summary>
internal static class CardStore
{
    /// <summary>The card store of board <paramref name="key"/>, with the board's own settings.</summary>
    /// <param name="home">A folder of the board's workspace: the board and its cards are found through it.</param>
    /// <param name="key">The board identifier within that workspace.</param>
    /// <param name="checkout">The checkout the card works in, when it is another folder.</param>
    public static BoardRuntime Runtime(string home, string key, string? checkout = null)
    {
        var folder = BoardFolders.DirectoryFor(home, key, out var workspaceId);
        return new(checkout ?? home, Workspaces.StateFolderOf(folder), Path.Combine(folder, "config.md"), home, workspaceId, key);
    }
    // A moved card stays in its original store. Its qualified reference is unique even
    // when two workspaces allocated the same job number and slug independently.
    internal static (string Home, Card Job)? FindCard(string repo, string current, string reference, bool followMoves = false)
    {
        var separator = reference.LastIndexOf('~');
        var id = separator < 0 ? reference : reference[..separator];
        var homes = separator < 0 ? BoardFolders.List(repo).Prepend(current).Distinct(StringComparer.Ordinal) : [reference[(separator + 1)..]];
        (string Home, Card Job)? found = null;
        foreach (var home in homes)
        {
            if (!BoardDefinition.IsId(home)) continue;
            var job = Runtime(repo, home).Board.Find(id);
            if (job == null) continue;
            if (followMoves && (separator >= 0 || home == current)) return (home, job);
            if ((job.Workflow?.CurrentWorkspace ?? home) != current) continue;
            if (separator < 0 && home == current) return (home, job);
            if (found != null)
                throw new InvalidOperationException($"Several cards match '{id}'. Use {id}~<origin-workspace> from the dashboard.");
            found = (home, job);
        }
        return found;
    }
    private static string LeasePath(string jobDirectory) => Path.Combine(jobDirectory, "runner.lock");

    // A decision can become available before the outgoing navigator releases runner.lock.
    // Only guarded decisions may wait. Callers must revalidate under the lease before acting.
    internal static async Task<FileStream> DecisionLeaseAsync(string jobDirectory, CardGuard? guard,
        CancellationToken token, CancellationToken admission = default)
    {
        if (guard == null) return RunnerLease(jobDirectory);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token, admission);
        return await ExclusiveFile.OpenAsync(LeasePath(jobDirectory), TimeSpan.FromSeconds(5), waiting.Token);
    }

    /// <summary>The lease a runner holds on a card for as long as it works on it. A process crash
    /// releases it, and two runners can never advance the same visit.</summary>
    internal static FileStream RunnerLease(string jobDirectory)
    {
        try { return new FileStream(LeasePath(jobDirectory), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException e) when (e is not DirectoryNotFoundException)
        {
            throw new InvalidOperationException("Another runner is working on this card. Stop it first.", e);
        }
    }
    internal const string ReleaseRequired = "Release card requires confirmation";

    // A foreign host name is inconclusive after a container restart. Never clear a
    // different owner or visit, even if the snapshot was current before taking the lock.
    internal static bool ReleaseOrphan(BoardRuntime store, Card observed, bool stopping = false, bool confirmed = false)
    {
        if (observed.Owner == null || observed.Ended != null) return false;
        var restoring = !stopping && observed.IsWorking && !observed.StoppedByOwner
            && (observed.Assignment != null || observed.Workflow?.NotBefore != null);
        // A fast container restart can reuse both the hostname and PID within
        // the start-time tolerance. The local card lock still excludes a live owner.
        if (observed.Owner.Inspect() != null && !(restoring && observed.Owner.Pid == Environment.ProcessId))
            return false;
        var folder = store.JobDirectory(observed.Id);
        if (!Directory.Exists(folder)) return false;
        var local = IsLocal(folder);
        if (!local && !stopping) return false;
        FileStream lease;
        try { lease = RunnerLease(folder); }
        catch (InvalidOperationException e) when (e.InnerException is IOException && !confirmed) { return false; }
        using (lease)
        {
            if (!local && !confirmed)
                throw new InvalidOperationException(ReleaseRequired + ". Verify that no other machine is running the card.");
            store.Board.UpdateJob(observed.Id, current =>
            {
                if (current.Owner != observed.Owner || current.Updated != observed.Updated ||
                    current.Assignment != observed.Assignment || current.Workflow?.Visit != observed.Workflow?.Visit)
                    throw new InvalidOperationException("The card changed before it could be released. Refresh its status.");
                // A replaced server owned the navigation lock, not the runner's
                // assignment. Keep the grant, staged files and pending route together.
                if (restoring)
                {
                    current.Owner = null;
                    return;
                }
                current.StopRuns();
                current.Assignment = StoppedAssignment(store, current.Assignment);
                current.RecordOwnerStop(" (previous runner unavailable)");
            });
            return true;
        }
    }

    internal static string DeliveryPath(BoardRuntime store, string id) =>
        ConfinedFile.ResolveTarget(store.StateDirectory, $"delivery-{id}.json")
        ?? throw new InvalidDataException("Invalid delivery path.");

    internal static string PreparedPath(BoardRuntime store, string id) =>
        ConfinedFile.ResolveTarget(store.StateDirectory, $"publish-{id}.json")
        ?? throw new InvalidDataException("Invalid publication path.");

    internal static StepLease? StoppedAssignment(BoardRuntime store, StepLease? grant)
    {
        if (grant == null) return null;
        var journal = grant.DeliveryLeaseId ?? (File.Exists(DeliveryPath(store, grant.Id)) ? grant.LeaseId : null);
        if (journal == null && !grant.PublicationPending && !File.Exists(PreparedPath(store, grant.Id))) return null;
        return grant with
        {
            LeaseId = null, Expires = null, RunnerId = null, RunnerName = null, CheckAfter = null,
            PublicationPending = true, DeliveryLeaseId = journal,
        };
    }

    private static bool IsLocal(string folder)
    {
        try
        {
            var directory = new DirectoryInfo(folder);
            for (var part = directory; part != null; part = part.Parent)
                if (part.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            var mount = DriveInfo.GetDrives().Where(d => Path.GetRelativePath(d.Name, directory.FullName)
                is var path && !Path.IsPathRooted(path) && path != ".." && !path.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                .MaxBy(d => d.Name.Length);
            return mount?.DriveType == DriveType.Fixed && mount.DriveFormat.ToLowerInvariant() is
                "apfs" or "hfs" or "ntfs" or "refs" or "ext2" or "ext3" or "ext4" or "xfs" or "btrfs" or "overlay";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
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
            return (BoardDefinition.Load(BoardVersions.Checked(repo, target, known)), known);
        if (!BoardFolders.List(repo).Contains(target, StringComparer.Ordinal))
            throw new InvalidDataException($"Destination board '{target}' has no board.yaml in this workspace. Restore it and resume the card.");
        var version = BoardVersions.Save(repo, target);
        return (BoardDefinition.Load(BoardVersions.FolderOf(repo, target, version)), version);
    }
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
            progress.ApprovedUnknownCosts = Workflow.UnknownCosts(j);
            progress.PendingUnknownCosts = null;
            j.Log($"Transferred from {from} to {target}", workspace: target);
            // What the card changed on the previous board is that board's history.
            j.MergeCommit = null;
            Workflow.Enter(j, definition, target, entry);
        });
        return (moved, definition);
    }
}
