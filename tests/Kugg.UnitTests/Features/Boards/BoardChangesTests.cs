using Kugg.Dashboard.Features.Boards;
using Kugg.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kugg.UnitTests.Features.Boards;

public sealed class BoardChangesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DatabaseLoopRetriesThePendingRevisionAfterAnOutage(bool duringAcknowledgement)
    {
        var services = new ServiceCollection();
        services.AddLogging().AddSignalR();
        await using var provider = services.BuildServiceProvider();
        using var changes = new BoardChanges(provider.GetRequiredService<IHubContext<BoardHub>>(),
            provider.GetRequiredService<ILogger<BoardChanges>>());
        var storage = new InterruptedStorage(duringAcknowledgement);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(20));
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var loop = changes.ObserveDatabaseAsync(storage, clock, stop.Token);
        try
        {
            var outcome = Task.WhenAny(loop, storage.Acknowledged.Task);
            while (!outcome.IsCompleted)
            {
                clock.Advance(TimeSpan.FromMilliseconds(500));
                await Task.Delay(1, stop.Token);
            }
            var completed = await outcome;
            await completed;
            Assert.Same(storage.Acknowledged.Task, completed);
            Assert.Equal(storage.Revision, await storage.Acknowledged.Task);
            Assert.Equal(duringAcknowledgement ? 2 : 1, changes.Revision);
        }
        finally { await stop.CancelAsync(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop);
    }

    private sealed class InterruptedStorage(bool duringAcknowledgement) : ISharedStorage
    {
        public Guid Revision { get; } = Guid.NewGuid();
        public TaskCompletionSource<Guid> Acknowledged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _failed;

        public IBoardStorage Open(string workspace, string board) => throw new NotSupportedException();

        public Task<Guid[]> PendingChangesAsync(CancellationToken token)
        {
            if (!duringAcknowledgement) InterruptOnce();
            return Task.FromResult<Guid[]>(Acknowledged.Task.IsCompleted ? [] : [Revision]);
        }

        public Task AcknowledgeAsync(Guid[] changes, CancellationToken token)
        {
            if (duringAcknowledgement) InterruptOnce();
            Acknowledged.TrySetResult(changes.Single());
            return Task.CompletedTask;
        }

        private void InterruptOnce()
        {
            if (_failed) return;
            _failed = true;
            throw new InvalidOperationException("Transient failure", new Npgsql.NpgsqlException("Connection unavailable"));
        }
    }
}
