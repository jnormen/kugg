namespace Kugg.Engine;

/// <summary>
/// One agent run: a step (spec-writer, builder, a reviewer…), with what its CLI reported.
/// Token counts and cost are only what the CLI itself reports — nothing is estimated from a price
/// list. <see cref="CostUsd"/> is exact when set (Claude's result event); <see cref="Credits"/> is
/// what Copilot reports, in GitHub AI credits; <see cref="CostNote"/> carries a CLI's own unit when
/// it reports neither (an older Copilot's premium requests), or says why there is nothing.
/// </summary>
public sealed class StepRun
{
    private const decimal DollarsPerCredit = 0.01m;

    public required string Step { get; set; }
    /// <summary>One invocation, including retries on the same model. Older cards have no ID.</summary>
    public Guid? AttemptId { get; init; }
    /// <summary>The model requested at launch. Models below are reported by the CLI.</summary>
    public string? RequestedModel { get; set; }
    /// <summary>Kept under its name from before the rename: <c>board.json</c> and the page read it.</summary>
    public StepVisit? WorkspaceRun { get; set; }
    public string? Tool { get; set; }
    public string? TraceId { get; set; }
    // Transient parser state for this attempt only. Never persist provider error payloads.
    internal string? ConnectionFailure { get; set; }
    internal bool FailedBeforeWork { get; set; }

    /// <summary>running, done, error, timeout or stalled (no output for too long, so it was stopped).</summary>
    public string Status { get; set; } = StepStatus.Running;

    public DateTimeOffset Started { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? Ended { get; set; }

    /// <summary>When the agent last did something. A CLI's "still running" heartbeats don't count:
    /// a hung command sends them for ever.</summary>
    public DateTimeOffset? LastEventAt { get; set; }

    public List<string> Models { get; set; } = [];

    /// <summary>True when the CLI supplied input and output totals. Partial counts cannot establish usage.</summary>
    public bool TokensReported { get; set; }

    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long CacheReadTokens { get; set; }
    public long CacheWriteTokens { get; set; }
    public long ThinkingTokens { get; set; }
    public decimal? CostUsd { get; set; }

    /// <summary>GitHub AI credits, as Copilot reports them (its usage file's <c>totalNanoAiu</c>).
    /// GitHub bills them at a fixed $0.01 each.</summary>
    public decimal? Credits { get; set; }
    internal long PromptTokens => InputTokens + CacheReadTokens + CacheWriteTokens;
    internal decimal? KnownCostUsd => CostUsd ?? Credits * DollarsPerCredit;

    public string? CostNote { get; set; }
    public long? DurationMs { get; set; }
    public int? Turns { get; set; }
    public string? SessionId { get; set; }

    /// <summary>The run's readable log, relative to the job folder.</summary>
    public string? Log { get; set; }

    /// <summary>The outcome the run returned to its step. Null while it runs, and when it delivered none.</summary>
    public string? Outcome { get; set; }

    /// <summary>The agent ID named by this assignment in the step.</summary>
    public string? Agent { get; set; }

    /// <summary>Whether this run had write access to the repository (<c>write</c> or <c>read-only</c>).</summary>
    public string? Access { get; set; }

    /// <summary>The skills the run was given, so cost and outcomes can be compared per skill set.</summary>
    public List<string> Skills { get; set; } = [];

    /// <summary>The last few things the agent did ("Bash: dotnet test", a line of text).</summary>
    public List<string> Recent { get; set; } = [];
    internal string? DefinitionRoot { get; set; }
    public string[]? PromptFiles { get; set; }
    public ContextUsage? Context { get; set; }
    public List<ToolSignal> Signals { get; set; } = [];

    /// <summary>A copy safe to hand to another thread while this one keeps changing.</summary>
    public StepRun Snapshot()
    {
        var copy = (StepRun)MemberwiseClone();
        copy.Models = [.. Models];
        copy.Recent = [.. Recent];
        copy.Signals = [.. Signals];
        copy.Skills = [.. Skills];
        return copy;
    }
}
