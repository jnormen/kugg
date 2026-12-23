using Kugg.Dashboard.Features.Runners;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;

namespace Kugg.Tests.Features.Runners;

public sealed partial class RunnerQueueTests
{
    private static async Task<Task<List<MemberReport>>> QueueExclusiveAsync(
        SampleRepository sample, RunnerQueue queue, string branch, CancellationToken stop, TargetTurn? turn = null, Action<Card>? change = null)
    {
        var id = await Cards.CreateAsync(new(sample.Repo, SampleRepository.Key, "Inspect")
            { Tool = "claude", Source = ColumnTrigger.Mcp }, stop);
        var card = sample.Store.Board.UpdateJob(id, c => { c.Base = branch; change?.Invoke(c); });
        var definition = BoardDefinition.Load(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key));
        var step = definition.Steps[card.Stage];
        step.ExclusiveTarget = true;
        var task = queue.RunAsync(new(definition, card, step, sample.Store, SampleRepository.Key) { Turn = turn }, stop);
        await UntilAsync(sample, id, _ => queue.Snapshot().QueuedSteps.Any(s => s.Card == id));
        return task;
    }

    [Theory, Trait("Storage", "Regression")]
    [InlineData("", "main", true)]
    [InlineData("", "other", false)]
    [InlineData("main", "", true)]
    public async Task RunnerChosenBaseProtectsExclusiveGrantAndRoute(string initial, string other, bool conflicts)
    {
        var token = TestContext.Current.CancellationToken;
        using var sample = await SampleRepository.CreateAsync(("weave", "done"));
        using var turn = new TargetTurn();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var queue = new RunnerQueue(cleanupDirectory: Path.Combine(sample.Root, "cleanup"));
        var runner = new RunnerCall(Clis: Claude, Owners: Me);
        var first = await QueueExclusiveAsync(sample, queue, initial, lifetime.Token, turn);
        var grant = Assert.IsType<StepAssignment>(await queue.TakeAsync(runner, TimeSpan.Zero, token));
        var second = await QueueExclusiveAsync(sample, queue, other, lifetime.Token);
        try
        {
            Assert.Null(await queue.TakeAsync(runner, TimeSpan.Zero, token));
            var state = sample.Card(grant.Card);
            if (initial == "")
            {
                state.Base = "bad..ref";
                await Assert.ThrowsAsync<InvalidDataException>(() =>
                    queue.PulseAsync(grant.Assignment, grant.LeaseId, state, "remote", token).AsTask());
                Assert.Empty(sample.Card(grant.Card).Base);
                Assert.Null(await queue.TakeAsync(runner, TimeSpan.Zero, token));
            }
            state.Base = "main";
            Assert.False((await queue.PulseAsync(grant.Assignment, grant.LeaseId, state, "remote", token)).Stop);
            state.Base = "other";
            Assert.False((await queue.PulseAsync(grant.Assignment, grant.LeaseId, state, "remote", token)).Stop);
            Assert.Equal("main", sample.Card(grant.Card).Base);
            Assert.Equal(conflicts, await queue.TakeAsync(runner, TimeSpan.Zero, token) == null);
            await queue.ReportAsync(grant.Assignment, grant.LeaseId, new(Assignment: grant.Assignment,
                LeaseId: grant.LeaseId, Results: [new("code", "completed", "Woven")]), token);
            await first;
            if (conflicts)
            {
                Assert.Null(await queue.TakeAsync(runner, TimeSpan.Zero, token));
                turn.Dispose();
                Assert.NotNull(await queue.TakeAsync(runner, TimeSpan.Zero, token));
            }
        }
        finally
        {
            await lifetime.CancelAsync();
            try { await Task.WhenAll(first, second); }
            catch (OperationCanceledException) { }
        }
    }

    [Theory, Trait("Storage", "Regression")]
    [InlineData("main", true)]
    [InlineData("other", false)]
    public async Task AJobInSeveralRepositoriesHoldsTheTargetInEachOfThem(string branch, bool conflicts)
    {
        // Arrange: the first job delivers to two repositories, the second only to the first job's second one.
        var token = TestContext.Current.CancellationToken;
        using var sample = await SampleRepository.CreateAsync(("weave", "done"));
        using var turn = new TargetTurn();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var sut = new RunnerQueue(cleanupDirectory: Path.Combine(sample.Root, "cleanup"));
        var runner = new RunnerCall(Clis: Claude, Owners: Me, CanPublish: true) { AcceptOtherRepositories = true, ChecksIgnoreFiles = true };
        var first = await QueueExclusiveAsync(sample, sut, "main", lifetime.Token, turn,
            card => card.OtherRepositories = [new(Orchard) { Base = "main" }]);
        var grant = Assert.IsType<StepAssignment>(await sut.TakeAsync(runner, TimeSpan.Zero, token));
        var second = await QueueExclusiveAsync(sample, sut, branch, lifetime.Token, change: card => card.Repo = Orchard);

        // Act
        var taken = await sut.TakeAsync(runner, TimeSpan.Zero, token);

        // Assert
        try
        {
            Assert.Equal(conflicts, taken == null);
            await sut.ReportAsync(grant.Assignment, grant.LeaseId, new(Assignment: grant.Assignment,
                LeaseId: grant.LeaseId, Results: [new("code", "completed", "Woven")]), token);
            await first;
            if (!conflicts) return;
            Assert.Null(await sut.TakeAsync(runner, TimeSpan.Zero, token));
            turn.Dispose();
            Assert.NotNull(await sut.TakeAsync(runner, TimeSpan.Zero, token));
        }
        finally
        {
            await lifetime.CancelAsync();
            try { await Task.WhenAll(first, second); }
            catch (OperationCanceledException) { }
        }
    }

    [Theory, Trait("Storage", "Regression")]
    [InlineData("main", false)]
    [InlineData("", true)]
    [InlineData("", false)]
    public async Task RunnerChosenBaseSurvivesStopAndCleanupRestart(string initial, bool pulse)
    {
        var token = TestContext.Current.CancellationToken;
        using var sample = await SampleRepository.CreateAsync(("collect", "done"));
        var folder = Path.Combine(sample.Root, "cleanup");
        var queue = new RunnerQueue(cleanupDirectory: folder);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var task = await QueueExclusiveAsync(sample, queue, initial, lifetime.Token);
        var grant = Assert.IsType<StepAssignment>(await queue.TakeAsync(new(Clis: Claude, Owners: Me), TimeSpan.Zero, token));
        if (pulse)
        {
            var state = sample.Card(grant.Card);
            state.Base = "main";
            Assert.False((await queue.PulseAsync(grant.Assignment, grant.LeaseId, state, "remote", token)).Stop);
            Assert.Equal("main", sample.Card(grant.Card).Base);
        }
        await lifetime.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        var poll = new RunnerCall(Repositories: [grant.Repository!], AcceptPendingCleanup: true);
        if (!pulse && initial == "")
        {
            Assert.False(queue.HasCleanupFor(poll));
            Assert.False(Directory.Exists(folder));
            return;
        }
        var restarted = new RunnerQueue(cleanupDirectory: folder);
        var reloaded = Assert.Single(restarted.TakeCleanups(poll));
        Assert.Equal(Assert.Single(queue.TakeCleanups(poll)).Id, reloaded.Id);
        Assert.Equal("main", reloaded.Base);
        Assert.Equal(Guid.Parse(grant.Assignment), reloaded.PendingAssignment);
        await restarted.CompleteCleanupAsync(reloaded.Id);
        Assert.Empty(new RunnerQueue(cleanupDirectory: folder).TakeCleanups(poll));
    }

    [Fact, Trait("Storage", "Regression")]
    public async Task RunnerChosenBaseProtectsAcceptedRouteDuringRestart()
    {
        var token = TestContext.Current.CancellationToken;
        using var sample = await SampleRepository.CreateAsync(("collect", "done"));
        var folder = BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key);
        File.AppendAllText(Path.Combine(folder, "steps", "collect.yaml"), "exclusiveTarget: true\n");
        var runner = new RunnerCall(Clis: Claude, Owners: Me);
        var queue = new RunnerQueue();
        var first = await QueueExclusiveAsync(sample, queue, "", token);
        var grant = Assert.IsType<StepAssignment>(await queue.TakeAsync(runner, TimeSpan.Zero, token));
        var state = sample.Card(grant.Card);
        state.Base = "main";
        await queue.ReportAsync(grant.Assignment, grant.LeaseId, new(Assignment: grant.Assignment,
            LeaseId: grant.LeaseId, State: state, Results: [new("code", "completed", "Collected")]), token);
        await first;

        // The server stopped between accepting the result and saving its route.
        var restarted = new RunnerQueue(cleanupDirectory: Path.Combine(sample.Root, "cleanup"));
        var current = sample.Card(grant.Card);
        Assert.Equal("main", current.Base);
        restarted.RestoreTarget(current);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var other = await QueueExclusiveAsync(sample, restarted, "main", lifetime.Token);
        try
        {
            Assert.Null(await restarted.TakeAsync(runner, TimeSpan.Zero, token));
            using var turn = new TargetTurn();
            var definition = BoardDefinition.Load(folder);
            var result = await restarted.RunAsync(new(definition, current, definition.Steps[current.Stage],
                sample.Store, SampleRepository.Key) { Turn = turn }, token);
            Assert.Equal("Collected", Assert.Single(result).Text);
            Assert.Null(await restarted.TakeAsync(runner, TimeSpan.Zero, token));
            turn.Dispose();
            Assert.NotNull(await restarted.TakeAsync(runner, TimeSpan.Zero, token));
        }
        finally
        {
            await lifetime.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => other);
        }
    }

    [Fact]
    public void CleanupRejectsUnreadableRequestsBeforeWriting()
    {
        var folder = Directory.CreateTempSubdirectory("bad-cleanup-");
        try
        {
            var queue = new RunnerQueue(cleanupDirectory: folder.FullName);
            Assert.Throws<InvalidDataException>(() => queue.RequestCleanup(new("repo", "branch", "", "card", null)));
            Assert.Throws<InvalidDataException>(() => queue.RequestCleanup(new("repo", "branch", "main", "card", "broken")));
            Assert.Empty(folder.EnumerateFiles());
        }
        finally { folder.Delete(true); }
    }
}
