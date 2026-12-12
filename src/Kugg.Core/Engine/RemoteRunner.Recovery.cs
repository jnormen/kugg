using Kugg.Boards;

namespace Kugg.Engine;

internal sealed partial class RemoteRunner
{
    // Private to this process. A server-prepared publication takes precedence.
    private sealed record FinishedStep(StepAssignment Assignment, BoardRuntime Store, Card Job, string? SourceHead, RunnerCall Report);
    private FinishedStep? _unreported;

    // Prompt inputs also travel in the card itself. Ignore changing telemetry and lease metadata.
    private static bool SameCardInputs(Card before, Card now) =>
        before.Id == now.Id && before.Stage == now.Stage && before.Title == now.Title &&
        before.Reference == now.Reference && before.Type == now.Type && before.Repo == now.Repo &&
        before.AutoBuild == now.AutoBuild && before.Feedback.SequenceEqual(now.Feedback) &&
        before.Workflow?.StartingModel == now.Workflow?.StartingModel &&
        before.Workflow?.ChosenModel == now.Workflow?.ChosenModel;

    private async Task<PlacedStep?> RecoverCompletedAsync(StepAssignment next, CancellationToken token)
    {
        var saved = Volatile.Read(ref _unreported);
        if (saved == null || next.Assignment != saved.Assignment.Assignment) return null;
        if (!ReferenceEquals(Interlocked.CompareExchange(ref _unreported, null, saved), saved)) return null;
        var (prior, store, job, start, report) = saved;
        // The server increments Attempt for every grant under this assignment ID.
        // A gap means another lease intervened, even if it is now free again.
        if (next.Attempt != prior.Attempt + 1 || next.LeaseId == prior.LeaseId ||
            next.PreparedHead != null || next.SharesCardStore || next.State is not { } current ||
            prior.State is not { } original || !SameCardInputs(original, current) ||
            current.DiscardUnfinishedWork || current.PublishedHead != job.PublishedHead ||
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
                await git.CleanHeadAsync(tree, token) != (report.PublishedHead ?? start)) return null;
            var source = current.PublishedHead == null ? job.Base : job.Branch;
            var tip = await git.RunAsync(store.Root, $"ls-remote --refs origin refs/heads/{source}", token);
            if (!tip.Succeeded || !tip.Output.StartsWith(start + "\t", StringComparison.Ordinal)) return null;
        }
        var definition = BoardDefinition.Load(BoardVersions.Checked(store.Root, next.Board, next.Version));
        return new(next, store, definition, job) { Completed = saved, SourceHead = start };
    }
}
