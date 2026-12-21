using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Storage;

namespace Kugg.Infrastructure.Observability;

internal sealed record AgentRunResult(string Board, string Step, string Agent, StepRun Run, string Outcome, string? RequestedModel,
    string? Workspace = null);

public static class KuggTelemetry
{
    public const string Name = "Kugg";
    public const string McpSource = "Experimental.ModelContextProtocol";

    // Card ids contain a slug of the user's request. Never send that text to a collector.
    internal static string CardKey(string id) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)).AsSpan(0, 12));

    internal static string Label(string? value) => value is { Length: > 0 and <= 80 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':' or '/')
        && !value.StartsWith('/') && !value.Contains(":/", StringComparison.Ordinal)
        && !value.Contains("..", StringComparison.Ordinal) ? value : "other";

    internal static readonly ActivitySource Source = new(Name);
    internal static readonly Meter Meter = new(Name);
    internal static readonly Counter<long> McpCalls = Meter.CreateCounter<long>(
        "kugg.mcp.calls", "{call}", "Server tool calls by registered tool and application result.");
    internal static readonly Histogram<double> McpDuration = Meter.CreateHistogram<double>(
        "kugg.mcp.duration", "s", "Time in the MCP tool handler, including failed calls.");

    /// <summary>Steps and agents take seconds to hours: the buckets an exporter would choose
    /// by itself end long before that.</summary>
    private static readonly InstrumentAdvice<double> SecondsToHours = new() { HistogramBucketBoundaries = [1, 5, 15, 30, 60, 120, 300, 600, 1200, 1800, 3600, 7200] };

    private static readonly Histogram<double> StepDuration = Meter.CreateHistogram(
        "kugg.step.duration", "s", "How long a card's visit to a step took, from its start to its last agent's outcome.", advice: SecondsToHours);

    private static readonly Histogram<double> AgentDuration = Meter.CreateHistogram(
        "kugg.agent.duration", "s", "How long one run of an agent took: every attempt, also one that failed or was replaced.", advice: SecondsToHours);

    /// <summary>The steps a server's queue holds for runners, and those a runner has a lease on.</summary>
    internal static readonly UpDownCounter<long> StepsWaiting = Meter.CreateUpDownCounter<long>(
        "kugg.runner.steps.waiting", "{step}", "Steps the server holds for runners: offered or with a runner.");

    internal static readonly UpDownCounter<long> StepsLeased = Meter.CreateUpDownCounter<long>(
        "kugg.runner.steps.leased", "{step}", "Steps a runner has a lease on.");

    internal static readonly Histogram<double> StepWait = Meter.CreateHistogram(
        "kugg.runner.step.wait", "s", "How long a step was offered before a runner took it.", advice: SecondsToHours);

    internal static readonly Counter<long> LeasesLost = Meter.CreateCounter<long>(
        "kugg.runner.leases.lost", "{lease}", "Leases that ran out before their runner reported the step.");

    internal static readonly Counter<long> StepsAbandoned = Meter.CreateCounter<long>(
        "kugg.runner.steps.abandoned", "{step}", "Steps that failed because every runner that took them stopped answering.");

    private static readonly Counter<double> AgentCost = Meter.CreateCounter<double>(
        "kugg.agent.cost", "USD", "What agent runs cost, as their CLI reported it.");

    private static readonly Counter<long> AgentTokens = Meter.CreateCounter<long>(
        "kugg.agent.tokens", "{token}", "Tokens agent runs used, by direction: uncached input, output, cache read and cache write.");

    private static readonly Counter<long> CardRuns = Meter.CreateCounter<long>(
        "kugg.card.runs", "{run}", "Runs of a card, by the stage each left it in: done, needs-human, failed, stopped or a step.");

    private static readonly Counter<long> StepRuns = Meter.CreateCounter<long>(
        "kugg.step.runs", "{run}", "Completed step visits by technical result, independent of board outcomes.");
    private static readonly Counter<long> AgentAttempts = Meter.CreateCounter<long>(
        "kugg.agent.attempts", "{attempt}", "All model attempts, including retries, by result and price coverage.");

    /// <summary>Keep an MCP tool and the run it starts together. Other background runs have
    /// their own trace linked to the caller. A human response starts another run.</summary>
    internal static Activity? StartCardRun(Card job, string board, string? workspace = null)
    {
        var caller = Activity.Current;
        var tool = caller?.Source.Name == McpSource;
        if (!tool) Activity.Current = null;
        var activity = tool ? Source.StartActivity("card run") :
            Source.StartActivity("card run", ActivityKind.Internal, default(ActivityContext),
                links: caller == null ? null : [new ActivityLink(caller.Context)]);
        if (activity == null)
        {
            Activity.Current = caller;
            return null;
        }
        activity.SetTag("kugg.board", board);
        activity.SetTag("kugg.workspace", workspace);
        activity.SetTag("kugg.card", CardKey(job.Id));
        activity.SetTag("kugg.card.type", job.Type == null ? null : Label(job.Type));
        activity.SetTag("kugg.agent.cli", Label(job.Tool));
        return activity;
    }

    /// <summary>Close a card run with the stage it left the card in.</summary>
    internal static void CardRunEnded(Activity? activity, string board, Card? job, Exception? error, string? workspace = null)
    {
        var stage = job?.Stage ?? "unknown";
        activity?.SetTag("kugg.stage", stage);
        if (error != null) Failed(activity, error);
        CardRuns.Add(1, new("kugg.workspace", Label(workspace)), new("kugg.board", Label(board)), new("kugg.stage", Label(stage)));
    }

    /// <summary>The span of one step visit, under the card run.</summary>
    internal static Activity? StartStep(Card job, string board, string step, int visit, string? workspace = null)
    {
        var activity = Source.StartActivity($"step {step}");
        activity?.SetTag("kugg.board", board);
        activity?.SetTag("kugg.workspace", workspace);
        activity?.SetTag("kugg.card", CardKey(job.Id));
        activity?.SetTag("kugg.board.version", job.BoardVersions.GetValueOrDefault(board));
        activity?.SetTag("kugg.card.type", job.Type == null ? null : Label(job.Type));
        activity?.SetTag("kugg.step", step);
        activity?.SetTag("kugg.visit", visit);
        return activity;
    }

    /// <summary>Close a step visit: its outcomes, or the error that ended it, and its duration.</summary>
    internal static void StepEnded(Activity? activity, string board, string step, TimeSpan elapsed, IEnumerable<string>? outcomes, Exception? error, string? workspace = null)
    {
        var outcome = error switch
        {
            OperationCanceledException => "cancelled",
            not null => "error",
            _ => string.Join(",", (outcomes ?? []).Distinct().Order(StringComparer.Ordinal)),
        };
        activity?.SetTag("kugg.outcome", outcome);
        if (error != null) Failed(activity, error);
        TagList tags = new() { { "kugg.workspace", Label(workspace) }, { "kugg.board", Label(board) }, { "kugg.step", Label(step) } };
        tags.Add("kugg.result", error switch { null => "completed", OperationCanceledException => "cancelled", _ => "error" });
        StepRuns.Add(1, tags);
        tags.Add("kugg.outcome", Label(outcome));
        StepDuration.Record(elapsed.TotalSeconds, tags);
    }

    /// <summary>The span of a step a runner does for a server, in the trace of the server's own span
    /// of that step when the server sent one.</summary>
    internal static Activity? StartRunnerStep(StepAssignment assignment)
    {
        var activity = ActivityContext.TryParse(assignment.TraceParent, null, isRemote: true, out var parent)
            ? Source.StartActivity($"run step {assignment.Step}", ActivityKind.Consumer, parent)
            : Source.StartActivity($"run step {assignment.Step}", ActivityKind.Consumer);
        activity?.SetTag("kugg.board", assignment.Board);
        activity?.SetTag("kugg.workspace", assignment.WorkspaceId);
        activity?.SetTag("kugg.card", CardKey(assignment.Card));
        activity?.SetTag("kugg.board.version", assignment.Version);
        activity?.SetTag("kugg.step", assignment.Step);
        activity?.SetTag("kugg.visit", assignment.Visit);
        activity?.SetTag("kugg.attempt", assignment.Attempt);
        return activity;
    }

    /// <summary>Close a runner's span of a step that ended with an error.</summary>
    internal static void RunnerStepFailed(Activity? activity, Exception error) => Failed(activity, error);

    private static void Failed(Activity? activity, Exception error)
    {
        if (error is OperationCanceledException)
        {
            activity?.SetTag("kugg.result", "cancelled");
            return;
        }
        activity?.SetTag("error.type", error.GetType().FullName);
        activity?.SetStatus(ActivityStatusCode.Error);
    }

    /// <summary>The span of one agent of a step, over every attempt it takes to deliver. The agent's
    /// CLI is a program of its own that calls its provider, so this is a client span, named and
    /// tagged as OpenTelemetry's GenAI conventions name an agent invocation.</summary>
    internal static Activity? StartAgent(string step, string agent, string cli, string provider)
    {
        var activity = Source.StartActivity($"invoke_agent {agent}", ActivityKind.Client);
        activity?.SetTag("gen_ai.operation.name", "invoke_agent");
        activity?.SetTag("gen_ai.provider.name", Label(provider));
        activity?.SetTag("gen_ai.agent.name", agent);
        activity?.SetTag("kugg.step", step);
        activity?.SetTag("kugg.agent", agent);
        activity?.SetTag("kugg.agent.cli", cli);
        return activity;
    }

    /// <summary>Count one attempt of an agent when it ends, however it ends: its time, tokens and
    /// cost were spent also when it failed, ran out of time or gave way to another model. The
    /// agent's span gets an event for it.</summary>
    /// <param name="result">Its Outcome is what the attempt delivered, else how its run ended.</param>
    /// <param name="status">Technical result, independent of any outcome named by a board.</param>
    /// <param name="activity">The agent invocation that made this attempt.</param>
    internal static void AttemptEnded(Activity? activity, AgentRunResult result, string status = "completed")
    {
        var (board, step, agent, run, outcome, requested, workspace) = result;
        var model = Label(requested ?? run.Models.LastOrDefault() ?? "default");
        var tool = Label(run.Tool ?? "unknown");
        KeyValuePair<string, object?>[] tags =
            [new("kugg.workspace", Label(workspace)), new("kugg.board", Label(board)), new("kugg.step", Label(step)),
                new("kugg.agent", Label(agent)), new("gen_ai.request.model", model), new("kugg.agent.cli", tool)];
        AgentAttempts.Add(1, [.. tags, new("kugg.result", status), new("kugg.cost.known", run.KnownCostUsd != null)]);
        if (run.DurationMs is { } ms) AgentDuration.Record(ms / 1000.0, [.. tags, new("kugg.outcome", Label(outcome))]);
        if (run.KnownCostUsd is { } cost) AgentCost.Add((double)cost, tags);
        if (run.TokensReported)
        {
            foreach (var (direction, count) in new[] { ("input", run.InputTokens), ("output", run.OutputTokens), ("cache_read", run.CacheReadTokens), ("cache_write", run.CacheWriteTokens) })
                if (count > 0) AgentTokens.Add(count, [.. tags, new("gen_ai.token.type", direction)]);
        }
        if (activity == null) return;
        var attempt = new ActivityTagsCollection { ["gen_ai.request.model"] = model, ["kugg.outcome"] = Label(outcome), ["kugg.result"] = status };
        if (run.KnownCostUsd is { } usd) attempt["kugg.cost_usd"] = (double)usd;
        if (run.Models.LastOrDefault() is { } response) attempt["gen_ai.response.model"] = Label(response);
        if (run.TokensReported)
        {
            attempt["gen_ai.usage.input_tokens"] = run.PromptTokens;
            attempt["gen_ai.usage.output_tokens"] = run.OutputTokens;
        }
        if (run.Context?.Activity is { } tools)
        {
            attempt["kugg.tool.calls"] = tools.Calls;
            attempt["kugg.tool.results"] = tools.Results;
            attempt["kugg.tool.failures"] = tools.Failures;
            attempt["kugg.tool.scripts"] = tools.Scripts;
        }
        activity.AddEvent(new("kugg.agent.attempt", tags: attempt));
    }

    /// <summary>Close an agent's span with the attempt that delivered: the model it was started on
    /// (its RequestedModel; null for the CLI's default), the one its CLI reported, the outcome,
    /// tokens and cost.</summary>
    internal static void AgentEnded(Activity? activity, AgentRunResult result)
    {
        var (_, _, _, run, outcome, requested, _) = result;
        activity?.SetTag("kugg.outcome", outcome);
        activity?.SetTag("gen_ai.request.model", Label(requested ?? run.Models.LastOrDefault() ?? "default"));
        if (run.Models.LastOrDefault() is { } reported) activity?.SetTag("gen_ai.response.model", Label(reported));
        if (run.TokensReported)
        {
            activity?.SetTag("gen_ai.usage.input_tokens", run.PromptTokens);
            activity?.SetTag("gen_ai.usage.output_tokens", run.OutputTokens);
        }
        if (run.KnownCostUsd is { } usd) activity?.SetTag("kugg.cost_usd", (double)usd);
    }

    /// <summary>Close the span of an agent that did not deliver: its attempts are its events.</summary>
    internal static void AgentFailed(Activity? activity, Exception error)
    {
        activity?.SetTag("kugg.outcome", error is OperationCanceledException ? "cancelled" : "error");
        Failed(activity, error);
    }
}
