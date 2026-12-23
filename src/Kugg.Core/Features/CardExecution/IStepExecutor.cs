using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.CardExecution;

/// <summary>One visit of a card to a step: everything the one who runs it needs to know which work it is.</summary>
/// <param name="Store">The card's store: the one of the board the card started on.</param>
/// <param name="HomeBoard">The board the card started on. <see cref="Card.Progress"/> names the one it is on now.</param>
internal sealed record StepWork(BoardDefinition Definition, Card Job, StepDefinition Step, BoardRuntime Store, string HomeBoard)
{
    internal bool UsesRepository => CardRepository.UsesRepository(Step, Job);
    internal TargetTurn? Turn { get; init; }
}

/// <summary>Bridges the short gap between a reported exclusive step and its immediate successor.
/// Owned by one navigator. No runner lease is kept while it decides the route.</summary>
internal sealed class TargetTurn : IDisposable
{
    internal Action? Release { get; set; }
    public void Dispose()
    {
        Release?.Invoke();
        Release = null;
    }
}

/// <summary>Runs one visit of a card to a step, with all the step's members, and returns what each
/// delivered. The navigator decides the step and follows the route; whoever implements this does
/// the work: the navigator's own process, or a runner on the machine that has the repository.</summary>
internal interface IStepExecutor
{
    bool ExternalRunnersOnly => false;
    Task<List<MemberReport>> RunAsync(StepWork work, CancellationToken token);
    void RequestCleanup(BranchCleanup cleanup) { }
}
