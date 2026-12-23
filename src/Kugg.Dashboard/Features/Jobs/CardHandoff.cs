using Kugg.Dashboard.Features.Runners;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;

namespace Kugg.Dashboard.Features.Jobs;

/// <param name="StartOverFrom">The step where the unpushed work began, or null when it began on another board.</param>
internal sealed record UnpushedWork(string? Owner, string Computer, string? StartOverFrom, string Explanation);

internal static class CardHandoff
{
    internal static bool CanTakeOver(Card job, bool live) =>
        job.Ended == null && job.Recovery == null &&
        (job.Stage != Stage.NeedsHuman || job.AwaitingRepositoryAt != null) &&
        (!live || QueuedAssignment(job) != null);

    /// <summary>What a person needs to know before continuing work that only another computer has.</summary>
    internal static UnpushedWork? UnpushedWork(Card job) =>
        job is { Ended: null, LocalWork: { } work, WorkPlace: { } place }
            ? new(place.Owner, place.RunnerName, work.Board == job.Progress.Board ? work.Step : null,
                $"The work so far is not pushed. It is only on {(place.Owner is { } owner ? owner + "'s computer" : "one computer")} ({place.RunnerName}).")
            : null;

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
        if (UnpushedWork(job) is { } unpushed)
            return $"{unpushed.Explanation} Resume on that computer, or let someone else start over with take_over_card and startOver.";
        if (job.AwaitingTakeover || job.Repo == null) return null;
        return job.PublishedHead is { } head
            ? $"Last confirmed commit {head}. Check the original checkout for newer edits."
            : "No shared commit confirmed. Check the original checkout for local changes before repeating work.";
    }
}
