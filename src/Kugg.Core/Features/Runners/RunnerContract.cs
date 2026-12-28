using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Actions;
using Kugg.Features.Harnesses;

namespace Kugg.Features.Runners;

/// <summary>One file that travels between the server and a runner, named without a path of either
/// machine.</summary>
/// <param name="Root">Which folder it belongs to: <c>card</c> (the card's own folder), <c>version</c>
/// (the board's definition as the card runs on it) or <c>board</c> (the board's standing decisions and settings).</param>
/// <param name="Path">Its path below that folder, with forward slashes.</param>
/// <param name="Content">Its bytes, base64.</param>
/// <param name="Deleted">Remove the file when applying a report.</param>
internal sealed record RunnerFile(string Root, string Path, string Content, bool Deleted = false)
{
    public const string Card = "card", Version = "version", Board = "board";
}

/// <summary>One visit of a card to a step, as a runner gets it: which work it is, the lease it holds
/// on it for this attempt, and everything the step reads: the card, its files, the board's version.</summary>
/// <param name="Assignment">The work's ID: the same for every attempt at it.</param>
/// <param name="Board">The board the card is on now; <paramref name="HomeBoard"/> the one it started on, which keeps its files.</param>
/// <param name="Attempt">1 for the first runner that takes it, one more each time a lease on it is lost.</param>
/// <param name="LeaseId">What the runner sends with each pulse and with its report. A new attempt has a new one.</param>
/// <param name="LeaseSeconds">How long the lease lasts without a pulse.</param>
/// <param name="Cli">The agent CLI the card runs in: only a runner that has it is given the work.</param>
/// <param name="Repository">The repository the card works in, as its address without scheme.</param>
internal sealed record StepAssignment(string Assignment, string WorkspaceId, string WorkspaceName, string Board, string HomeBoard, string Version,
    string Card, string Step, int Visit, IReadOnlyList<string> Members, int Attempt, string LeaseId, int LeaseSeconds, string? Cli, string? Repository)
{
    /// <summary>The card as the server has it.</summary>
    public Card? State { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SkillScan { get; init; }

    public RunnerOptimization? Optimization { get; init; }
    public bool RecoveryEnabled { get; init; }
    public RecoveryPacket? Recovery { get; init; }

    public bool SharesCardStore { get; init; }

    /// <summary>The harnesses the server's owner added. A member pinned to another runs on the card's harness.
    /// Null from a server that has no harness settings: any harness this runner has may run.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Harnesses { get; init; }

    /// <summary>The server records unpushed commits and gives the next step to the same runner. False from an
    /// older server: the runner then pushes after each writing step.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepsLocalWork { get; init; }

    /// <summary>A later step asks for the push, here or on a board the card can be handed to.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PushesLater { get; init; }

    /// <summary>True when this visit uses the card repository and branch.</summary>
    public bool UsesRepository { get; init; } = true;

    public string? PreparedHead { get; init; }
    public bool PreparedPublication { get; init; } = true;
    public bool PreparedMerge { get; init; }

    public IReadOnlyList<RunnerFile> Files { get; init; } = [];

    /// <summary>The server's span of this step, as a W3C <c>traceparent</c>: the runner's spans join its trace.
    /// Null when the server reports no telemetry.</summary>
    public string? TraceParent { get; init; }
}

/// <summary>A step handed out to runners, as the card remembers it.</summary>
/// <param name="Id">The assignment's ID.</param>
/// <param name="Attempt">How many runners have taken it so far.</param>
/// <param name="LeaseId">The lease of the runner that has it, or null while it waits for one.</param>
public sealed record StepLease(string Id, string Step, int Visit, int Attempt, string? LeaseId)
{
    /// <summary>A stopped delivery must be reconciled before the step can be changed.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PublicationPending { get; init; }
    /// <summary>Identifies the saved file journal without authorizing the old writer.</summary>
    public string? DeliveryLeaseId { get; init; }
    public bool ExclusiveTarget { get; init; }
    /// <summary>Before the first grant, an optional choice for this attempt. After grant, the current runner for diagnostics only.</summary>
    public string? RunnerId { get; init; }
    public string? RecoveryKeyId { get; init; }
    public long RecoverySequence { get; init; }
    public string? RunnerName { get; init; }
    public DateTimeOffset? LastContact { get; init; }
    public DateTimeOffset? CheckAfter { get; init; }
    public DateTimeOffset? Expires { get; init; }
}

/// <summary>Only the pointer and metadata are on the card. The encrypted patch stays outside its files.</summary>
public sealed record RecoveryPoint(Guid Id, string KeyId, string BaseHead, string Board, string Step, DateTimeOffset SavedAt);

/// <summary>Where a card's work in one of its other repositories ends.</summary>
internal sealed record RepositoryHeads(string Repo, string Base, string? PublishedHead, string? LocalHead);

/// <summary>The commit a runner is about to push, in the card's first repository or in the named other one.</summary>
internal sealed record PushIntent(string? Repo, string Head);

/// <summary>What one member delivered, as a runner reports it.</summary>
internal sealed record MemberResult(string Member, string Outcome, string Report);

/// <summary>What a runner asks and says.</summary>
/// <param name="Capacity">Concurrent steps. Zero means unlimited. An omitted value means unknown.</param>
/// <param name="Clis">With a request for work: the agent CLIs the runner has.</param>
/// <param name="Repositories">With a request for work: the repositories it has checked out.</param>
/// <param name="Owners">With a request for work: whose runner this is, as the names its checkouts
/// commit under (<c>git config user.name</c>). A card someone started is given only to that person's runner.</param>
/// <param name="Team">With a request for work: true for a team's runner, which takes the cards handed
/// to the team and no person's own.</param>
/// <param name="State">With a pulse or a report: the card as the step has left it so far.</param>
/// <param name="Files">With a report: the files the step wrote in the card's folder.</param>
/// <param name="Error">With a report: why the step failed, instead of results.</param>
/// <param name="Home">The Kugg folder the runner works in (<see cref="RunnerLimits.HomeOf"/>). A runner
/// that shares the server's has written the card and its files there already: the server takes neither again.</param>
internal sealed record RunnerCall(IReadOnlyList<string>? Clis = null, IReadOnlyList<string>? Repositories = null, int? WaitSeconds = null,
    string? Assignment = null, string? LeaseId = null, IReadOnlyList<MemberResult>? Results = null,
    Card? State = null, IReadOnlyList<RunnerFile>? Files = null, string? Error = null, string? Home = null,
    IReadOnlyList<string>? Owners = null, bool Team = false, string? PublishedHead = null, bool CanPublish = false, bool RequiresPublication = true, Guid? CompletedCleanup = null, bool AcceptCleanups = false,
    string? RecoveryKeyId = null, RecoveryPacket? Recovery = null, string? RecoveryStatus = null, long RecoverySequence = 0,
    int? ProtocolVersion = null, int? Capacity = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool SkillOpt = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    Guid? PollId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool AcceptPendingCleanup = false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SkillScan { get; init; }

    // Optional adapter capabilities for diagnostics. Never used to grant or route work.
    public IReadOnlyDictionary<string, MeasurementSupport>? Measurements { get; init; }

    // With a request for work: the models and login each agent CLI reports. Shown on Harnesses, never used to route work.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, HarnessReport>? Harnesses { get; init; }

    // A take advertises support. Only a separate, leased pulse after the
    // worktree has been reset acknowledges an owner's discard request.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AcceptDiscard { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AcceptCleanStart { get; init; }
    // This runner clones a repository it lacks. One that already has it is still offered the work first.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AcceptClone { get; init; }
    // This runner can work in several repositories for one card.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AcceptOtherRepositories { get; init; }
    // This runner checks every commit against the repository's .gitignore before it pushes, and can open and change that file.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ChecksIgnoreFiles { get; init; }
    // This runner can read a board where an action has an optional outcome, such as a target that moved before the merge.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AcceptOptionalOutcomes { get; init; }
    // The answer to one question about an ignore file.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Kugg.Features.Repositories.IgnoreFileReply? IgnoreFile { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Discarded { get; init; }

    // With a report: where each of the card's other repositories is. With a pulse: the one that was pushed.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RepositoryHeads>? OtherRepositories { get; init; }

    // With a pulse: the push that follows if the server answers that the step may go on. An older server ignores it.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PushIntent? Pushing { get; init; }

    // With a report: the accepted commit that is on this computer only. A pulse with PublishedHead says it was pushed.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? LocalHead { get; init; }

    // With a completed cleanup: the work that was left in place because only this computer has it.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? OldWork { get; init; }

    // Assigned only by the authenticated server. It is never a runner assertion or a report field.
    [System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlySet<string>? AllowedWorkspaces { get; init; }

    internal bool Allows(string? workspace) => AllowedWorkspaces == null || workspace != null && AllowedWorkspaces.Contains(workspace);
}

/// <summary>The answer to a pulse: <see cref="Stop"/> when the owner stopped the card, so the runner ends the step at once.</summary>
internal sealed record PulseAnswer([property: System.Text.Json.Serialization.JsonRequired] bool Stop)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Discarded { get; init; }
}

/// <summary>A finished or cancelled card whose remote branch and runner worktree should be cleaned up
/// by a runner that has a checkout of <paramref name="Repository"/>.</summary>
internal sealed record BranchCleanup(string Repository, string Branch, string Base, string CardId, string? ExpectedHead)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string? WorkspaceId { get; init; }

    public Guid? PendingAssignment { get; init; }

    /// <summary>The one computer this is for. Null for any runner with the repository.</summary>
    public string? RunnerId { get; init; }
    /// <summary>The card's last commit on origin: nothing up to it can be lost.</summary>
    public string? PushedHead { get; init; }
    /// <summary>The owner of the work chose to throw it away.</summary>
    public bool ThrowAway { get; init; }
    // Server-only address for the acknowledgment. Never sent to a runner.
    public string? CardDirectory { get; init; }
}
