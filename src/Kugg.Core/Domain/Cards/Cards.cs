using Kugg.Features.Attachments;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Harnesses;
using Kugg.Features.Memory;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Domain.Cards;

/// <summary>What the command line or the dashboard asks of one card. At most one of the answer,
/// the instructions, <see cref="Consult"/>, <see cref="Cancel"/> and <see cref="Stop"/> is given:
/// without any, the card is resumed.</summary>
internal sealed record CardRequest(string Root, string Workspace, string Job)
{
    public string? Tool { get; init; }
    public int TimeoutMinutes { get; init; } = Cards.DefaultTimeoutMinutes;

    /// <summary>The owner's answer to a waiting card, or the changes asked for with <see cref="Rework"/>.</summary>
    public string? Answer { get; init; }
    internal string? AnsweredBy { get; init; }
    public bool Rework { get; init; }
    public string? Instructions { get; init; }
    public bool DiscardUnfinishedWork { get; init; }
    public bool Remember { get; init; }
    public string? Consult { get; init; }
    public bool Cancel { get; init; }
    public bool Stop { get; init; }
    public DateTimeOffset? ReleaseAt { get; init; }
    public CardGuard? Guard { get; init; }
    internal Action<Card>? TakeOver { get; init; }
    internal CancellationToken AdmissionToken { get; init; }

    /// <summary>What runs the card's agents instead of an agent CLI started here: a test's own.
    /// Null for an agent CLI on this machine.</summary>
    public IAgentRunner? Agents { get; init; }

    /// <summary>The harnesses a pinned member may run on: a test's own. Null for the agent CLIs on
    /// this machine that the owner added in Harnesses, or none when a test's &lt;see cref="Agents"/&gt; runs.</summary>
    internal RunnerHarnesses? Harnesses { get; init; }

    /// <summary>What runs the card's steps instead of this process: a server that hands each step to a runner.</summary>
    public IStepExecutor? Steps { get; init; }

    /// <summary>Called once the request has been taken on: the dashboard answers its page then,
    /// and the work goes on in the background.</summary>
    public Action? Accepted { get; init; }
}

/// <summary>Start a card and do what is asked of one. The command line and the dashboard both come
/// here, so a card behaves the same whichever of them started it.</summary>
/// <summary>A card to put on a board: the repository, the board and what is asked, the model it
/// starts on, whether it may pass its own checkpoints, the agent CLI that runs it, the ticket or URL
/// the request came from and the trigger that receives it.</summary>
internal sealed record NewCard(string Root, string Workspace, string Request)
{
    /// <summary>The source is set by the caller, never by what a client sends.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Source { get; init; } = "";
    internal string? TriggerId { get; init; }
    internal string? McpStep { get; init; }
    internal string EntryStep(BoardDefinition definition) => Source == ColumnTrigger.Mcp
        ? definition.McpEntryStep(McpStep) : definition.EntryStep(Source, TriggerId);
    internal IntakeReceipt? Intake { get; init; }

    /// <summary>Repositories the card works in besides the one it starts in. Each is connected to the workspace.</summary>
    internal IReadOnlyList<string> OtherRepositories { get; init; } = [];
    internal Action? RecheckIntake { get; init; }

    /// <summary>Authenticated by the server, independently of CLI hints and the host checkout's Git identity.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? VerifiedStarter { get; init; }
    internal string? RequestedBy { get; init; }
    internal string? SourceCli { get; init; }

    public string? Model { get; init; }
    public bool Auto { get; init; }
    public string? Tool { get; init; }
    public string? Reference { get; init; }

    /// <summary>What the card is about, as a person wrote it or the ticket had it.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Hand the card to the team's runners instead of its starter's own.</summary>
    public bool TeamRuns { get; init; }
    public bool Runners { get; init; }

    /// <summary>True when the card is created without an agent CLI and stays in its trigger column until a CLI claims it.</summary>
    public bool AwaitingTakeover { get; init; }

    /// <summary>The repository the card works in when this machine has no checkout of it: a server
    /// whose workers have the code. The base branch may be empty; the worker that takes the card's
    /// first step fills it in from its checkout.</summary>
    public CardRepository.Origin? Origin { get; init; }

    /// <summary>IDs of uploaded files the card takes into its folder.</summary>
    public IReadOnlyList<string> Attachments { get; init; } = [];
}

internal static class Cards
{
    /// <summary>How long a single agent step may run, in minutes, unless the caller names another limit.</summary>
    public const int DefaultTimeoutMinutes = 60;

    private const int ExitSuccess = 0;
    private const int ExitFailure = 1;
    private const int ExitNeedsHuman = 2;

    private sealed record CardSetup(
        BoardRuntime State, BoardDefinition Definition, string Version, string Entry,
        string? Type, string Title, string? Reference, CardRepository.Origin? Origin)
    {
        internal List<JobRepository> Others { get; init; } = [];
        internal List<string>? Tags { get; init; }
    }

    private sealed record CardTarget(BoardRuntime State, string Home, Card Job);

    private sealed record MemoryNote(string? Question, string Answer);

    /// <summary>The agent CLI that runs a card's agents: the one asked for, else the one this process
    /// was started from, else the first one installed.</summary>
    public static string AgentTool(string? requested, ProcessRunner processes)
    {
        var tool = requested ?? AgentCli.Calling(Environment.GetEnvironmentVariable) ?? AgentCli.Detect(processes);
        if (tool == null || !AgentCli.Supported.Contains(tool) || processes.Locate(tool) == null)
            throw new InvalidOperationException("Choose an installed agent with --tool claude, codex or copilot.");
        return tool;
    }

    /// <summary>Put a new card at its entry step on the current board version and return its ID.</summary>
    public static async Task<string> CreateAsync(NewCard card, CancellationToken cancellationToken)
    {
        var live = ValidateNewCard(card);
        var source = Reference(card.Reference);
        var tags = CardTags.Typed(card.Tags);
        if (string.IsNullOrWhiteSpace(card.Request)) throw new InvalidDataException("Enter a request for the card.");
        var attached = JobAttachments.Find(card.Attachments);
        // The card runs on the board as it is now: later changes reach new cards only.
        var version = BoardVersions.Save(card.Root, card.Workspace);
        var definition = BoardDefinition.Load(BoardVersions.FolderOf(card.Root, card.Workspace, version));
        var entry = card.EntryStep(definition);
        var origin = await ResolveOriginAsync(card, cancellationToken);
        var others = OtherRepositories(card, origin);
        var (type, title) = JobType.SplitPrefix(card.Request, definition);
        // A board can be archived during the snapshot. Recheck before writing the new card.
        var created = await EditMembershipAsync(() =>
        {
            if (BoardFolders.DirectoryFor(card.Root, card.Workspace) != live.Folder || !File.Exists(Path.Combine(live.Folder, "board.yaml")))
                throw new InvalidOperationException("The board moved or was removed. Refresh and try again.");
            card.RecheckIntake?.Invoke();
            var state = CardStore.Runtime(card.Root, card.Workspace);
            var setup = new CardSetup(state, definition, version, entry, type, title, source, origin) { Others = others, Tags = tags };
            return SaveNewCard(card, setup, attached);
        }, cancellationToken);
        // The card has its own copies. A leftover upload expires by itself.
        foreach (var upload in card.Attachments)
        {
            try { JobAttachments.Discard(upload); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return created;
    }

    // Validate the workspace and take the board lock in that order. If the board is busy,
    // release the workspace before waiting. UpdateNow throws BusyException before any edits.
    internal static async Task<T> EditMembershipAsync<T>(Func<T> change, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await Workspaces.ExclusiveAsync(change, token); }
            catch (BoardStore.BusyException) when (attempt < 200) { await Task.Delay(50, token); }
        }
    }

    private static BoardDefinition ValidateNewCard(NewCard card)
    {
        var live = BoardDefinition.Load(BoardFolders.DirectoryFor(card.Root, card.Workspace));
        if (card.Intake != null && (!card.AwaitingTakeover || card.RecheckIntake == null))
            throw new InvalidOperationException("Imported work must be checked and await takeover.");
        if (!ColumnTrigger.Active.Contains(card.Source) &&
            !(card.Source == ColumnTrigger.Reference && card.Intake != null && TriggerDefinition.ValidId(card.TriggerId)))
            throw new InvalidOperationException($"A new card needs its source: {string.Join(", ", ColumnTrigger.Active)}.");
        card.EntryStep(live);
        // Includes and skill references are resolved when a prompt is put together: a broken one
        // must refuse the card here, not fail it at the step that uses it.
        foreach (var member in live.Steps.Values.SelectMany(step => step.Agents))
            StepPrompts.AgentInstructions(live, member);
        if (card.Model != null && !BoardDefinition.ModelId(card.Model))
            throw new InvalidDataException("Invalid starting model.");
        return live;
    }

    // Resolve only the caller's choice or the workspace binding. A later board
    // can use the same origin even if no step on the entry board uses Git.
    private static async Task<CardRepository.Origin?> ResolveOriginAsync(NewCard card, CancellationToken token)
    {
        if (WorkspaceRepos.WorkspaceOf(card.Root)?.RepositoryRoot is { } pinned)
        {
            if (card.Origin is { Repo.Length: > 0 } source && !WorkspaceRepos.Is(WorkspaceRepo.At(pinned), source.Repo))
                throw new InvalidOperationException("This workspace is locked to its repository.");
            return card.Origin is { Repo.Length: > 0 } ? card.Origin : await CardRepository.OriginAsync(pinned, token);
        }
        if (card.Origin is { Repo.Length: > 0 }) return card.Origin;
        return await CardRepository.OriginAsync(card.Root, token);
    }

    private static List<JobRepository> OtherRepositories(NewCard card, CardRepository.Origin? origin)
    {
        var wanted = card.OtherRepositories.Select(RepoAddress.Identity).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(repo => !string.Equals(repo, origin?.Repo, StringComparison.OrdinalIgnoreCase)).ToList();
        if (wanted.Count == 0) return [];
        if (origin is not { Repo.Length: > 0 }) throw new InvalidOperationException("Choose the repository the job starts in as well.");
        if (WorkspaceRepos.WorkspaceOf(card.Root) is not { RepositoryRoot: null } workspace)
            throw new InvalidOperationException("This workspace is locked to its repository.");
        if (wanted.Append(origin.Repo).FirstOrDefault(RepoAddress.IsCheckoutPath) is { } folder)
            throw new InvalidOperationException($"{folder} has no Git address. A job in several repositories needs an origin in each.");
        var connected = WorkspaceRepos.Of(workspace);
        return [.. wanted.Select(repo => new JobRepository(connected.FirstOrDefault(known => WorkspaceRepos.Is(known, repo))?.Identity
            ?? throw new InvalidOperationException($"{repo} is not connected to {workspace.Name}. Ask before connecting it.")))];
    }

    /// <summary>The card that took in this delivery, on the board or in its archive.</summary>
    internal static Card? Received(IEnumerable<Card> live, string stateDirectory, string key) =>
        live.FirstOrDefault(job => job.Intake?.Key == key) ?? CardArchive.Find(stateDirectory, job => job.Intake?.Key == key);

    private static string SaveNewCard(NewCard card, CardSetup setup, IReadOnlyList<string> attached)
    {
        var id = "";
        setup.State.Board.UpdateNow(board =>
        {
            if (card.Intake != null && Received(board.Jobs, setup.State.StateDirectory, card.Intake.Key) is { } existing)
            {
                id = existing.Id;
                return;
            }
            id = setup.State.NextJobId(setup.Title);
            var jobDir = setup.State.JobDirectory(id);
            Directory.CreateDirectory(jobDir);
            JobAttachments.CopyTo(jobDir, attached);
            var started = BuildNewCard(id, jobDir, card, setup);
            if (started.Tags == null) started.TagChoices = CardTags.InUse(board.Jobs);
            LogNewCardEvents(started, card, setup);
            File.WriteAllText(Path.Combine(jobDir, "feature.md"), setup.Title);
            board.Jobs.Add(started);
        });
        return id;
    }

    private static Card BuildNewCard(string id, string jobDir, NewCard card, CardSetup setup)
    {
        var entry = setup.Entry;
        var first = setup.Definition.Steps[entry];
        var usesRepository = setup.Origin != null && !first.Disabled && first.UsesRepository(setup.Origin.Repo);
        var worktree = usesRepository
            ? KuggHome.CardWorktree(KuggHome.ShortHash(setup.State.StateDirectory + id))
            : Path.Combine(jobDir, "workspace");
        if (!usesRepository) Directory.CreateDirectory(worktree);
        return new Card
        {
            Id = id, Title = setup.Title, Type = setup.Type, Intake = card.Intake, QualityEvents = [],
            AllowBranchDeletion = !setup.Definition.Steps[entry].RetainBranch,
            Base = setup.Origin?.Base ?? "", Branch = usesRepository ? $"workspace/{card.Workspace}/{id}" : "",
            Worktree = worktree, Stage = entry, Source = card.Source, SourceCli = card.SourceCli,
            Repo = setup.Origin?.Repo, OtherRepositories = setup.Others.Count == 0 ? null : setup.Others, AutoBuild = card.Auto, Reference = setup.Reference, Tags = setup.Tags,
            TeamRuns = card.TeamRuns, StartedBy = card.VerifiedStarter ?? setup.Origin?.StartedBy ?? card.Origin?.StartedBy,
            BoardVersions = { [card.Workspace] = setup.Version },
            Workflow = new()
            {
                Workspace = card.Workspace, StartingModel = card.Model,
                VisitLimit = setup.Definition.Board.MaxVisits,
            },
            Tool = card.Tool, AwaitingTakeover = card.AwaitingTakeover,
        };
    }

    private static void LogNewCardEvents(Card started, NewCard card, CardSetup setup)
    {
        started.Interactions.Add(new(started.Created, "created", card.VerifiedStarter ?? card.RequestedBy ?? started.StartedBy));
        started.Log($"Created in {setup.Definition.Board.Name} from {card.Source}", workspace: card.Workspace);
        started.Log(card.AwaitingTakeover ? "Waiting for a CLI to take over" : $"Starting model: {card.Model ?? "tool default"}");
        if (setup.Reference != null) started.Log($"Reference: {setup.Reference}");
        if (setup.Origin == null && !card.AwaitingTakeover && CardRepository.UsesRepository(setup.Definition, started))
            CardRepository.AwaitRepository(started, card.Root, card.Runners);
    }

    /// <summary>A card's reference as it is stored, or null when none was given. It reaches shell
    /// commands as an environment variable, and <c>cmd.exe</c> expands <c>%KUGG_REF%</c> as text
    /// before it parses the line: only characters no shell gives a meaning to are let through.</summary>
    public static string? Reference(string? value)
    {
        const int MaxLength = 200;
        const string Punctuation = "._:/#@+~=?,-";
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length > MaxLength || !text.All(c => char.IsAsciiLetterOrDigit(c) || Punctuation.Contains(c)))
            throw new InvalidDataException($"A reference is a key or a URL of at most {MaxLength} characters: letters, digits and {string.Join(' ', Punctuation.AsEnumerable())}");
        return text;
    }

    /// <summary>Do what is asked of a card, write how it went to <paramref name="output"/> and return
    /// the command's exit code. A card that fails is also reported through <paramref name="reportFailure"/>.</summary>
    public static async Task<int> ExecuteAsync(CardRequest request, TextWriter output, Action<string> reportFailure, CancellationToken token)
    {
        var (home, job) = CardStore.FindCard(request.Root, request.Workspace, request.Job)
            ?? throw new InvalidOperationException($"No card '{request.Job}' on workspace '{request.Workspace}'. Check its current board in the dashboard.");
        var board = request.Root;
        if (job.AwaitingRepositoryAt != null) (request, job) = await CardRepository.AssignAsync(request, home, job, token);
        var checkout = ResolveCheckoutRoot(request, job, board);
        request = request with { Root = checkout };
        var target = new CardTarget(CardStore.Runtime(board, home, checkout), home, job);
        if (request.Stop) return RequestStop(request, target.State, job, output);
        if (request.Cancel) return await CancelAsync(request, target, output, token);
        return await RunCardRequestAsync(request, target, output, reportFailure, token);
    }

    private static string ResolveCheckoutRoot(CardRequest request, Card job, string board)
    {
        // Stopping or cancelling a card needs no checkout; neither does a card whose steps run on workers.
        if (request.Stop || request.Cancel || request.Steps != null)
        {
            var existing = job.Repo is { } identity ? CardRepository.CheckoutOf(identity, board) : null;
            // A server can be reading the board through a different checkout.
            // Never run Git cleanup against it when the card's checkout is absent.
            return existing ?? WorkspaceRepos.WorkspaceOf(board)?.Folder ?? board;
        }
        return CardRepository.RootFor(job, board);
    }

    private static async Task<int> RunCardRequestAsync(
        CardRequest request, CardTarget target, TextWriter output, Action<string> reportFailure, CancellationToken token)
    {
        var accepted = request.Remember && request.Answer != null && target.Job.Stage == Stage.NeedsHuman
            ? RememberThenAccept(request, target.State, target.Job, request.Answer)
            : request.Accepted;
        if (request.Consult is { } consultant)
        {
            CardAction.Consult.Require(target.Job);
            var processes = new ProcessRunner();
            var agents = ResolveAgent(request, target.Job, processes);
            var consultation = new CardConsultation(target.State, agents, processes, TimeSpan.FromMinutes(Math.Max(request.TimeoutMinutes, 1)));
            var advice = await consultation.ConsultAsync(new(target.Home, request.Workspace, target.Job.Id,
                consultant, request.Guard, accepted, target.Job.Updated, request.AdmissionToken), token);
            output.WriteLine($"Advice from {consultant}: {advice}");
            output.WriteLine("The card still waits for your answer.");
            return ExitNeedsHuman;
        }
        if (request.Answer != null && CardAction.Consulting(target.Job))
            CardAction.Answer.Require(target.Job);
        var runner = Runner(request, target.State, target.Job, reportFailure);
        var result = await runner.RunWorkflowAsync(new(target.Home, request.Workspace, target.Job.Id)
        {
            Answer = request.Answer, AnsweredBy = request.AnsweredBy, Rework = request.Rework, Instructions = request.Instructions,
            AdmissionToken = request.AdmissionToken, TakeOver = request.TakeOver,
            DiscardUnfinishedWork = request.DiscardUnfinishedWork, Guard = request.Guard, Accepted = accepted,
        }, token);
        var active = result.Workflow?.CurrentWorkspace ?? target.Home;
        var reference = active == target.Home ? result.Id : $"{result.Id}~{target.Home}";
        output.WriteLine($"{reference} on {active}: {result.Stage} {Workflow.Headline(result.Note ?? "")}");
        return result.Successful == true ? ExitSuccess : ExitCode(result.Stage);
    }

    /// <summary>What a command returns for where a card was left: 0 when it ended well, 2 when it
    /// waits for its owner, 1 for anything else.</summary>
    public static int ExitCode(string stage) => stage switch
    {
        _ when BoardDefinition.Succeeded(stage) => ExitSuccess,
        Stage.NeedsHuman => ExitNeedsHuman,
        _ => ExitFailure,
    };

    /// <summary>Tell the card's runner, in whatever process it runs, to stop: it watches for this file.</summary>
    private static int RequestStop(CardRequest request, BoardRuntime state, Card job, TextWriter output)
    {
        CardAction.Stop.Require(job);
        if (request.Guard is { } guard && guard.Visit != job.Progress.Visit ||
            request.ReleaseAt is { } at && at != job.Updated)
            throw new InvalidOperationException("The card changed. Refresh its status.");
        if (CardStore.ReleaseOrphan(state, job, stopping: true, confirmed: request.ReleaseAt != null))
        {
            request.Accepted?.Invoke();
            output.WriteLine($"{request.Job} released. Resume to continue.");
            return ExitSuccess;
        }
        if (request.ReleaseAt != null) throw new InvalidOperationException("This card can no longer be released.");
        var marker = CardRunner.StopRequest.PathFor(state.JobDirectory(job.Id), job.Owner!.Navigator);
        try { using var signal = File.Open(marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read); }
        catch (IOException) when (File.Exists(marker)) { /* already requested */ }
        request.Accepted?.Invoke();
        output.WriteLine($"{request.Job}: stop requested. Its runner stops within a few seconds.");
        return ExitSuccess;
    }

    private static async Task<int> CancelAsync(CardRequest request, CardTarget target, TextWriter output, CancellationToken token)
    {
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(token, request.AdmissionToken);
        await CardRunner.CancelAsync(target.State, target.Job, new(target.Home, request.Workspace, request.Guard), admission.Token);
        var cancelled = target.State.Board.Find(target.Job.Id) ?? target.Job;
        await new CardWorktrees(target.State, new GitCli(new ProcessRunner())).ReleaseAsync(cancelled, request.Steps != null, request.Steps);
        request.Accepted?.Invoke();
        output.WriteLine($"{request.Job} cancelled.");
        return ExitSuccess;
    }

    /// <summary>A runner on the agent CLI the request names, else the one the card started with.</summary>
    private static CardRunner Runner(CardRequest request, BoardRuntime state, Card job, Action<string> reportFailure)
    {
        var processes = new ProcessRunner();
        return new CardRunner(state, ResolveAgent(request, job, processes), processes, reportFailure,
            TimeSpan.FromMinutes(Math.Max(request.TimeoutMinutes, 1)))
        {
            Executor = request.Steps,
            Harnesses = request.Harnesses ?? (request.Agents == null && request.Steps == null ? LocalHarnesses(processes) : null),
        };
    }

    private static RunnerHarnesses LocalHarnesses(ProcessRunner processes)
    {
        var added = HarnessSettings.AddedIn(HarnessSettings.DefaultFile);
        var probe = new HarnessProbe(processes, TimeProvider.System);
        return new(tool => new AgentCli(tool, processes), tool => added.Contains(tool) && processes.Locate(tool) != null, probe.ModelsAsync);
    }

    private static IAgentRunner ResolveAgent(CardRequest request, Card job, ProcessRunner processes) =>
        // A card whose steps a runner runs needs no agent CLI where the navigator is (except local consultation).
        request.Agents ?? (request.Steps != null && request.Consult == null
            ? new AgentsElsewhere(request.Tool ?? job.Tool ?? "")
            : new AgentCli(AgentTool(request.Tool ?? job.Tool, processes), processes));

    /// <summary>The agents of a card whose steps run on a runner: this process records the card's
    /// agent CLI and never starts one.</summary>
    private sealed class AgentsElsewhere(string tool) : IAgentRunner
    {
        public string Tool => tool;

        public Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken) =>
            throw new InvalidOperationException($"{options.Role} runs on a runner, not in the process that keeps the card.");
    }

    /// <summary>What to call once the runner has taken the card, when the answer is also kept for
    /// future cards: the memory is written then, not before, so a refused answer leaves none.</summary>
    private static Action RememberThenAccept(CardRequest request, BoardRuntime state, Card job, string answer)
    {
        var note = new MemoryNote(job.Note, answer);
        return () =>
        {
            var remembered = Remembered(state.Home, request.Workspace, job, note);
            state.Board.UpdateJob(job.Id, j => j.Log(remembered));
            request.Accepted?.Invoke();
        };
    }

    /// <summary>Keep the answer for future cards and return the card event that says how it went.
    /// A memory folder that cannot be written must not fail the card: the answer still goes through.</summary>
    private static string Remembered(string root, string key, Card job, MemoryNote note)
    {
        try { return $"Remembered for future cards: memory/{Path.GetFileName(BoardMemory.Remember(root, key, job, note.Question, note.Answer))}"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return $"Not remembered for future cards: {e.Message}";
        }
    }
}
