using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Repositories;

internal sealed class CardWorktrees(BoardRuntime workspace, GitCli git)
{
    private const int Sha1HexLength = 40;

    internal async Task<string> AttachAsync(Card job, CancellationToken token)
    {
        var path = StepRunner.Worktree(job);
        var result = await git.EnsureWorktreeAsync(workspace.Root, path, job.Branch, job.Base, token);
        if (!result.Succeeded) throw new IOException(result.Combined);
        return path;
    }

    internal async Task DiscardUnfinishedWorkAsync(string worktree, string branch, CancellationToken token)
    {
        if (await git.CurrentBranchAsync(worktree, token) != branch)
            throw new IOException($"The runner worktree at '{worktree}' is on a different branch. Inspect it before resuming.");
        var reset = await git.RunAsync(worktree, "reset --hard HEAD", token);
        if (!reset.Succeeded) throw new IOException(reset.Combined);
        var clean = await git.RunAsync(worktree, "clean -fd", token);
        if (!clean.Succeeded) throw new IOException(clean.Combined);
    }

    /// <summary>Give back the worktree and remote card branch of a card that has ended. The card stays ended whatever happens here.</summary>
    internal async Task<Card> ReleaseAsync(Card job, bool remote, IStepExecutor? executor = null)
    {
        if (string.IsNullOrEmpty(job.Branch) || string.IsNullOrEmpty(job.Base)) return job;
        var remoteHeadToDelete = job.KeepPublishedBranch ? null : job.PublishedHead;
        if (!HasGitRepository())
            return QueueRemoteCleanup(job, remoteHeadToDelete, executor);

        var notes = new List<string>();
        job = await ReleaseLocalWorktreeAsync(job, remote, notes);
        if (remoteHeadToDelete is { } head)
            await DeleteRemoteBranchAsync(job, head, notes);
        if (notes.Count == 0) return Released(job);
        return workspace.Board.UpdateJob(job.Id, card =>
        {
            card.CleanupPending = false;
            foreach (var note in notes) card.Log(note);
        });
    }

    internal async Task<Card> SyncCheckoutAsync(Card job, string configPath, IStepExecutor? executor)
    {
        if (job.Ended == null || string.IsNullOrEmpty(job.Repo) || string.IsNullOrEmpty(job.Base)
            || string.IsNullOrEmpty(job.Branch) || !(job.Successful ?? BoardDefinition.Succeeded(job.Stage))) return job;
        Card Note(string message) => workspace.Board.UpdateJob(job.Id, card => card.Log(message));
        try
        {
            if ((job.SyncCheckoutOn ?? RepoConfig.Load(configPath).SyncCheckoutOn) != job.Stage || job.SyncCheckoutOn == "none") return job;
            if (string.IsNullOrWhiteSpace(job.StartedBy))
                return Note("Checkout sync skipped: no personal Git owner on this card.");
            var request = new BranchCleanup(job.Repo, job.Branch, job.Base, job.Id, null)
                { WorkspaceId = workspace.WorkspaceId, SyncOwner = job.StartedBy, CardDirectory = workspace.StateDirectory };
            if (executor != null)
            {
                job = Note($"Checkout sync requested for {job.Base} on the starter's personal runner.");
                executor.RequestCleanup(request);
                return job;
            }
            if (RepoAddress.Of(workspace.Root) == null) return job;
            using var timeout = new CancellationTokenSource(CheckoutSync.Timeout);
            return Note((await CheckoutSync.RunAsync(git, workspace.Root, request, timeout.Token)).Message());
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return Note("Checkout sync failed. Check your personal runner and Git connection.");
        }
    }

    private bool HasGitRepository()
    {
        var gitMarker = Path.Combine(workspace.Root, ".git");
        return Directory.Exists(gitMarker) || File.Exists(gitMarker);
    }

    private Card Released(Card job) => !job.CleanupPending ? job :
        workspace.Board.UpdateJob(job.Id, card => card.CleanupPending = false);

    private Card QueueRemoteCleanup(Card job, string? remoteHeadToDelete, IStepExecutor? executor)
    {
        if (executor == null || string.IsNullOrEmpty(job.Repo)) return job;
        try
        {
            executor.RequestCleanup(new(job.Repo, job.Branch, job.Base, job.Id, remoteHeadToDelete) { WorkspaceId = workspace.WorkspaceId });
            return Released(job);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return workspace.Board.UpdateJob(job.Id, card => card.Log($"Could not queue cleanup of {job.Branch}: {error.Message}"));
        }
    }

    private async Task<Card> ReleaseLocalWorktreeAsync(Card job, bool remote, List<string> notes)
    {
        if (remote && !Directory.Exists(job.Worktree)) return job;
        try
        {
            job = await RecordMergeCommitAsync(job);
            if (await git.ReleaseAsync(workspace.Root, StepRunner.Worktree(job), job.Branch, job.Base, CancellationToken.None) is { } released)
                notes.Add(released);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            notes.Add($"Worktree not released: {error.Message}");
        }
        return job;
    }

    private async Task<Card> RecordMergeCommitAsync(Card job)
    {
        // A terminal state is not evidence of a merge. Only use a local merge whose second parent
        // is the exact card tip. A hosted merge may not have reached this checkout.
        if (job.Ended == null || job.MergeCommit != null || !(job.Successful ?? BoardDefinition.Succeeded(job.Stage)) || RepoAddress.Of(workspace.Root) != null) return job;
        var result = await git.RunAsync(workspace.Root, $"rev-list --parents -1 refs/heads/{job.Base}", CancellationToken.None);
        if (!result.Succeeded || result.Output.Trim().Split(' ') is not [var merge, _, var parent] || merge.Length != Sha1HexLength)
            return job;
        var tip = await git.RunAsync(workspace.Root, $"rev-parse --verify refs/heads/{job.Branch}", CancellationToken.None);
        return tip.Succeeded && tip.Output.Trim() == parent
            ? workspace.Board.UpdateJob(job.Id, card => card.MergeCommit = merge)
            : job;
    }

    private async Task DeleteRemoteBranchAsync(Card job, string publishedHead, List<string> notes)
    {
        try
        {
            if (await new RunnerBranch(git).DeleteRemoteBranchAsync(workspace.Root, job.Branch, job.Base, publishedHead, CancellationToken.None) is { } deleted)
                notes.Add(deleted);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            notes.Add($"Remote branch not removed: {error.Message}");
        }
    }
}
