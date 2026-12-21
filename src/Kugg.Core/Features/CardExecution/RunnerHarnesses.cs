using Kugg.Features.Agents;

namespace Kugg.Features.CardExecution;

/// <summary>The harnesses a member may be put on where its step runs: the agent that drives each,
/// whether a pinned one may run here, and the models it lists (null when it lists none).</summary>
internal sealed record RunnerHarnesses(Func<string, IAgentRunner> Agent, Func<string, bool> Available,
    Func<string, CancellationToken, Task<IReadOnlyList<string>?>> OfferedAsync, SemaphoreSlim? AgentSlots = null);
