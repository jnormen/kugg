using Kugg.Features.Runners;
using Kugg.Infrastructure.Storage;
using Kugg.Postgres;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Kugg.Tests.Infrastructure.Storage;

[Collection(typeof(StorageRegressionCollection))]
public sealed class BoardStorageTests
{
    [Fact, Trait("Storage", "Regression")]
    public async Task ReopeningAfterArchiveCommitFailureDoesNotExposeOldCards()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        var store = sample.Store.Board;
        store.Update(state => state.Jobs.Add(new() { Id = "fruit", Branch = "", Base = "", Title = "First" }));
        var moved = false;
        if (BoardStorage.Shared is PostgresStorage postgres)
        {
            using var db = postgres.Connect();
            db.Database.ExecuteSqlRaw("""
                CREATE FUNCTION kugg.reject_commit() RETURNS trigger LANGUAGE plpgsql
                    AS $$ BEGIN RAISE EXCEPTION 'archive commit refused'; END $$;
                CREATE CONSTRAINT TRIGGER refuse_archive AFTER INSERT OR UPDATE ON kugg.changes
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION kugg.reject_commit();
                """);
            try
            {
                var error = Assert.Throws<PostgresException>(() => store.Archive(() => moved = true));
                Assert.Contains("archive commit refused", error.Message);
                var index = new BoardIndex(sample.Repo, () => [], () => [sample.Workspace]);
                var errors = new Dictionary<string, string>();
                var cards = await BoardIndex.CardsByBoardAsync(index.All(), errors, TestContext.Current.CancellationToken);
                Assert.Empty(cards[sample.BoardId]);
                Assert.Contains("archive", errors[sample.BoardId]);
            }
            finally { db.Database.ExecuteSqlRaw("DROP FUNCTION kugg.reject_commit() CASCADE"); }
            // A handle acquired before deletion must not leak the rolled-back rows
            // or accept a new card that the recovery pass would archive as well.
            Assert.Throws<InvalidDataException>(() => store.Find("fruit"));
            Assert.Throws<InvalidDataException>(() => store.Update(state => state.Jobs.Clear()));
        }
        else
        {
            var file = Path.Combine(sample.Store.StateDirectory, "board.json");
            store.Archive(() => { File.Move(file, file + ".archived"); moved = true; });
        }
        Assert.True(moved);
        var reopened = new BoardStore(sample.Store.StateDirectory);
        Assert.Empty(reopened.Read().Jobs);
        reopened.Update(state => state.Jobs.Add(new() { Id = "pear", Branch = "", Base = "", Title = "Second" }));
        Assert.Equal("Second", Assert.Single(new BoardStore(sample.Store.StateDirectory).Read().Jobs).Title);
    }

    [Fact, Trait("Storage", "Regression")]
    public async Task OfflineInspectionReadsTheMatchingStoreWithoutChangingTheCard()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        var store = sample.Store;
        store.Board.Update(state => state.Jobs.Add(new() { Id = "fruit", Branch = "", Base = "", Title = "Inspect" }));
        var job = TestHome.Postgres is { } connection
            ? PostgresStorage.InspectCards(connection).Single(row => row.Workspace == sample.Workspace.Id
                && row.Board == SampleRepository.Key && row.Job.Id == "fruit").Job
            : new FileBoardStorage(store.StateDirectory).Read().Jobs.Single();
        Assert.Equal("Inspect", job.Title);
        Assert.Null(job.Ended);
        Assert.Equal("Inspect", store.Board.Find(job.Id)!.Title);
    }

    [Fact, Trait("Storage", "Regression")]
    public async Task ReassignmentRejectsOldPulsesAndTheWorkerCannotReviveItsLease()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        var store = sample.Store.Board;
        var now = DateTimeOffset.UtcNow;
        var lease = TimeSpan.FromMinutes(2);
        var token = TestContext.Current.CancellationToken;
        var grant = new StepLease("assign", "map", 1, 1, "worker") { LastContact = now, Expires = now + lease };
        store.Update(state => state.Jobs.Add(new() { Id = "fruit", Branch = "", Base = "", Title = "Initial", Assignment = grant }));
        Assert.True(await store.TryPulseAsync("fruit", now.AddSeconds(1), lease, job => job.Assignment!,
            card => card.Title = "Visible", 0, token));
        var second = new BoardStore(sample.Store.StateDirectory);
        Assert.Equal(now.AddSeconds(1), second.Find("fruit")!.Assignment!.LastContact);
        var replacement = grant with { LeaseId = "other" };
        await second.UpdateJobAsync("fruit", card => card.Assignment = replacement, token);
        store.WorkerLeaseId = "worker";
        store.UpdateJob("fruit", card => card.Title = "Stale");
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await store.TryPulseAsync("fruit", now.AddSeconds(2), lease, job =>
                job.Assignment == replacement ? throw new InvalidOperationException("Stale lease") : grant,
                card => card.Title = "Late", 0, token));
        Assert.Equal("Visible", second.Find("fruit")!.Title);
        Assert.Equal(replacement, second.Find("fruit")!.Assignment);
    }

    [Fact, Trait("Storage", "Regression")]
    public async Task ArchiveRequiresSuccessfulValidationAndReusedNamesHaveNoLiveCards()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        var store = sample.Store.Board;
        store.Update(state => state.Jobs.Add(new() { Id = "fruit", Branch = "", Base = "", Title = "First" }));
        Assert.Throws<InvalidOperationException>(() => store.Archive(() => throw new InvalidOperationException("Refused")));
        Assert.Equal("First", store.Find("fruit")!.Title);
        var file = Path.Combine(sample.Store.StateDirectory, "board.json");
        store.Archive(() =>
        {
            if (File.Exists(file)) File.Move(file, file + ".archived");
        });
        Assert.Empty(new BoardStore(sample.Store.StateDirectory).Read().Jobs);
    }

    [Fact, Trait("Storage", "Regression")]
    public async Task RejectedWritesRollBackAndOldNotificationsCannotConsumeANewerChange()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        var store = sample.Store.Board;
        var shared = BoardStorage.Shared;
        Assert.Equal(TestHome.Postgres != null, shared != null);
        var token = TestContext.Current.CancellationToken;
        store.Update(state => state.Jobs.Add(new() { Id = "fruit", Branch = "", Base = "", Title = "Initial" }));
        var first = shared == null ? [] : await shared.PendingChangesAsync(token);
        if (shared != null) Assert.NotEmpty(first);
        Assert.Throws<InvalidOperationException>(() => store.UpdateJob("fruit", job =>
        {
            job.Title = "Rejected";
            throw new InvalidOperationException("Rejected");
        }));
        Assert.Equal("Initial", store.Find("fruit")!.Title);
        await store.UpdateJobAsync("fruit", job => job.Title = "Accepted", token);
        if (shared != null)
        {
            await shared.AcknowledgeAsync(first, token);
            var pending = await shared.PendingChangesAsync(token);
            Assert.Single(pending);
            await shared.AcknowledgeAsync(pending, token);
            Assert.Empty(await shared.PendingChangesAsync(token));
        }
        Assert.Equal("Accepted", (await store.ReadAsync(token)).Jobs.Single().Title);
    }

    [Fact, Trait("Storage", "Regression")]
    [Trait("Category", "Smoke")]
    public async Task WritersSerializeAcrossSeparateHandlesAndCancelWhenTheBoardIsHeld()
    {
        using var sample = await SampleRepository.CreateAsync(("map", "done"));
        var store = sample.Store.Board;
        store.Update(state => state.Jobs.Add(new() { Id = "fruit", Branch = "", Base = "", Title = "" }));
        var second = new BoardStore(sample.Store.StateDirectory);
        using (store.AcquireLock())
        {
            Assert.Null(second.TryUpdateJob("fruit", job => job.Title = "busy", 0));
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await second.UpdateJobAsync("fruit", job => job.Title = "cancelled", timeout.Token));
        }
        var token = TestContext.Current.CancellationToken;
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
            (i % 2 == 0 ? store : second).UpdateJobAsync("fruit", job => job.Title += "a", token).AsTask()));
        Assert.Equal(new string('a', 12), store.Find("fruit")!.Title);
    }
}
