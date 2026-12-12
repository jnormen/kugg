using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Kugg.Engine;

/// <summary>What Kugg reports to OpenTelemetry: a span for each step a card visits and each agent
/// run within it, and metrics for how long steps and agents take and what they cost. The names are
/// <see cref="Name"/> for both; a host that listens (Aspire's service defaults) exports them, and
/// without a listener they cost nothing.</summary>
/// <summary>How one agent run ended, as <see cref="KuggTelemetry.AgentEnded"/> reports it.</summary>
internal sealed record AgentRunResult(string Board, string Step, string Agent, StepRun Run, string Outcome, string? RequestedModel);

public static class KuggTelemetry
{
    public const string Name = "Kugg";

    internal static readonly ActivitySource Source = new(Name);
    internal static readonly Meter Meter = new(Name);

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

    /// <summary>The span of one run of a card, from when a runner takes it until it ends, waits for a
    /// person or stops. A trace of its own, linked to the request that started it: a card outlives
    /// that request by hours, and the steps of its run belong together.</summary>
    internal static Activity? StartCardRun(Card job, string board)
    {
        var caller = Activity.Current;
        Activity.Current = null;
        var activity = Source.StartActivity("card run", ActivityKind.Internal, default(ActivityContext),
            links: caller == null ? null : [new ActivityLink(caller.Context)]);
        if (activity == null)
        {
            Activity.Current = caller;
            return null;
        }
        activity.SetTag("kugg.board", board);
        activity.SetTag("kugg.card", job.Id);
        activity.SetTag("kugg.card.type", job.Type);
        activity.SetTag("kugg.agent.cli", job.Tool);
        return activity;
    }

    /// <summary>Close a card run with the stage it left the card in.</summary>
    internal static void CardRunEnded(Activity? activity, string board, Card? job, Exception? error)
    {
        var stage = job?.Stage ?? "unknown";
        activity?.SetTag("kugg.stage", stage);
        if (error != null) Failed(activity, error);
        CardRuns.Add(1, new("kugg.board", board), new("kugg.stage", stage));
    }

    /// <summary>The span of one step visit, under the card run.</summary>
    internal static Activity? StartStep(Card job, string board, string step, int visit)
    {
        var activity = Source.StartActivity($"step {step}");
        activity?.SetTag("kugg.board", board);
        activity?.SetTag("kugg.card", job.Id);
        activity?.SetTag("kugg.card.type", job.Type);
        activity?.SetTag("kugg.step", step);
        activity?.SetTag("kugg.visit", visit);
        return activity;
    }

    /// <summary>Close a step visit: its outcomes, or the error that ended it, and its duration.</summary>
    internal static void StepEnded(Activity? activity, string board, string step, TimeSpan elapsed, IEnumerable<string>? outcomes, Exception? error)
    {
        var outcome = error != null ? "error" : string.Join(",", (outcomes ?? []).Distinct().Order(StringComparer.Ordinal));
        activity?.SetTag("kugg.outcome", outcome);
        if (error != null) Failed(activity, error);
        StepDuration.Record(elapsed.TotalSeconds,
            new("kugg.board", board), new("kugg.step", step), new("kugg.outcome", outcome));
    }

    /// <summary>The span of a step a runner does for a server, in the trace of the server's own span
    /// of that step when the server sent one.</summary>
    internal static Activity? StartRunnerStep(StepAssignment assignment)
    {
        var activity = ActivityContext.TryParse(assignment.TraceParent, null, isRemote: true, out var parent)
            ? Source.StartActivity($"run step {assignment.Step}", ActivityKind.Consumer, parent)
            : Source.StartActivity($"run step {assignment.Step}", ActivityKind.Consumer);
        activity?.SetTag("kugg.board", assignment.Board);
        activity?.SetTag("kugg.card", assignment.Card);
        activity?.SetTag("kugg.step", assignment.Step);
        activity?.SetTag("kugg.visit", assignment.Visit);
        activity?.SetTag("kugg.attempt", assignment.Attempt);
        return activity;
    }

    /// <summary>Close a runner's span of a step that ended with an error.</summary>
    internal static void RunnerStepFailed(Activity? activity, Exception error) => Failed(activity, error);

    private static void Failed(Activity? activity, Exception error)
    {
        activity?.SetTag("error.type", error.GetType().FullName);
        activity?.SetStatus(ActivityStatusCode.Error, error.Message);
    }

    /// <summary>The span of one agent of a step, over every attempt it takes to deliver. The agent's
    /// CLI is a program of its own that calls its provider, so this is a client span, named and
    /// tagged as OpenTelemetry's GenAI conventions name an agent invocation.</summary>
    internal static Activity? StartAgent(string step, string agent, string cli)
    {
        var activity = Source.StartActivity($"invoke_agent {agent}", ActivityKind.Client);
        activity?.SetTag("gen_ai.operation.name", "invoke_agent");
        activity?.SetTag("gen_ai.provider.name", Provider(cli));
        activity?.SetTag("gen_ai.agent.name", agent);
        activity?.SetTag("kugg.step", step);
        activity?.SetTag("kugg.agent", agent);
        activity?.SetTag("kugg.agent.cli", cli);
        return activity;
    }

    /// <summary>Whose models an agent CLI runs, as the GenAI conventions name the provider.</summary>
    internal static string Provider(string cli) => cli switch
    {
        "claude" => "anthropic",
        "codex" => "openai",
        "copilot" => "github.copilot",
        _ => cli,
    };

    /// <summary>Count one attempt of an agent when it ends, however it ends: its time, tokens and
    /// cost were spent also when it failed, ran out of time or gave way to another model. The
    /// agent's span gets an event for it.</summary>
    /// <param name="result">Its Outcome is what the attempt delivered, else how its run ended.</param>
    internal static void AttemptEnded(Activity? activity, AgentRunResult result)
    {
        var (board, step, agent, run, outcome, requested) = result;
        var model = requested ?? run.Models.LastOrDefault() ?? "default";
        var tool = run.Tool ?? "unknown";
        KeyValuePair<string, object?>[] tags =
            [new("kugg.board", board), new("kugg.step", step), new("kugg.agent", agent), new("gen_ai.request.model", model), new("kugg.agent.cli", tool)];
        if (run.DurationMs is { } ms) AgentDuration.Record(ms / 1000.0, [.. tags, new("kugg.outcome", outcome)]);
        if (run.KnownCostUsd is { } cost) AgentCost.Add((double)cost, tags);
        if (run.TokensReported)
        {
            foreach (var (direction, count) in new[] { ("input", run.InputTokens), ("output", run.OutputTokens), ("cache_read", run.CacheReadTokens), ("cache_write", run.CacheWriteTokens) })
                if (count > 0) AgentTokens.Add(count, [.. tags, new("gen_ai.token.type", direction)]);
        }
        if (activity == null) return;
        var attempt = new ActivityTagsCollection { ["gen_ai.request.model"] = model, ["kugg.outcome"] = outcome };
        if (run.TokensReported)
        {
            attempt["gen_ai.usage.input_tokens"] = run.PromptTokens;
            attempt["gen_ai.usage.output_tokens"] = run.OutputTokens;
        }
        activity.AddEvent(new("kugg.agent.attempt", tags: attempt));
    }

    /// <summary>Close an agent's span with the attempt that delivered: the model it was started on
    /// (its RequestedModel; null for the CLI's default), the one its CLI reported, the outcome,
    /// tokens and cost.</summary>
    internal static void AgentEnded(Activity? activity, AgentRunResult result)
    {
        var (_, _, _, run, outcome, requested) = result;
        activity?.SetTag("kugg.outcome", outcome);
        activity?.SetTag("gen_ai.request.model", requested ?? run.Models.LastOrDefault() ?? "default");
        if (run.Models.LastOrDefault() is { } reported) activity?.SetTag("gen_ai.response.model", reported);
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
        activity?.SetTag("kugg.outcome", "error");
        Failed(activity, error);
    }
}
