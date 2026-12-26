using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;
using Kugg.Features.Insights;

namespace Kugg.Features.CardExecution;

/// <summary>What one member of a step delivered: the outcome it chose and its report.</summary>
internal sealed record MemberReport(string Id, string Outcome, string Text);

/// <summary>The outcome a step's reports chose, and the reports of the members that chose it.</summary>
internal sealed record StepOutcome(string Outcome, string Message)
{
    /// <summary>Kugg itself asks the owner for a model. No route of the step answers that.</summary>
    public bool AsksForModel { get; init; }
}

/// <summary>Where a card is routed from: the definition of the board it is on, that board's ID, and
/// the boards it has visited in this run (a route back to one of them waits for its owner).</summary>
internal sealed record RouteScope(BoardDefinition Definition, string Board, IReadOnlySet<string> Visited,
    Func<string, string?, string>? ToolStepQuestion = null);

/// <summary>Details of a checkpoint that pauses a card for a human response.</summary>
internal sealed record PauseCheckpoint(string From, string Destination, string? Rework, string Question, string? QuestionColumn = null);

/// <summary>A board's rules for moving a card, apart from running anything: which outcome a step's
/// reports choose, where its route sends the card, when the card waits for a person and with what
/// question, and the board's visit and cost limits. Everything here works on a card and a board
/// definition alone, so the runner and an MCP tool that receives a report move a card the same way.</summary>
internal static class Workflow
{
    /// <summary>Move the card along the route <paramref name="decided"/> has, or make it wait with a question.</summary>
    internal static void FollowRoute(Card job, RouteScope scope, StepDefinition step, StepOutcome decided, bool skipped = false)
    {
        var route = decided.AsksForModel ? null : step.Routes.FirstOrDefault(r => r.Outcome == decided.Outcome);
        if (!skipped)
            job.QualityEvents?.Add(new(job.Progress.Visit, scope.Board, step.Id, "decision", decided.Outcome,
                route?.Measurement?.Result, route?.Measurement?.Rework == true, route?.Measurement?.Delivery,
                Destination: route?.To));
        job.Log(new JobEvent(DateTimeOffset.Now, $"{step.Name}: {decided.Outcome}",
            Workspace: scope.Board, StepId: step.Id, Outcome: decided.Outcome, Destination: route?.To ?? Stage.NeedsHuman,
            Comparison: ReportComparison.Read(decided.Message)));
        ReportMilestones.Record(job, decided.Message);
        job.Progress.NotBefore = route?.DelaySeconds is int delay ? DateTimeOffset.UtcNow.AddSeconds(delay) : null;
        // Record the first run before evaluating a possible self-loop. A skipped step did no work.
        if (!skipped && step.MaxReworkAttempts.HasValue)
            (job.Progress.ReworkAttempts ??= []).TryAdd($"{scope.Board}/{step.Id}", 0);
        if (route == null)
        {
            PauseForMissingRoute(job, scope.Definition, step, decided);
            return;
        }
        // What the step was given is dealt with once the card moves on. A step that waits
        // for an answer keeps it for its next visit.
        if (route.To != Stage.NeedsHuman && route.To != step.Id) job.Feedback.Clear();
        var repeated = RouteDefinition.Handoff(route.To) is { } next && scope.Visited.Contains(next.Board);
        if (RequiresHumanResponse(job, route, repeated))
        {
            PauseForRoute(job, scope, new(step, route, decided, repeated));
            return;
        }
        if (scope.Definition.Steps.TryGetValue(route.To, out var nextStep) && !nextStep.Disabled
            && StepLimit(job, scope.Board, nextStep, !skipped && route.Measurement?.Rework == true) is { } reason)
        {
            Pause(job, new(step.Id, nextStep.Id, null, $"{reason}\n\n{decided.Message}",
                step.WaitingColumn(scope.Definition.Board)), "limit");
            return;
        }
        Enter(job, scope.Definition, scope.Board, route.To);
        // How a card ended is what its last step reported.
        if (job.Ended != null) job.Note = decided.Message;
    }

    // Check only automatic routes. A planned approval already asks the owner. An answer to
    // either checkpoint enters the destination once without consuming another attempt.
    private static string? StepLimit(Card job, string board, StepDefinition next, bool rework)
    {
        if (next.AskAfterVisits is int visits && job.QualityEvents?.Count(
                item => item.Kind == "decision" && item.Board == board && item.Step == next.Id) >= visits)
            return $"{next.Name} already ran {visits} or more times. How should it proceed?";

        var key = $"{board}/{next.Id}";
        if (rework && next.MaxReworkAttempts is int limit && job.Progress.ReworkAttempts is { } attempts
            && attempts.TryGetValue(key, out var used))
        {
            if (used >= limit)
                return $"{next.Name} reached its limit of {limit} automatic rework " +
                    (limit == 1 ? "attempt." : "attempts.") + " Allow one more attempt or cancel the card?";
            attempts[key] = used + 1;
        }
        return null;
    }

    /// <summary>What a step that is switched off hands on: the outcome its board names for it, and a
    /// message saying that nothing ran, for the card's owner where that route asks them.</summary>
    internal static StepOutcome Skipped(StepDefinition step) =>
        new(step.SkipOutcome, $"{step.Name} is switched off on this board, so it did not run. The card follows its {step.SkipOutcome} route.");

    /// <summary>Pass a card through a step that is off: record that nothing ran, then follow the route
    /// the board names for it as if the step had returned that outcome.</summary>
    internal static void SkipDisabled(Card job, RouteScope scope, StepDefinition step)
    {
        job.Log($"Skipped {step.Name}: the step is off", workspace: scope.Board, stepId: step.Id);
        // Nobody read what the card was given on its way here: it is still for the step that runs next.
        var unread = job.Feedback.ToList();
        FollowRoute(job, scope, step, Skipped(step), skipped: true);
        job.Feedback = unread;
    }

    private sealed record RoutePause(StepDefinition Step, RouteDefinition Route, StepOutcome Decided, bool Repeated);

    private static bool RequiresHumanResponse(Card job, RouteDefinition route, bool repeated)
    {
        var approval = route.Approval;
        var needsAnswer = approval != null && (approval.Mode != "unless-auto" || !job.AutoBuild);
        return needsAnswer || repeated || route.To == Stage.NeedsHuman;
    }

    private static void PauseForMissingRoute(Card job, BoardDefinition definition, StepDefinition step, StepOutcome decided)
    {
        // A question interrupts the current step. Only a route can send an answer elsewhere.
        var question = string.IsNullOrWhiteSpace(decided.Message)
            ? $"{step.Name} asked for a decision, but its report gave no question. Open the card's Files tab to read the step's reports."
            : decided.Message;
        Pause(job, new(step.Id, step.Id, null, question, step.WaitingColumn(definition.Board)));
    }

    private static void PauseForRoute(Card job, RouteScope scope, RoutePause pause)
    {
        var (step, route, _, repeated) = pause;
        var approval = route.Approval;
        var destination = route.To == Stage.NeedsHuman ? step.Id : route.To;
        var question = WaitingQuestion(pause, destination);
        // A step made only of tools reads no answer: its question says so.
        if (scope.ToolStepQuestion != null && !repeated && destination == step.Id)
            question = scope.ToolStepQuestion(question, approval?.OnRework);
        Pause(job, new(step.Id, destination, approval?.OnRework, question, step.WaitingColumn(scope.Definition.Board)),
            route.Measurement?.Question ?? (approval != null && (approval.Mode != "unless-auto" || !job.AutoBuild) ? "approval" : "unknown"));
    }

    /// <summary>Put the card in <paramref name="next"/>: a step, or a state that ends it. A card bound
    /// for another board is only marked for the move, and one at a limit waits for its owner instead.</summary>
    internal static void Enter(Card job, BoardDefinition definition, string board, string next)
    {
        var progress = job.Progress;
        if (RouteDefinition.Handoff(next) is { } target)
        {
            progress.PendingWorkspace = target.Board;
            progress.PendingStep = target.Step;
            return;
        }
        var entering = definition.Steps.GetValueOrDefault(next);
        // Older saved cards can lack an allowance. Never leave an automatic cycle unbounded.
        progress.VisitLimit ??= definition.Board.MaxVisits;
        if (entering != null && LimitReached(job) is { } limit)
        {
            progress.PendingUnknownCosts = progress.CostLimit.HasValue ? UnknownCosts(job) : null;
            Pause(job, new(job.Stage, next, null, limit, entering.WaitingColumn(definition.Board)), "limit");
            return;
        }
        progress.Visit++;
        progress.Activities.Clear();
        progress.Icons.Clear();
        progress.StepName = entering?.Name;
        job.Stage = next;
        if (entering == null)
        {
            job.Ended = DateTimeOffset.Now;
            job.Successful = definition.Board.SuccessfulStates.Contains(next) || BoardDefinition.Succeeded(next);
            job.SyncCheckoutOn = definition.Board.SyncCheckoutOn;
            job.CleanupPending = !string.IsNullOrEmpty(job.Branch);
        }
        job.Log(new JobEvent(DateTimeOffset.Now, $"Entered {next}", Workspace: board, StepId: next, Delayed: progress.NotBefore != null));
        if (progress.NotBefore is { } start)
            job.Log($"Scheduled {next} for {start:u}", workspace: board, stepId: next);
    }
    /// <summary>The first line of a text, cut to fit a card event. The whole text is kept elsewhere:
    /// events are rewritten with the board every few seconds.</summary>
    internal static string Headline(string text)
    {
        const int MaxLength = 200;
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return line.Length > MaxLength ? TextPreview.Prefix(line, MaxLength) + "…" : line;
    }
    /// <summary>The step's outcome from what its members returned. A question for the owner comes
    /// first: the answer can change everything else. Otherwise the first route, top to bottom, that
    /// any member chose. The message is the reports of the members that chose it.</summary>
    internal static StepOutcome Decide(StepDefinition step, IReadOnlyList<MemberReport> reports)
    {
        var question = step.QuestionOutcome;
        var outcome = reports.Any(r => r.Outcome == question) ? question
            : step.Routes.FirstOrDefault(route => reports.Any(r => r.Outcome == route.Outcome))?.Outcome
            ?? throw new InvalidDataException($"{step.Id} returned no outcome the step has a route for.");
        return new(outcome, string.Join("\n\n", reports.Where(r => r.Outcome == outcome).Select(r => r.Text)));
    }
    /// <summary>True when the step's agents choose between outcomes. A step with one automatic exit asks for none.</summary>
    internal static bool Chooses(StepDefinition step) => step.Routes.Any(r => r.Outcome != BoardDefinition.Completed);
    internal static void Pause(Card job, PauseCheckpoint checkpoint, string reason = "unknown")
    {
        var progress = job.Progress;
        progress.QuestionColumn = checkpoint.QuestionColumn;
        progress.PausedAt = checkpoint.From;
        progress.Destination = checkpoint.Destination;
        progress.Rework = checkpoint.Rework;
        job.QualityEvents?.Add(new(progress.Visit, progress.Board, checkpoint.From, "question", Question: reason));
        job.Stage = Stage.NeedsHuman;
        job.Note = checkpoint.Question;
        job.Log(JobEvent.QuestionPrefix + Headline(checkpoint.Question));
    }
    /// <summary>What the human is asked when the step itself gave no question: a tool's result carries none.</summary>
    internal static string Question(string? message, StepDefinition step, string outcome, string destination)
    {
        if (!string.IsNullOrWhiteSpace(message)) return message;
        return destination == step.Id
            ? $"{step.Name} returned {outcome}. How should it proceed?"
            : $"{step.Name} returned {outcome}. Continue to {destination}?";
    }
    /// <summary>What a card that waits on a route is asked. A fixed approval question comes first;
    /// the reports behind it say what to look at.</summary>
    private static string WaitingQuestion(RoutePause pause, string destination)
    {
        var approvalQuestion = pause.Route.Approval?.Question;
        if (pause.Route.Approval?.Mode == "trial")
            approvalQuestion = ($"Trial · {pause.Step.Name} returned {pause.Decided.Outcome}. Continue to {destination}?" +
                (approvalQuestion == null ? "" : "\n" + approvalQuestion));
        if (approvalQuestion != null)
            return string.IsNullOrWhiteSpace(pause.Decided.Message) ? approvalQuestion : approvalQuestion + "\n\n" + pause.Decided.Message;
        if (pause.Repeated) return $"This run already visited {destination}. Continue there again?";
        return Question(pause.Decided.Message, pause.Step, pause.Decided.Outcome, destination);
    }
    /// <summary>What the card has cost so far, as the agent CLIs reported it. Copilot's credits are $0.01 each.</summary>
    internal static decimal Spent(Card job) => job.Steps.Sum(s => s.KnownCostUsd ?? 0m);
    internal static int UnknownCosts(Card job) =>
        job.Steps.Count(s => (s.Agent != null || s.Tool != null) && s.KnownCostUsd == null);

    /// <summary>Why the card may not enter another step without a human, or null. Checked between
    /// steps, so the step that crosses a limit still finishes.</summary>
    internal static string? LimitReached(Card job)
    {
        var progress = job.Progress;
        var reasons = new List<string>();
        if (progress.VisitLimit <= progress.Visit)
            reasons.Add("This card has reached the board's limit on step visits (maxVisits).");
        if (progress.CostLimit is { } limit)
        {
            var unknown = UnknownCosts(job);
            var spent = Spent(job);
            if (unknown > progress.ApprovedUnknownCosts || spent >= limit)
            {
                var total = unknown == 0 ? "" : "at least ";
                reasons.Add(FormattableString.Invariant($"This card has spent {total}${spent:0.00} (maxCostUsd threshold ${limit:0.00})."));
                if (unknown > 0) reasons.Add($"Runs with unknown cost: {unknown}. The actual total may be higher.");
            }
        }
        return reasons.Count == 0 ? null : string.Join(" ", reasons) + " Answer to allow more, or cancel the card.";
    }
    /// <summary>A human who answers a card that is at a limit grants it a fresh allowance.</summary>
    internal static void ExtendLimits(Card job, BoardLayout board)
    {
        var progress = job.Progress;
        var fresh = FreshAllowance(job, board);
        if (progress.VisitLimit <= progress.Visit) progress.VisitLimit = fresh.VisitLimit;
        if (progress.PendingUnknownCosts is { } approved)
        {
            progress.ApprovedUnknownCosts = approved;
            progress.PendingUnknownCosts = null;
        }
        if (progress.CostLimit <= Spent(job)) progress.CostLimit = fresh.CostLimit;
    }
    /// <summary>The limits of a card that gets all of <paramref name="board"/>'s allowance from where it is now.</summary>
    internal static (int VisitLimit, decimal? CostLimit) FreshAllowance(Card job, BoardLayout board) =>
        (job.Progress.Visit + board.MaxVisits, board.MaxCostUsd is { } budget ? Spent(job) + budget : null);
}
