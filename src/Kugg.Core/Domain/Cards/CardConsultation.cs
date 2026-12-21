using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Memory;
using Kugg.Features.Repositories;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using static Kugg.Features.CardExecution.Workflow;

namespace Kugg.Domain.Cards;

/// <summary>Asks an expert skill (from <c>experts/</c>) for advice on an open question while a card
/// waits for its owner. Writes <c>consult-&lt;visit&gt;-&lt;expert&gt;.md</c> without moving the card.</summary>
internal sealed class CardConsultation(BoardRuntime workspace, IAgentRunner agent, ProcessRunner processes, TimeSpan stepTimeout)
{
    /// <summary>Consultations one question may get. Each costs a run, and a third opinion rarely changes the answer.</summary>
    internal const int MaxConsultations = 3;

    private const string DefaultConsultInstructions =
        "You are being consulted for advice on an open question while the card waits for its owner. "
        + "Do not modify repository files. Inspect the available evidence and write concise, actionable advice to {{output}}.\n\n"
        + "**Question:**\n{{question}}";

    internal sealed record Request(string Home, string ExpectedWorkspace, string JobId, string ExpertId,
        CardGuard? Guard = null, Action? Accepted = null, DateTimeOffset? ObservedAt = null,
        CancellationToken AdmissionToken = default);

    private sealed record PreparedConsult(
        string Directory, Card Job, StepMember Member, string Slug, string Output,
        string Worktree, bool UsesRepository, string PromptFile, StepRun Run, string Log);

    private sealed record ConsultContext(
        string Directory, BoardDefinition Live, Card Job, string Current, StepMember Member, string Slug, string Output, string Worktree, bool UsesRepository);

    private readonly CardWorktrees _worktrees = new(workspace, new GitCli(processes));
    private string _configPath = workspace.ConfigPath;
    private StepRunner? _steps;

    private StepRunner Steps => _steps ??= new(workspace, agent, processes, new(stepTimeout, () => _configPath, MissingModels.Default));

    internal async Task<string> ConsultAsync(Request request, CancellationToken token)
    {
        var directory = workspace.JobDirectory(request.JobId);
        using var lease = await CardStore.DecisionLeaseAsync(directory, request.Guard, token, request.AdmissionToken);
        request.AdmissionToken.ThrowIfCancellationRequested();
        using var stop = new CardRunner.StopRequest(directory, token);
        var prepared = await PrepareConsultAsync(directory, request, stop.Token);
        return await ExecuteConsultAsync(prepared, stop, request.Accepted);
    }

    private async Task<PreparedConsult> PrepareConsultAsync(string directory, Request request, CancellationToken token)
    {
        var job = workspace.Board.Find(request.JobId) ?? throw new InvalidOperationException("Unknown workspace job.");
        var progress = job.Progress;
        var current = progress.CurrentWorkspace ?? request.Home;
        if (current != request.ExpectedWorkspace) throw new InvalidOperationException($"This card has moved to '{current}'.");
        CardAction.Consult.Require(job);
        // Advice leaves the visit open. Do not start a second paid consultation if
        // another one completed while this request was waiting for the lease.
        if (request.Guard != null && (!request.Guard.Matches(job) ||
            request.ObservedAt is { } observed && job.Updated != observed))
            throw new InvalidOperationException("This card has already moved. Refresh the board.");
        if (!SkillCatalog.IsSkillId(request.ExpertId)) throw new InvalidDataException($"Invalid expert '{request.ExpertId}'.");

        var live = BoardDefinition.Load(BoardFolders.DirectoryFor(workspace.Home, current));
        var snapshot = CardStore.DefinitionFolder(workspace.Home, job, current);
        _configPath = CardRepository.SettingsFile(workspace, current, snapshot);
        var expert = SkillCatalog.ResolveExpert(request.ExpertId, live.Folder)
            ?? throw new InvalidOperationException($"Unknown expert '{request.ExpertId}'. Only skills in the '{SkillCatalog.ExpertsFolder}/' folder can be consulted.");
        var slug = SkillCatalog.SplitId(expert.Id).Name;
        var output = Path.Combine(directory, $"consult-{progress.Visit}-{slug}.md");
        if (!File.Exists(output) && Directory.GetFiles(directory, $"consult-{progress.Visit}-*.md").Length >= MaxConsultations)
            throw new InvalidOperationException($"This question already has {MaxConsultations} consultations. Answer it, or request changes.");

        var member = new StepMember { Id = slug, Skill = expert.Id };
        member.Apply(expert);
        var definition = BoardDefinition.Load(snapshot);
        var usesRepository = !string.IsNullOrEmpty(job.Branch) && CardRepository.UsesRepository(definition, job);
        var worktree = await ResolveConsultWorktreeAsync(job, usesRepository, token);
        var sources = new HashSet<string>(StringComparer.Ordinal);
        var (promptFile, usage) = WriteConsultPrompt(new(directory, live, job, current, member, slug, output, worktree, usesRepository), sources);
        var (run, log) = Steps.NewRun(request.JobId, $"consult-{slug}", new(progress.Visit, progress.PausedAt ?? job.Stage, "Consultation", member.Icon, false, current));
        run.Agent = expert.Id;
        run.DefinitionRoot = live.Folder;
        run.PromptFiles = [.. sources];
        run.PromptUsage = usage;
        run.Skills = [.. member.AssignedSkills()];
        return new(directory, job, member, slug, output, worktree, usesRepository, promptFile, run, log);
    }

    private async Task<string> ResolveConsultWorktreeAsync(Card job, bool usesRepository, CancellationToken token)
    {
        if (usesRepository) return await _worktrees.AttachAsync(job, token);
        var folder = Path.Combine(workspace.JobDirectory(job.Id), "workspace");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private (string, PromptUsage) WriteConsultPrompt(ConsultContext context, ISet<string> sources)
    {
        var sizes = new PromptUsage.Builder();
        var consultTask = SkillCatalog.Resolve(SkillCatalog.ConsultSkill, context.Live.Folder) is { } consultSkill
            ? StepPrompts.SkillInstructions(context.Live, consultSkill.Id, promptFiles: sources, measure: sizes.Include)
            : DefaultConsultInstructions;
        // The question is data for the agent, placed where the consult skill asks for it.
        var instructions = StepPrompts.AgentInstructions(context.Live, context.Member, sources, sizes.Include) + "\n\n" + consultTask;
        var memory = BoardMemory.ForAgents(workspace.Home, context.Current, sources);
        var brief = $"\n\nTime budget for this consultation: {Steps.TimeBudgetLabel()}. If you hit an environment, credential, tool or skill problem, note it briefly under a `## Harness issues` heading in your advice.";
        var prompt = Steps.Prompt(context.Job, new(context.Slug, context.Output, context.Worktree, context.UsesRepository), instructions + memory + brief)
            .Replace("{{question}}", context.Job.Note ?? "", StringComparison.Ordinal);
        var promptFile = Path.Combine(context.Directory, $"consult-{context.Job.Progress.Visit}-{context.Slug}.prompt.txt");
        File.WriteAllText(promptFile, prompt);
        return (promptFile, sizes.Measure(prompt, instructions.Length, memory.Length, 0, brief.Length));
    }

    private async Task<string> ExecuteConsultAsync(PreparedConsult consult, CardRunner.StopRequest stop, Action? accepted)
    {
        var name = $"consult-{consult.Slug}";
        var label = consult.Member.Name ?? consult.Slug;
        await workspace.Board.UpdateJobAsync(consult.Job.Id, j =>
        {
            j.Owner = JobOwner.Current() with { Navigator = stop.Navigator };
            j.Running[name] = DateTimeOffset.Now;
            StepDelivery.RecordStep(j, consult.Run.Snapshot());
            j.Log($"Asked {label} for advice");
        }, stop.Token);
        string? note = null;
        try
        {
            accepted?.Invoke();
            File.Delete(consult.Output);
            var exit = await RunConsultAgentAsync(consult, stop.Token);
            if (consult.Run.Status == StepStatus.Running) consult.Run.Status = exit == 0 ? StepStatus.Done : StepStatus.Error;
            consult.Run.Ended ??= DateTimeOffset.Now;
            if (!StepRunner.HasContent(consult.Output))
                throw new InvalidOperationException(NoOutputMessage(consult.Slug, exit, consult.Run.Log));
            note = $"Advice from {label}: {Path.GetFileName(consult.Output)}";
            return consult.Output;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (error is not OperationCanceledException)
            {
                if (consult.Run.Status is StepStatus.Running or StepStatus.Done) consult.Run.Status = StepStatus.Error;
                consult.Run.Ended ??= DateTimeOffset.Now;
                CardRunner.RecordError(consult.Directory, error);
            }
            // The dialog shows this while the card waits: the owner sees why no advice came.
            var reason = NoAdviceReason(error, stop.Requested);
            note = Headline($"No advice from {label}: {reason}");
            throw;
        }
        finally
        {
            // Close the attempt together with the advice, even when the owner
            // cancelled the consult or its last progress snapshot could not save.
            await workspace.Board.UpdateJobAsync(consult.Job.Id, j =>
            {
                StepDelivery.RecordStep(j, consult.Run.Snapshot());
                if (note != null) j.Log(note);
                j.StopRuns();
            }, CancellationToken.None);
        }
    }

    private Task<int> RunConsultAgentAsync(PreparedConsult consult, CancellationToken token)
    {
        var config = Steps.ReadConfig();
        Task<int> RunOnceAsync() => agent.RunAsync(new()
        {
            Role = consult.Slug, PromptFile = consult.PromptFile, WorkingDirectory = consult.Worktree, LogBase = consult.Log,
            UsesRepository = consult.UsesRepository,
            Timeout = stepTimeout, QuietLimit = config.StallTimeout, RepeatLimit = config.RepeatLimit, Lean = config.LeanAgents,
            Model = consult.Member.Models.FirstOrDefault() ?? consult.Job.Progress.StartingModel, Effort = consult.Member.Effort,
            ReportFile = consult.Output, AllowedTools = consult.Member.AllowedTools,
            Environment = Steps.CardEnvironment(consult.Job, consult.Directory, workingDirectory: consult.Worktree, usesRepository: consult.UsesRepository),
        }, consult.Run, snapshot => Steps.SaveProgress(consult.Job.Id, snapshot), token);
        // A consulted expert only advises: the worktree is put back whatever access its own file gives it.
        return consult.UsesRepository
            ? Steps.LeavingWorktreeUntouchedAsync(consult.Job.Id, consult.Worktree, consult.Member.Name ?? consult.Slug, token, RunOnceAsync)
            : RunOnceAsync();
    }

    /// <summary>Why a consulted agent wrote no advice. <paramref name="log"/> is relative to the card,
    /// so it still fits in a card event.</summary>
    private static string NoOutputMessage(string agentId, int exit, string? log) => exit switch
    {
        -1 => $"{agentId} was stopped before it gave advice: it ran out of time or went quiet; see {log}",
        _ => $"{agentId} gave no advice (exit {exit}); see {log}",
    };

    /// <summary>The reason a card event gives for a consultation that ended without advice.</summary>
    private static string NoAdviceReason(Exception error, bool stopRequested) => error switch
    {
        OperationCanceledException when stopRequested => "stopped by the owner",
        OperationCanceledException => "stopped",
        _ => error.Message,
    };
}
