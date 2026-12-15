using Kugg.Dashboard;
using Kugg.Engine;

namespace Kugg.Tests;

public sealed class CardWaitStreamTests
{
    [Fact]
    public async Task WaitCursorAdvancesOnlyWhenTheMemberResultAndReceiptAreAvailable()
    {
        var folder = Directory.CreateTempSubdirectory("kugg-cursor-");
        try
        {
            var visit = folder.CreateSubdirectory("visit-1");
            var run = new StepRun
            {
                Step = "scribe", Agent = "experts/writer", Status = StepStatus.Done, Ended = DateTimeOffset.UtcNow,
                WorkspaceRun = new(1, "compose", "Compose", null, false)
            };
            var job = new Card { Id = "001", Title = "Draft", Base = "main", Branch = "topic",
                Stage = "compose", Workflow = new() { Visit = 1 }, Steps = [run] };
            var receipt = Path.Combine(visit.FullName, "scribe" + StepRunner.ReceiptFile);
            var reads = 0;
            McpCardWatcher.CardSnapshot Read()
            {
                // Persist each state separately, independent of poll timing and machine load.
                reads++;
                if (reads == 2) run.Outcome = "ready";
                if (reads == 3) StepDelivery.SaveReceipt(receipt, new("scribe", "ready", null!));
                if (reads == 4) StepDelivery.SaveReceipt(receipt, new("other", "ready", "Other summary."));
                if (reads == 5) StepDelivery.SaveReceipt(receipt, new("scribe", "ready", "## Summary\nPublished the draft."));
                Assert.InRange(reads, 1, 5);
                return new(job, folder.FullName, new("sample", job.Id, job.Stage, "working", "", ""));
            }

            var turn = await McpCardWatcher.WatchAsync(Read, TimeSpan.Zero, new(10, 0, 0, true, null),
                TestContext.Current.CancellationToken);
            Assert.Equal(5, reads);
            Assert.Equal(1, turn.StepCount);
            Assert.Single(turn.Progress, line => line.Contains("ready: Published the draft."));
            var resumed = new CardWaitStream(turn.StepCount, turn.EventCount);
            Assert.Empty(resumed.CollectDelta(job, folder.FullName, false));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void BusyReceiptDefersProgressWithoutConsumingTheCursorOrRerunningTheMember()
    {
        var folder = Directory.CreateTempSubdirectory("kugg-cursor-");
        try
        {
            var visit = folder.CreateSubdirectory("visit-1");
            var run = new StepRun
            {
                Step = "scribe", Outcome = "ready", Status = StepStatus.Done, Ended = DateTimeOffset.UtcNow,
                WorkspaceRun = new(1, "compose", "Compose", null, false)
            };
            var job = new Card { Id = "001", Title = "Draft", Base = "main", Branch = "topic",
                Stage = "compose", Workflow = new() { Visit = 1 }, Steps = [run] };
            var path = Path.Combine(visit.FullName, "scribe" + StepRunner.ReceiptFile);
            StepDelivery.SaveReceipt(path, new("scribe", "ready", "Published the draft."));
            var stream = new CardWaitStream(0, 0);
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                // Recovery must not mistake a locked receipt for a missing delivery.
                Assert.ThrowsAny<IOException>(() => StepRunner.ReadReceipt(path));
                stream.CollectDelta(job, folder.FullName, true);
                Assert.Equal(0, stream.CompletedStepCount);
            }
            var lines = stream.CollectDelta(job, folder.FullName, false);
            Assert.Single(lines, line => line.Contains("ready: Published the draft."));
            Assert.Equal(1, stream.CompletedStepCount);
            Assert.Empty(stream.CollectDelta(job, folder.FullName, false));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void ParallelCompletionCannotMoveTheCursorPastAnEarlierRunningMember()
    {
        var first = new StepRun { Step = "first", WorkspaceRun = new(1, "pair", "Pair", null, true) };
        var second = new StepRun { Step = "second", WorkspaceRun = first.WorkspaceRun,
            Status = StepStatus.Error, Ended = DateTimeOffset.UtcNow };
        var job = new Card { Id = "001", Title = "Draft", Base = "main", Branch = "topic",
            Stage = "pair", Workflow = new() { Visit = 1 }, Steps = [first, second] };
        var waiting = new CardWaitStream(0, 0);
        waiting.CollectDelta(job, "", true);
        Assert.Equal(0, waiting.CompletedStepCount);

        first.Status = StepStatus.Stopped;
        first.Ended = DateTimeOffset.UtcNow;
        var resumed = new CardWaitStream(waiting.CompletedStepCount, 0);
        var lines = resumed.CollectDelta(job, "", false);
        Assert.Collection(lines, line => Assert.Contains("• first", line), line => Assert.Contains("• second", line));
        Assert.Equal(2, resumed.CompletedStepCount);
        Assert.Empty(resumed.CollectDelta(job, "", false));
    }
}
