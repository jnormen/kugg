using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Repositories;

/// <summary>
/// The repository a card works in: which checkout on this machine that is, the workspace that records it,
/// and the settings the card's agents and tools read from it. A workspace's board holds cards of several
/// repositories, so each card finds its own here.
/// </summary>
internal static class CardRepository
{
    /// <summary>The checkout a card works in: <paramref name="fallback"/> when it is the card's repository
    /// (or the card names none), else the workspace's or the registry's checkout of it.</summary>
    internal static string RootFor(Card job, string fallback) =>
        job.Repo is not { } identity ? fallback
            : CheckoutOf(identity, fallback) ?? throw new InvalidOperationException($"Card {job.Id} works in {identity}, which is not checked out on this machine. "
                + "Clone it and add it to the workspace under Settings › Workspaces.");

    /// <summary>This machine's checkout of the repository <paramref name="identity"/>, found from the
    /// checkout at <paramref name="near"/>: that one when it is the repository, else its workspace's.
    /// Null when the workspace has none: a card never works in another workspace's repository.</summary>
    internal static string? CheckoutOf(string identity, string near) =>
        WorkspaceRepos.Is(WorkspaceRepo.At(near), identity) ? near
            : WorkspaceRepos.WorkspaceOf(near) is { } workspace ? WorkspaceRepos.CheckoutOf(workspace, identity) : null;

    /// <summary>Where a new card in <paramref name="root"/> starts from: its base branch, who started it
    /// and the repository. Null for a workspace's own folder, where there is no repository yet.</summary>
    internal sealed record Origin(string Base, string? StartedBy, string Repo);

    internal static async Task<Origin?> OriginAsync(string root, CancellationToken token)
    {
        if (WorkspaceRepos.IsWorkspaceFolder(WorkspaceRepo.At(root).Path) != null) return null;
        if (WorkspaceRepos.WorkspaceOf(root) is { } workspace) WorkspaceRepos.Add(workspace, root);
        var git = new GitCli(new ProcessRunner());
        var branch = await git.CurrentBranchAsync(root, token) ?? throw new InvalidOperationException("Check out a base branch.");
        if (!(await git.RunAsync(root, "rev-parse --verify HEAD", token)).Succeeded) throw new InvalidOperationException("Make a first commit in this repo.");
        var name = await git.RunAsync(root, "config user.name", token);
        return new(branch, name.Succeeded && !string.IsNullOrWhiteSpace(name.Output) ? name.Output.Trim() : null, WorkspaceRepo.At(root).Identity);
    }

    internal static bool UsesRepository(BoardDefinition definition, Card card)
    {
        var stage = card.Stage switch
        {
            Stage.Failed => card.FailedAt,
            Stage.NeedsHuman => card.AwaitingRepositoryAt ?? card.Progress.PausedAt,
            _ => card.Stage,
        };
        return stage != null && definition.Steps.TryGetValue(stage, out var step) &&
            !step.Disabled && UsesRepository(step, card);
    }

    internal static bool UsesRepository(StepDefinition step, Card card) =>
        step.UsesRepository(card.Repo) && !(card.WithoutRepository && string.IsNullOrEmpty(card.Repo));

    internal static void PrepareBranch(Card job, BoardRuntime store, string home)
    {
        if (!string.IsNullOrEmpty(job.Branch)) return;
        job.Branch = $"workspace/{home}/{job.Id}";
        job.Worktree = KuggHome.CardWorktree(KuggHome.ShortHash(store.StateDirectory + job.Id));
    }

    /// <summary>Hold the card at the first enabled step that requires a missing repository.</summary>
    internal static void AwaitRepository(Card card, string root, bool runners)
    {
        card.AwaitingRepositoryAt = card.Stage;
        card.QualityEvents?.Add(new(card.Progress.Visit, card.Progress.Board, card.Stage, "question", Question: "missing-input"));
        card.Stage = Stage.NeedsHuman;
        var workspace = WorkspaceRepos.WorkspaceOf(root);
        var names = workspace == null ? [] : WorkspaceRepos.Of(workspace).Select(r => r.Name).ToList();
        card.Note = runners ? RunnerRepositoryQuestion : $"{RepositoryQuestion} " + (names.Count > 0
            ? $"Answer with one of: {string.Join(", ", names)}."
            : "No repository is connected. Add it to the workspace under Settings › Workspaces, then answer with its name.") + WithoutHint;
        card.Log(card.Note);
    }

    internal const string RepositoryQuestion = "Which repository is this for?";

    /// <summary>The answer that lets a card go on with files only.</summary>
    internal const string WithoutRepository = "continue without a repository";

    internal const string RunnerRepositoryQuestion = RepositoryQuestion + " Enter the Git remote address or runner identity of a repository attached to this workspace." + WithoutHint;

    private const string WithoutHint = $" To work with files only, answer: {WithoutRepository}";

    internal static WorkspaceRepo? Resolve(IReadOnlyList<WorkspaceRepo> repositories, string answer)
    {
        var wanted = answer.Trim();
        if (wanted.Length == 0) return null;
        var address = RepoAddress.Identity(wanted);
        var exact = repositories.FirstOrDefault(r => r.Identity == address || WorkspaceRepos.Is(r, wanted));
        if (exact != null) return exact;
        var matches = repositories.Where(r => string.Equals(r.Name, wanted, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        if (matches.Count > 1)
            throw new InvalidOperationException("Several repositories share that name. Answer with the full repository identity.");
        return matches.SingleOrDefault();
    }

    /// <summary>Give a waiting card the repository the answer names (its name or address), and let it
    /// start at the step it waited before. Without an answer, the card keeps waiting.</summary>
    internal static async Task<(CardRequest, Card)> AssignAsync(CardRequest request, string home, Card card, CancellationToken token)
    {
        if (request.Answer is not { } answer) return (request, card);
        if (request.Rework) throw new InvalidOperationException("Choose a repository to start this card.");
        var workspace = WorkspaceRepos.WorkspaceOf(request.Root) ?? throw new InvalidOperationException($"Card {card.Id} is on no workspace's board.");
        var selected = Resolve(WorkspaceRepos.Of(workspace), answer);
        if (selected == null && answer.Trim().TrimEnd('.').Equals(WithoutRepository, StringComparison.OrdinalIgnoreCase))
            return ContinueWithout(request, home, card);
        var repo = selected != null && Directory.Exists(selected.Path) ? selected : null;
        Origin origin;
        if (repo != null)
        {
            if (WorkspaceRepo.At(repo.Path).Identity != repo.Identity)
                throw new InvalidOperationException("The selected repository no longer matches this checkout. Refresh the workspace link.");
            origin = await OriginAsync(repo.Path, token)
                ?? throw new InvalidOperationException($"{repo.Path} is not a repository.");
        }
        else if (workspace.RepositoryRoot == null && request.Steps?.ExternalRunnersOnly == true)
        {
            // As for a card started over MCP, the runner matches this identity and supplies its base branch.
            if (selected == null)
                throw new InvalidOperationException($"Attach the runner repository to {workspace.Name} before answering.");
            origin = new("", card.StartedBy, selected.Identity);
        }
        else throw new InvalidOperationException($"{workspace.Name} has no matching checkout. Add the repository to the workspace first.");
        var (settled, updated) = Settle(request, home, card, $"Repository: {repo?.Name ?? origin.Repo}", (job, store) =>
        {
            (job.Repo, job.Base) = (origin.Repo, origin.Base);
            PrepareBranch(job, store, home);
            job.StartedBy ??= origin.StartedBy;
        });
        return (settled with { Root = repo?.Path ?? request.Root }, updated);
    }

    private static (CardRequest, Card) ContinueWithout(CardRequest request, string home, Card card) =>
        Settle(request, home, card, "Continues without a repository", (job, store) =>
        {
            job.WithoutRepository = true;
            // Nothing has run in Git yet: the card works in the folder its files are saved in.
            (job.Repo, job.Base, job.Branch) = (null, "", "");
            job.Worktree = Path.Combine(store.JobDirectory(job.Id), "workspace");
            Directory.CreateDirectory(job.Worktree);
        });

    private static (CardRequest, Card) Settle(CardRequest request, string home, Card card, string log, Action<Card, BoardRuntime> choose)
    {
        var store = CardStore.Runtime(request.Root, home);
        var updated = store.Board.UpdateJob(card.Id, job =>
        {
            if (job.Stage != Stage.NeedsHuman || job.AwaitingRepositoryAt == null || job.Ended != null
                || (job.Workflow?.CurrentWorkspace ?? home) != request.Workspace || request.Guard?.Matches(job) == false)
                throw new InvalidOperationException("This repository question has already changed. Refresh the board.");
            choose(job, store);
            (job.Stage, job.Note, job.AwaitingRepositoryAt) = (job.AwaitingRepositoryAt!, null, null);
            job.Interactions.Add(new(DateTimeOffset.Now, "repository", request.AnsweredBy, job.Progress.Visit));
            job.Log(log);
        });
        // The answer consumed the waiting guard. Guard the resume against the state we just saved.
        return (request with { Answer = null, Guard = request.Guard == null ? null : new(updated.Progress.Visit, updated.Updated) }, updated);
    }

    internal static string SettingsFile(BoardRuntime store, string workspace, string snapshot)
    {
        var live = Path.Combine(store.AssignedBoardFolder ?? BoardFolders.DirectoryFor(store.Home, workspace), "config.md");
        return File.Exists(live) ? live : Path.Combine(snapshot, "config.md");
    }
}
