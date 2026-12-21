using Kugg.Features.CardExecution;

namespace Kugg.Domain.Cards;

internal sealed record CardAction(string Id, string Label)
{
    internal static readonly CardAction Resume = new("resume", "Resume");
    internal static readonly CardAction Instructions = new("instructions", "Resume with instructions");
    internal static readonly CardAction Answer = new("answer", "Send answer");
    internal static readonly CardAction Rework = new("rework", "Request changes");
    internal static readonly CardAction Consult = new("consult", "Get advice");
    internal static readonly CardAction Cancel = new("cancel", "Cancel card");
    internal static readonly CardAction Stop = new("stop", "Stop run");

    internal static IReadOnlyList<CardAction> Available(Card job, bool live)
    {
        if (job.Ended != null || job.Workflow == null) return [];
        // A consultation leaves the card waiting: it keeps what it offers, and the consultation can be stopped.
        if (live && !Consulting(job)) return [Stop];
        if (job.Assignment?.PublicationPending == true) return [Resume];
        if (job.AwaitingTakeover) return [Cancel];
        if (job.Stage == Stage.NeedsHuman)
        {
            if (job.AwaitingRepositoryAt != null) return [Answer, Cancel];
            List<CardAction> actions = [];
            if (job.Workflow.Destination != null) actions.Add(Answer);
            if (job.Workflow.Rework != null) actions.Add(Rework);
            actions.Add(Consult);
            actions.Add(Cancel);
            if (live) actions.Add(Stop);
            return actions;
        }
        return job.IsWorking || job is { Stage: Stage.Failed, FailedAt: not null } ? [Resume, Instructions, Cancel] : [Cancel];
    }

    /// <summary>True when what runs on the card is only advice on the question it waits on.</summary>
    internal static bool Consulting(Card job) =>
        job.Stage == Stage.NeedsHuman && job.Running.Count > 0 && job.Running.Keys.All(name => name.StartsWith("consult-", StringComparison.Ordinal));

    internal void Require(Card job)
    {
        var live = job.Owner?.IsAlive() == true;
        if (!Available(job, live).Contains(this))
            throw new InvalidOperationException($"'{Label}' is unavailable for this card. Refresh its available actions.");
        // The waiting actions stay on the card during a consultation, but only Stop may be taken until it ends.
        if (live && this != Stop)
            throw new InvalidOperationException($"An agent is being asked for advice on this card. Wait for the advice, or stop it, before '{Label}'.");
    }
}
