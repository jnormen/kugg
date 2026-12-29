using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;
using Kugg.Features.Decisions;
using Kugg.Features.Memory;
using Kugg.Features.Repositories;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Observability;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using System.Diagnostics;
using System.Globalization;
using static Kugg.Features.CardExecution.StepDelivery;
using static Kugg.Features.CardExecution.Workflow;

namespace Kugg.Features.CardExecution;

/// <summary>Runs the members of one step of a card: each agent and tool, in parallel or in turn as the
/// step says, with its prompt, its models and its retries, and keeps what each one delivered. What
/// the card does next is not decided here: <see cref="CardRunner"/> navigates, <see cref="Workflow"/>
/// holds the board's rules. With MCP the members run in the developer's own CLI instead.</summary>
internal sealed class StepRunner(BoardRuntime workspace, IAgentRunner agent, ProcessRunner runner, StepSettings settings)
{
    /// <summary>The file beside a member's report that records it was delivered: a resumed visit
    /// does not run that member again.</summary>
    internal const string ReceiptFile = StepDelivery.ReceiptFile;

    internal IReadOnlyList<MemoryNote>? AssignedMemory { get; init; }

    internal Func<CancellationToken, Task>? AuthorizeAction { get; init; }

    internal Func<StepMember, CancellationToken, Task>? BeforeMember { get; init; }

    internal string? ObserverDirectory { get; init; }

    /// <summary>Null keeps every member on the step's own agent and lets it try any model.</summary>
    internal RunnerHarnesses? Harnesses { get; init; }

    internal DecisionTool Decisions { get; init; } = DecisionTool.InRun;

    private readonly GitCli _git = new(runner);
    private StepPromptBuilder? _prompts;
    private readonly Dictionary<string, string> _cleanHeads = [];

    private StepPromptBuilder Prompts => _prompts ??= new(workspace, settings, AssignedMemory, _cleanHeads);

    internal async Task<List<MemberReport>> RunMembersAsync(BoardDefinition definition, Card job, StepDefinition step,
        string visit, CancellationToken token)
    {
        // A scorer that cannot grade stops the step before any of its members has cost anything.
        foreach (var member in step.Agents)
            if (StepDelivery.ReadReceipt(Path.Combine(visit, member.Id + ReceiptFile)) == null) Processor(definition, member);
        if (step.Execution == "parallel")
            return [.. await Task.WhenAll(step.Agents.Select(member => RunAgentAsync(new(definition, job, step, member, visit), token)))];
        var reports = new List<MemberReport>();
        foreach (var member in step.Agents)
        {
            reports.Add(await RunAgentAsync(new(definition, job, step, member, visit), token));
            // The rest of the step waits for the owner's answer too.
            if (reports[^1].Outcome == step.QuestionOutcome) break;
        }
        return reports;
    }

    /// <summary>Run the work of read-only agents: whatever it changed in the worktree is undone and
    /// logged on the card, also when the work failed or the owner stopped it, so nothing a read-only
    /// agent left behind is there for the next commit. The check needs a clean start to compare
    /// with: a worktree with uncommitted changes is left as the work leaves it. A worktree that
    /// cannot be put back fails the card, so no later step builds on what was left.</summary>
    internal Task<T> LeavingWorktreesUntouchedAsync<T>(Card job, string worktree, string who, CancellationToken token, Func<Task<T>> work)
    {
        foreach (var other in job.OtherRepositories ?? [])
        {
            if (other is not { Checkout: { } checkout, Worktree: { } tree } || !Directory.Exists(tree)) continue;
            var inner = work;
            work = () => LeavingWorktreeUntouchedAsync(job.Id, tree, who, token, inner, checkout);
        }
        return LeavingWorktreeUntouchedAsync(job.Id, worktree, who, token, work);
    }

    private async Task<T> LeavingWorktreeUntouchedAsync<T>(string jobId, string worktree, string who, CancellationToken token, Func<Task<T>> work, string? checkout = null)
    {
        var untouched = await _git.CleanHeadAsync(worktree, token);
        if (untouched == null)
            await workspace.Board.UpdateJobAsync(jobId, j => j.Log($"{who}: the worktree has uncommitted changes, so what a read-only agent changes is not undone"), CancellationToken.None);
        T result;
        if (untouched != null) _cleanHeads[worktree] = untouched;
        try { result = await work(); }
        catch
        {
            await TryUndoAfterErrorAsync(jobId, worktree, who, untouched, checkout);
            throw;
        }
        finally { _cleanHeads.Remove(worktree); }
        await UndoReadOnlyChangesAsync(jobId, worktree, who, untouched, checkout);
        return result;
    }

    private async Task TryUndoAfterErrorAsync(string jobId, string worktree, string who, string? untouched, string? checkout)
    {
        // The card ends with the work's own error: a failed undo is only logged next to it.
        try { await UndoReadOnlyChangesAsync(jobId, worktree, who, untouched, checkout); }
        catch (InvalidOperationException error)
        {
            await workspace.Board.UpdateJobAsync(jobId, j => j.Log(Headline($"{who}: {error.Message}")), CancellationToken.None);
        }
    }

    private async Task UndoReadOnlyChangesAsync(string jobId, string worktree, string who, string? untouched, string? checkout)
    {
        if (untouched == null) return;
        var card = (await workspace.Board.ReadAsync(CancellationToken.None)).Jobs.Find(card => card.Id == jobId);
        if (card == null || !await _git.IsCardWorktreeAsync(checkout ?? workspace.Root, worktree, card.Branch, CancellationToken.None))
            throw new InvalidOperationException($"Cannot verify the card's worktree at '{worktree}'. Inspect it before resuming.");
        if (await _git.RestoreAsync(worktree, untouched, CancellationToken.None) is { } undone)
            await workspace.Board.UpdateJobAsync(jobId, j => j.Log($"{who}: undid changes made by a read-only agent: {undone}"), CancellationToken.None);
    }

    /// <summary>What an agent is told about the answers and instructions the owner left for this step.</summary>
    internal static string WorkspaceFeedback(IReadOnlyList<string> feedback, string jobDirectory) =>
        StepPromptBuilder.WorkspaceFeedback(feedback, jobDirectory);

    /// <summary>What a member delivered, or null when it has not: a receipt without the member or its
    /// outcome says nothing, and the member runs again.</summary>
    internal static MemberReport? ReadReceipt(string file) => StepDelivery.ReadReceipt(file);

    /// <summary>What an agent is told about the card through its environment.</summary>
    internal Dictionary<string, string> CardEnvironment(Card job, string visit, string? output = null, string? workingDirectory = null, bool usesRepository = true)
    {
        var workdir = workingDirectory ?? StepDelivery.Worktree(job);
        var variables = new Dictionary<string, string>
        {
            ["KUGG_JOB"] = job.Id,
            ["KUGG_JOB_DIR"] = workspace.JobDirectory(job.Id),
            ["KUGG_VISIT_DIR"] = visit,
            ["KUGG_REPO"] = usesRepository && !string.IsNullOrEmpty(job.Branch) ? workspace.Root : "",
            ["KUGG_WORKTREE"] = workdir,
            ["KUGG_CONFIG"] = settings.ConfigPath(),
            ["KUGG_BASE"] = usesRepository ? job.Base : "",
            ["KUGG_BRANCH"] = usesRepository ? job.Branch : "",
            ["KUGG_REF"] = job.Reference ?? "",
            ["KUGG_REPOSITORIES"] = usesRepository ? Repositories(job, workdir) : "[]",
            ["KUGG_TIMEOUT_MINUTES"] = ((int)settings.Timeout.TotalMinutes).ToString(CultureInfo.InvariantCulture),
        };
        if (output != null)
        {
            variables["KUGG_OUTPUT"] = output;
            variables["KUGG_OUTCOME"] = output + StepDelivery.OutcomeExtension;
        }
        return variables;
    }

    // For tools that go through every repository of the card, the first one first.
    private string Repositories(Card job, string worktree) => System.Text.Json.JsonSerializer.Serialize(
        new[] { new { repository = job.Repo ?? workspace.Root, worktree, branch = job.Branch, @base = job.Base } }
            .Concat((job.OtherRepositories ?? []).Select(other => new { repository = other.Repo, worktree = other.Worktree ?? "", branch = job.Branch, @base = other.Base })));

    /// <summary>A run named <paramref name="name"/> that is about to start, and the path of its log
    /// without the extension: an agent CLI writes more than one file there.</summary>
    internal (StepRun Run, string LogBase) NewRun(string jobId, string name, StepVisit place)
    {
        var directory = workspace.JobDirectory(jobId);
        var logs = Path.Combine(directory, StepDelivery.LogsFolder);
        Directory.CreateDirectory(logs);
        var id = Guid.NewGuid();
        var logBase = Path.Combine(logs, $"{place.Visit}-{name}-{id:N}");
        var run = new StepRun { AttemptId = id, Step = name, WorkspaceRun = place, Log = Path.GetRelativePath(directory, logBase + ".log").Replace('\\', '/') };
        return (run, logBase);
    }

    /// <summary>Where a member of a step runs: the card's visit, the step and the board it is on.</summary>
    private static StepVisit MemberRun(Card job, StepDefinition step, StepMember member) =>
        new(job.Progress.Visit, step.Id, step.Name, member.Icon, step.Execution == "parallel" && step.Agents.Count > 1, job.Progress.Board, member.Output);

    private static void MarkDelivered(Card job, string member, string outcome) => job.Progress.Activities[member] = outcome;

    internal string TimeBudgetLabel() => Prompts.TimeBudgetLabel();

    private sealed record ReportData(string? CardType, CardTypeDefinition? FieldType, List<CardFieldValue>? Fields);
    private sealed record DeliveredRun(StepRun Run, string Outcome, ReportData? Report, string? Model);

    private async Task<MemberReport> RunAgentAsync(MemberTask task, CancellationToken token)
    {
        var (definition, job, step, member, visit) = task;
        var receipt = Path.Combine(visit, member.Id + ReceiptFile);
        if (StepDelivery.ReadReceipt(receipt) is { } delivered)
        {
            StepDelivery.CheckRepair(StepDelivery.PendingApproval(job.Steps, member.Id, MemberRun(job, step, member)), delivered.Outcome);
            if (delivered.Id != member.Id || Chosen(step, delivered.Outcome) != delivered.Outcome)
                throw new InvalidDataException($"Invalid receipt for '{member.Id}'.");
            if (!BoardDefinition.IsQuestionReport(delivered.Outcome)) ResultValue(member, delivered.Text);
            await workspace.Board.UpdateJobAsync(job.Id, j => MarkDelivered(j, member.Id, delivered.Outcome), token);
            return delivered;
        }
        if (BeforeMember != null)
        {
            await BeforeMember(member, token);
            job = workspace.Board.Find(job.Id) ?? job;
            task = task with { Job = job };
        }
        if (member.Action is { } action)
        {
            token.ThrowIfCancellationRequested();
            var started = DateTimeOffset.UtcNow;
            var output = ConfinedFile.ResolveTarget(visit, member.Id + ".md")
                ?? throw new InvalidOperationException($"Unsafe output path for '{action}'.");
            var result = await StepActions.ExecuteAsync(task, runner, AuthorizeAction, token);
            if (Chosen(step, result.Outcome) != result.Outcome)
                throw new InvalidOperationException($"Unexpected action outcome for '{action}'.");
            AtomicFile.Write(output, result.Text);
            var run = new StepRun
            {
                AttemptId = Guid.NewGuid(), Step = member.Id, WorkspaceRun = MemberRun(job, step, member),
                Started = started, Ended = DateTimeOffset.UtcNow, Tool = "tool", CostUsd = 0,
                Agent = action, Access = ReadOnlyAccess, DurationSource = "measured"
            };
            run.DurationMs = (long)(run.Ended.Value - started).TotalMilliseconds;
            return await FinalizeAgentRunAsync(task, receipt, new(run, result.Outcome, null, null));
        }
        var typeDefinition = ResolveFieldType(definition, job, step, member);
        var unfinishedWork = await UnfinishedWorkNoteAsync(task);
        if (member.Observer != null && typeDefinition == null && unfinishedWork == null && !job.DiscardUnfinishedWork)
        {
            var started = DateTimeOffset.UtcNow;
            var repeat = await RepeatObservation.TryAsync(task, runner, ObserverDirectory, token);
            if (repeat != null)
            {
                token.ThrowIfCancellationRequested();
                File.WriteAllText(task.Output, repeat.Report.Text);
                var run = new StepRun
                {
                    AttemptId = Guid.NewGuid(), Step = member.Id, WorkspaceRun = MemberRun(job, step, member),
                    Started = started, Ended = DateTimeOffset.UtcNow, Tool = "tool", CostUsd = 0,
                    Resources = repeat.Resources, DurationSource = "measured",
                    Context = new(0, 0, 0, 0, 0, null, false, true, Scripts: [repeat.Script]),
                    Agent = member.Observer, Access = ReadOnlyAccess, Skills = [.. member.AssignedSkills()]
                };
                run.DurationMs = (long)(run.Ended.Value - started).TotalMilliseconds;
                return await FinalizeAgentRunAsync(task, receipt, new(run, repeat.Report.Outcome, null, null));
            }
        }
        var prompt = Prompts.WritePrompt(task, typeDefinition, unfinishedWork);
        var harnessed = await HarnessAsync(task, token);
        var slots = Harnesses?.AgentSlots;
        if (slots != null) await slots.WaitAsync(token);
        try
        {
            return await RunHarnessedAsync(task, receipt, harnessed, prompt, typeDefinition, token);
        }
        finally { slots?.Release(); }
    }

    private async Task<MemberReport> RunHarnessedAsync(MemberTask task, string receipt, Harnessed harnessed,
        PreparedPrompt prompt, CardTypeDefinition? typeDefinition, CancellationToken token)
    {
        var (_, job, step, member, _) = task;
        using var activity = KuggTelemetry.StartAgent(step.Id, member.Id, harnessed.Agent.Tool, harnessed.Agent.Provider);
        try
        {
            var finished = await RunUntilDeliveredAsync(task, harnessed, prompt, typeDefinition, token);
            return await FinalizeAgentRunAsync(task, receipt, finished);
        }
        catch (Exception error)
        {
            KuggTelemetry.AgentFailed(activity, error);
            await workspace.Board.UpdateJobAsync(job.Id, j => j.Running.Remove(member.Id), CancellationToken.None);
            throw;
        }
    }

    private static CardTypeDefinition? ResolveFieldType(BoardDefinition definition, Card job, StepDefinition step, StepMember member)
    {
        var typeDefinition = definition.CardTypeFor(job.Type, step.Id);
        return typeDefinition?.WritesFields(step.Id, member.Id) == true ? typeDefinition : null;
    }

    private async Task<MemberReport> FinalizeAgentRunAsync(MemberTask task, string receipt, DeliveredRun delivered)
    {
        var (_, job, step, member, _) = task;
        var title = member.Action == null ? StepDelivery.Title(task.Output) : null;
        var tags = CardTagging.Read(task);
        delivered.Run.Outcome = delivered.Outcome;
        if (delivered.Run.Status == StepStatus.Running) delivered.Run.Status = StepStatus.Done;
        delivered.Run.Ended ??= DateTimeOffset.Now;
        var snapshot = delivered.Run.Snapshot();
        KuggTelemetry.AgentEnded(Activity.Current, new(job.Progress.Board, step.Id, member.Id, snapshot, delivered.Outcome, delivered.Model));
        var report = new MemberReport(member.Id, delivered.Outcome, File.ReadAllText(task.Output));
        if (!BoardDefinition.IsQuestionReport(report.Outcome)) ResultValue(member, report.Text);
        await workspace.Board.UpdateJobAsync(job.Id, j =>
        {
            j.Running.Remove(member.Id);
            if (title != null) j.Title = title;
            j.Type ??= delivered.Report?.CardType;
            CardTagging.Fill(j, tags);
            if (delivered.Report is { Fields: { Count: > 0 } fields, FieldType: { } fieldType })
                StepDelivery.MergeFields(j, fields, fieldType);
            StepDelivery.RecordStep(j, snapshot);
            MarkDelivered(j, member.Id, report.Outcome);
        }, CancellationToken.None);
        return StepDelivery.SaveReceipt(receipt, report);
    }

    /// <summary>The agent and models a member runs on. A pinned harness that cannot run here is logged on the card.</summary>
    private async Task<Harnessed> HarnessAsync(MemberTask task, CancellationToken token)
    {
        var harness = MemberHarness.Resolve(task.Step, task.Member, agent.Tool, Harnesses?.Available ?? (_ => false));
        var startingModel = task.Job.Progress.StartingModel;
        var needsModels = task.Member.Models.Count > 0 || task.Step.Models.Count > 0 || startingModel != null;
        var offered = Harnesses != null && harness.Fallback == null && needsModels
            ? await Harnesses.OfferedAsync(harness.Cli, token) : null;
        var plan = MemberHarness.Plan(task.Step, task.Member, harness.Cli, agent.Tool, startingModel,
            task.Job.Progress.ReserveModel(harness.Cli), offered, harness.Fallback);
        if (harness.Fallback != null || plan.Source.StartsWith(BoardDefinition.AutomaticModel + ":", StringComparison.Ordinal))
            await workspace.Board.UpdateJobAsync(task.Job.Id,
                j => j.Log($"{task.Member.Id}: runs on {AgentCli.Label(harness.Cli)} with Automatic ({plan.Source[(BoardDefinition.AutomaticModel.Length + 2)..]})"), token);
        var memberAgent = harness.Cli == agent.Tool || Harnesses == null ? agent : Harnesses.Agent(harness.Cli);
        return new(memberAgent, plan, offered);
    }

    private sealed record Harnessed(IAgentRunner Agent, MemberHarness.ModelPlan Plan, IReadOnlyList<string>? Offered);

    /// <summary>Run the agent until it delivers. A model its CLI does not have gives way to the next
    /// one listed, and a run that can still deliver gets one more go, once. Anything else fails the member.</summary>
    private async Task<DeliveredRun> RunUntilDeliveredAsync(
        MemberTask task, Harnessed harnessed, PreparedPrompt prompt, CardTypeDefinition? type, CancellationToken token)
    {
        var (cli, (models, _), _) = harnessed;
        var pending = StepDelivery.PendingApproval(task.Job.Steps, task.Member.Id, MemberRun(task.Job, task.Step, task.Member));
        if (pending != null) File.AppendAllText(prompt.File, RepairInstruction(pending));
        var (modelIndex, mayRetry, keepReport) = (settings.Missing.FirstToTry(cli.Tool, models), true, false);
        while (true)
        {
            PrepareAttemptFiles(task.Output, keepReport);
            keepReport = false;
            var (attempt, report, deliveryError) = await AttemptAsync(task, harnessed, prompt, models[modelIndex], modelIndex > 0, type, mayRetry, pending, token);
            var diagnostic = RecordStartupDiagnostic(cli, attempt, task.Output, models[modelIndex]);
            var action = DecideAttempt(attempt, new(deliveryError, diagnostic, modelIndex + 1 < models.Count, mayRetry));
            if (await TryCompleteAttemptAsync(action, task, cli, new(models, modelIndex, attempt, report, diagnostic)) is { } completed)
                return completed;
            if (action == AttemptAction.TryNextModel)
            {
                modelIndex = await AdvanceToNextModelAsync(task, cli, models, modelIndex, diagnostic);
                continue;
            }
            mayRetry = false;
            if (attempt.Run.ConnectionFailure != null)
            {
                await workspace.Board.UpdateJobAsync(task.Job.Id, j => j.Log($"{task.Member.Id}: {attempt.Run.ConnectionFailure}. Retrying once on the same model."), CancellationToken.None);
                await Task.Delay(TimeSpan.FromSeconds(2), token);
                continue;
            }
            keepReport = attempt is { Exit: 0, HasReport: true };
            await workspace.Board.UpdateJobAsync(task.Job.Id, j => j.Log(Headline(RetryEvent(task.Step, task.Member.Id, attempt, deliveryError))), CancellationToken.None);
            pending ??= attempt.Run.PendingApprovalOutcome;
            var note = BuildRetryNote(task.Step, task.Output, attempt, deliveryError);
            if (pending != null) note += RepairInstruction(pending);
            File.AppendAllText(prompt.File, note);
            if (prompt.Usage is { } usage)
                prompt = prompt with { Usage = usage with
                {
                    Chars = usage.Chars + note.Length, Bytes = usage.Bytes + System.Text.Encoding.UTF8.GetByteCount(note),
                    Brief = usage.Brief + note.Length
                } };
        }
    }

    private sealed record AttemptOutcome(List<string?> Models, int ModelIndex, AgentAttempt Attempt, ReportData? Report, string? Diagnostic);

    private string? RecordStartupDiagnostic(IAgentRunner cli, AgentAttempt attempt, string output, string? model)
    {
        if (!NeverStarted(attempt, output)) return null;
        if (attempt.Run.ConnectionFailure != null) return attempt.Run.ConnectionFailure;
        var diagnostic = StepDiagnostics.LastWords(attempt);
        if (StepDiagnostics.NamesMissingModel(diagnostic))
            settings.Missing.Remember(cli.Tool, model);
        return diagnostic;
    }

    private async Task<DeliveredRun?> TryCompleteAttemptAsync(AttemptAction action, MemberTask task, IAgentRunner cli, AttemptOutcome outcome)
    {
        var model = outcome.Models[outcome.ModelIndex];
        if (action == AttemptAction.Deliver && outcome.Attempt.Delivered is { } delivered)
            return new(outcome.Attempt.Run, delivered, outcome.Report, model);
        if (action == AttemptAction.AskForModel)
        {
            AskForModel(task, cli.Tool, outcome.Models, outcome.Diagnostic ?? "");
            return new(outcome.Attempt.Run, BoardDefinition.Ask, null, model);
        }
        if (action == AttemptAction.Fail)
            throw new InvalidOperationException(await WhyFailedAsync(task, outcome.Attempt));
        return null;
    }

    private static void PrepareAttemptFiles(string output, bool keepReport)
    {
        // A retry for a missing outcome keeps the report the agent is asked to finish.
        if (!keepReport)
        {
            File.Delete(output);
            File.Delete(output + ".type");
            CardTagging.Discard(output);
        }
        File.Delete(output + StepDelivery.OutcomeExtension);
    }

    private async Task<(ReportData? Report, string? Error)> TryReadDeliveryAsync(
        MemberTask task, AgentAttempt attempt, CardTypeDefinition? type, bool mayRetry, CancellationToken token)
    {
        if (attempt.Run.RejectedReport is { } rejection) return (null, rejection);
        if (attempt.Delivered is not { } outcome) return (null, null);
        try { return (await ReadDeliveryAsync(task, outcome, type, token), null); }
        catch (Exception error) when (mayRetry && error is InvalidDataException or FileNotFoundException)
        {
            return (null, error.Message);
        }
    }

    private async Task<int> AdvanceToNextModelAsync(MemberTask task, IAgentRunner cli, List<string?> models, int currentIndex, string? diagnostic)
    {
        var next = currentIndex + 1 + settings.Missing.FirstToTry(cli.Tool, models[(currentIndex + 1)..]);
        var message = $"{task.Member.Id}: {cli.Tool} did not start on {StepDiagnostics.NamedModel(models[currentIndex])} ({diagnostic}). Trying {StepDiagnostics.NamedModel(models[next])}.";
        await workspace.Board.UpdateJobAsync(task.Job.Id, j => j.Log(Headline(message)), CancellationToken.None);
        return next;
    }

    /// <summary>What the card shows when a member gets its one more go, so a second run never appears without a reason.</summary>
    internal static string RetryEvent(StepDefinition step, string member, AgentAttempt attempt, string? deliveryError) =>
        $"{member}: {RetryReason(step, attempt, deliveryError)}. Retrying once with a note on what to fix.";

    private static string RetryReason(StepDefinition step, AgentAttempt attempt, string? deliveryError)
    {
        if (deliveryError != null) return "incomplete delivery: " + deliveryError.TrimEnd('.');
        if (HasInvalidOutcome(step, attempt)) return "its outcome was invalid";
        if (attempt.Stopped) return $"it was stopped because it {StepDiagnostics.WhyStopped(attempt.Run)}";
        return StepDiagnostics.Undelivered(step, attempt.HasReport, attempt.Written, attempt.Outcome);
    }

    private static bool HasInvalidOutcome(StepDefinition step, AgentAttempt attempt) =>
        !Chooses(step) && attempt.Outcome == null && attempt.Exit == 0 && attempt.HasReport;

    private static string RepairInstruction(string pending) =>
        $"\nCorrect only the report. The outcome {pending} already requires approval and must stay {pending}. No new approval has been granted.\n";

    private static string BuildRetryNote(StepDefinition step, string output, AgentAttempt attempt, string? deliveryError)
    {
        if (deliveryError != null)
            return $"\nYour delivery is incomplete: {deliveryError}\nCorrect the missing or invalid output and deliver the report and outcome again.\n";
        if (HasInvalidOutcome(step, attempt))
            return "\nYour outcome was invalid. Finish the task and report. On success leave the outcome file absent or write completed. If blocked, write ASK and explain what you need in the report.\n";
        var outcomeFile = Chooses(step) ? output + StepDelivery.OutcomeExtension : null;
        return StepDiagnostics.RetryNote(attempt.Run, attempt.Stopped, outcomeFile);
    }

    internal enum AttemptAction { Deliver, Retry, TryNextModel, AskForModel, Fail }

    internal static AttemptAction DecideAttempt(AgentAttempt attempt, AttemptDecisionContext context)
    {
        if (attempt.Delivered != null && context.DeliveryError == null) return AttemptAction.Deliver;
        if (attempt.Run.ConnectionFailure != null)
            return context.MayRetry && context.StartupError != null && attempt.Run.FailedBeforeWork && attempt.Written.Length == 0
                ? AttemptAction.Retry : AttemptAction.Fail;
        if (context.StartupError != null)
        {
            if (context.HasNextModel) return AttemptAction.TryNextModel;
            return StepDiagnostics.NamesMissingModel(context.StartupError) ? AttemptAction.AskForModel : AttemptAction.Fail;
        }
        return context.MayRetry && attempt.CanStillDeliver ? AttemptAction.Retry : AttemptAction.Fail;
    }

    /// <summary>The card fields an agent delivered with <paramref name="outcome"/>. Refuses a delivery
    /// that lacks what the card needs: a card type a later step depends on, or a required field.</summary>
    private async Task<ReportData?> ReadDeliveryAsync(MemberTask task, string outcome, CardTypeDefinition? type, CancellationToken token)
    {
        var (definition, job, step, member, _) = task;
        var output = task.Output;
        if (BoardDefinition.IsQuestionReport(outcome)) return null;
        if (member.RevisionHeading is { Length: > 0 } heading && CardRepository.UsesRepository(step, job))
        {
            var revisions = new[] { job.LocalWork?.Head ?? job.PublishedHead }
                .Concat((job.OtherRepositories ?? []).Select(repo => repo.LocalHead ?? repo.PublishedHead)).OfType<string>();
            StepDelivery.CheckRevisions(heading, [.. revisions], File.ReadAllText(output));
        }
        string? deliveredType = null;
        if (job.Type == null)
        {
            if (CardTypeDecision.For(task) is { } decision)
                deliveredType = await decision.ReadAsync(task, workspace.JobDirectory(job.Id), Decisions, token);
            else if (!member.AllowedTools.Contains(CardTypeDecision.Capability))
                deliveredType = StepDelivery.ReadType(task);
            if (step.Agents.Count == 1 && step.Routes.Find(r => r.Outcome == outcome) is { } route)
                definition.CardTypeFor(deliveredType, route.To);
        }
        if (member.Format == "object") ResultValue(member, File.ReadAllText(output));
        if (job.Type == null && definition.TypesToClassify(step).Any())
        {
            var classified = deliveredType ?? throw new InvalidDataException("Deliver the card type in the report's .type file.");
            type = definition.CardTypeFor(classified, step.Id);
        }
        return new(deliveredType, type, type?.ReadFields(step.Id, member.Id, output));
    }

    private static ReportProcessor? Processor(BoardDefinition definition, StepMember member) =>
        member.ReportProcessor == null ? null
            : ReportProcessor.Resolve(member.ReportProcessor, StepPrompts.AgentInstructions(definition, member), member.PrimarySkillFile);

    /// <summary>Run the agent once on <paramref name="model"/>, and read what it left behind.</summary>
    private async Task<(AgentAttempt Attempt, ReportData? Report, string? DeliveryError)> AttemptAsync(
        MemberTask task, Harnessed harnessed, PreparedPrompt prompt, string? model, bool fallback, CardTypeDefinition? type, bool mayRetry, string? pending, CancellationToken token)
    {
        var (definition, job, step, member, visit) = task;
        var output = task.Output;
        var workdir = WorkingFolder(definition, job);
        var (run, log) = NewRun(job.Id, member.Id, MemberRun(job, step, member));
        if (Activity.Current is { Recorded: true } span && span.Source == KuggTelemetry.Source)
            run.TraceId = span.TraceId.ToHexString();
        run.Agent = member.Skill ?? member.Id;
        run.Access = StepDelivery.IsReadOnly(member) ? StepDelivery.ReadOnlyAccess : "write";
        run.PromptFiles = prompt.Sources;
        run.PromptUsage = prompt.Usage;
        run.DefinitionRoot = definition.Folder;
        run.Skills = [.. member.AssignedSkills()];
        var config = ReadConfig();
        run.Tool = harnessed.Agent.Tool;
        run.RequestedModel = model;
        run.RequestedEffort = member.Effort ?? step.Effort;
        var source = model == null ? "CLI default" : fallback && model == job.Progress.ReserveModel(run.Tool) ? "owner" : harnessed.Plan.Source;
        run.ModelSource = fallback && source != "owner" ? source + " fallback" : source;
        await workspace.Board.UpdateJobAsync(job.Id, j =>
        {
            j.Running.TryAdd(member.Id, run.Started);
            StepDelivery.RecordStep(j, run.Snapshot());
        }, token);

        string? outcome = null;
        var status = StepStatus.Error;
        try
        {
            var exit = await harnessed.Agent.RunAsync(new()
            {
                Role = member.Id, PromptFile = prompt.File, WorkingDirectory = workdir, LogBase = log,
                UsesRepository = CardRepository.UsesRepository(step, job),
                Timeout = settings.Timeout, QuietLimit = config.StallTimeout, RepeatLimit = config.RepeatLimit, Lean = config.LeanAgents,
                Model = model, Effort = run.RequestedEffort, ReportFile = output, AllowedTools = member.AllowedTools,
                Offered = harnessed.Offered,
                RepositoryCount = CardRepository.UsesRepository(step, job) ? 1 + (job.OtherRepositories?.Count ?? 0) : 0,
                Outcomes = Chooses(step) ? [.. step.Routes.Select(r => r.Outcome)] : [],
                Processor = Processor(definition, member), WantsTags = CardTagging.Asks(task),
                Environment = CardEnvironment(job, visit, workingDirectory: workdir, usesRepository: CardRepository.UsesRepository(step, job)),
            }, run, snapshot => SaveProgress(job.Id, snapshot), token);
            if (run.EffortFallback is { } reason)
                await workspace.Board.UpdateJobAsync(job.Id, j => j.Log($"{member.Id}: {reason}"), CancellationToken.None);
            var outcomeFile = output + StepDelivery.OutcomeExtension;
            var written = File.Exists(outcomeFile) ? File.ReadAllText(outcomeFile).Trim() : "";
            var attempt = new AgentAttempt(run, exit, log, HasContent(output), written, Chosen(step, written));
            outcome = attempt.Delivered;
            if (outcome != null && pending != null)
            {
                if (outcome != pending) run.Status = StepStatus.Error;
                StepDelivery.CheckRepair(pending, outcome);
            }
            var (report, deliveryError) = await TryReadDeliveryAsync(task, attempt, type, mayRetry, token);
            if (deliveryError != null) run.PendingApprovalOutcome = StepDelivery.ApprovalForRepair(step, outcome);
            if (outcome != null && deliveryError == null) status = "completed";
            else if (run.Status is StepStatus.Stalled or StepStatus.Timeout or StepStatus.Looping or StepStatus.Stopped)
                status = run.Status;
            return (attempt, report, deliveryError);
        }
        catch (OperationCanceledException)
        {
            status = StepStatus.Stopped;
            throw;
        }
        finally
        {
            // FinalizeAgentRunAsync persists a validated delivery and its outcome together.
            // Failed attempts and model fallbacks still need their own durable record.
            if (run.Status == StepStatus.Running) run.Status = status == "completed" ? StepStatus.Done : status;
            run.Ended ??= DateTimeOffset.Now;
            if (status != "completed")
                await workspace.Board.UpdateJobAsync(job.Id, j => StepDelivery.RecordStep(j, run.Snapshot()), CancellationToken.None);
            KuggTelemetry.AttemptEnded(Activity.Current, new(job.Progress.Board, step.Id, member.Id, run,
                outcome ?? status, model, workspace.WorkspaceId), status);
        }
    }

    /// <summary>The outcome an agent chose, by its declared ID, or null when it named none the step
    /// has. Agents vary the case; the ID decides the route. A step with one automatic exit needs no
    /// choice, and any agent may ask the owner instead.</summary>
    internal static string? Chosen(StepDefinition step, string written)
    {
        var declared = step.Routes.FirstOrDefault(r => r.Outcome.Equals(written, StringComparison.OrdinalIgnoreCase))?.Outcome;
        if (written.Equals(step.QuestionOutcome, StringComparison.OrdinalIgnoreCase)) return step.QuestionOutcome;
        return !Chooses(step) && written.Length == 0 ? BoardDefinition.Completed : declared;
    }

    /// <summary>True when the run never got going: its CLI ended with an error, took no turn, used no
    /// tool and wrote nothing. No reported turn is not enough: a CLI reports a turn only when it ends,
    /// and a run that died inside its first turn may have changed the worktree for minutes. A model
    /// listed by the CLI might still be unavailable to the account.</summary>
    private static bool NeverStarted(AgentAttempt attempt, string output) =>
        attempt.Exit != 0 && !attempt.Stopped && attempt.Run.Status != StepStatus.Timeout
        && !File.Exists(output) && attempt.Run.Turns is null or 0 && attempt.Run.Signals.Count == 0;

    /// <summary>The file in the card's folder that says the question of a visit asks for a model: the
    /// owner's answer to it is a model's name, kept on the card. Each line has a member that asks and its agent CLI, with a tab between.</summary>
    internal static string ModelQuestionFile(int visit) => $"model-question-{visit}";

    /// <summary>The agent CLIs a visit asks a model for. A file from an older runner holds only the CLI.</summary>
    internal static IReadOnlyList<string> ModelQuestionClis(string file) =>
        [.. File.ReadAllLines(file).Select(line => line.Split('\t')[^1].Trim()).Where(cli => cli.Length > 0).Distinct(StringComparer.Ordinal)];

    /// <summary>Members of a parallel step can ask at the same time.</summary>
    private static readonly Lock ModelQuestionGate = new();

    /// <summary>The question for the owner when members of a visit found no model to run on, or null. It is
    /// Kugg's own question, so it goes before the step's routes, also when the step has an ASK route.</summary>
    internal static StepOutcome? ModelQuestion(string jobDirectory, int visit, IReadOnlyList<MemberReport> reports)
    {
        var file = Path.Combine(jobDirectory, ModelQuestionFile(visit));
        if (!File.Exists(file)) return null;
        var asking = File.ReadAllLines(file).Select(line => line.Split('\t')[0]).ToList();
        var questions = reports.Where(r => r.Outcome == BoardDefinition.Ask && asking.Contains(r.Id, StringComparer.Ordinal)).ToList();
        return questions.Count == 0 ? null
            : new(BoardDefinition.Ask, string.Join("\n\n", questions.Select(r => r.Text))) { AsksForModel = true };
    }

    /// <summary>Ask the card's owner which model to use: the member's report is the question.</summary>
    private void AskForModel(MemberTask task, string tool, List<string?> models, string said)
    {
        File.WriteAllText(task.Output,
            $"**Question:** Which model should {tool} use for this card?\n\n"
            + $"{tool} did not start {task.Member.Id} on any of the step's models: {string.Join(", ", models.Select(StepDiagnostics.NamedModel).Distinct())}. "
            + $"It said: {said}\n\n"
            + $"Answer with the name of a model {tool} has. Agents on {tool} use it when none of their own models start. "
            + "If the reason is not the model (the CLI is not signed in, for example), fix that and answer `automatic`.\n");
        var file = Path.Combine(workspace.JobDirectory(task.Job.Id), ModelQuestionFile(task.Job.Progress.Visit));
        lock (ModelQuestionGate) File.AppendAllText(file, $"{task.Member.Id}\t{tool}\n");
    }

    private async Task<string> WhyFailedAsync(MemberTask task, AgentAttempt attempt)
    {
        var workNote = await UnfinishedWorkNoteAsync(task);
        return StepDiagnostics.WhyFailed(task.Step, attempt, workNote);
    }

    private async Task<string?> UnfinishedWorkNoteAsync(MemberTask task)
    {
        if (!CardRepository.UsesRepository(task.Step, task.Job) || StepDelivery.IsReadOnly(task.Member))
            return null;
        var workdir = WorkingFolder(task.Definition, task.Job);
        if (!Directory.Exists(workdir)) return null;
        List<string> notes = [];
        foreach (var tree in (task.Job.OtherRepositories ?? []).Select(other => other.Worktree).OfType<string>().Where(Directory.Exists).Prepend(workdir))
        {
            var status = await _git.RunAsync(tree, "status --porcelain", CancellationToken.None);
            if (status.Succeeded && StepDiagnostics.FormatUnfinishedWork(status.Output) is { } note)
                notes.Add(tree == workdir ? note : $"In {tree.Replace('\\', '/')}: {note}");
        }
        return notes.Count == 0 ? null : string.Join('\n', notes);
    }

    internal void SaveProgress(string jobId, StepRun snapshot)
    {
        if (snapshot is { Status: StepStatus.Running, AttemptId: not null })
            workspace.Board.SaveRunning(jobId, snapshot);
    }

    /// <summary>Fill the placeholders an agent's instructions may use: where the card, its job folder
    /// and its worktree are, and where the target member writes its report.</summary>
    internal string Prompt(Card job, PromptTarget target, string template) =>
        Prompts.Fill(job, target, template);

    /// <summary>The workspace's config.md from the checkout, read fresh each time: its owner may edit it between steps.</summary>
    internal RepoConfig ReadConfig() => RepoConfig.Load(settings.ConfigPath());

    internal static string Worktree(Card job) => StepDelivery.Worktree(job);

    internal string WorkingFolder(BoardDefinition definition, Card job) =>
        Prompts.WorkingFolder(definition, job);

    /// <summary>True for a file with text in it. One that holds only blank lines says nothing.</summary>
    internal static bool HasContent(string path) => File.Exists(path) && !string.IsNullOrWhiteSpace(File.ReadAllText(path));
}
