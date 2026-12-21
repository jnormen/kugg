using System.Net;
using System.Text.Json;
using Kugg.Cli.Features.LocalServer;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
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
    private sealed class LoseDiscardReply(string action) : DelegatingHandler(new HttpClientHandler())
    {
        internal bool Dropped { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = await base.SendAsync(request, token);
            if (Dropped || response.StatusCode != HttpStatusCode.OK || request.RequestUri!.Segments.Last() != action)
                return response;
            if (action == "pulse")
            {
                using var call = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                if (!call.RootElement.TryGetProperty("discarded", out var confirmed) || !confirmed.GetBoolean())
                    return response;
            }
            response.Dispose();
            Dropped = true;
            throw new HttpRequestException("Simulated lost reply");
        }
    }

    [Theory, Trait("Storage", "Regression")]
    [InlineData("none")]
    [InlineData("restart")]
    [InlineData("take")]
    [InlineData("pulse")]
    public async Task DiscardOnlyRetriesUnpublishedMemberAndCommitsFreshOutput(string interruption)
    {
        using var sample = await SampleRepository.CreateAsync(("weave", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var remote = Path.Combine(sample.Root, "origin.git");
        foreach (var command in new[] { $"clone --bare . \"{remote}\"", $"remote add origin \"{remote}\"" })
            Assert.True((await git.RunAsync(sample.Repo, command, token)).Succeeded);
        WorkspaceRepos.Add(sample.Workspace, sample.Repo);
        var clock = new ManualClock();
        var lease = TimeSpan.FromMinutes(2);
        var key = RecoveryKey.Generate();
        var calls = 0;
        string? prior = null;
        var agent = new ScriptedAgent(("Woven", "completed"))
        {
            OnWorktree = async (tree, ct) =>
            {
                var file = Path.Combine(tree, "cloth.txt");
                if (++calls == 1)
                {
                    // Valid member outcome and receipt, but publication must fail.
                    await File.WriteAllTextAsync(file, "uncommitted", ct);
                    return;
                }
                prior = File.Exists(file) ? await File.ReadAllTextAsync(file, ct) : null;
                if (prior == null) await File.WriteAllTextAsync(file, "fresh", ct);
                foreach (var command in new[] { "add cloth.txt", "commit -m woven" })
                    Assert.True((await git.RunAsync(tree, command, ct)).Succeeded);
            },
        };
        var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock);
        RemoteRunner Worker(HttpClient http) => new(http, server.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Clis = ["claude"], Agents = _ => agent, Home = "runner:/home/Kugg", RegistryPath = null,
            ReadRecoveryKey = () => key,
        };
        using var http = new HttpClient();
        try
        {
            var card = await NewCardAsync(server, sample);
            Assert.True(await Worker(http).RunOnceAsync(10, token));
            var failed = await UntilAsync(sample, card, c => c.Stage == Stage.Failed && c.Owner == null);
            Assert.Contains("uncommitted", failed.Note);
            Assert.NotNull(failed.Recovery);
            var receipt = Path.Combine(sample.Store.JobDirectory(card), $"visit-{failed.Progress.Visit}", "code" + StepRunner.ReceiptFile);
            Assert.Equal("completed", StepRunner.ReadReceipt(receipt)?.Outcome);
            var resumed = await server.Client.CallToolAsync("resume_card",
                new Dictionary<string, object?> { ["board"] = sample.BoardId, ["card"] = card, ["discardUnfinishedWork"] = true },
                cancellationToken: token);
            Assert.True(resumed.IsError != true);
            await UntilAsync(sample, card, c => c.Assignment != null && c.DiscardUnfinishedWork);
            if (interruption == "restart")
            {
                await server.DisposeAsync();
                server = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock);
                await UntilAsync(sample, card, _ => server.Server.Queue.Snapshot().QueuedSteps.Count == 1);
                Assert.True(sample.Card(card).DiscardUnfinishedWork);
                Assert.Equal(HttpStatusCode.NoContent, (await TakeAsync(server, ["claude"], 0)).Status);
                var queued = Assert.Single(server.Server.Queue.Snapshot().QueuedSteps);
                Assert.Equal(0, queued.MatchingOnlineRunners);
                Assert.Contains("update the runner", queued.WaitingFor);
            }
            if (interruption is "take" or "pulse")
            {
                using var fault = new LoseDiscardReply(interruption);
                using var lossy = new HttpClient(fault);
                await Assert.ThrowsAsync<HttpRequestException>(() => Worker(lossy).RunOnceAsync(10, token));
                Assert.True(fault.Dropped);
                Assert.Equal(1, calls);
                var stored = sample.Card(card);
                Assert.Equal(interruption == "take", stored.DiscardUnfinishedWork);
                Assert.Equal(interruption == "take" ? failed.Recovery : null, stored.Recovery);
                if (interruption == "take")
                {
                    var grant = Assert.IsType<StepLease>(stored.Assignment);
                    var stale = new RunnerCall(Assignment: grant.Id, LeaseId: "old", Home: "runner:/home/Kugg") { Discarded = true };
                    Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(server, "pulse", stale)).Status);
                    var foreign = stale with { LeaseId = grant.LeaseId, Home = "another:/home/Kugg" };
                    Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(server, "pulse", foreign)).Status);
                    Assert.Equal(failed.Recovery, sample.Card(card).Recovery);
                    Assert.True(sample.Card(card).DiscardUnfinishedWork);
                }
                else
                {
                    // The server accepted the reset. A retry must leave later edits alone.
                    var draft = Path.Combine(Assert.Single(agent.Worktrees), "cloth.txt");
                    Assert.False(File.Exists(draft));
                    File.WriteAllText(draft, "after reset");
                    await server.DisposeAsync();
                    server = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, runnerClock: clock);
                    await UntilAsync(sample, card, _ => server.Server.Queue.Snapshot().QueuedSteps.Count == 1);
                    Assert.False(sample.Card(card).DiscardUnfinishedWork);
                }
                clock.Advance(lease + TimeSpan.FromSeconds(1));
            }
            Assert.True(await Worker(http).RunOnceAsync(10, token));
            var done = await UntilAsync(sample, card, c => c.Ended != null || c.Stage == Stage.Failed);
            Assert.True(done.Stage == "done", done.Note);
            Assert.Equal(2, calls);
            Assert.Equal(interruption == "pulse" ? "after reset" : null, prior);
            Assert.NotNull(done.PublishedHead);
            Assert.Equal(prior ?? "fresh", (await git.RunAsync(remote, $"show {done.PublishedHead}:cloth.txt", token)).Output);
            Assert.False(done.DiscardUnfinishedWork);
            Assert.Null(done.Recovery);
        }
        finally { await server.DisposeAsync(); }
    }
}
