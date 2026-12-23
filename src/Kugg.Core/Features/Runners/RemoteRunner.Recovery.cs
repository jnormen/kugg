using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Runners;

internal sealed partial class RemoteRunner
{
    // Private to this process. A server-prepared publication takes precedence.
    private sealed record FinishedStep(StepAssignment Assignment, BoardRuntime Store, Card Job, string? SourceHead, RunnerCall Report);
    // Bound recovery memory even when acquisition is unlimited. Keep the former local cache size.
    private const int DefaultRecoveryEntries = 8;
    private readonly List<FinishedStep> _unreported = [];

    private void RememberResult(FinishedStep step)
    {
        lock (_unreported)
        {
            _unreported.RemoveAll(old => old.Assignment.Assignment == step.Assignment.Assignment);
            _unreported.Add(step);
            if (_unreported.Count > (MaxConcurrentSteps ?? DefaultRecoveryEntries)) _unreported.RemoveAt(0);
        }
    }

    private FinishedStep? TakeResult(string assignment)
    {
        lock (_unreported)
        {
            var index = _unreported.FindIndex(step => step.Assignment.Assignment == assignment);
            if (index < 0) return null;
            var saved = _unreported[index];
            _unreported.RemoveAt(index);
            return saved;
        }
    }

    // Prompt inputs also travel in the card itself. Ignore changing telemetry and lease metadata.
    private static bool SameCardInputs(Card before, Card now) =>
        before.Id == now.Id && before.Stage == now.Stage && before.Title == now.Title &&
        before.Reference == now.Reference && before.Type == now.Type && before.Repo == now.Repo &&
        before.AutoBuild == now.AutoBuild && before.Feedback.SequenceEqual(now.Feedback) &&
        before.Workflow?.StartingModel == now.Workflow?.StartingModel &&
        before.Workflow?.ChosenModel == now.Workflow?.ChosenModel;

    private async Task<PlacedStep?> RecoverCompletedAsync(StepAssignment next, CancellationToken token)
    {
        var saved = TakeResult(next.Assignment);
        if (saved == null) return null;
        var (prior, store, job, start, report) = saved;
        // The server increments Attempt for every grant under this assignment ID.
        // A gap means another lease intervened, even if it is now free again.
        if (next.Attempt != prior.Attempt + 1 || next.LeaseId == prior.LeaseId ||
            next.PreparedHead != null || next.SharesCardStore || next.State is not { } current ||
            prior.State is not { } original || !SameCardInputs(original, current) ||
            current.DiscardUnfinishedWork || current.PublishedHead != job.PublishedHead || current.LocalWork != job.LocalWork ||
            next.Visit != prior.Visit || next.Card != prior.Card || next.Step != prior.Step ||
            next.WorkspaceId != prior.WorkspaceId || next.Board != prior.Board || next.HomeBoard != prior.HomeBoard ||
            next.Version != prior.Version || next.Repository != prior.Repository || next.Cli != prior.Cli ||
            next.UsesRepository != prior.UsesRepository || !next.Members.SequenceEqual(prior.Members) ||
            !next.Files.SequenceEqual(prior.Files) || report.Results is not { Count: > 0 } results)
            return null;

        var folder = Path.Combine(store.JobDirectory(next.Card), $"visit-{next.Visit}");
        foreach (var member in results)
        {
            if (!next.Members.Contains(member.Member)) return null;
            var receipt = StepDelivery.ReadReceipt(Path.Combine(folder, member.Member + StepDelivery.ReceiptFile));
            if (receipt != new MemberReport(member.Member, member.Outcome, member.Report)) return null;
        }
        if (next.UsesRepository)
        {
            if (start == null || current.Branch != job.Branch || current.Base != job.Base) return null;
            var git = new GitCli(processes);
            var tree = StepRunner.Worktree(job);
            if (!await git.IsCardWorktreeAsync(store.Root, tree, job.Branch, token) ||
                await git.CleanHeadAsync(tree, token) != (report.LocalHead ?? report.PublishedHead ?? start)) return null;
            if (!await OthersAreAsReportedAsync(git, job, current, report, token)) return null;
            var source = current.PublishedHead == null ? job.Base : job.Branch;
            var tip = await git.RunAsync(store.Root, $"ls-remote --refs origin refs/heads/{source}", token);
            if (job.LocalWork == null && (!tip.Succeeded || !tip.Output.StartsWith((current.PublishedHead ?? start) + "\t", StringComparison.Ordinal))) return null;
        }
        var definition = BoardDefinition.Load(CheckedPrivateVersion(store, next));
        return new(next, store, definition, job) { Completed = saved, SourceHead = start };
    }
}
