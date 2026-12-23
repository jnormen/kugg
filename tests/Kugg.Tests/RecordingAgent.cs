using Kugg.Features.Agents;
using Kugg.Features.CardExecution;

namespace Kugg.Tests;

/// <summary>An agent that does the test's own work in each worktree and reports the outcome it returns.</summary>
internal sealed class RecordingAgent(Func<AgentRunOptions, CancellationToken, Task<string>>? work = null) : IAgentRunner
{
    private readonly List<(string Worktree, string Prompt)> _runs = [];
    public string Tool => "claude";
    public IReadOnlyList<string> Worktrees { get { lock (_runs) return [.. _runs.Select(run => run.Worktree)]; } }
    public IReadOnlyList<string> Prompts { get { lock (_runs) return [.. _runs.Select(run => run.Prompt)]; } }

    public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken)
    {
        var prompt = await File.ReadAllTextAsync(options.PromptFile, cancellationToken);
        lock (_runs) _runs.Add((options.WorkingDirectory, prompt));
        var outcome = work == null ? "completed" : await work(options, cancellationToken);
        await File.WriteAllTextAsync(options.ReportFile!, "Done.\n", cancellationToken);
        await File.WriteAllTextAsync(options.ReportFile! + ".outcome", outcome, cancellationToken);
        return 0;
    }
}
