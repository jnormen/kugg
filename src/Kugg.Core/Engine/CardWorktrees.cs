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
        if (job.Stage != Stage.Merged || job.MergeCommit != null) return job;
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
