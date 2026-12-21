using Kugg.Dashboard.Features.Runners;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;

namespace Kugg.Tests.Features.Runners;

public sealed class RunnerQueueConcurrencyTests
{
    [Fact]
    public async Task StopDuringAssignmentDoesNotGrantOrBlockAnotherBoard()
    {
        var token = TestContext.Current.CancellationToken;
        using var first = await SampleRepository.CreateAsync(("collect", "done"));
        using var other = await SampleRepository.CreateAsync(("pack", "done"));
        var queue = new RunnerQueue();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var (fast, fastResult) = await StartAsync(other, queue, token);
        var (card, slowResult) = await EnqueueAsync(first, queue, lifetime.Token);
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        // Matching runs once more inside the persisted grant transaction. Pause there
        // while the first board owns its writer lock, before the assignment is saved.
        var path = Path.Combine(first.Store.StateDirectory, "board.lock");
        var tools = new StalledList<string>("claude", () => File.Exists(path), writing, release, token);
        var take = Task.Run(() => queue.TakeAsync(new(Clis: tools, Owners: ["Test"]), TimeSpan.Zero, token), token);
        try
        {
            await writing.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            await Task.Run(async () =>
            {
                await lifetime.CancelAsync();
                await queue.ReportAsync(fast.Assignment, fast.LeaseId, Report(fast), token);
                Assert.Equal("pack", Assert.Single(await fastResult).Text);
            }, token).WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(slowResult.IsCompleted);
        }
        finally { release.Set(); }
        Assert.Null(await take);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slowResult);
        Assert.Null(first.Card(card).Assignment);
    }

    [Fact]
    public async Task StalledFileDeliverySerializesOnlyItsOwnAssignment()
    {
        var token = TestContext.Current.CancellationToken;
        using var first = await SampleRepository.CreateAsync(("collect", "done"));
        using var other = await SampleRepository.CreateAsync(("pack", "done"));
        var clock = new RunnerQueueTests.LeaseClock();
        var queue = new RunnerQueue(clock: clock);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var (slow, slowResult) = await StartAsync(first, queue, lifetime.Token);
        var (fast, fastResult) = await StartAsync(other, queue, token);
        var journal = Path.Combine(first.Store.StateDirectory, $"delivery-{slow.Assignment}.json");
        var staged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var files = new StalledList<RunnerFile>(Output, () => File.Exists(journal), staged, release, token);
        var report = Report(slow) with { Files = files };
        var storing = Task.Run(() => queue.ReportAsync(slow.Assignment, slow.LeaseId, report, token), token);
        Task? retry = null;
        try
        {
            await staged.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            // A second board must renew and complete while the first board holds its
            // disk lock. The duplicate on the first assignment waits for its receipt.
            await Task.Run(async () =>
            {
                Assert.False((await queue.PulseAsync(fast.Assignment, fast.LeaseId, token: token)).Stop);
                await queue.ReportAsync(fast.Assignment, fast.LeaseId, Report(fast), token);
                Assert.Equal("pack", Assert.Single(await fastResult).Text);
            }, token).WaitAsync(TimeSpan.FromSeconds(5), token);
            retry = queue.ReportAsync(slow.Assignment, slow.LeaseId, report with { Files = [files[0]] }, token);
            Assert.False(retry.IsCompleted);
            clock.Advance(3 * queue.Lease);
            Assert.Null(await queue.TakeAsync(new(Clis: ["claude"], Owners: ["Test"]), TimeSpan.Zero, token));
            await lifetime.CancelAsync();
            Assert.False(slowResult.IsCompleted);
            Assert.True(File.Exists(journal));
        }
        finally
        {
            release.Set();
            await storing;
        }
        await retry!;
        Assert.Equal("collect", Assert.Single(await slowResult).Text);
        Assert.Equal("1", File.ReadAllText(Path.Combine(first.Store.JobDirectory(slow.Card), "result.md")));
        Assert.False(File.Exists(journal));
        await Assert.ThrowsAsync<LeaseLostException>(() => queue.ReportAsync(slow.Assignment, slow.LeaseId, Report(slow), token));
    }

    [Fact]
    public async Task ExpiryDuringPreparationCannotLeaveAnAuthorizedPublication()
    {
        var token = TestContext.Current.CancellationToken;
        using var sample = await SampleRepository.CreateAsync(("collect", "done"));
        var clock = new RunnerQueueTests.LeaseClock();
        var queue = new RunnerQueue(clock: clock);
        var (original, result) = await StartAsync(sample, queue, token);
        var validating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var report = Report(original) with
        {
            PublishedHead = new string('a', 40),
            Files = new StalledList<RunnerFile>(Output, () => true, validating, release, token)
        };
        var preparing = Task.Run(() => queue.PrepareAsync(original.Assignment, original.LeaseId, report, token), token);
        try
        {
            await validating.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            clock.Advance(queue.Lease);
        }
        finally { release.Set(); }
        await Assert.ThrowsAsync<LeaseLostException>(() => preparing);
        Assert.False(File.Exists(Path.Combine(sample.Store.StateDirectory, $"publish-{original.Assignment}.json")));
        var next = Assert.IsType<StepAssignment>(await queue.TakeAsync(new(Clis: ["claude"], Owners: ["Test"]), TimeSpan.Zero, token));
        Assert.NotEqual(original.LeaseId, next.LeaseId);
        Assert.Null(next.PreparedHead);
        await queue.ReportAsync(next.Assignment, next.LeaseId, Report(next), token);
        Assert.Equal("collect", Assert.Single(await result).Text);
    }

    private static RunnerCall Report(StepAssignment lease) => new(Assignment: lease.Assignment, LeaseId: lease.LeaseId,
        Results: [new("code", "completed", lease.Step)]);

    private static RunnerFile Output => new(RunnerFile.Card, "result.md", "MQ==");

    private static async Task<(StepAssignment, Task<List<MemberReport>>)> StartAsync(
        SampleRepository sample, RunnerQueue queue, CancellationToken token)
    {
        var (_, result) = await EnqueueAsync(sample, queue, token);
        var assignment = await queue.TakeAsync(new(Clis: ["claude"], Owners: ["Test"]), TimeSpan.Zero, token);
        return (Assert.IsType<StepAssignment>(assignment), result);
    }

    private static async Task<(string, Task<List<MemberReport>>)> EnqueueAsync(
        SampleRepository sample, RunnerQueue queue, CancellationToken token)
    {
        var id = await Cards.CreateAsync(new(sample.Repo, SampleRepository.Key, "Study a route")
            { Tool = "claude", Source = ColumnTrigger.Mcp }, token);
        var card = sample.Card(id);
        var definition = BoardDefinition.Load(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key));
        var result = queue.RunAsync(new(definition, card, definition.Steps[card.Stage], sample.Store, SampleRepository.Key), token);
        return (id, result);
    }

    // Block enumeration during validation or after journaling, as chosen by the test.
    private sealed class StalledList<T>(T value, Func<bool> stall, TaskCompletionSource staged, ManualResetEventSlim release,
        CancellationToken token) : IReadOnlyList<T>
    {
        public int Count => 1;
        public T this[int index] => index == 0 ? value : throw new ArgumentOutOfRangeException(nameof(index));

        public IEnumerator<T> GetEnumerator()
        {
            if (stall())
            {
                staged.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(20), token)) throw new TimeoutException("Stalled file was never released.");
            }
            yield return this[0];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
