using System.Text;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Processes;

namespace Kugg.Features.Agents;

/// <summary>What one run of an agent is given. The step is stopped when it runs longer than
/// <see cref="Timeout"/> (status <c>timeout</c>), when the agent does nothing for
/// <see cref="QuietLimit"/> (status <c>stalled</c>) or when it makes the same call
/// <see cref="RepeatLimit"/> times in a row (status <c>looping</c>): a command that hangs would
/// otherwise hold the job in its stage for the whole timeout while the CLI's heartbeats make it
/// look alive.</summary>
public sealed record AgentRunOptions
{
    /// <summary>The agent's name, for the log.</summary>
    public required string Role { get; init; }

    /// <summary>The file with the full prompt: the CLI is only told to read it.</summary>
    public required string PromptFile { get; init; }

    public required string WorkingDirectory { get; init; }
    public bool UsesRepository { get; init; } = true;

    /// <summary>The path of the run's log files, without an extension.</summary>
    public required string LogBase { get; init; }

    public required TimeSpan Timeout { get; init; }
    public required TimeSpan QuietLimit { get; init; }

    /// <summary>config.md's <c>repeatLimit</c>. <c>0</c> turns the check off.</summary>
    public int RepeatLimit { get; init; }

    /// <summary>Restrict tools in addition to the skill isolation used on every run.</summary>
    public bool Lean { get; init; }

    /// <summary>The model to run on. Without one, the CLI's own default.</summary>
    public string? Model { get; init; }

    /// <summary>Optional reasoning effort level (<c>low</c>, <c>medium</c>, <c>high</c>, <c>max</c>).</summary>
    public string? Effort { get; init; }

    /// <summary>The file the prompt tells the agent to write its report to. </summary>
    public string? ReportFile { get; init; }
    internal int RepositoryCount { get; init; }
    internal IReadOnlyList<string>? Offered { get; init; }
    internal IReadOnlyList<string> Outcomes { get; init; } = [];
    internal ReportProcessor? Processor { get; init; }

    /// <summary>The step also says what the card is about: see <see cref="Kugg.Features.CardExecution.CardTagging"/>.</summary>
    public bool WantsTags { get; init; }

    /// <summary>Optional tool allowlist from a Markdown subagent's <c>tools:</c> header (e.g. Read, Grep, Glob).</summary>
    public IReadOnlyList<string> AllowedTools { get; init; } = [];

    /// <summary>What the agent's process is told about the card through its environment.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

}

/// <summary>
/// Runs one agent headlessly in Claude Code, Codex or GitHub Copilot. The full prompt is
/// written to a file and the CLI is only told to read it: that keeps the command line short and
/// free of quoting trouble on every shell, and leaves the exact prompt on disk for debugging.
///
/// Every CLI runs in its machine-readable mode, so the step can be followed while it runs: each
/// output line is saved as-is to <c>logs/&lt;step&gt;.jsonl</c>, read by an <see cref="AgentStream"/>
/// into the step's <see cref="StepRun"/> (activity, models, tokens, cost), and written as a
/// readable line to <c>logs/&lt;step&gt;.log</c>.
///
/// Agents run unattended, so each CLI is started with its approvals turned off — they could not be
/// answered anyway. That is why every card runs in its own worktree on its own branch, and why
/// nothing reaches the base branch without the approver's APPROVE or a human's approval of the
/// card. Flags verified against each CLI's <c>--help</c> and real output
/// (claude 2.1.326, codex-cli 0.169.0, copilot 1.0.115).
///
/// The job supplies skills through its prompt and frozen board. Tool names are provider hints, independent
/// of worktree protection. An explicit lean setting must be supported by the selected CLI.
/// </summary>
/// <summary>What runs one agent of a step and fills in its <see cref="StepRun"/>: an agent CLI
/// started on this machine (<see cref="AgentCli"/>), or the developer's own CLI over MCP.</summary>
public interface IAgentRunner
{
    /// <summary>What runs the agents, as a card and its runs record it: <c>claude</c>, <c>codex</c>, <c>copilot</c> or <c>mcp</c>.</summary>
    string Tool { get; }

    /// <summary>OpenTelemetry provider for this adapter. Defaults preserve existing runner labels.</summary>
    string Provider => AgentCli.Provider(Tool);

    /// <summary>Run the agent until it ends; returns its exit code (0 when it finished).</summary>
    Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken);
}

public sealed record MeasurementSupport(bool Tokens, bool Model, bool Cost, bool Tools, bool Turns,
    bool? ModelBreakdown = null, bool? UsageUpdates = null, bool? ToolOutput = null);

public sealed class AgentCli(string tool, ProcessRunner runner) : IAgentRunner
{
    public static readonly IReadOnlyList<string> Supported = ["claude", "codex", "copilot"];

    public static string Label(string cli) => cli switch
    {
        "claude" => "Claude Code",
        "codex" => "Codex",
        "copilot" => "GitHub Copilot",
        _ => cli,
    };

    /// <summary>What to run on a runner to sign a CLI in with its own login.</summary>
    public static string LoginCommand(string cli) => cli switch
    {
        "claude" => "claude auth login",
        _ => cli + " login",
    };

    /// <summary>Whose models an agent CLI runs, as the GenAI conventions name the provider.</summary>
    internal static string Provider(string cli) => cli switch
    {
        "claude" => "anthropic",
        "codex" => "openai",
        "copilot" => "github.copilot",
        _ => cli,
    };

    internal static MeasurementSupport? Measurements(string adapter) => adapter switch
    {
        "codex" => new(true, false, false, true, true, false, true, true),
        "claude" => new(true, true, true, true, true, true, true, true),
        "copilot" => new(true, true, true, true, true, true, false, true),
        _ => null
    };

    // Wire names describe runner capabilities. They are never executable paths.
    public static bool IsToolId(string? value) => value is { Length: > 0 and <= 64 } &&
        char.IsAsciiLetter(value[0]) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    /// <summary>How often a running step's progress is written to board.json.</summary>
    private static readonly TimeSpan FlushEvery = TimeSpan.FromSeconds(2);

    /// <summary>The built-in tools a lean Claude agent gets: shell, files, search and the web. Left
    /// out on purpose: scheduling and background-session tools (an agent that ends its turn to wait
    /// has not written its file), subagents, and everything that comes from an MCP server.</summary>
    public const string ClaudeTools = "Bash,Read,Edit,Write,Glob,Grep,WebFetch,WebSearch";

    /// <summary>Claude tools denied in every session, all or lean. Scheduling and remote triggers act
    /// after the run has ended, and a worktree switch moves the edits out of the card's worktree.
    /// Print mode already leaves out the question and plan-mode tools.</summary>
    public const string ClaudeDeniedTools = "CronCreate,CronDelete,CronList,ScheduleWakeup,RemoteTrigger,EnterWorktree,ExitWorktree";

    /// <summary>How long the CLI gets to advertise its capabilities.</summary>
    private static readonly TimeSpan HelpTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Variables that make an agent CLI bill an API key or a cloud account instead of the
    /// login it was signed in with (claude login, codex login, copilot's GitHub sign-in). Agents
    /// started by the factory never see them, so a key left in someone's environment is not
    /// charged without them knowing.</summary>
    public static readonly IReadOnlyList<string> ApiKeyVariables =
    [
        "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "ANTHROPIC_FOUNDRY_API_KEY",
        "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY",
        "OPENAI_API_KEY", "OPENAI_BASE_URL", "CODEX_API_KEY",
    ];

    // Filter at the first child process. Python helpers can start agent CLIs of their own.
    // Configuration keys are case insensitive even on hosts with case-sensitive environments.
    internal static string[] PrivateVariables() =>
        [.. ApiKeyVariables, "KUGG_TOKEN_FILE", "KUGG_LOCAL_SESSION", "KUGG_LOCAL_KEY", "Identity__ClientSecret", .. Environment.GetEnvironmentVariables().Keys.Cast<string>()
            .Where(name => name.StartsWith("OTEL_EXPORTER_OTLP_", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Identity__ClientSecret", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Identity:ClientSecret", StringComparison.OrdinalIgnoreCase))];

    private Task<string?>? _helpProbe;

    public string Tool { get; } = tool;

    /// <summary>Why the runner stopped a run before its CLI ended.</summary>
    internal enum StopReason { Timeout, Stalled, Looping }

    /// <summary>The first supported CLI on PATH, in <see cref="Supported"/> order.</summary>
    public static string? Detect(ProcessRunner runner) => Supported.FirstOrDefault(t => runner.Locate(t) is not null);

    /// <summary>The supported CLI this process was started from, read from the environment it
    /// inherited: the <c>AI_AGENT</c> convention, or Claude Code's <c>CLAUDECODE=1</c>. Null in a
    /// plain terminal.</summary>
    public static string? Calling(Func<string, string?> environment)
    {
        var agent = environment("AI_AGENT");
        if (!string.IsNullOrWhiteSpace(agent) && Supported.FirstOrDefault(t => agent.Contains(t, StringComparison.OrdinalIgnoreCase)) is { } named)
            return named;
        return environment("CLAUDECODE") == "1" ? "claude" : null;
    }

    /// <summary>Run an agent as <paramref name="options"/> say. <paramref name="run"/> is filled as
    /// output arrives, and <paramref name="flush"/> is called with it every couple of seconds and
    /// once at the end. Returns the CLI's exit code, or -1 when the run was stopped.</summary>
    public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken)
    {
        var environment = new Dictionary<string, string>(options.Environment);
        var instruction = JobInstruction(Tool, options.PromptFile, environment);
        var reply = options.Processor != null || Tool == "copilot" && run.Access == "read-only"
            && options.ReportFile != null && options.Outcomes.Count > 0 && !options.AllowedTools.Contains(CardTypeDecision.Capability);
        if (reply) instruction += FinalReport.Instruction(options.Processor != null, options.Outcomes, options.WantsTags);
        if (options.Processor != null)
        {
            environment["KUGG_REVIEW_CONTEXT"] = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(options.PromptFile)));
            options = options with { Environment = new Dictionary<string, string>(environment) };
        }
        var usageFile = options.LogBase + ".usage.json";
        var restricted = options.Lean || options.AllowedTools.Count > 0;
        var wantsEffort = !string.IsNullOrWhiteSpace(options.Effort);
        var help = restricted && Tool != "codex" || wantsEffort ? await ProbedHelpAsync() : null;
        var toolArguments = ToolArguments(Tool, help, options.AllowedTools, !reply && options.ReportFile != null, options.Lean);
        var effortArguments = wantsEffort && help is not null ? EffortArguments(Tool, help, options.Effort) : null;
        AutomaticModel? selection = null;
        if (BoardDefinition.IsAutomaticModel(options.Model))
        {
            var offered = Tool == "copilot"
                ? !string.IsNullOrEmpty(effortArguments)
                    ? await CopilotModels.ForEffortAsync(runner, options.Effort!, cancellationToken) : []
                : options.Offered ?? await new Harnesses.HarnessProbe(runner, TimeProvider.System)
                    .ModelsAsync(Tool, cancellationToken) ?? [];
            var broad = AutomaticModel.Broad(options.RepositoryCount, run.PromptUsage?.Handoff?.References.Count ?? 0, run.Access);
            selection = AutomaticModel.Select(Tool, offered, options.Effort, broad);
            if (selection.InheritEffort)
            {
                effortArguments = null;
                run.EffortFallback = selection.Reason;
            }
        }
        var arguments = Arguments(Tool, instruction, usageFile, toolArguments, selection?.Id ?? options.Model, effortArguments);
        AgentStream stream = Tool == "copilot" ? new CopilotStream(usageFile) : AgentStream.For(Tool);
        run.Tool = Tool;
        run.RequestedEffort = options.Effort;
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(options.Timeout);
        using var output = new RunOutput(options, stream, run, flush, timer);
        var watchdog = StopWhenQuietAsync(output, options.QuietLimit, timer);

        int exit;
        try
        {
            if (selection != null) output.Note($"[factory] Automatic: {selection.Id}. {selection.Reason}");
            output.Note($"$ {Tool} {arguments}");
            if (wantsEffort && run.EffortFallback == null && string.IsNullOrEmpty(effortArguments))
                output.Note($"[factory] {Tool} did not advertise a reasoning flag. Requested level {options.Effort} was not sent.");
            if (restricted && toolArguments.Length == 0)
                output.Note($"[factory] Warning: {Tool} does not support this skill's tool list. Using the CLI's usual tools.");
            using var profile = Tool == "copilot"
                ? await CopilotJobProfile.CreateAsync(runner, options.WorkingDirectory, environment, timer.Token)
                : null;
            exit = await runner.RunTailedAsync(Tool, arguments, options.WorkingDirectory, output.Accept, timer.Token, environment, PrivateVariables(), Encoding.UTF8,
                measured: usage => run.Resources = usage);
            if (exit == 0 && stream.ResultFailed)
            {
                output.Note($"[factory] {Tool} reported an error in its final result despite exit code 0.");
                exit = 1;
            }
            if (reply && exit == 0)
            {
                try
                {
                    await FinalReport.DeliverAsync(options, stream.FinalText, runner, timer.Token);
                    output.Note("[factory] Kugg delivered the final response" +
                        (options.Processor == null ? "." : " after verification by the packaged scorer."));
                }
                catch (InvalidDataException error)
                {
                    output.Note("[factory] Report rejected: " + error.Message);
                    // Never put process stderr or agent-supplied content in the retry instructions.
                    run.RejectedReport = options.Processor == null
                        ? "Expected an outcome ID on the first line and a complete report below"
                        : "Evidence rejected. Run --plan again. Check the plan token, exact source anchors and that checks cover production and tests only. Give a separate exclusion for each other ID";
                    exit = 1;
                }
            }
            run.Status = exit == 0 ? StepStatus.Done : StepStatus.Error;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            output.Stopped(wentQuiet: await watchdog);
            exit = -1;
        }
        finally
        {
            await timer.CancelAsync();
            await watchdog;
        }

        output.Finish();
        return exit;
    }

    internal static string JobInstruction(string tool, string prompt, Dictionary<string, string> environment)
    {
        // Codex expands explicit $skill mentions before the model sees the prompt.
        // Keep such paths out of the command, even when automatic discovery is off.
        var file = $"'{prompt.Replace('\\', '/')}'";
        if (tool == "codex" && prompt.Contains('$'))
        {
            environment["KUGG_PROMPT_FILE"] = prompt;
            file = "at the path stored in the KUGG_PROMPT_FILE environment variable";
        }
        return $"Read the file {file} and follow its instructions exactly. Work independently. " +
            "Use only skills supplied by Kugg for this job. Do not load personal, project or plugin skills.";
    }

    /// <summary>
    /// The output of one run, shared under one lock by the threads that deliver its lines, the
    /// watchdog and the runner: the two log files (every line as it came in <c>.jsonl</c>, the
    /// readable ones in <c>.log</c>), the stream reader and the step's progress.
    /// </summary>
    private sealed class RunOutput : IDisposable
    {
        private readonly object _gate = new();
        private readonly AgentRunOptions _options;
        private readonly AgentStream _stream;
        private readonly StepRun _run;
        private readonly Action<StepRun> _flush;
        private readonly CancellationTokenSource _timer;
        private readonly StreamWriter _raw;
        private readonly StreamWriter _log;
        private DateTimeOffset _lastFlush = DateTimeOffset.MinValue;
        private bool _looping;
        private bool _closed;

        public RunOutput(AgentRunOptions options, AgentStream stream, StepRun run, Action<StepRun> flush, CancellationTokenSource timer)
        {
            (_options, _stream, _run, _flush, _timer) = (options, stream, run, flush, timer);
            if (Path.GetDirectoryName(options.LogBase) is { Length: > 0 } logs)
                Directory.CreateDirectory(logs);
            _stream.Trace = new(options.WorkingDirectory, run.DefinitionRoot,
                Path.GetDirectoryName(Path.GetDirectoryName(options.LogBase)), options.UsesRepository);
            _raw = new StreamWriter(options.LogBase + ".jsonl", append: true) { AutoFlush = true };
            _log = new StreamWriter(options.LogBase + ".log", append: true) { AutoFlush = true };
        }

        /// <summary>Take one line of the CLI's output: save it, read it into the step's progress, stop
        /// the run when the agent goes in circles and pass the progress on when the board is due it.</summary>
        public void Accept(string line)
        {
            StepRun? snapshot = null;
            var stop = false;
            lock (_gate)
            {
                // A killed process can still deliver buffered lines after we stop waiting; those are dropped
                // instead of written to a closed log on a thread-pool thread.
                if (_closed)
                    return;
                _raw.WriteLine(line);
                if (_stream.Accept(line, _run) is { } readable)
                    _log.WriteLine($"[{DateTime.Now:HH:mm:ss}] {readable}");
                if (_options.RepeatLimit > 0 && !_looping && _stream.Repeats >= _options.RepeatLimit)
                    _looping = stop = true;
                if (DateTimeOffset.Now - _lastFlush >= FlushEvery)
                {
                    _lastFlush = DateTimeOffset.Now;
                    snapshot = _run.Snapshot();
                }
            }
            if (stop)
                _ = _timer.CancelAsync();
            if (snapshot != null) TryFlush(snapshot);
        }

        public void Finish()
        {
            lock (_gate)
            {
                _closed = true; // Ignore late lines from a killed CLI.
                _stream.Finish(_run);
                if (_stream is CodexStream) CodexSession.Complete(_options, _run);
                var models = _run.Models.Count > 0 ? string.Join(", ", _run.Models) : "not reported";
                _log.WriteLine($"[factory] {_run.Tool} | model requested {_run.RequestedModel ?? "CLI default"} ({_run.ModelSource ?? "CLI"}) | model reported {models} | reasoning requested {_run.RequestedEffort ?? "inherit"} | reasoning reported {_run.ReportedEffort ?? "not reported"}");
                _run.Context = _stream.Trace?.Save(_options.LogBase, _run.Started);
                _run.Ended = DateTimeOffset.Now;
                if (_run.DurationMs == null) _run.DurationSource = "measured";
                _run.DurationMs ??= (long)(_run.Ended.Value - _run.Started).TotalMilliseconds;
            }
            TryFlush(_run.Snapshot(), final: true);
        }

        // Even the last callback only publishes progress. StepRunner validates
        // delivery and commits the attempt together with its actual outcome.
        private void TryFlush(StepRun snapshot, bool final = false)
        {
            try { _flush(snapshot); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                lock (_gate)
                    if (!_closed || final) _log.WriteLine($"[factory] Progress save delayed ({error.GetType().Name}).");
            }
        }

        /// <summary>Write a line of the runner's own to the readable log.</summary>
        public void Note(string text)
        {
            lock (_gate) _log.WriteLine(text);
        }

        public bool IsQuiet()
        {
            lock (_gate) return IsStalled(_run, _options.QuietLimit, DateTimeOffset.Now);
        }

        /// <summary>Record on the step and in the readable log that the runner stopped the run, and why.
        /// <paramref name="wentQuiet"/> is the watchdog's word.</summary>
        public void Stopped(bool wentQuiet)
        {
            lock (_gate)
            {
                var reason = WhyStopped(_looping, wentQuiet);
                _run.Status = Status(reason);
                _log.WriteLine(StopNote(reason, _options, _run.Recent.LastOrDefault()));
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _closed = true;
                // Cancellation can leave RunAsync before Finish. Keep the interrupted attempt separate.
                _run.Context ??= _stream.Trace?.Save(_options.LogBase, _run.Started);
                _raw.Dispose();
                _log.Dispose();
            }
        }
    }

    /// <summary>The watchdog: stop the step when the agent has been quiet for too long. True when it
    /// did, false when the step ended first.</summary>
    private static async Task<bool> StopWhenQuietAsync(RunOutput output, TimeSpan quietLimit, CancellationTokenSource timer)
    {
        var every = TimeSpan.FromMilliseconds(Math.Clamp(quietLimit.TotalMilliseconds / 4, 50, 5000));
        try
        {
            while (true)
            {
                await Task.Delay(every, timer.Token);
                if (!output.IsQuiet())
                    continue;
                await timer.CancelAsync();
                return true;
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Why a run that the runner stopped was stopped. Going in circles says the most about
    /// what went wrong, so it comes before going quiet; a run that did neither ran out of time.</summary>
    internal static StopReason WhyStopped(bool looping, bool wentQuiet) => (looping, wentQuiet) switch
    {
        (true, _) => StopReason.Looping,
        (false, true) => StopReason.Stalled,
        _ => StopReason.Timeout,
    };

    /// <summary>The status a stopped run gets on its card. The engine reads these.</summary>
    internal static string Status(StopReason reason) => reason switch
    {
        StopReason.Looping => StepStatus.Looping,
        StopReason.Stalled => StepStatus.Stalled,
        _ => StepStatus.Timeout,
    };

    /// <summary>What the readable log says about a stopped run. <paramref name="lastAction"/> is the
    /// last thing the agent did, when it did anything.</summary>
    internal static string StopNote(StopReason reason, AgentRunOptions options, string? lastAction) => reason switch
    {
        StopReason.Looping => $"[factory] {options.Role} made the same call {options.RepeatLimit} times in a row and was stopped. Last: {lastAction ?? "nothing yet"}",
        StopReason.Stalled => $"[factory] {options.Role} did nothing for {options.QuietLimit.TotalMinutes:0} min and was stopped. Last: {lastAction ?? "nothing yet"}",
        _ => $"[factory] {options.Role} timed out after {options.Timeout.TotalMinutes:0} min and was stopped.",
    };

    /// <summary>True when the agent's last sign of work (its start, before the first one) is older
    /// than <paramref name="quietLimit"/>.</summary>
    public static bool IsStalled(StepRun run, TimeSpan quietLimit, DateTimeOffset now) =>
        now - (run.LastEventAt ?? run.Started) > quietLimit;

    // A missing help response from a supported CLI must not silently broaden its tool set.
    // Codex has no equivalent tool list. Its filesystem sandbox is a separate capability.
    internal static string ToolArguments(string cli, string? help, IReadOnlyList<string> allowed, bool report, bool lean)
    {
        if (!lean && allowed.Count == 0) return "";
        // The runner handles decisions through the report. An empty provider list would enable defaults.
        if (allowed.Contains(CardTypeDecision.Capability))
        {
            allowed = [.. allowed.Where(tool => tool != CardTypeDecision.Capability)];
            if (allowed.Count == 0)
                allowed = report ? ["Write"] : throw Unsupported(cli, CardTypeDecision.Capability);
        }
        var flags = help?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];
        void Require(string flag)
        {
            if (!flags.Contains(flag)) throw Unsupported(cli, flag);
        }
        switch (cli)
        {
            case "claude":
                Require("--strict-mcp-config");
                Require("--tools");
                if (lean) Require("--disable-slash-commands");
                return $"--strict-mcp-config --tools {EffectiveClaudeTools(allowed, report)}";
            case "copilot":
                Require("--available-tools");
                Require("--disable-builtin-mcps");
                return "--disable-builtin-mcps --available-tools " + EffectiveCopilotTools(allowed, report);
            case "codex" when !lean:
                return "";
            default:
                throw Unsupported(cli, "lean");
        }
    }

    private static InvalidOperationException Unsupported(string cli, string requirement) =>
        new($"{cli} cannot enforce the required tool policy ({requirement}). Check the installed CLI, agentTools and the skill's tools list.");

    private static string EffectiveCopilotTools(IReadOnlyList<string> allowed, bool report)
    {
        if (allowed.Count == 0) allowed = ["Read", "Write", "Edit", "Bash", "Glob", "Grep", "WebFetch"];
        var tools = allowed.Select(name => name.ToLowerInvariant() switch
        {
            "read" => "view",
            "write" => "create",
            "edit" => "edit",
            "bash" => OperatingSystem.IsWindows() ? "powershell" : "bash",
            "glob" => "glob",
            "grep" => "grep",
            "webfetch" => "web_fetch",
            _ => throw Unsupported("copilot", name),
        });
        if (report) tools = tools.Append("create");
        return string.Join(" ", tools.Distinct());
    }

    /// <summary>Tools passed to Claude's <c>--tools</c>. When a Markdown subagent declares an allowlist
    /// (e.g. <c>Read, Grep, Glob</c>), keep only those tools plus <c>Write</c> when Kugg expects a report
    /// file (worktree edits are still reverted by read-only enforcement).</summary>
    internal static string EffectiveClaudeTools(IReadOnlyList<string>? allowedTools, bool needsReportWrite)
    {
        if (allowedTools is not { Count: > 0 }) return ClaudeTools;
        var list = allowedTools.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (needsReportWrite && !list.Contains("Write", StringComparer.OrdinalIgnoreCase)) list.Add("Write");
        return string.Join(',', list);
    }

    /// <summary>The CLI flag that passes a reasoning effort level when the installed CLI's <c>--help</c>
    /// advertises support for it, or empty when unsupported.</summary>
    public static string EffortArguments(string tool, string help, string? effort)
    {
        if (string.IsNullOrWhiteSpace(effort) || !SkillProfile.IsEffort(effort)) return "";
        var level = effort.Trim().ToLowerInvariant();
        return tool switch
        {
            "claude" when help.Contains("--effort", StringComparison.Ordinal) => $"--effort {level}",
            "copilot" when help.Contains("--reasoning-effort", StringComparison.Ordinal) => $"--reasoning-effort {level}",
            "codex" when help.Contains("--config", StringComparison.Ordinal) => $"-c model_reasoning_effort={level}",
            _ => "",
        };
    }

    /// <summary>The CLI's help text, probed once per run: every step shares the answer. A probe
    /// that timed out is not kept, so the next step asks again instead of the whole run going
    /// without them.</summary>
    private async Task<string?> ProbedHelpAsync()
    {
        var probe = _helpProbe ??= ProbeHelpAsync(Tool, runner);
        var help = await probe;
        if (help is null)
            _helpProbe = null;
        return help;
    }

    /// <summary>Null when the CLI did not print its help in time.</summary>
    private static async Task<string?> ProbeHelpAsync(string tool, ProcessRunner runner)
    {
        var help = new StringBuilder();
        using var timer = new CancellationTokenSource(HelpTimeout);
        try
        {
            var exit = await runner.RunTailedAsync(tool, "--help", workingDirectory: null, line => { lock (help) help.AppendLine(line); }, timer.Token, unset: PrivateVariables(), outputEncoding: Encoding.UTF8);
            if (exit != 0) return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        return help.ToString();
    }

    internal const string CodexSkillOptions = "--strict-config -c skills.include_instructions=false -c skills.bundled.enabled=false --disable plugins";

    public static string Arguments(string tool, string instruction, string usageFile, string leanArguments, string? model = null, string? effortArguments = null)
    {
        if (model is not null && !BoardDefinition.ModelId(model))
            throw new ArgumentException("Invalid model ID.", nameof(model));
        var modelOption = model switch
        {
            null => "",
            _ when BoardDefinition.IsAutomaticModel(model) => tool == "copilot" ? " --model auto" : "",
            _ => $" --model {model}"
        };
        var effortOption = string.IsNullOrWhiteSpace(effortArguments) ? "" : $" {effortArguments.Trim()}";
        var copilotTools = leanArguments.Length == 0 ? "--allow-all" : leanArguments + " --allow-all-tools";
        var quoted = $"\"{instruction}\"";
        return tool switch
        {
            "claude" => $"-p {quoted} --disable-slash-commands --permission-mode bypassPermissions --disallowedTools {ClaudeDeniedTools}{modelOption}{effortOption} --output-format stream-json --verbose {leanArguments}".TrimEnd(),
            "codex" => $"exec --json --dangerously-bypass-approvals-and-sandbox {CodexSkillOptions}{modelOption}{effortOption} {quoted}",
            "copilot" => $"-p {quoted} {copilotTools} --no-ask-user --output-format json --usage-output-file \"{usageFile}\"{modelOption}{effortOption}",
            _ => throw new InvalidOperationException($"Unsupported AI CLI '{tool}'. Use one of: {string.Join(", ", Supported)}."),
        };
    }
}
