using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Actions;
using Kugg.Infrastructure.Processes;

namespace Kugg.Features.CardExecution;

/// <summary>One attempt, independent of how the agent was invoked.</summary>
public sealed class StepRun
{
    public required string Step { get; set; }
    /// <summary>One invocation, including retries on the same model. Older cards have no ID.</summary>
    public Guid? AttemptId { get; init; }
    /// <summary>The model requested at launch. Models below are reported by the adapter.</summary>
    public string? RequestedModel { get; set; }
    public string? ModelSource { get; set; }
    /// <summary>Board preference, independent of the effort the provider actually reports.</summary>
    public string? RequestedEffort { get; set; }
    public string? ReportedEffort { get; set; }
    /// <summary>What the agent is told about a report that did not pass. Lives with this attempt only.</summary>
    internal string? RejectedReport
    {
        get;
        set
        {
            field = value;
            if (value != null) ReportRejected = true;
        }
    }
    /// <summary>The agent delivered a report and Kugg refused it. Without this it looks as if none was written.</summary>
    public bool? ReportRejected { get; set; }
    internal string? EffortFallback { get; set; }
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

    /// <summary>True when the adapter supplied input and output totals. Partial counts cannot establish usage.</summary>
    public bool TokensReported { get; set; }

    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long CacheReadTokens { get; set; }
    public long CacheWriteTokens { get; set; }
    public long ThinkingTokens { get; set; }
    public decimal? CostUsd { get; set; }

    /// <summary>Legacy credit field, retained for stored cards and older readers.</summary>
    public decimal? Credits { get; set; }
    internal long PromptTokens => InputTokens + CacheReadTokens + CacheWriteTokens;
    public long CountedTokens() => PromptTokens + OutputTokens;
    public decimal? KnownCostUsd => CostUsd ?? LegacyBilling.Usd(Credits);
    public decimal? PremiumRequests => LegacyBilling.Requests(CostNote);
    public decimal? EstimatedCostUsd { get; set; }
    // Older runs have no presence flags. Only positive values prove an optional counter existed.
    public TokenDetails? TokenDetails { get; set; }
    public TokenDetails? ReportedDetails => TokensReported
        ? TokenDetails ?? new(CacheReadTokens > 0, CacheWriteTokens > 0, ThinkingTokens > 0) : null;
    public string? DurationSource { get; set; }

    public AttemptUsage Usage => new(TokensReported ? CountedTokens() : null,
        TokensReported ? "reported" : "unavailable",
        CostUsd != null && Tool != "tool" ? "reported" : Credits != null ? "calculated" : EstimatedCostUsd != null ? "estimated" : "unavailable",
        DurationMs == null ? "unavailable" : DurationSource ?? "unknown",
        Context == null ? "unavailable" : Context.Activity?.Inferred > 0 ? "reported + inferred" : "observed",
        Context?.Truncated == true || Context?.Saved == false, EstimatedCostUsd);

    public string? CostNote { get; set; }
    public long? DurationMs { get; set; }
    public int? Turns { get; set; }
    public string? SessionId { get; set; }

    /// <summary>The run's readable log, relative to the job folder.</summary>
    public string? Log { get; set; }

    /// <summary>The outcome the run returned to its step. Null while it runs, and when it delivered none.</summary>
    public string? Outcome { get; set; }
    /// <summary>A rejected delivery already requested approval on this visit. A repair cannot revoke it.</summary>
    public string? PendingApprovalOutcome { get; set; }

    /// <summary>The agent ID named by this assignment in the step.</summary>
    public string? Agent { get; set; }

    /// <summary>Whether this run had write access to the repository (<c>write</c> or <c>read-only</c>).</summary>
    public string? Access { get; set; }

    /// <summary>The skills the run was given, so cost and outcomes can be compared per skill set.</summary>
    public List<string> Skills { get; set; } = [];

    /// <summary>The last few things the agent did ("Bash: dotnet test", a line of text).</summary>
    public List<string> Recent { get; set; } = [];
    public List<string> Phases { get; set; } = [];
    // Offsets from the runner clock. Older records have only the labels.
    public List<long?> PhaseStartedMs { get; set; } = [];
    internal string? DefinitionRoot { get; set; }
    public PromptUsage? PromptUsage { get; set; }
    public string[]? PromptFiles { get; set; }
    public ModelUsage[]? ModelUsage { get; set; }
    public ProcessUsage? Resources { get; set; }
    public long? FirstActivityMs { get; set; }
    public int? UnavailableTools { get; set; }
    public bool? ModelRejected { get; set; }
    public bool? ConnectionFailed { get; set; }
    public int? Compactions { get; set; }
    public int? UsageSamples { get; set; }
    public long? ContextWindow { get; set; }
    public ContextUsage? Context { get; set; }
    public List<ToolSignal> Signals { get; set; } = [];

    /// <summary>A copy safe to hand to another thread while this one keeps changing.</summary>
    public StepRun Snapshot()
    {
        var copy = (StepRun)MemberwiseClone();
        copy.Models = [.. Models];
        copy.Recent = [.. Recent];
        copy.Phases = [.. Phases];
        copy.PhaseStartedMs = [.. PhaseStartedMs];
        copy.Signals = [.. Signals];
        copy.Skills = [.. Skills];
        return copy;
    }
}

public sealed record TokenDetails(bool CacheRead, bool CacheWrite, bool Reasoning);

public sealed record AttemptUsage(long? Tokens, string TokenSource, string CostSource,
    string DurationSource, string ContextSource, bool LimitedHistory, decimal? EstimatedCostUsd);

public sealed record ModelUsage(string Model, long? Input, long? Output, long? CacheRead, long? CacheWrite,
    long? Reasoning, long? ContextWindow, decimal? CostUsd)
{
    public long? Tokens => Input + Output + (CacheRead ?? 0) + (CacheWrite ?? 0);
}
