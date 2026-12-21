using Kugg.Features.Agents;
using Kugg.Features.CardExecution;

namespace Kugg.Tests;

/// <summary>Fixture for a card that must use an existing receipt or an external executor.</summary>
internal sealed class NoAgent : IAgentRunner
{
    public string Tool => "claude";

    public Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The navigator ran an agent itself.");
}
