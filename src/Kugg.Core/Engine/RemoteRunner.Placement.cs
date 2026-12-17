using System.Collections.Concurrent;
using Kugg.Boards;

namespace Kugg.Engine;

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
            checkout = Checkout(workspace, assignment.Repository)
                ?? throw new InvalidOperationException($"{assignment.Repository ?? "The card's repository"} is not checked out on this runner's machine.");
        }
        else
        {
            Directory.CreateDirectory(workspace.Folder);
            checkout = workspace.Folder;
        }
        var store = CardStore.Runtime(checkout, assignment.HomeBoard);
        var roots = new Dictionary<string, string>
        {
            [RunnerFile.Card] = store.JobDirectory(job.Id),
            [RunnerFile.Version] = BoardVersions.FolderOf(checkout, assignment.Board, assignment.Version),
            [RunnerFile.Board] = BoardFolders.DirectoryFor(checkout, assignment.Board),
        };
        if (!assignment.SharesCardStore)
        {
            var budget = new RunnerFileBudget();
            foreach (var file in assignment.Files) budget.Validate(file, report: false);
            if (!assignment.UsesRepository)
                ReconcileWorkspace(roots[RunnerFile.Card], assignment.Files);
            // Only receipts present on the server can prove delivery on a resumed lease.
            var visit = $"visit-{assignment.Visit}";
            var visitFolder = ConfinedFile.ResolveTarget(roots[RunnerFile.Card], visit) ?? throw new InvalidDataException("Invalid visit folder.");
            if (Directory.Exists(visitFolder))
            {
                var files = assignment.Files.Where(f => f.Root == RunnerFile.Card).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
                foreach (var receipt in Directory.EnumerateFiles(visitFolder, "*" + StepRunner.ReceiptFile))
                    if (!files.Contains($"{visit}/{Path.GetFileName(receipt)}")) File.Delete(receipt);
            }
            foreach (var file in assignment.Files) PlaceFile(roots, file);
        }
        Directory.CreateDirectory(store.JobDirectory(job.Id));
        if (assignment.UsesRepository)
        {
            // A server without a checkout could not tell where the card starts from: this one can.
            if (string.IsNullOrEmpty(job.Base)) job.Base = await CurrentBranchAsync(checkout, token);
            // The worktree is this machine's own: include the checkout path so two clones on one machine never collide.
            job.Worktree = Path.Combine(KuggHome.Directory, "wt", KuggHome.ShortHash(checkout + "\0" + store.StateDirectory + job.Id));
        }
        else
        {
            job.Worktree = Path.Combine(store.JobDirectory(job.Id), "workspace");
            Directory.CreateDirectory(job.Worktree);
        }
        if (assignment.SharesCardStore)
        {
            store.Board.WorkerLeaseId = assignment.LeaseId;
            var live = store.Board.UpdateJob(job.Id, card =>
            {
                if (assignment.UsesRepository)
                {
                    card.Worktree = job.Worktree;
                    card.Base = job.Base;
                }
            });
            if (live.Assignment?.LeaseId != assignment.LeaseId) throw new OperationCanceledException("The assignment ended before placement.");
        }
        else store.Board.Update(board => KeepLocalCard(board.Jobs, job));
        var definition = BoardDefinition.Load(BoardVersions.Checked(checkout, assignment.Board, assignment.Version));
        return new(assignment, store, definition, store.Board.Find(job.Id) ?? throw new InvalidDataException("Placed card is missing."));
    }

    private static void ReconcileWorkspace(string cardRoot, IReadOnlyList<RunnerFile> files)
    {
        var folder = ConfinedFile.ResolveTarget(cardRoot, "workspace")
            ?? throw new InvalidDataException("Invalid card workspace.");
        if (!Directory.Exists(folder)) return;
        var expected = files.Where(f => f.Root == RunnerFile.Card).Select(f => f.Path)
            .ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var file in Directory.EnumerateFiles(folder, "*", options))
        {
            var relative = Path.GetRelativePath(cardRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!expected.Contains(relative)) File.Delete(file);
        }
        foreach (var dir in Directory.EnumerateDirectories(folder, "*", options).OrderByDescending(path => path.Length))
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
    }

    private static void KeepLocalCard(List<Card> jobs, Card job)
    {
        var index = jobs.FindIndex(known => known.Id == job.Id);
        if (index < 0) { jobs.Add(job); return; }
        job.Owner = jobs[index].Owner;
        jobs[index] = job;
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

    /// <summary>The repositories this runner has checked out, by address.</summary>
    private Dictionary<string, string> Repositories()
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var registered = RegistryPath is { Length: > 0 } path
            ? RepoRegistry.All(path).Select(repo => WorkspaceRepo.At(repo.Path))
            : [];
        foreach (var repo in Checkouts.Select(WorkspaceRepo.At).Concat(Workspaces.All().SelectMany(WorkspaceRepos.Of)).Concat(registered))
            if (repo.Identity is { Length: > 0 } identity && Directory.Exists(repo.Path)) known.TryAdd(identity, repo.Path);
        return known;
    }

    // Parallel takes discover owners while cleanup requests read this cache.
    private readonly ConcurrentDictionary<string, string?> _names = new();

    /// <summary>Whose runner this is: the names its checkouts commit under, which is how a card knows who started it.</summary>
    private async Task<IReadOnlyList<string>> OwnersAsync(IEnumerable<string> checkouts, CancellationToken token)
    {
        var git = new GitCli(processes);
        var list = checkouts.ToList();
        if (Directory.Exists(KuggHome.Directory)) list.Add(KuggHome.Directory);
        foreach (var checkout in list)
        {
            if (_names.ContainsKey(checkout)) continue;
            await ReadOwnerAsync(git, checkout, token);
        }
        return [.. _names.Values.OfType<string>().Distinct(StringComparer.Ordinal)];
    }

    private async Task ReadOwnerAsync(GitCli git, string checkout, CancellationToken token)
    {
        if (!Directory.Exists(checkout)) return;
        try
        {
            var name = await git.RunAsync(checkout, "config user.name", token);
            _names.TryAdd(checkout, name.Succeeded && !string.IsNullOrWhiteSpace(name.Output) ? name.Output.Trim() : null);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException)
        {
            log.OwnerLookupFailed(checkout, error.Message);
        }
    }

}
