using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Memory;
using Kugg.Features.Repositories;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.CardExecution;

/// <summary>
/// The workspace engine: a navigator. It takes a card through the steps its board declares (see
/// <see cref="RunWorkflowAsync"/>): it starts each step's agents and tools, reads the outcome they chose
/// and follows the route the board gives that outcome. It knows where a card is and what state it is
/// in, never what the work means: that is in the step's agents, skills and tools. It writes the
/// board's <c>board.json</c>; a tool may record on its card what it did (the merge tool, its commit).
///
/// Agents get their context from files, never from this process: each gets a prompt file that points
/// at the card's files and names the report it must write. An agent that does not produce its report
/// has failed, whatever its exit code says.
///
/// <c>reportFailure</c> tells the person who started the card that it failed, in plain
/// text: the host decides where and how.
/// </summary>
public sealed partial class CardRunner(BoardRuntime workspace, IAgentRunner agent, ProcessRunner runner, Action<string> reportFailure, TimeSpan stepTimeout)
{
    private readonly CardWorktrees _worktrees = new(workspace, new GitCli(runner));
    private readonly CardQuestions _questions = new(workspace);

    /// <summary>Which models the agent CLIs turned down lately; a test gives a store of its own.</summary>
    internal MissingModels Missing { get; init; } = MissingModels.Default;

    /// <summary>What runs a step's members: this process, unless a server hands the step to a runner
    /// (<see cref="IStepExecutor"/>).</summary>
    internal IStepExecutor? Executor { get; init; }

    internal IReadOnlyList<MemoryNote>? AssignedMemory { get; init; }

    internal bool ManagesPublication { get; init; }
    internal Func<CancellationToken, Task>? AuthorizeAction { get; init; }

    /// <summary>Runs before each member that has not delivered yet, so the host can prepare what the member declares.</summary>
    internal Func<StepMember, CancellationToken, Task>? BeforeMember { get; init; }

    internal string? ObserverDirectory { get; init; } = RepeatObservation.DirectorySetting;

    internal RunnerHarnesses? Harnesses { get; init; }

    private StepRunner? _steps;

    /// <summary>Runs the members of the step the card is in.</summary>
    private StepRunner Steps => _steps ??= new(workspace, agent, runner, new(stepTimeout, () => _configPath, Missing)) { AssignedMemory = AssignedMemory, ObserverDirectory = ObserverDirectory, AuthorizeAction = AuthorizeAction, BeforeMember = BeforeMember, Harnesses = Harnesses };

    /// <summary>The <c>config.md</c> of the board the card is on. The card's store stays the one of
    /// the board it started on, so this is not always that store's own config.</summary>
    private string _configPath = workspace.ConfigPath;

    private void UseConfigOf(string board, string snapshot) =>
        _configPath = CardRepository.SettingsFile(workspace, board, snapshot);

    private Card Fail(Card job, string reason)
    {
        var failed = workspace.Board.UpdateJob(job.Id, j =>
        {
            if (j.Stage != Stage.Failed)
                j.FailedAt = j.Stage;
            j.Assignment = null;
            j.Stage = Stage.Failed;
            j.Note = reason;
            j.Log($"Failed in {j.FailedAt}: {reason}");
        });
        reportFailure($"{job.Id} failed: {reason}. Logs: {Path.Combine(workspace.JobDirectory(job.Id), StepDelivery.LogsFolder)}");
        return failed;
    }
}
