using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Infrastructure.Client;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Kugg.Tests.Features.CardExecution;
using static Kugg.Tests.Features.Runners.RunnerQueueTests;

namespace Kugg.Tests.Features.Runners;

public sealed partial class RemoteRunnerTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RestartWithoutDraftRepeatsOnlyTheInterruptedStepAfterServerRestart(bool published, bool stopped)
    {
        using var sample = published
            ? await SampleRepository.CreateAsync(("fold", "wrap"), ("wrap", "done"))
            : await SampleRepository.CreateAsync(("wrap", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var remote = Path.Combine(sample.Root, "origin.git");
        var second = Path.Combine(sample.Root, "second");
        await GitAsync(sample.Repo, $"clone --bare . \"{remote}\"");
        await GitAsync(sample.Repo, $"remote add origin \"{remote}\"");
        await GitAsync(sample.Repo, $"clone \"{remote}\" \"{second}\"");
        await GitAsync(second, "config user.name Robin");
        await GitAsync(second, "config user.email robin@example.com");
        WorkspaceRepos.Add(sample.Workspace, sample.Repo);
        using var http = new HttpClient();
        var key = RecoveryKey.Generate();
        var lease = TimeSpan.FromMinutes(2);
        string card, originalTree, expectedHead;
        await using (var before = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease))
        {
            var client = new KuggServerClient(http, before.Server.Url);
            RemoteRunner Original(IAgentRunner agent) => new(http, before.Server.Url, new ProcessRunner(), NullLogger.Instance)
            {
                Agents = _ => agent, Clis = ["claude"], RegistryPath = null, Checkouts = [sample.Repo],
                PulseEvery = TimeSpan.FromMilliseconds(100), ReadRecoveryKey = () => key,
                FirstRecoveryAfter = TimeSpan.FromMilliseconds(200), RecoveryEvery = TimeSpan.FromMilliseconds(500),
            };

            card = await NewCardAsync(before, sample, "Wrap fruit");
            if (published)
            {
                var fold = new ScriptedAgent(("Folded", "completed"))
                {
                    OnWorktree = (tree, _) => GitAsync(tree, "commit --allow-empty -m folded")
                };
                Assert.True(await Original(fold).RunOnceAsync(15, token));
                var folded = await UntilAsync(sample, card, job => job.Stage is "wrap" or Stage.Failed);
                Assert.Equal("wrap", folded.Stage);
                Assert.NotNull(folded.PublishedHead);
            }
            Assert.True(await Original(new TimeoutThenFinishAgent(git)).RunOnceAsync(15, token));
            var failed = await UntilAsync(sample, card, job => job.Stage == Stage.Failed && job.Owner == null);
            originalTree = Assert.IsType<string>(failed.Worktree);
            expectedHead = await GitAsync(remote, published ? $"rev-parse {failed.Branch}" : "rev-parse main");
            Assert.NotNull(failed.Recovery);
            Assert.Equal(expectedHead, failed.Recovery.BaseHead);
            var detail = await client.GetCardAsync(sample.BoardId, card, token);
            Assert.NotNull(detail.RestartWithoutDraft);
            var takeover = new TakeOverCardRequest(sample.BoardId, card, StartedBy: "Robin");
            var denied = await Assert.ThrowsAsync<InvalidOperationException>(() => client.TakeOverCardAsync(takeover, token));
            Assert.Contains("recovery point", denied.Message);
            Assert.Equal(failed.Recovery, sample.Card(card).Recovery);

            if (stopped)
                detail = await StopWithNewDraftAsync(sample, client, Original, takeover, detail);

            await client.TakeOverCardAsync(takeover with { RestartWithoutDraft = detail.RestartWithoutDraft }, token);
            var queued = await UntilAsync(sample, card, job => job.Assignment != null);
            Assert.Equal("Robin", queued.StartedBy);
            Assert.Null(queued.Recovery);
            Assert.Equal(expectedHead, queued.CleanStartHead);
            Assert.Equal("wrap", queued.Stage);
            Assert.Equal(failed.Progress.Visit + 1, queued.Progress.Visit);
        }

        await GitAsync(sample.Repo, "commit --allow-empty -m advance");
        await GitAsync(sample.Repo, "push origin main");
        sample.ForgetCheckout();
        WorkspaceRepos.Add(sample.Workspace, second);
        await using var after = await McpDashboard.StartAsync(second, runnerLease: lease);
        var restored = await UntilAsync(sample, card, _ => after.Server.Queue.Snapshot().QueuedSteps.Count == 1);
        Assert.Equal(expectedHead, restored.CleanStartHead);
        var legacy = new RunnerCall(["claude"], [restored.Repo!], 0, Owners: ["Robin"],
            CanPublish: true, ProtocolVersion: RunnerLimits.ProtocolVersion) { ChecksIgnoreFiles = true };
        Assert.Equal(System.Net.HttpStatusCode.NoContent, (await PostAsync(after, "take", legacy)).Status);

        var replacement = new ScriptedAgent(("Wrapped", "completed"))
        {
            OnWorktree = async (tree, ct) =>
            {
                Assert.NotEqual(originalTree, tree);
                Assert.Equal(expectedHead, await GitAsync(tree, "rev-parse HEAD"));
                Assert.False(File.Exists(Path.Combine(tree, "draft.txt")));
                await File.WriteAllTextAsync(Path.Combine(tree, "result.txt"), "wrapped", ct);
                await GitAsync(tree, "add result.txt");
                await GitAsync(tree, "commit -m wrapped");
            }
        };
        var worker = new RemoteRunner(http, after.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => replacement, Clis = ["claude"], RegistryPath = null, Checkouts = [second],
            Home = "second:/factory", ReadRecoveryKey = () => null,
        };
        Assert.True(await worker.RunOnceAsync(15, token));
        var done = await UntilAsync(sample, card, job => job.Ended != null || job.Stage == Stage.Failed);
        Assert.True(done.Stage == "done", done.Note);
        Assert.Single(replacement.Worktrees);
        Assert.Null(done.CleanStartHead);
        Assert.NotNull(done.PublishedHead);
        Assert.Equal(expectedHead, await GitAsync(remote, $"rev-parse {done.PublishedHead}^"));
        Assert.Equal("wrapped", await GitAsync(remote, $"show {done.PublishedHead}:result.txt"));
        Assert.Equal(stopped ? "almost done updated" : "almost done", await File.ReadAllTextAsync(Path.Combine(originalTree, "draft.txt"), token));
    }

    private static async Task<string> GitAsync(string repo, string command)
    {
        var result = await new GitCli(new ProcessRunner()).RunAsync(repo, command, TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded, result.Combined);
        return result.Output.Trim();
    }

    private static async Task<CardDetailResult> StopWithNewDraftAsync(SampleRepository sample, KuggServerClient client,
        Func<IAgentRunner, RemoteRunner> original, TakeOverCardRequest takeover, CardDetailResult previous)
    {
        var token = TestContext.Current.CancellationToken;
        var card = takeover.CardId;
        await client.ResumeCardAsync(sample.BoardId, card, token);
        var edited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var editing = new ScriptedAgent(("Interrupted", "completed"))
        {
            OnWorktree = async (tree, ct) =>
            {
                await File.AppendAllTextAsync(Path.Combine(tree, "draft.txt"), " updated", ct);
                edited.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var running = original(editing).RunOnceAsync(15, stop.Token);
        try
        {
            await edited.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
            var prior = sample.Card(card).Recovery?.Id;
            await UntilAsync(sample, card, job => job.Recovery != null && job.Recovery.Id != prior);
            await client.StopCardAsync(sample.BoardId, card, cancellationToken: token);
            await running.WaitAsync(TimeSpan.FromSeconds(20), token);
        }
        finally { await stop.CancelAsync(); }

        var paused = await UntilAsync(sample, card, job => job.StoppedByOwner && job.Owner == null);
        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() => client.TakeOverCardAsync(
            takeover with { RestartWithoutDraft = previous.RestartWithoutDraft }, token));
        Assert.Contains("current private draft", stale.Message);
        Assert.Equal(paused.Recovery, sample.Card(card).Recovery);
        var current = await client.GetCardAsync(sample.BoardId, card, token);
        Assert.NotNull(current.RestartWithoutDraft);
        Assert.NotEqual(previous.RestartWithoutDraft, current.RestartWithoutDraft);
        return current;
    }
}
