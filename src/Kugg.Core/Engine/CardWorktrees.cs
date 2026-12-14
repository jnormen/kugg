using Kugg.Boards;

namespace Kugg.Engine;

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
        var remoteHeadToDelete = RemoteHeadToDelete(job);
        if (!HasGitRepository())
            return QueueRemoteCleanup(job, remoteHeadToDelete, executor);

        var notes = new List<string>();
        job = await ReleaseLocalWorktreeAsync(job, remote, notes);
        if (remoteHeadToDelete is { } head)
            await DeleteRemoteBranchAsync(job, head, notes);
        if (notes.Count == 0) return job;
        return workspace.Board.UpdateJob(job.Id, card =>
        {
            foreach (var note in notes) card.Log(note);
        });
    }

    internal async Task<Card> SyncCheckoutAsync(Card job, string configPath, IStepExecutor? executor)
    {
        if (job.Ended == null || string.IsNullOrEmpty(job.Repo) || string.IsNullOrEmpty(job.Base)
            || string.IsNullOrEmpty(job.Branch) || job.Stage is Stage.Failed or Stage.Rejected) return job;
        Card Note(string message) => workspace.Board.UpdateJob(job.Id, card => card.Log(message));
        try
        {
            if (RepoConfig.Load(configPath).SyncCheckoutOn != job.Stage) return job;
            if (string.IsNullOrWhiteSpace(job.StartedBy))
                return Note("Checkout sync skipped: no personal Git owner on this card.");
            var request = new BranchCleanup(job.Repo, job.Branch, job.Base, job.Id, null)
                { SyncOwner = job.StartedBy, CardDirectory = workspace.StateDirectory };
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

    // Keep the remote branch when an open pull request still depends on it.
    private static string? RemoteHeadToDelete(Card job) =>
        job.PublishedHead is { } head && (job.PullRequest == null || job.PullRequest.MergeCommit != null)
            ? head
            : null;

    private bool HasGitRepository()
    {
        var gitMarker = Path.Combine(workspace.Root, ".git");
        return Directory.Exists(gitMarker) || File.Exists(gitMarker);
    }

    private Card QueueRemoteCleanup(Card job, string? remoteHeadToDelete, IStepExecutor? executor)
    {
        if (executor == null || string.IsNullOrEmpty(job.Repo)) return job;
        try
        {
            executor.RequestCleanup(new(job.Repo, job.Branch, job.Base, job.Id, remoteHeadToDelete));
            return job;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return workspace.Board.UpdateJob(job.Id, card => card.Log($"Could not queue cleanup of {job.Branch}: {error.Message}"));
        }
    }

    private async Task<Card> ReleaseLocalWorktreeAsync(Card job, bool remote, List<string> notes)
    {
        if (remote && !Directory.Exists(job.Worktree)) return job;
        job = await RecordMergeCommitAsync(job);
        try
        {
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
        // A hosted merge may not have reached this checkout, or another change may already follow it.
        if (job.Stage != Stage.Merged || job.MergeCommit != null || RepoAddress.Of(workspace.Root) != null) return job;
        var head = await git.RunAsync(workspace.Root, $"rev-parse --verify {job.Base}", CancellationToken.None);
        var sha = head.Succeeded ? head.Output.Trim() : null;
        return sha is { Length: Sha1HexLength }
            ? workspace.Board.UpdateJob(job.Id, card => card.MergeCommit = sha)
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
