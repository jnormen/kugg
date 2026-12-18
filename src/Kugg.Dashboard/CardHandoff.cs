using Kugg.Engine;

namespace Kugg.Dashboard;

internal static class CardHandoff
{
    internal static bool CanTakeOver(Card job, bool live) =>
        job.Ended == null && job.Recovery == null &&
        (job.Stage != Stage.NeedsHuman || job.AwaitingRepositoryAt != null) &&
        (!live || QueuedAssignment(job) != null);

    internal static string? QueuedAssignment(Card job) =>
        job.Assignment is { LeaseId: null, DeliveryLeaseId: null, PublicationPending: false } grant &&
        grant.Attempt == 0 ? grant.Id : null;

    internal static string? Note(Card job, bool live)
    {
        if (job.Ended != null || live) return null;
        if (job.Stage == Stage.NeedsHuman && job.AwaitingRepositoryAt == null)
            return "Answer the current question without changing the runner owner.";
        if (job.Assignment?.DeliveryLeaseId != null)
            return "Resume to finish applying the saved files. Check server storage if delivery remains blocked.";
        if (job.Assignment?.PublicationPending == true)
            return "Resume to verify the prepared commit on the remote branch before starting new work.";
        if (job.Recovery != null)
            return "Resume with the paired recovery key. Newer edits may still be on the original machine.";
        if (job.AwaitingTakeover || job.Repo == null) return null;
        return job.PublishedHead is { } head
            ? $"Last confirmed commit {head}. Check the original checkout for newer edits."
            : "No shared commit confirmed. Check the original checkout for local changes before repeating work.";
    }
}
