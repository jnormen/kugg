using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.UnitTests.Infrastructure.Storage;

public sealed class BoardPulseTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("kugg-pulse-").FullName;
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private static readonly TimeSpan Duration = TimeSpan.FromMinutes(2);
    private string BoardPath => Path.Combine(_root, "board.json");
    private string ContactsPath => Path.Combine(_root, "board.contacts");
    private string ProgressPath => Path.Combine(_root, "board.progress");

    public void Dispose() => TestWorkspace.DeleteDirectory(_root);

    private static Card Active(string id) => new()
    {
        Id = id, Title = "Pack baskets", Branch = "topic", Base = "main", Stage = "pack",
        Workflow = new() { Workspace = "source", CurrentWorkspace = "orchard", Visit = 3 },
        Assignment = new("assignment", "pack", 3, 1, "first")
        {
            RunnerId = "runner", LastContact = Start, Expires = Start + Duration, RecoverySequence = 7,
        },
    };

    [Fact]
    public async Task QuietAndProgressPulsesSurviveRestartAndFoldTogetherOnTheNextDurableWrite()
    {
        var store = new FileBoardStorage(_root);
        var first = Active("item");
        var target = Active("item-å");
        target.Note = "Keep this note";
        var history = new string('x', 20 * 1024);
        store.Update(state =>
        {
            state.Jobs.Add(first);
            for (var i = 0; i < 254; i++)
                state.Jobs.Add(new Card
                {
                    Id = $"old-{i}", Title = "Old card", Branch = "", Base = "", Events = [new(Start, history)],
                });
            state.Jobs.Add(target);
        });
        var snapshot = File.ReadAllBytes(BoardPath);
        Assert.True(await store.TryPulseAsync(first.Id, Start.AddSeconds(1), Duration, job => job.Assignment!, null, 0, TestContext.Current.CancellationToken));
        Assert.True(await store.TryPulseAsync(target.Id, Start.AddSeconds(2), Duration, job =>
        {
            Assert.Equal(target.Id, job.Id);
            Assert.Equal(target.Note, job.Note);
            Assert.Equal("orchard", job.Progress.Board);
            Assert.Equal(3, job.Progress.Visit);
            Assert.Equal(target.Assignment, job.Assignment);
            return job.Assignment!;
        }, null, 0, TestContext.Current.CancellationToken));
        Assert.Equal(snapshot, File.ReadAllBytes(BoardPath));

        var restarted = new FileBoardStorage(_root);
        Assert.True(await restarted.TryPulseAsync(target.Id, Start.AddSeconds(4), Duration, job =>
        {
            Assert.Equal(Start.AddSeconds(2), job.Assignment!.LastContact);
            return job.Assignment!;
        }, null, 0, TestContext.Current.CancellationToken));
        Assert.True(await restarted.TryPulseAsync(first.Id, Start.AddSeconds(5), Duration, job => job.Assignment!,
            job => job.Note = "In progress", 0, TestContext.Current.CancellationToken));
        Assert.Equal(snapshot, File.ReadAllBytes(BoardPath));
        Assert.True(File.Exists(ContactsPath));
        Assert.True(new FileInfo(ProgressPath).Length < snapshot.Length / 10);
        var afterProgress = new FileBoardStorage(_root);
        var jobs = afterProgress.Read().Jobs;
        Assert.Equal(256, jobs.Count);
        Assert.Equal("In progress", jobs[0].Note);
        Assert.Equal(Start.AddSeconds(5), jobs[0].Assignment!.LastContact);
        Assert.Equal(Start.AddSeconds(4), jobs[^1].Assignment!.LastContact);
        Assert.Equal(history, Assert.Single(jobs[^2].Events).Text);
        var staleContacts = File.ReadAllBytes(ContactsPath);
        var staleProgress = File.ReadAllBytes(ProgressPath);
        afterProgress.UpdateJob(first.Id, card => card.Note = "Owner change");
        Assert.False(File.Exists(ProgressPath));
        Assert.False(File.Exists(ContactsPath));
        // Emulate the crash window after publishing the board, before removing its overlays.
        File.WriteAllBytes(ProgressPath, staleProgress);
        File.WriteAllBytes(ContactsPath, staleContacts);
        jobs = new FileBoardStorage(_root).Read().Jobs;
        Assert.Equal("Owner change", jobs[0].Note);
        Assert.Equal(Start.AddSeconds(5), jobs[0].Assignment!.LastContact);
        Assert.Equal(Start.AddSeconds(4), jobs[^1].Assignment!.LastContact);
    }

    [Fact]
    public async Task PollReadsTheDurableCardWhenAContactFileIsBeingRemoved()
    {
        var store = new FileBoardStorage(_root);
        store.Update(state => state.Jobs.Add(Active("item")));
        File.WriteAllText(ContactsPath, "{}");
        ValueTask<BoardState> poll;
        const FileShare share = FileShare.ReadWrite | FileShare.Delete;
        using (File.Open(ContactsPath, FileMode.Open, FileAccess.Read, share))
        {
            // Windows can still list the file but deny new readers until the last handle closes.
            new FileStream(ContactsPath, FileMode.Open, FileAccess.Read, share, 1, FileOptions.DeleteOnClose).Dispose();
            poll = store.ReadAsync(TestContext.Current.CancellationToken);
        }
        Assert.Equal("item", Assert.Single((await poll).Jobs).Id);
    }

    [Fact]
    public async Task QuietPulseRechecksReplacedGrantEvenWithTheSameSizeAndWriteTime()
    {
        var store = new FileBoardStorage(_root);
        var card = Active("item");
        store.Update(state => state.Jobs.Add(card));
        var stamp = File.GetLastWriteTimeUtc(BoardPath);
        var size = new FileInfo(BoardPath).Length;
        Assert.True(await store.TryPulseAsync(card.Id, Start.AddSeconds(1), Duration, job => job.Assignment!, null, 0, TestContext.Current.CancellationToken));
        var old = File.ReadAllBytes(ContactsPath);

        var replacement = card.Assignment! with { LeaseId = "other", RunnerId = "second", RecoverySequence = 8 };
        using (store.AcquireLock())
        {
            Assert.False(await store.TryPulseAsync(card.Id, Start.AddSeconds(2), Duration, _ => throw new InvalidOperationException(), null, 0, TestContext.Current.CancellationToken));
            card.Assignment = replacement;
            AtomicFile.Write(BoardPath, stream => JsonSerializer.Serialize(stream, new BoardState { Jobs = [card] }, BoardJson.Options));
            File.SetLastWriteTimeUtc(BoardPath, stamp);
        }
        Assert.Equal(size, new FileInfo(BoardPath).Length);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.TryPulseAsync(card.Id, Start.AddSeconds(3), Duration, job =>
        {
            if (job.Assignment is { LeaseId: "first" } oldGrant) return oldGrant;
            Assert.Equal(replacement, job.Assignment);
            throw new InvalidOperationException("The previous lease is invalid.");
        }, null, 0, TestContext.Current.CancellationToken));
        Assert.Equal("The previous lease is invalid.", error.Message);
        Assert.Equal(old, File.ReadAllBytes(ContactsPath));
        Assert.Equal(replacement, new FileBoardStorage(_root).Find(card.Id)!.Assignment);
    }

    [Fact]
    public async Task BrokenTailCannotRenewTheFirstCard()
    {
        var store = new FileBoardStorage(_root);
        store.Update(state => state.Jobs.Add(Active("item")));
        File.AppendAllText(BoardPath, "{");
        await Assert.ThrowsAnyAsync<JsonException>(async () => await store.TryPulseAsync("item", Start.AddSeconds(1), Duration, job => job.Assignment!, null, 0, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(ContactsPath));
    }

    [Fact]
    public async Task LocalProgressKeepsParallelAttemptsAndDoesNotReplaceANewLease()
    {
        var card = Active("crate");
        var first = new StepRun { Step = "count", AttemptId = Guid.NewGuid() };
        var second = new StepRun { Step = "weigh", AttemptId = Guid.NewGuid() };
        card.Steps.AddRange([first, second]);
        var navigator = new FileBoardStorage(_root);
        navigator.Update(state => state.Jobs.Add(card));
        var baseline = File.ReadAllBytes(BoardPath);
        var worker = new FileBoardStorage(_root) { WorkerLeaseId = "first" };
        first.InputTokens = 11;
        worker.SaveRunning(card.Id, first);
        second.InputTokens = 22;
        worker.SaveRunning(card.Id, second);
        Assert.True(await navigator.TryPulseAsync(card.Id, Start.AddSeconds(15), Duration, job => job.Assignment!, null, 0, TestContext.Current.CancellationToken));
        first.InputTokens = 33;
        worker.SaveRunning(card.Id, first);
        Assert.Equal(baseline, File.ReadAllBytes(BoardPath));
        var recovered = new FileBoardStorage(_root).Find(card.Id)!;
        Assert.Equal([33L, 22L], recovered.Steps.Select(run => run.InputTokens));
        Assert.Equal(Start.AddSeconds(15), recovered.Assignment!.LastContact);
        var stale = File.ReadAllBytes(ProgressPath);
        navigator.UpdateJob(card.Id, job => job.Assignment = job.Assignment! with { LeaseId = "next" });
        File.WriteAllBytes(ProgressPath, stale);
        second.InputTokens = 99;
        worker.SaveRunning(card.Id, second);
        var next = new FileBoardStorage(_root).Find(card.Id)!;
        Assert.Equal("next", next.Assignment!.LeaseId);
        Assert.Equal([33L, 22L], next.Steps.Select(run => run.InputTokens));
    }

    [Fact]
    public async Task RemoteProgressUpgradesALegacyBoardOnceAndPreservesTerminalCostsOnPowerLoss()
    {
        var card = Active("crate");
        File.WriteAllText(BoardPath, JsonSerializer.Serialize(new { jobs = new[] { card } }, BoardJson.Options));
        var store = new FileBoardStorage(_root);
        var run = new StepRun { Step = "fold", AttemptId = Guid.NewGuid() };
        async Task Pulse(int seconds)
        {
            run.InputTokens++;
            Assert.True(await store.TryPulseAsync(card.Id, Start.AddSeconds(seconds), Duration, job => job.Assignment!,
                job => StepDelivery.RecordStep(job, run), 0, TestContext.Current.CancellationToken));
        }
        await Pulse(1);
        Assert.NotEqual(Guid.Empty, store.Read().Generation);
        var upgraded = File.ReadAllBytes(BoardPath);
        await Pulse(2);
        await Pulse(3);
        Assert.Equal(upgraded, File.ReadAllBytes(BoardPath));
        Assert.Equal(3, Assert.Single(new FileBoardStorage(_root).Find(card.Id)!.Steps).InputTokens);
        run.Status = StepStatus.Done;
        run.CostUsd = 4;
        run.Outcome = "shipped";
        await Pulse(4);
        Assert.False(File.Exists(ProgressPath));
        File.WriteAllText(ProgressPath, "{");
        File.WriteAllBytes(ContactsPath, []);
        var completed = Assert.Single(new FileBoardStorage(_root).Find(card.Id)!.Steps);
        Assert.Equal(4m, completed.CostUsd);
        Assert.Equal("shipped", completed.Outcome);
    }

    [Fact]
    public async Task DurableReplacementYieldsToTheReaderAndAppliesTheChangeOnce()
    {
        var store = new FileBoardStorage(_root);
        store.Update(state => state.Jobs.Add(Active("crate")));
        var edits = 0;
        ValueTask<Card> result;
        using (File.OpenRead(BoardPath))
        {
            result = store.UpdateJobAsync("crate", job => job.Note = $"edit-{++edits}", TestContext.Current.CancellationToken);
            // Windows denies the move until this handle closes. Unix permits it.
            if (OperatingSystem.IsWindows()) Assert.False(result.IsCompleted);
        }
        Assert.Equal("edit-1", (await result).Note);
        Assert.Equal("edit-1", new FileBoardStorage(_root).Find("crate")!.Note);
        Assert.False(File.Exists(BoardPath + ".tmp"));
    }

    [Fact]
    public async Task BusyBoardDoesNotBlockOrMutateWhileAwaitingTheLock()
    {
        var store = new FileBoardStorage(_root);
        store.Update(state => state.Jobs.Add(Active("crate")));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using (store.AcquireLock())
        {
            var change = store.UpdateJobAsync("crate", job => job.Note = "late", cancel.Token);
            Assert.False(change.IsCompleted);
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => change.AsTask());
        }
        Assert.Null(store.Find("crate")!.Note);
    }
}
