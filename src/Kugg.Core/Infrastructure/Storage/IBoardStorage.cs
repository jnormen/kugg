using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;

namespace Kugg.Infrastructure.Storage;

/// <summary>One board's persisted state, including the grant used by a worker sharing the store.</summary>
internal interface IBoardStorage
{
    string? WorkerLeaseId { get; set; }
    BoardState Read();
    ValueTask<BoardState> ReadAsync(CancellationToken token);
    Card? Find(string jobId);
    BoardState Update(Action<BoardState> change);
    ValueTask<BoardState> UpdateAsync(Action<BoardState> change, CancellationToken token);
    void UpdateNow(Action<BoardState> change);
    // The callback needs only this card and the delivery receipts.
    void UpdateDelivery(string cardId, Action<BoardState> change) => UpdateNow(change);
    Card UpdateJob(string jobId, Action<Card> change);
    ValueTask<Card> UpdateJobAsync(string jobId, Action<Card> change, CancellationToken token);
    Card? TryUpdateJob(string jobId, Action<Card> change, int attempt);
    void SaveRunning(string id, StepRun snapshot);
    ValueTask<bool> TryPulseAsync(string id, DateTimeOffset now, TimeSpan lease, Func<Card, StepLease> validate,
        Action<Card>? progress, int attempt, CancellationToken token);
    IDisposable AcquireLock();
    void Archive(Action move)
    {
        using var locked = AcquireLock();
        move();
    }
}
