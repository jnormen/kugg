namespace Kugg.Engine;

/// <summary>The stages this CLI names itself. Every other stage of a card is a step or end state
/// of its own board. The engine sets <see cref="NeedsHuman"/>, <see cref="Failed"/> and, for a
/// cancelled card, <see cref="Rejected"/>; the dashboard reads <see cref="Merged"/>.</summary>
public static class Stage
{
    public const string NeedsHuman = "needs-human";
    public const string Merged = "merged";
    public const string Failed = "failed";
    public const string Rejected = "rejected";
}

/// <summary>How one run of a step's member stands, as <c>board.json</c> keeps it and the page reads it.</summary>
public static class StepStatus
{
    public const string Running = "running";
    public const string Done = "done";
    public const string Error = "error";
    public const string Timeout = "timeout";
    /// <summary>It produced nothing for too long, so it was stopped.</summary>
    public const string Stalled = "stalled";
    /// <summary>It made the same call over and over, so it was stopped.</summary>
    public const string Looping = "looping";
    /// <summary>Its card stopped while it ran.</summary>
    public const string Stopped = "stopped";
}

public static class Verdict
{
    public const string Pending = "pending";
    public const string Pass = "PASS";
    public const string Fail = "FAIL";
}
