using Kugg.Dashboard.Features.Runners;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;

namespace Kugg.Dashboard.Features.Jobs;

internal static class CardHandoff
{
    internal static bool CanTakeOver(Card job, bool live) =>
        job.Ended == null && job.Recovery == null &&
        (job.Stage != Stage.NeedsHuman || job.AwaitingRepositoryAt != null) &&
        (!live || QueuedAssignment(job) != null);

    internal static string? QueuedAssignment(Card job) =>
        job.Assignment is { LeaseId: null, DeliveryLeaseId: null, PublicationPending: false } grant &&
        grant.Attempt == 0 ? grant.Id : null;

    // Consent is for this exact snapshot. A newer upload invalidates it.
    internal static string? RestartWithoutDraft(Card job, bool live)
    {
        if (live || job.Ended != null || job.Assignment != null || job.Recovery is not { } point ||
            job.DiscardUnfinishedWork || string.IsNullOrWhiteSpace(job.Repo) ||
            !(job.Stage == Stage.Failed || job.StoppedByOwner) || job.Stage == Stage.NeedsHuman ||
            point.Board != job.Workflow?.Board || point.Step != (job.Stage == Stage.Failed ? job.FailedAt : job.Stage) ||
            !RunnerMatching.IsValidCommitId(point.BaseHead) ||
            (job.PublishedHead != null && job.PublishedHead != point.BaseHead)) return null;
        return point.Id.ToString("N");
    }

    internal static string? Note(Card job, bool live)
    {
        if (job.Ended != null || live) return null;
        if (job.Stage == Stage.NeedsHuman && job.AwaitingRepositoryAt == null)
            return "Answer the current question without changing the runner owner.";
        if (job.Assignment?.DeliveryLeaseId != null)
            return "Resume to finish applying the saved files. Check server storage if delivery remains blocked.";
        if (job.Assignment?.PublicationPending == true)
            return "Resume to verify the prepared commit on the remote branch before starting new work.";
        if (RestartWithoutDraft(job, live) != null)
            return $"Resume with the paired recovery key or explicitly take over from {job.Recovery!.BaseHead} with restartWithoutDraft. The card loses access to the private draft. Local files stay on the original machine.";
        if (job.Recovery != null)
            return "Resume with the paired recovery key. Newer edits may still be on the original machine.";
        if (job.AwaitingTakeover || job.Repo == null) return null;
        return job.PublishedHead is { } head
            ? $"Last confirmed commit {head}. Check the original checkout for newer edits."
            : "No shared commit confirmed. Check the original checkout for local changes before repeating work.";
    }
}
