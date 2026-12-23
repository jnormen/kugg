using System.Net;
using Kugg.Domain.Cards;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Runners;

/// <summary>A card's repositories besides its first one: each has a checkout, a worktree and a branch of its own.</summary>
internal sealed partial class RemoteRunner
{
    /// <summary>One of them during a step, with the commit the step started from.</summary>
    private sealed record OtherWork(string Repo, RunnerBranch Branch, string Start);

    private static JobRepository Find(Card job, string repo) => job.OtherRepositories!.Single(other => other.Repo == repo);

    private string WorktreeOf(string checkout, BoardRuntime local, Card job) =>
        // The worktree is this machine's own: include the checkout path so two clones on one machine never collide.
        KuggHome.CardWorktree(KuggHome.ShortHash(checkout + "\0" + local.StateDirectory + job.Id
            + (job.WorkAttempt > 0 ? $"\0{job.WorkAttempt}" : "")));

    private async Task PlaceOthersAsync(WorkspaceInfo workspace, StepAssignment assignment, BoardRuntime local, Card job, CancellationToken token)
    {
        foreach (var other in job.OtherRepositories?.ToList() ?? [])
        {
            var checkout = Checkout(workspace, other.Repo) ?? await CloneAsync(workspace, assignment, other.Repo, token)
                ?? throw new InvalidOperationException($"{other.Repo} is not checked out on this runner's machine.");
            job.Update(other with
            {
                Checkout = checkout, Worktree = WorktreeOf(checkout, local, job),
                Base = other.Base.Length > 0 ? other.Base : await DefaultBranchAsync(checkout, token),
            });
        }
    }

    private async Task<List<OtherWork>> PrepareOthersAsync(StepAssignment assignment, Card job, Func<CancellationToken, Task> authorize,
        bool allowUnfinishedWork, CancellationToken token)
    {
        List<OtherWork> prepared = [];
        foreach (var other in job.OtherRepositories ?? [])
        {
            var branch = new RunnerBranch(new GitCli(processes), authorize,
                assignment.OtherNeverPush?.GetValueOrDefault(other.Repo) is { } files ? new(files) : null);
            var start = await branch.PrepareAsync(other.Checkout!, other.View(job), token, allowUnfinishedWork, job.DiscardUnfinishedWork)
                ?? throw new InvalidOperationException($"{other.Repo} has no origin on this computer. A job in several repositories needs one in each.");
            prepared.Add(new(other.Repo, branch, start));
        }
        return prepared;
    }

    // The server hears of each push at once, as for the first repository.
    private async Task PushOthersAsync(PlacedStep placed, List<OtherWork> others, Card job, CancellationToken token)
    {
        foreach (var work in others)
        {
            var other = Find(job, work.Repo);
            var head = await work.Branch.PushAsync(other.Checkout!, other.View(job), work.Start, token);
            if (head == null || head == other.PublishedHead) continue;
            using var response = await PostAsync("pulse", new RunnerCall(Assignment: placed.Assignment.Assignment,
                LeaseId: placed.Assignment.LeaseId, Home: Home) { OtherRepositories = [new(other.Repo, other.Base, head, null)] }, token);
            if (response.StatusCode == HttpStatusCode.Conflict || await StopRequestedAsync(response, token))
                throw new OperationCanceledException("The card stopped after its branch was pushed.");
            var pushed = other with { PublishedHead = head, LocalHead = null };
            job.Update(pushed);
            if (!placed.Assignment.SharesCardStore) await placed.Store.Board.UpdateJobAsync(job.Id, card => card.Update(pushed), token);
        }
    }

    private static async Task<List<RepositoryHeads>> HandOffOthersAsync(List<OtherWork> others, Card job, CancellationToken token)
    {
        List<RepositoryHeads> heads = [];
        foreach (var work in others)
        {
            var other = Find(job, work.Repo);
            var head = await work.Branch.HandoffAsync(other.Checkout!, other.View(job), work.Start, token);
            heads.Add(new(other.Repo, other.Base, other.PublishedHead, head == other.PublishedHead ? null : head));
        }
        return heads;
    }

    // A finished step is only reused when every worktree still is as the step left it.
    private static async Task<bool> OthersAreAsReportedAsync(GitCli git, Card job, Card current, RunnerCall report, CancellationToken token)
    {
        var expected = (job.OtherRepositories ?? []).Select(other => (other.Repo, other.PublishedHead));
        if (!expected.SequenceEqual((current.OtherRepositories ?? []).Select(other => (other.Repo, other.PublishedHead)))) return false;
        foreach (var other in job.OtherRepositories ?? [])
        {
            var heads = report.OtherRepositories?.FirstOrDefault(heads => heads.Repo == other.Repo);
            if (heads == null || !await git.IsCardWorktreeAsync(other.Checkout!, other.Worktree!, job.Branch, token)) return false;
            var head = await git.CleanHeadAsync(other.Worktree!, token);
            if (head == null || (heads.LocalHead ?? heads.PublishedHead) is { } known && head != known) return false;
        }
        return true;
    }

    /// <summary>The branch new work starts from: the one origin names as its default.</summary>
    private async Task<string> DefaultBranchAsync(string checkout, CancellationToken token)
    {
        const string prefix = "ref: refs/heads/";
        var git = new GitCli(processes);
        var remote = await git.RunAsync(checkout, "ls-remote --symref origin HEAD", token);
        var line = remote.Succeeded ? remote.Output.Split('\n').FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal)) : null;
        return line != null ? line[prefix.Length..].Split('\t')[0].Trim() : await CurrentBranchAsync(checkout, token);
    }
}
