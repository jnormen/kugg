using System.Diagnostics;
using System.Text.Json.Serialization;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Insights;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Storage;

namespace Kugg.Domain.Cards;

/// <summary>Durable deduplication within the originating board, independent of subsequent edits.</summary>
public sealed record IntakeReceipt(string Key, string RequestHash);

/// <summary>One line of the job's timeline.</summary>
public sealed record JobEvent(DateTimeOffset At, string Text,
    string? Workspace = null, string? StepId = null, string? Outcome = null, string? Destination = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Comparison = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Delayed = false)
{
    public const string QuestionPrefix = "Waiting for a response: ";

    /// <summary>The card paused here for its owner's answer. Read from the text, so older cards answer too.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AsksOwner => Text.StartsWith(QuestionPrefix, StringComparison.Ordinal);
}
public sealed record CardInteraction(DateTimeOffset At, string Action, string? Actor, int? Visit = null);
public sealed record StepVisit(int Visit, string StepId, string StepName, string? Icon, bool Parallel, string? Workspace = null,
    string? ResultName = null);
public sealed record ToolSignal(long Sequence, DateTimeOffset At, string Tool, string? Path, bool BoardFile = false);

/// <summary>The process running a job, so <c>resume</c> can tell a live job from an orphaned one.</summary>
public sealed record JobOwner(int Pid, DateTime StartedUtc, string Machine)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid Navigator { get; init; }

    // A previously read snapshot must not turn into an interrupted card just because
    // normal navigation finished while the dashboard was building its response.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> FailedReleases = new();
    internal void ReleaseFailed() => FailedReleases.TryAdd(Navigator, 0);
    internal void Replaced() => FailedReleases.TryRemove(Navigator, out _);

    public static JobOwner Current()
    {
        using var self = Process.GetCurrentProcess();
        return new JobOwner(self.Id, self.StartTime.ToUniversalTime(), Environment.MachineName);
    }

    /// <summary>True when the owning process still runs. Another machine's owner (a repo on a share)
    /// counts as alive: it can't be checked from here, and guessing wrong would run the job twice.</summary>
    public bool IsAlive() => Inspect() != false;

    internal bool? Inspect()
    {
        if (!Machine.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            return null;
        // The dashboard can outlive a navigator whose final board write failed.
        if (Pid == Environment.ProcessId && Navigator != Guid.Empty && FailedReleases.ContainsKey(Navigator)) return false;
        try
        {
            using var process = Process.GetProcessById(Pid);
            return Math.Abs((process.StartTime.ToUniversalTime() - StartedUtc).TotalSeconds) < StartTimeToleranceSeconds;
        }
        catch (ArgumentException) { return false; }          // no such process
        catch (InvalidOperationException) { return false; }   // exited
        catch (System.ComponentModel.Win32Exception) { return null; } // exists, but not ours to inspect
    }

    private const double StartTimeToleranceSeconds = 2;
}

/// <summary>A pull request associated with a card, shown on the card and in its summary.</summary>
public sealed record PullRequestReference(int Id, string Url, string Head, string Status, string? MergeCommit = null,
    bool RequiresHuman = false, string? ObservationStep = null, string? WaitReason = null);

/// <summary>Where the unpushed commits of a card end, and the step that made the first of them.</summary>
/// <param name="Head">The last of them in the card's first repository, or null when only its other repositories have some.</param>
public sealed record LocalWork(string? Head, string Board, string Step);

/// <summary>A computer that holds a worktree of a card, and whose card it was then.</summary>
public sealed record WorkPlace(string RunnerId, string RunnerName, string? Owner);

/// <summary>An old worktree with work that was never pushed, and what is in it.</summary>
public sealed record OldWork(string RunnerId, string RunnerName, string? Owner, string Repository, string Detail);

/// <summary>One card on a board. The engine keeps where it is (<see cref="Stage"/>, <see cref="Workflow"/>),
/// what ran (<see cref="Steps"/>, <see cref="Events"/>) and who owns it.</summary>
public sealed class Card
{
    public required string Id { get; set; }
    public required string Title { get; set; }
    public required string Branch { get; set; }
    public required string Base { get; set; }

    /// <summary>The merge commit on the base branch, once merged: what the job changed stays
    /// viewable after its branch is deleted.</summary>
    public string? MergeCommit { get; set; }

    public RecoveryPoint? Recovery { get; set; }
    public string? RecoveryStatus { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CleanStartHead { get; set; }

    public string? PublishedHead { get; set; }

    /// <summary>The commit a runner said it was about to push. Until it reports the push, origin's branch is
    /// at <see cref="PublishedHead"/> or here, and both are the job's own work.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PushingHead { get; set; }

    /// <summary>Accepted commits that are not pushed yet. Only the computer in <see cref="WorkPlace"/> has them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalWork? LocalWork { get; set; }

    /// <summary>The runner that last took a step in the card's repository: its worktree is there.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkPlace? WorkPlace { get; set; }

    /// <summary>Other computers that still hold a worktree of the card, from before someone else continued it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<WorkPlace>? LeftBehind { get; set; }

    /// <summary>Work that only another computer has, found when the ended card was cleaned up. Its owner decides.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<OldWork>? OldWork { get; set; }

    internal void LeaveBehind(WorkPlace place)
    {
        if (LeftBehind?.Any(other => other.RunnerId == place.RunnerId) != true) (LeftBehind ??= []).Add(place);
    }

    /// <summary>How many times the card's work was started over. Each time gets a worktree of its own.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int WorkAttempt { get; set; }

    public PullRequestReference? PullRequest { get; set; }

    // Older cards have no positive evidence that every step allowed deletion. This includes
    // snapshots where a missing step setting was previously written as retainBranch: false.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowBranchDeletion { get; set; }

    // Older snapshots can contain external references but no explicit retention setting.
    [JsonIgnore]
    internal bool KeepPublishedBranch => !AllowBranchDeletion || Milestones is { Count: > 0 } || MilestonesTruncated
        || PullRequest != null || Steps.Any(run => run.Status != StepStatus.Done);

    /// <summary>The job's git worktree, recorded once it exists.</summary>
    public string? Worktree { get; set; }

    /// <summary>True when the owner asked to discard uncommitted files in the card's worktree
    /// before retrying the interrupted step. Cleared once the worktree is prepared.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DiscardUnfinishedWork { get; set; }

    public string Stage { get; set; } = "";
    public WorkflowProgress? Workflow { get; set; }

    /// <summary><see cref="Workflow"/> of a card the workspace engine runs: it always has one.</summary>
    [JsonIgnore]
    internal WorkflowProgress Progress => Workflow ?? throw new InvalidOperationException("Missing workflow state.");

    /// <summary>The card waits on a suggestion to reject it, with a step that can look at it again. Every
    /// answer goes to that step. The owner accepts the rejection by cancelling or archiving the card.</summary>
    [JsonIgnore]
    internal bool ReconsidersRejection => Progress is { Destination: Kugg.Domain.Cards.Stage.Rejected, Rework: not null };

    /// <summary>Started with <c>--auto</c>: the card passes the checkpoints a board marks
    /// <c>unless-auto</c> without waiting for a human.</summary>
    public bool AutoBuild { get; set; }

    /// <summary>The card type ID from the board — see <see cref="JobType"/>. Null until known.</summary>
    public string? Type { get; set; }

    /// <summary>Fields extracted from the specification using the card's saved board definition.</summary>
    public List<CardFieldValue>? CardFields { get; set; }
    public int? CardFieldsVisit { get; set; }

    /// <summary>Where the request came from, as given when the card was created: a ticket key or a
    /// URL. The engine never reads it. Tools get it as <c>KUGG_REF</c>, prompts as <c>{{ref}}</c>.</summary>
    public string? Reference { get; set; }

    /// <summary>What the card is about: see <see cref="CardTags"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Tags { get; set; }

    /// <summary>Tags the board used when an untagged card was created. The first step picks from them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? TagChoices { get; set; }

    /// <summary>The repository the card works in: its git address (<see cref="RepoAddress"/>), or the
    /// local path of a repository without a remote.</summary>
    public string? Repo { get; set; }

    /// <summary>The repositories the card works in besides <see cref="Repo"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<JobRepository>? OtherRepositories { get; set; }

    internal void Update(JobRepository repository)
    {
        OtherRepositories = [.. (OtherRepositories ?? []).Select(other => other.Repo == repository.Repo ? repository : other)];
        if (LocalWork is { Head: null } && !OtherRepositories.Exists(other => other.LocalHead != null)) LocalWork = null;
    }

    /// <summary>The version of each board the card runs on, by board key: see <see cref="BoardVersions"/>.</summary>
    public Dictionary<string, string> BoardVersions { get; set; } = [];

    /// <summary>Set while the card waits for its repository: the step it starts at once one is chosen.</summary>
    public string? AwaitingRepositoryAt { get; set; }

    /// <summary>The person chose to go on with files only. Steps that want a repository then run without one,
    /// unless the card is given one later.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool WithoutRepository { get; set; }

    /// <summary>The entry source, including a published trigger for local imports.</summary>
    public string? Source { get; set; }
    public IntakeReceipt? Intake { get; init; }

    /// <summary>The CLI reported at creation, independent of later runner or owner changes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceCli { get; init; }

    // The runner owner can change on takeover. Keep human decisions independently of the rolling event log.
    public List<CardInteraction> Interactions { get; set; } = [];

    /// <summary>The current owner for runner matching.</summary>
    public string? StartedBy { get; set; }

    /// <summary>True for a card handed to the team's runners. Otherwise the card is its starter's own:
    /// only a runner of the person who started it takes its steps.</summary>
    public bool TeamRuns { get; set; }

    /// <summary>The step that waits for a runner or is with one, on a server that hands its steps out.
    /// Kept with the card so a restarted server offers the same work again, and a runner that was
    /// working on it through the restart can still hand it in.</summary>
    public StepLease? Assignment { get; set; }

    /// <summary>The owner's answers and instructions (files in the job folder) the next agents must read.</summary>
    public List<string> Feedback { get; set; } = [];

    public string? Decision { get; set; }
    public string? Note { get; set; }
    public string? FailedAt { get; set; }
    public string? Tool { get; set; }

    /// <summary>Agents running right now, and since when.</summary>
    public Dictionary<string, DateTimeOffset> Running { get; set; } = [];

    /// <summary>Every agent run of this job, with its tokens, cost and recent activity.</summary>
    public List<StepRun> Steps { get; set; } = [];

    public JobOwner? Owner { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ReportMilestone>? Milestones { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MilestonesTruncated { get; set; }
    public List<JobEvent> Events { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int EventOffset { get; set; }
    internal int EventCount => EventOffset + Events.Count;
    /// <summary>Server-recorded measurements outside the rolling event log. Null on legacy cards.</summary>
    public List<QualityEvent>? QualityEvents { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset Updated { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? Ended { get; set; }
    public bool? Successful { get; set; }
    public bool CleanupPending { get; set; }
    public bool DiffUnavailable { get; set; }

    internal const int MaxEvents = 200;

    /// <summary>How the event of a run its owner stopped begins. The page tells such a stop from an
    /// interrupted run by the same words.</summary>
    internal const string StoppedByOwnerText = "Stopped by the owner";

    /// <summary>True when the owner stopped the card's run and nothing has run on it since: the card
    /// stays where it is until someone asks for it to go on.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OwnerStopped { get; set; }

    internal bool StoppedByOwner => OwnerStopped ??
        Events.LastOrDefault()?.Text.StartsWith(StoppedByOwnerText, StringComparison.Ordinal) == true;

    internal void RecordOwnerStop(string detail)
    {
        OwnerStopped = true;
        Log($"{StoppedByOwnerText} in {Stage}{detail}");
    }

    /// <summary>True when the card was created without an agent CLI and waits to be claimed from a CLI.</summary>
    public bool AwaitingTakeover { get; set; }

    internal bool IsInterruptedWorkspaceJob => IsWorking && Owner?.IsAlive() != true;

    /// <summary>True while a runner has work to do on this card (as opposed to waiting for a human).</summary>
    public bool IsWorking => Workflow != null && Ended == null
        && Stage is not (Kugg.Domain.Cards.Stage.NeedsHuman or Kugg.Domain.Cards.Stage.Failed or StepStatus.Stopped);

    /// <summary>No runner works on the card any more: release it and close the runs it left open.</summary>
    internal void StopRuns()
    {
        Owner = null;
        StopAttempts();
    }

    internal void StopAttempts()
    {
        Running.Clear();
        foreach (var run in Steps.Where(s => s.Status == StepStatus.Running))
        {
            run.Status = StepStatus.Stopped;
            run.Ended = DateTimeOffset.Now;
        }
    }

    public void Log(string text, string? workspace = null, string? stepId = null) =>
        Log(new JobEvent(DateTimeOffset.Now, text, Workspace: workspace, StepId: stepId));

    internal void MergeEvents(List<JobEvent> events)
    {
        // A pulse may still include a prefix evicted by the server's own events.
        var known = Events.ToHashSet();
        var lastShared = events.FindLastIndex(known.Contains);
        for (var index = lastShared + 1; index < events.Count; index++) Log(events[index]);
    }

    public void Log(JobEvent entry)
    {
        Events.Add(entry);
        if (Events.Count > MaxEvents)
        {
            EventOffset += Events.Count - MaxEvents;
            Events.RemoveRange(0, Events.Count - MaxEvents);
        }
    }
}
