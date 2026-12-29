using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Runners;

internal sealed partial class RemoteRunner
{
    /// <summary>Put what the step reads where the engine looks for it on this machine: the card in its
    /// board's store, its files in the card's folder, the board's version and its standing decisions.</summary>
    private async Task<PlacedStep> PlaceAsync(StepAssignment assignment, CancellationToken token)
    {
        var job = assignment.State ?? throw new InvalidDataException("The assignment carries no card.");
        var workspace = Workspaces.Ensure(assignment.WorkspaceId, assignment.WorkspaceName);
        RepositoryWorkspace.ValidateFiles(workspace);
        string checkout;
        if (assignment.UsesRepository)
        {
            checkout = Checkout(workspace, assignment.Repository) ?? await CloneAsync(workspace, assignment, assignment.Repository, token)
                ?? throw new InvalidOperationException($"{assignment.Repository ?? "The card's repository"} is not checked out on this runner's machine.");
        }
        else
        {
            Directory.CreateDirectory(workspace.Folder);
            checkout = workspace.Folder;
        }
        if (job.Id != assignment.Card || string.IsNullOrWhiteSpace(job.Id) || job.Id is "." or ".." ||
            job.Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Invalid runner card identifier.");
        var local = CardStore.Runtime(checkout, assignment.HomeBoard);
        if (!BoardDefinition.IsId(assignment.Board) || assignment.Version is not { Length: 12 } ||
            !assignment.Version.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Invalid runner board or version.");
        var store = assignment.SharesCardStore ? local : PlacePrivateCopy(local, assignment);
        Directory.CreateDirectory(store.JobDirectory(job.Id));
        var resolveBase = assignment.UsesRepository && string.IsNullOrEmpty(job.Base);
        if (assignment.UsesRepository)
        {
            // A server without a checkout could not tell where the card starts from: this one can. The person's
            // own checkout may be on any branch, so origin says it.
            if (resolveBase) job.Base = await DefaultBranchAsync(checkout, token);
            job.Worktree = WorktreeOf(checkout, local, job);
            await PlaceOthersAsync(workspace, assignment, local, job, token);
        }
        else
        {
            job.Worktree = Path.Combine(store.JobDirectory(job.Id), "workspace");
            Directory.CreateDirectory(job.Worktree);
        }
        if (assignment.SharesCardStore)
        {
            store.Board.WorkerLeaseId = assignment.LeaseId;
            var live = await store.Board.UpdateJobAsync(job.Id, card =>
            {
                if (assignment.UsesRepository)
                {
                    card.Worktree = job.Worktree;
                    card.Base = job.Base;
                    card.OtherRepositories = job.OtherRepositories;
                }
            }, token);
            if (live.Assignment?.LeaseId != assignment.LeaseId) throw new OperationCanceledException("The assignment ended before placement.");
        }
        else await store.Board.UpdateAsync(board => board.Jobs.Add(job), token);
        var definition = BoardDefinition.Load(assignment.SharesCardStore
            ? BoardVersions.Checked(checkout, assignment.Board, assignment.Version)
            : CheckedPrivateVersion(store, assignment));
        if (resolveBase) await ConfirmBaseAsync(assignment, job, token);
        return new(assignment, store, definition, store.Board.Find(job.Id) ?? throw new InvalidDataException("Placed card is missing."));
    }

    // Even a short step can stage a ref before its first periodic pulse. Record the
    // checkout's choice first, without resending the full history or dropping state.
    private async Task ConfirmBaseAsync(StepAssignment assignment, Card job, CancellationToken token)
    {
        var state = assignment.SharesCardStore ? null : new Card
        {
            Id = job.Id, Stage = job.Stage, Branch = job.Branch, Base = job.Base, Workflow = job.Workflow,
            Title = job.Title, Type = job.Type, Tags = job.Tags, Running = job.Running,
            CardFields = job.CardFields, CardFieldsVisit = job.CardFieldsVisit,
        };
        var call = new RunnerCall(Assignment: assignment.Assignment, LeaseId: assignment.LeaseId, State: state, Home: Home);
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(call, BoardJson.Options);
        if (bytes.Length > RunnerLimits.RequestBytes("pulse"))
            throw new InvalidDataException("Card data exceeds the limit for confirming its base branch.");
        using var response = await SendAsync("pulse", bytes, token);
        if (response.StatusCode == System.Net.HttpStatusCode.Conflict || await StopRequestedAsync(response, token))
            throw new OperationCanceledException("The assignment ended before confirming its base branch.");
    }

    private static BoardRuntime PlacePrivateCopy(BoardRuntime local, StepAssignment assignment)
    {
        var state = Path.Combine(HomeLayout.RunnerCache, Guid.NewGuid().ToString("N"));
        var board = Path.Combine(state, "board");
        var store = new BoardRuntime(local.Root, state, Path.Combine(board, RunnerLimits.BoardConfigFileName), local.Home)
            { WorkspaceId = local.WorkspaceId, AssignedBoardFolder = board };
        var roots = new Dictionary<string, string>
        {
            [RunnerFile.Card] = store.JobDirectory(assignment.Card),
            [RunnerFile.Version] = Path.Combine(state, "versions", assignment.Version),
            [RunnerFile.Board] = board,
        };
        var budget = new RunnerFileBudget();
        foreach (var file in assignment.Files) budget.Validate(file, report: false);
        foreach (var file in assignment.Files) PlaceFile(roots, file);
        return store;
    }

    private static string CheckedPrivateVersion(BoardRuntime store, StepAssignment assignment) =>
        BoardVersions.CheckedFolder(Path.Combine(store.StateDirectory, "versions", assignment.Version),
            assignment.Board, assignment.Version);

    private void RemoveDeliveredCopy(PlacedStep delivery, RunnerCall report)
    {
        if (delivery.Assignment.SharesCardStore) return;
        var store = delivery.Store;
        try
        {
            // Logs excluded by either transfer limit belong to this runner. Preserve them locally.
            var card = store.JobDirectory(delivery.Job.Id);
            var logs = ConfinedFile.ResolveTarget(card, "logs");
            if (logs != null && Directory.Exists(logs))
            {
                var sent = (report.Files ?? []).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
                var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
                foreach (var file in Directory.EnumerateFiles(logs, "*", options))
                {
                    var path = Path.GetRelativePath(card, file).Replace(Path.DirectorySeparatorChar, '/');
                    if (sent.Contains(path)) continue;
                    var retained = Path.Combine(KuggHome.Directory, "runner-logs", Path.GetFileName(store.StateDirectory), path);
                    Directory.CreateDirectory(Path.GetDirectoryName(retained)!);
                    File.Move(file, retained);
                }
            }
            Directory.Delete(store.StateDirectory, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log.CopyCleanupFailed(delivery.Job.Id, error);
        }
    }

    private static void PlaceFile(Dictionary<string, string> roots, RunnerFile file)
    {
        if (!roots.TryGetValue(file.Root, out var folder))
            throw new InvalidDataException($"Unknown folder '{file.Root}' in the assignment.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var path = ConfinedFile.ResolveTarget(root, file.Path)
            ?? throw new InvalidDataException($"'{file.Path}' is outside the folder it belongs to.");
        if (file.Root == RunnerFile.Card && ConfinedFile.IsReservedCardFile(root, path))
            throw new InvalidDataException($"'{file.Path}' is a reserved runner control file.");
        var content = Convert.FromBase64String(file.Content);
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(content)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidDataException("Missing parent folder."));
        File.WriteAllBytes(path, content);
    }

    /// <summary>The branch the checkout is on: where a card that has no base branch yet starts from.</summary>
    private async Task<string> CurrentBranchAsync(string checkout, CancellationToken token)
    {
        var branch = await new GitCli(processes).CurrentBranchAsync(checkout, token);
        return branch ?? throw new InvalidOperationException($"{checkout} is on no branch: check out the branch the card starts from.");
    }

    /// <summary>This machine's checkout of the card's repository, in the card's workspace: one this
    /// runner was explicitly started with, else the one the workspace lists or has in another workspace.</summary>
    private string? Checkout(WorkspaceInfo workspace, string? repository)
    {
        if (workspace.RepositoryRoot is { } pinned)
            return repository != null && WorkspaceRepos.Is(WorkspaceRepo.At(pinned), repository) && Directory.Exists(pinned) ? pinned : null;
        if (repository == null)
            return Checkouts.FirstOrDefault(Directory.Exists)
                ?? WorkspaceRepos.Of(workspace).Select(repo => repo.Path).FirstOrDefault(Directory.Exists);
        var explicitCheckout = Checkouts.Select(WorkspaceRepo.At)
            .FirstOrDefault(repo => Directory.Exists(repo.Path) && WorkspaceRepos.Is(repo, repository));
        if (explicitCheckout != null)
        {
            WorkspaceRepos.Add(workspace, explicitCheckout.Path);
            return explicitCheckout.Path;
        }
        if (WorkspaceRepos.CheckoutOf(workspace, repository) is { } listed) return listed;
        if (!Repositories().TryGetValue(repository, out var elsewhere)) return null;
        WorkspaceRepos.Add(workspace, elsewhere);
        return elsewhere;
    }

    // Cloning a large repository can take longer than a lease, so the lease is renewed meanwhile.
    private async Task<string?> CloneAsync(WorkspaceInfo workspace, StepAssignment assignment, string? address, CancellationToken token)
    {
        if (Clones == null || address is not { } repository || RepoAddress.IsCheckoutPath(repository)) return null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        log.Cloning(assignment.Card, repository, Clones.Folder);
        var cloning = Clones.EnsureAsync(repository, stop.Token);
        try
        {
            while (await Task.WhenAny(cloning, Task.Delay(PulseEvery, Clock, token)) != cloning)
            {
                using var answer = await PostAsync("pulse", new(Assignment: assignment.Assignment, LeaseId: assignment.LeaseId), token);
                if (answer.StatusCode == System.Net.HttpStatusCode.Conflict || await StopRequestedAsync(answer, token))
                    throw new OperationCanceledException("The assignment ended while its repository was being cloned.");
            }
        }
        catch
        {
            await stop.CancelAsync();
            await ((Task)cloning).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw;
        }
        var checkout = await cloning;
        if (RegistryPath is { Length: > 0 } path) RepoRegistry.TryRememberForRunner(checkout, path);
        WorkspaceRepos.Add(workspace, checkout);
        return checkout;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _unreadable = new(StringComparer.Ordinal);

    /// <summary>The repositories this runner has checked out, by address.</summary>
    private Dictionary<string, string> Repositories()
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var registered = RegistryPath is { Length: > 0 } path ? RepoRegistry.All(path).Select(repo => repo.Path) : [];
        var listed = Workspaces.All().SelectMany(WorkspaceRepos.Of).Select(repo => repo.Path);
        // The workspace can still list yesterday's identity after a remote change.
        foreach (var checkout in Checkouts.Concat(listed).Concat(registered).Distinct(StringComparer.Ordinal))
        {
            if (!Directory.Exists(checkout)) continue;
            RegisteredRepo repo;
            try { repo = RepoRegistry.Describe(checkout); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // One checkout must not keep the runner from working in the others. Every poll comes here, so say it once.
                if (_unreadable.TryAdd(checkout, 0)) log.CheckoutUnreadable(checkout, error.Message);
                continue;
            }
            _unreadable.TryRemove(checkout, out _);
            if (RepoRegistry.Shareable(repo.Address)) known.TryAdd(repo.Identity, repo.Path);
        }
        return known;
    }

    // One identity snapshot per poll. A checkout can change owner without changing its path.
    private async Task<string[]> OwnersAsync(IEnumerable<string> checkouts, CancellationToken token)
    {
        HashSet<string> owners = new(StringComparer.Ordinal);
        var git = new GitCli(processes);
        foreach (var checkout in checkouts.Append(KuggHome.Directory).Distinct(StringComparer.Ordinal))
        {
            if (!Directory.Exists(checkout)) continue;
            try
            {
                var name = await git.RunAsync(checkout, "config user.name", token);
                if (name.Succeeded && !string.IsNullOrWhiteSpace(name.Output)) owners.Add(name.Output.Trim());
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException)
            {
                log.OwnerLookupFailed(checkout, error.Message);
            }
        }
        return [.. owners];
    }
}
