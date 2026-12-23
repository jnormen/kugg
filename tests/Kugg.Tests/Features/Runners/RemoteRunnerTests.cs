using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Kugg.Cli.Features.LocalServer;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Observability;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Tests.Features.Agents;
using Kugg.Tests.Features.CardExecution;
using static Kugg.Tests.Features.Runners.RunnerQueueTests;

namespace Kugg.Tests.Features.Runners;

/// <summary>A server that hands out its cards' steps, and a runner that does them with the real step
/// code and the test's agent. Both work in the test's one Kugg folder; the last tests are a
/// runner that says it works in another, so the card and its files travel in the report.</summary>
public sealed partial class RemoteRunnerTests
{
    /// <summary>The runner's agent CLI: each run writes the next report and outcome of its script.</summary>
    private sealed class ScriptedAgent(params (string Report, string Outcome)[] script) : IAgentRunner
    {
        private readonly List<string> _worktrees = [];

        public string? ReportPath { get; private set; }
        public string Tool => "claude";
        public Func<string, CancellationToken, Task>? OnWorktree { get; init; }
        public IReadOnlyList<string> Worktrees { get { lock (_worktrees) return [.. _worktrees]; } }

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken)
        {
            int index;
            lock (_worktrees)
            {
                index = Math.Min(_worktrees.Count, script.Length - 1);
                _worktrees.Add(options.WorkingDirectory);
            }
            if (OnWorktree != null) await OnWorktree(options.WorkingDirectory, cancellationToken);
            var file = options.ReportFile ?? throw new InvalidOperationException("No report file.");
            ReportPath = file;
            await File.WriteAllTextAsync(file, script[index].Report, cancellationToken);
            await File.WriteAllTextAsync(file + ".outcome", script[index].Outcome, cancellationToken);
            return 0;
        }
    }

    // Fixtures attach their own checkouts. An unrelated registry write must not wake a one-shot take.
    private static RemoteRunner Runner(McpDashboard dashboard, IAgentRunner agent, HttpClient http, ILogger? log = null) =>
        new(http, dashboard.Server.Url, new ProcessRunner(), log ?? NullLogger.Instance) { Agents = _ => agent, Clis = ["claude"], RegistryPath = null, PulseEvery = TimeSpan.FromMilliseconds(100) };

    private static async Task<string> NewCardAsync(McpDashboard dashboard, SampleRepository sample, string request = "Write a greeting", string cli = "claude")
    {
        var result = await dashboard.Client.CallToolAsync("create_card",
            new Dictionary<string, object?> { ["board"] = sample.BoardId, ["repo"] = sample.Repo, ["request"] = request, ["cli"] = cli },
            cancellationToken: TestContext.Current.CancellationToken);
        var text = ((ModelContextProtocol.Protocol.TextContentBlock)result.Content.Single()).Text;
        Assert.True(result.IsError != true, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("card").GetString()!;
    }

    private static async Task<(HttpStatusCode Status, string Text)> PostAsync(McpDashboard dashboard, string action, object call)
    {
        using var http = new HttpClient();
        using var response = await http.PostAsync($"{dashboard.Server.Url}api/runner/{action}",
            new StringContent(JsonSerializer.Serialize(call, BoardJson.Options), Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FirstFetchFailureStopsPublicationBeforeStartingWork()
    {
        using var sample = await SampleRepository.CreateAsync(("draft", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        Assert.True((await git.RunAsync(sample.Repo, "remote add origin ../missing.git", token)).Succeeded);
        var card = new Card { Id = "123", Title = "Prepare", Branch = "workspace/draft/123", Base = "main", Worktree = Path.Combine(sample.Root, "tree") };
        await Assert.ThrowsAsync<IOException>(() => new RunnerBranch(git).PrepareAsync(sample.Repo, card, token));
        Assert.False(Directory.Exists(card.Worktree));
    }

    [Fact]
    public void FileDeltaPrioritizesDeliverablesOverLogsAndExcludesControlAliases()
    {
        var folder = Directory.CreateTempSubdirectory("runner-delta-");
        try
        {
            foreach (var alias in new[] { "Stop.Request", "RUNNER.LOCK", ".Runner-Authorization.json" })
            {
                var path = Path.Combine(folder.FullName, alias);
                File.WriteAllText(path, "control");
                Assert.True(ConfinedFile.IsReservedCardFile(folder.FullName, path));
            }
            var workspace = folder.CreateSubdirectory("workspace");
            File.WriteAllText(Path.Combine(workspace.FullName, "RUNNER.LOCK"), "ordinary user file");
            var logs = folder.CreateSubdirectory("logs");
            for (var i = 0; i < 6; i++)
                using (var stream = File.Create(Path.Combine(logs.FullName, $"{i}.log"))) stream.SetLength(RunnerLimits.MaxFileBytes);
            File.WriteAllText(Path.Combine(folder.FullName, "result.md"), "delivered");
            var delta = RunnerFileTransfer.Changed(folder.FullName, []);
            Assert.Equal(6, delta.Count);
            Assert.Contains(delta, f => f.Path == "workspace/RUNNER.LOCK");
            Assert.Contains(delta, f => f.Path == "result.md");
            Assert.All(delta.Where(f => f.Path is not ("result.md" or "workspace/RUNNER.LOCK")), f => Assert.StartsWith("logs/", f.Path));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task FileDeltaCarriesRenamesAndRejectsOversizedDeliverables()
    {
        using var sample = await SampleRepository.CreateAsync(("draft", "done"));
        var folder = Directory.CreateDirectory(Path.Combine(sample.Root, "files")).FullName;
        var previous = Path.Combine(folder, "old.md");
        File.WriteAllText(Path.Combine(folder, "new.md"), "result");
        var delta = RunnerFileTransfer.Changed(folder, new() { [previous] = "previous" });
        Assert.Contains(delta, f => f.Deleted && f.Path == "old.md");
        Assert.Contains(delta, f => !f.Deleted && f.Path == "new.md");
        using (var stream = File.Create(Path.Combine(folder, "artifact.bin"))) stream.SetLength(RunnerLimits.MaxFileBytes + 1);
        Assert.Contains("artifact.bin", Assert.Throws<InvalidDataException>(() => RunnerFileTransfer.Changed(folder, [])).Message);
    }

    [Fact]
    public async Task StoppedExternalRunnerCannotShareItsWorktreeWithAReplacement()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        using var http = new HttpClient();
        var card = await NewCardAsync(server, sample);
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = new ScriptedAgent(("Old", "completed"))
        {
            OnWorktree = (_, _) => { running.SetResult(); return release.Task; }
        };
        var first = Runner(server, slow, http).RunOnceAsync(15, token);
        try
        {
            await running.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
            var args = new Dictionary<string, object?> { ["board"] = sample.BoardId, ["card"] = card };
            var stopped = await server.Client.CallToolAsync("stop_card", args, cancellationToken: token);
            Assert.False(stopped.IsError == true);
            await UntilAsync(sample, card, job => job.Owner == null && job.StoppedByOwner);
            var replacement = new ScriptedAgent(("New", "completed"));
            var worker = Runner(server, replacement, http);
            // The abandoned assignment can fill a poll with cleanup alone before resume queues the step.
            var queue = server.Server.Queue;
            Assert.Empty(queue.Snapshot().QueuedSteps);
            Assert.True(await worker.RunOnceAsync(0, token));
            Assert.Empty(replacement.Worktrees);

            var resumed = await server.Client.CallToolAsync("resume_card", args, cancellationToken: token);
            Assert.False(resumed.IsError == true);
            await UntilAsync(sample, card, _ => queue.Snapshot().QueuedSteps.Any(step => step.Card == card));
            Assert.True(await worker.RunOnceAsync(15, token));
            Assert.Empty(replacement.Worktrees);
            var failed = await UntilAsync(sample, card, job => job.Stage == Stage.Failed);
            Assert.Contains("worktree", failed.Note, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            release.TrySetResult();
            await first;
        }
    }

    [Fact]
    public async Task PublishedStepCanBeContinuedInAnotherCloneWithoutOverwritingAChangedBranch()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        async Task<string> Run(string dir, string args)
        {
            var result = await git.RunAsync(dir, args, token);
            Assert.True(result.Succeeded, result.Combined);
            return result.Output.Trim();
        }
        await Run(sample.Root, "clone --bare repo origin.git");
        await Run(sample.Repo, $"remote add origin \"{Path.Combine(sample.Root, "origin.git")}\"");
        await Run(sample.Root, "clone origin.git second");
        var second = Path.Combine(sample.Root, "second");
        await Run(second, "config user.name Test");
        await Run(second, "config user.email test@example.com");
        var card = new Card
        {
            Id = "123", Title = "Share code", Branch = "workspace/sample/123",
            Base = await Run(sample.Repo, "branch --show-current"), Worktree = Path.Combine(sample.Root, "first-tree")
        };
        var sync = new RunnerBranch(git);
        var start = Assert.IsType<string>(await sync.PrepareAsync(sample.Repo, card, token));
        File.WriteAllText(Path.Combine(card.Worktree, "change.txt"), "first worker");
        await Assert.ThrowsAsync<IOException>(() => sync.StageAsync(sample.Repo, card, start, "step1", token));
        await Run(card.Worktree, "add change.txt");
        await Run(card.Worktree, "commit -m intended");
        var head = Assert.IsType<string>(await sync.StageAsync(sample.Repo, card, start, "step1", token));
        await sync.PublishAsync(sample.Repo, card, "step1", head, token);
        await sync.PublishAsync(second, card, "step1", head, token);
        card.PublishedHead = head;
        card.Worktree = Path.Combine(sample.Root, "second-tree");
        Assert.Equal(card.PublishedHead, await sync.PrepareAsync(second, card, token));
        Assert.Equal(card.PublishedHead, await Run(card.Worktree, "rev-parse HEAD"));
        Assert.Equal("first worker", File.ReadAllText(Path.Combine(card.Worktree, "change.txt")));
        await Run(sample.Repo, "commit --allow-empty -m independent");
        await Run(sample.Repo, $"push --force origin HEAD:refs/heads/{card.Branch}");
        await sync.DeleteRemoteBranchAsync(second, card.Branch, card.Base, head, token);
        Assert.Equal(await Run(sample.Repo, "rev-parse HEAD"), await Run(Path.Combine(sample.Root, "origin.git"), $"rev-parse refs/heads/{card.Branch}"));
        File.WriteAllText(Path.Combine(card.Worktree, "change.txt"), "second worker");
        await Run(card.Worktree, "commit -am second");
        var abandoned = Guid.NewGuid();
        var secondHead = Assert.IsType<string>(await sync.StageAsync(second, card, head, abandoned.ToString("N"), token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sync.PublishAsync(second, card, abandoned.ToString("N"), secondHead, token));
        var pending = $"refs/heads/kugg-pending/{abandoned:N}";
        Assert.StartsWith(secondHead, await Run(second, $"ls-remote origin {pending}/{secondHead}"));
        // A mismatched tip in the same assignment and a different assignment are both protected.
        await Run(second, $"push origin {head}:{pending}/{start} {secondHead}:refs/heads/kugg-pending/other/{secondHead}");
        await Assert.ThrowsAsync<InvalidDataException>(() => sync.RemoveAbandonedAsync(second, abandoned, "", token));
        await sync.RemoveAbandonedAsync(second, abandoned, $"kugg-pending/{abandoned:N}/{secondHead}", token);
        Assert.StartsWith(secondHead, await Run(second, $"ls-remote origin {pending}/{secondHead}"));
        await sync.RemoveAbandonedAsync(second, abandoned, card.Base, token);
        Assert.Empty(await Run(second, $"ls-remote origin {pending}/{secondHead}"));
        Assert.StartsWith(head, await Run(second, $"ls-remote origin {pending}/{start}"));
        Assert.StartsWith(secondHead, await Run(second, $"ls-remote origin refs/heads/kugg-pending/other/{secondHead}"));
        Assert.StartsWith(await Run(sample.Repo, "rev-parse HEAD"), await Run(second, $"ls-remote origin refs/heads/{card.Branch}"));
    }

    // Let the server accept the report, then lose the HTTP reply. Hold the worker
    // until the replacement listener is ready so the retry is deterministic.
    private sealed class LostReply() : DelegatingHandler(new HttpClientHandler())
    {
        public TaskCompletionSource Accepted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Restarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<HttpStatusCode> Replies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = await base.SendAsync(request, token);
            if (request.RequestUri?.AbsolutePath != "/api/runner/report") return response;
            Replies.Add(response.StatusCode);
            if (Replies.Count != 1) return response;
            response.Dispose();
            Accepted.SetResult();
            await Restarted.Task.WaitAsync(token);
            throw new HttpRequestException("Response lost after delivery");
        }
    }

    [Fact]
    [Trait("Storage", "Regression")]
    public async Task RunnerRetriesTheAcceptedReportAcrossServerRestartWithoutAnotherInvocation()
    {
        using var sample = await SampleRepository.CreateAsync(("outline", "done"));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        using var handler = new LostReply();
        using var http = new HttpClient(handler);
        var agent = new ScriptedAgent(("Outlined", "completed"));
        var lease = TimeSpan.FromMinutes(1);
        int port;
        string id;
        Task<bool> running;
        await using (var first = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease))
        {
            port = new Uri(first.Server.Url).Port;
            id = await NewCardAsync(first, sample);
            running = Runner(first, agent, http).RunOnceAsync(10, limit.Token);
            await handler.Accepted.Task.WaitAsync(limit.Token);
            await UntilAsync(sample, id, card => card.Ended != null && card.Owner == null);
        }
        var saved = sample.Card(id);
        var attempt = Assert.Single(saved.Steps).AttemptId;
        Assert.NotNull(attempt);
        await using var second = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, port: port);
        handler.Restarted.SetResult();
        Assert.True(await running);
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK], handler.Replies);
        Assert.Single(agent.Worktrees);
        Assert.Equal(attempt, Assert.Single(sample.Card(id).Steps).AttemptId);
        Assert.Equal(saved.Updated, sample.Card(id).Updated);
    }

    private sealed class HostedAdapter : IAgentRunner
    {
        public string Tool => "cloud-x";
        public int Runs { get; private set; }

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken token)
        {
            Runs++;
            var trace = new ContextTrace(options.WorkingDirectory, null);
            trace.Record(run.Started, "search", id: "find");
            trace.Complete("find", run.Started.AddMilliseconds(10), false);
            trace.Record(run.Started.AddMilliseconds(20), "script", "tools/sample.py", "try");
            trace.Complete("try", run.Started.AddMilliseconds(50), true);
            run.Context = trace.Save(options.LogBase, run.Started);
            run.InputTokens = 15;
            run.OutputTokens = 5;
            run.TokensReported = true;
            run.EstimatedCostUsd = 3;
            flush(run.Snapshot());
            await File.WriteAllTextAsync(options.ReportFile!, "Mapped", token);
            await File.WriteAllTextAsync(options.ReportFile! + ".outcome", "completed", token);
            return 0;
        }
    }

    [Fact]
    public async Task HostedMeasurementsSurviveLostReportAndRestartWithoutCli()
    {
        using var sample = await SampleRepository.CreateAsync(("cartography", "done"));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        using var handler = new LostReply();
        using var http = new HttpClient(handler);
        var adapter = new HostedAdapter();
        var lease = TimeSpan.FromMinutes(1);
        int port;
        string id;
        Task<bool> running;
        await using (var first = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease))
        {
            port = new Uri(first.Server.Url).Port;
            id = await NewCardAsync(first, sample, "Map the islands", adapter.Tool);
            var worker = new RemoteRunner(http, first.Server.Url, new(), NullLogger.Instance)
            {
                Agents = _ => adapter, Clis = [adapter.Tool], RegistryPath = null,
                Measurements = _ => new(true, false, false, true, false)
            };
            running = worker.RunOnceAsync(10, limit.Token);
            await handler.Accepted.Task.WaitAsync(limit.Token);
            await UntilAsync(sample, id, card => card.Ended != null && card.Owner == null);
        }
        await using var second = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease, port: port);
        handler.Restarted.SetResult();
        Assert.True(await running);
        Assert.Equal(1, adapter.Runs);
        var run = Assert.Single(sample.Card(id).Steps);
        Assert.Equal("cloud-x", run.Tool);
        Assert.Equal(20, run.Usage.Tokens);
        Assert.Null(run.KnownCostUsd);
        Assert.Equal("estimated", run.Usage.CostSource);
        Assert.True(run.PromptUsage?.Bytes > 0);
        Assert.Single(run.Context!.Scripts!);
        var activity = Assert.IsType<ToolActivity>(run.Context?.Activity);
        Assert.Equal((2, 2, 1, 1, 40L), (activity.Calls, activity.Results, activity.Failures, activity.Scripts, activity.ElapsedMs));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK], handler.Replies);
    }

    private sealed class InterruptedPublication : DelegatingHandler
    {
        private readonly bool _beforePush;
        public InterruptedPublication(bool beforePush) : base(new HttpClientHandler()) => _beforePush = beforePush;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (!_beforePush && request.RequestUri?.AbsolutePath == "/api/runner/report")
                throw new OperationCanceledException("Simulated shutdown after push.");
            var response = await base.SendAsync(request, token);
            if (_beforePush && request.RequestUri?.AbsolutePath == "/api/runner/prepare" && response.IsSuccessStatusCode)
            {
                response.Dispose();
                throw new OperationCanceledException("Simulated shutdown after the server saved the report.");
            }
            return response;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ReplacementConfirmsPublishedStepWithoutRunningTheAgentAgain(bool beforePush, bool stop)
    {
        using var sample = await SampleRepository.CreateAsync(("work", "check"), ("check", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var remote = Path.Combine(sample.Root, "origin.git");
        foreach (var command in new[] { $"clone --bare . \"{remote}\"", $"remote add origin \"{remote}\"" })
            Assert.True((await git.RunAsync(sample.Repo, command, token)).Succeeded);
        WorkspaceRepos.Add(sample.Workspace, sample.Repo);
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromSeconds(4));
        var card = await NewCardAsync(dashboard, sample, "Recover a published step");
        var agent = new ScriptedAgent(("Finished once", "completed"))
        {
            OnWorktree = async (tree, ct) =>
            {
                await File.WriteAllTextAsync(Path.Combine(tree, "recovered.txt"), "once", ct);
                Assert.True((await git.RunAsync(tree, "add recovered.txt", ct)).Succeeded);
                Assert.True((await git.RunAsync(tree, "commit -m recovered", ct)).Succeeded);
            }
        };
        using var interrupted = new HttpClient(new InterruptedPublication(beforePush));
        var first = Runner(dashboard, agent, interrupted);
        if (beforePush) Assert.True(await first.RunOnceAsync(20, token));
        else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.RunOnceAsync(20, token));
        Assert.Null(sample.Card(card).PublishedHead);
        if (stop)
        {
            var original = Assert.IsType<StepLease>(sample.Card(card).Assignment);
            var args = new Dictionary<string, object?> { ["board"] = sample.BoardId, ["card"] = card };
            var stopped = await dashboard.Client.CallToolAsync("stop_card", args, cancellationToken: token);
            Assert.False(stopped.IsError == true);
            var paused = await UntilAsync(sample, card, job => job.Owner == null && job.StoppedByOwner);
            Assert.NotNull(paused.Assignment);
            Assert.Equal(original.Id, paused.Assignment.Id);
            Assert.Null(paused.Assignment.LeaseId);
            args["cli"] = "claude";
            var resumed = await dashboard.Client.CallToolAsync("take_over_card", args, cancellationToken: token);
            Assert.False(resumed.IsError == true);
        }
        using var http = new HttpClient();
        Assert.True(await Runner(dashboard, agent, http).RunOnceAsync(20, token));
        var job = await UntilAsync(sample, card, job => job.Stage == "check" && job.PublishedHead != null);
        Assert.Equal(job.PublishedHead, (await git.RunAsync(remote, $"rev-parse refs/heads/{job.Branch}", token)).Output.Trim());
        Assert.Single(agent.Worktrees);
    }

    [Fact]
    public async Task ServerKeepsThePublishedCommitWhenTheStepIsReported_And_DeletesRemoteBranchWhenCardEnds()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "check"), ("check", "done"));
        var steps = Path.Combine(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key), "steps");
        foreach (var stepId in new[] { "work", "check" })
            File.AppendAllText(Path.Combine(steps, stepId + ".yaml"), "retainBranch: false\n");
        var git = new GitCli(new ProcessRunner());
        var token = TestContext.Current.CancellationToken;
        var remote = Path.Combine(sample.Root, "origin.git");
        foreach (var command in new[] { $"clone --bare . \"{remote}\"", $"remote add origin \"{remote}\"" })
            Assert.True((await git.RunAsync(sample.Repo, command, token)).Succeeded);
        WorkspaceRepos.Add(sample.Workspace, sample.Repo);
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        using var http = new HttpClient();
        var card = await NewCardAsync(dashboard, sample, "Publish greeting");
        var step = 0;
        var runner = Runner(dashboard, new ScriptedAgent(("Hello", "completed"), ("Checked", "completed"))
        {
            OnWorktree = async (tree, ct) =>
            {
                if (Interlocked.Increment(ref step) != 1) return;
                await File.WriteAllTextAsync(Path.Combine(tree, "greeting.txt"), "Hello", ct);
                Assert.True((await git.RunAsync(tree, "add greeting.txt", ct)).Succeeded);
                Assert.True((await git.RunAsync(tree, "commit -m greeting", ct)).Succeeded);
            }
        }, http);
        Assert.True(await runner.RunOnceAsync(20, token));
        var mid = await UntilAsync(sample, card, job => job.Stage == "check" && job.PublishedHead != null);
        Assert.True(mid.AllowBranchDeletion);
        Assert.NotNull(mid.PublishedHead);
        Assert.Equal(mid.PublishedHead, (await git.RunAsync(remote, $"rev-parse refs/heads/{mid.Branch}", token)).Output.Trim());
        Assert.True(await runner.RunOnceAsync(20, token));
        var ended = await UntilAsync(sample, card, job => job.Ended != null && job.Events.Any(e => e.Text.Contains("Remote branch")));
        Assert.True(ended.Stage == "done", ended.Note);
        Assert.False((await git.RunAsync(remote, $"rev-parse --verify refs/heads/{ended.Branch}", token)).Succeeded);
    }

    [Fact]
    public async Task SwitchingServerDrainsTheLeasedStepAndLeavesTheNextStepForAnotherRunner()
    {
        using var sample = await SampleRepository.CreateAsync(("gather", "shape"), ("shape", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var polling = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var agent = new ScriptedAgent(("First result.", "completed"))
        {
            OnWorktree = (_, ct) => { started.TrySetResult(); return finish.Task.WaitAsync(ct); }
        };
        using var http = new HttpClient();
        var runner = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => agent, Clis = ["claude"], RegistryPath = null, MaxConcurrentSteps = 2,
        };
        var card = await NewCardAsync(dashboard, sample);
        var work = runner.RunConcurrentLoopAsync(timeout.Token, polling.Token);
        try
        {
            await started.Task.WaitAsync(timeout.Token);
            await polling.CancelAsync();
            Assert.False(work.IsCompleted);
            finish.SetResult();
            await work.WaitAsync(timeout.Token);
            Assert.Single(agent.Worktrees);
            var second = new ScriptedAgent(("Second result.", "completed"));
            Assert.True(await Runner(dashboard, second, http).RunOnceAsync(10, timeout.Token));
            Assert.Single(second.Worktrees);
            Assert.Equal("done", (await UntilAsync(sample, card, job => job.Ended != null)).Stage);
        }
        finally
        {
            await timeout.CancelAsync();
            await work;
        }
    }

    [Fact]
    public async Task Runner_RunsEachStepInTheCardsWorktree_And_TheServerFollowsTheRoutes()
    {
        // Arrange: the server has no agent of its own; a board of two steps.
        using var sample = await SampleRepository.CreateAsync(("work", "check"), ("check", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var agent = new ScriptedAgent(("# Greeting\n\nHello.\n", "completed"));
        using var http = new HttpClient();
        var sut = Runner(dashboard, agent, http);
        var card = await NewCardAsync(dashboard, sample);

        // Act
        var first = await sut.RunOnceAsync(20, TestContext.Current.CancellationToken);
        var second = await sut.RunOnceAsync(20, TestContext.Current.CancellationToken);
        var none = await sut.RunOnceAsync(0, TestContext.Current.CancellationToken);
        var job = await UntilAsync(sample, card, j => j.Ended != null);

        // Assert: the runner's agent did both steps in the card's worktree, and their reports are with the card.
        Assert.True(first && second);
        Assert.False(none);
        Assert.Equal("done", job.Stage);
        Assert.Equal(2, agent.Worktrees.Count);
        Assert.All(agent.Worktrees, worktree => Assert.Equal(job.Worktree, worktree));
        Assert.Equal(2, job.Steps.Count);
        Assert.Equal(2, Directory.EnumerateFiles(sample.Store.JobDirectory(card), "code.md", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public async Task Runner_SaysTheStepItTookAndThatItReportedIt_When_TheStepIsDelivered()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        using var http = new HttpClient();
        var log = new RecordingLogger();
        var sut = Runner(dashboard, new ScriptedAgent(("# Greeting\n\nHello.\n", "completed")), http, log);
        var card = await NewCardAsync(dashboard, sample);

        // Act
        await sut.RunOnceAsync(20, TestContext.Current.CancellationToken);

        // Assert: an entry's text is the line the runner's console shows (scoped to this card so parallel tests' queued cleanups don't pollute it).
        Assert.Equal([(LogLevel.Information, $"{card}: step work (attempt 1)"), (LogLevel.Information, $"{card}: step work reported")],
            log.Entries.Where(entry => entry.Message.StartsWith($"{card}:", StringComparison.Ordinal)).Select(entry => (entry.Level, entry.Message)));
    }

    [Fact]
    public async Task OwnRunner_WritesTheOriginalExceptionAndExportsItInTheStepTrace()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        using var output = new StringWriter();
        using var log = new RecordingLogger();
        using var listener = RecordingLogger.ListenToRunnerActivities();
        ActivityTraceId? trace = null;
        var original = new IOException("Cannot read the checkout.");
        var agent = new ScriptedAgent(("", ""))
        {
            OnWorktree = (_, _) => { trace = Activity.Current?.TraceId; throw original; },
        };
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, agent, ownRunner: true,
            logs: log, output: TextWriter.Synchronized(output));
        var card = await NewCardAsync(dashboard, sample);
        await UntilAsync(sample, card, job => job.Stage == Stage.Failed);

        // Assert
        var failed = Assert.Single(log.Entries, entry => entry.Level == LogLevel.Error);
        Assert.Equal($"{card}: step work failed: Cannot read the checkout.", failed.Message);
        Assert.Same(original, failed.Error);
        Assert.NotEmpty(original.StackTrace!);
        Assert.NotNull(trace);
        Assert.Equal(trace, failed.Context?.TraceId);
        Assert.Contains(original.ToString(), output.ToString());
    }

    [Fact]
    public async Task Runner_WarnsThatTheServerIsAway_And_GoesOnAsking_When_NoServerAnswers()
    {
        // Refuse the connection before opening a socket. A bound port with no listener
        // can take several seconds to time out on macOS on every attempt.
        const string server = "http://unavailable.invalid/";
        var attempts = 0;
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        using var http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = (_, _) =>
            {
                Interlocked.Increment(ref attempts);
                return ValueTask.FromException<Stream>(new SocketException((int)SocketError.ConnectionRefused));
            }
        });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(30));
        using var log = new RecordingLogger();
        var sut = new RemoteRunner(http, server, new ProcessRunner(), log) { Clis = ["claude"], Team = true, Clock = clock };

        var running = sut.RunAsync(stop.Token);
        try
        {
            while (log.Entries.Count < 2 && !running.IsCompleted)
            {
                clock.Advance(TimeSpan.FromSeconds(3));
                await Task.Delay(1, stop.Token);
            }
            Assert.False(running.IsCompleted);
            Assert.True(Volatile.Read(ref attempts) >= 2);
            Assert.All(log.Entries, away =>
            {
                Assert.Equal(LogLevel.Warning, away.Level);
                Assert.StartsWith($"The server at {server} does not answer (", away.Message);
            });
        }
        finally
        {
            await stop.CancelAsync();
            await running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public void WriterLogger_SaysAnEntrysTextAsALine()
    {
        // Arrange
        using var said = new StringWriter();
        var sut = new WriterLogger(said);

        // Act
        sut.StepTaken("001-greeting", "work", 2);
        sut.LeaseLost("001-greeting", "work");

        // Assert
        Assert.Equal(["001-greeting: step work (attempt 2)", "001-greeting: the lease on step work was lost."],
            said.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task Runner_ReportsItsStepAndAgentInTheTraceOfTheServersStep_When_TelemetryIsListenedTo()
    {
        // Arrange: something listens to Kugg's spans, as an exporter does on the server and on the runner.
        var spans = new System.Collections.Concurrent.ConcurrentBag<System.Diagnostics.Activity>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name is KuggTelemetry.Name or "Experimental.ModelContextProtocol",
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add,
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        using var http = new HttpClient();
        var sut = Runner(dashboard, new ScriptedAgent(("# Greeting\n\nHello.\n", "completed")), http);
        var card = await NewCardAsync(dashboard, sample, "Trace this greeting");

        // Act
        await sut.RunOnceAsync(20, TestContext.Current.CancellationToken);
        await UntilAsync(sample, card, job => job.Ended != null);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        bool Mine(System.Diagnostics.Activity span, string name) => span.DisplayName == name && (string?)span.GetTagItem("kugg.card") == KuggTelemetry.CardKey(card);
        while (!spans.Any(span => Mine(span, "card run"))) await Task.Delay(20, limit.Token);

        // Assert: server's step > runner's step > the agent it ran, in one trace.
        var served = Assert.Single(spans, span => Mine(span, "step work"));
        var run = Assert.Single(spans, span => Mine(span, "card run"));
        var call = Assert.Single(spans, span => span.Kind == ActivityKind.Server && span.SpanId == run.ParentSpanId);
        Assert.Equal("tools/call create_card", call.DisplayName);
        Assert.Equal("create_card", call.GetTagItem("gen_ai.tool.name"));
        Assert.Equal((call.TraceId, run.SpanId), (served.TraceId, served.ParentSpanId));
        var ran = Assert.Single(spans, span => Mine(span, "run step work"));
        Assert.Equal((served.TraceId, served.SpanId, System.Diagnostics.ActivityKind.Consumer), (ran.TraceId, ran.ParentSpanId, ran.Kind));
        var agent = Assert.Single(spans, span => span.ParentSpanId == ran.SpanId);
        Assert.Equal(("invoke_agent code", "anthropic"), (agent.DisplayName, agent.GetTagItem("gen_ai.provider.name")));
        Assert.Equal(call.TraceId.ToHexString(), Assert.Single(sample.Store.Board.Find(card)!.Steps).TraceId);
    }

    [Fact]
    public async Task Runner_GoesOnWithTheAnswer_When_ItsAgentAsked()
    {
        // Arrange: the step chooses PASS or asks.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var step = Path.Combine(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key), "steps", "work.yaml");
        File.WriteAllText(step, File.ReadAllText(step).Replace("  - outcome: completed\n", "  - outcome: PASS\n    when: The colour is chosen.\n"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        const string request = "اكتب تحية للزوار";
        const string question = "ما اللغة التي تفضّلها؟";
        const string answer = "हिन्दी और 日本語。";
        const string report = "नमस्ते！こんにちは 👋🏽";
        var agent = new ScriptedAgent((question, BoardDefinition.Ask), (report, "PASS"));
        using var http = new HttpClient();
        var sut = Runner(dashboard, agent, http);
        var card = await NewCardAsync(dashboard, sample, request);

        // Act: the question waits on the server with no runner busy; the answer puts the step in the queue again.
        await sut.RunOnceAsync(20, TestContext.Current.CancellationToken);
        var asked = await UntilAsync(sample, card, j => j.Stage == Stage.NeedsHuman);
        var idle = await sut.RunOnceAsync(0, TestContext.Current.CancellationToken);
        var answered = await dashboard.Client.CallToolAsync("answer_card",
            new Dictionary<string, object?> { ["board"] = sample.BoardId, ["card"] = card, ["answer"] = answer }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(answered.IsError != true, System.Text.Json.JsonSerializer.Serialize(answered.Content));
        Assert.True(await sut.RunOnceAsync(20, TestContext.Current.CancellationToken));
        var job = await UntilAsync(sample, card, j => j.Ended != null);

        // Assert
        Assert.Equal(request, asked.Title);
        Assert.Equal(question, asked.Note?.Trim());
        var directory = sample.Store.JobDirectory(card);
        Assert.Equal(answer, File.ReadAllText(Assert.Single(Directory.GetFiles(directory, "response-*.md"))));
        Assert.Equal(report, job.Note?.Trim());
        Assert.False(idle);
        Assert.Equal("done", job.Stage);
    }

    [Fact]
    public async Task Server_RunsItsOwnCards_When_ItIsAlsoARunner()
    {
        // Arrange: one program that keeps the cards and is a runner for itself.
        using var sample = await SampleRepository.CreateAsync(("work", "check"), ("check", "done"));
        var agent = new ScriptedAgent(("Hello.\n", "completed"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, agent, runnerLease: TimeSpan.FromMinutes(1), ownRunner: true);

        // Act: a card is started, and nothing else is done.
        var card = await NewCardAsync(dashboard, sample);
        var job = await UntilAsync(sample, card, j => j.Ended != null);

        // Assert
        Assert.Equal("done", job.Stage);
        Assert.Equal(2, agent.Worktrees.Count);
        Assert.Equal(0, Assert.Single(dashboard.Server.Queue.Snapshot().Runners).Capacity);
        Assert.Contains(job.Events, e => e.Text == "A runner took step 'work'");
    }

    [Fact]
    public async Task Card_Fails_When_TheRunnersStepFails()
    {
        // Arrange: the agent delivers an outcome the step has no route for... it writes no report at all.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        using var http = new HttpClient();
        var sut = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Clis = ["claude"], Agents = _ => throw new InvalidOperationException("claude is not signed in on this runner."),
        };
        var card = await NewCardAsync(dashboard, sample);

        // Act
        await sut.RunOnceAsync(20, TestContext.Current.CancellationToken);
        var job = await UntilAsync(sample, card, j => j.Stage == Stage.Failed);

        // Assert: the card says what the runner said.
        Assert.Contains("claude is not signed in on this runner.", job.Note);
    }

    private static string ConfigureTracking(SampleRepository sample)
    {
        var folder = BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key);
        var skill = Directory.CreateDirectory(Path.Combine(folder, "skills", "track")).FullName;
        var trusted = Directory.CreateDirectory(Path.Combine(sample.Root, "approved")).FullName;
        File.WriteAllText(Path.Combine(skill, "SKILL.md"), "---\naccess: read-only\nobserver: parcel\n---\nCheck tracking.");
        const string script = "import os\nassert os.environ['KUGG_OBSERVE_KEY'] == 'item-1'\nprint(open('signal').read()*64)\n";
        File.WriteAllText(Path.Combine(trusted, "signal"), "a");
        File.WriteAllText(Path.Combine(skill, "parcel.py"), script);
        File.WriteAllText(Path.Combine(trusted, "parcel.py"), script);
        File.WriteAllText(Path.Combine(folder, "steps", "parcel.yaml"), """
            id: parcel
            name: Track
            agents:
              - id: courier
                skill: track
            routes:
              - outcome: TRANSIT
                when: The item is on its way.
                to: parcel
                delaySeconds: 1
              - outcome: ARRIVED
                when: The item arrived.
                to: done
            """);
        return trusted;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalRunnerNeedsWorkerApprovalToRepeatAnObservation(bool enabled)
    {
        Assert.True(!enabled || new ProcessRunner().Locate("python3") != null, "Observer integration needs Python 3.");
        using var sample = await SampleRepository.CreateAsync(("parcel", "done"));
        var trusted = ConfigureTracking(sample);
        const string key = SampleRepository.Key, id = "001-track";
        var state = sample.Store;
        var version = BoardVersions.Save(sample.Repo, key);
        Directory.CreateDirectory(state.JobDirectory(id));
        File.WriteAllText(Path.Combine(state.JobDirectory(id), "feature.md"), "Track parcel");
        state.Board.Update(board => board.Jobs.Add(new Card
        {
            Repo = sample.Repo, Id = id, Title = "Track", Base = "main", Branch = "workspace/sample/track",
            Worktree = Path.Combine(sample.Root, "tree"), Stage = "parcel", Tool = "claude",
            BoardVersions = { [key] = version }, Workflow = new() { Workspace = key, VisitLimit = 8 }
        }));
        var agent = new ScriptedAgent(("Observation: item-1 " + new string('a', 64), "TRANSIT"), ("Here", "ARRIVED"));
        var sut = new CardRunner(state, agent, new ProcessRunner(), _ => { }, TimeSpan.FromMinutes(1))
        {
            ObserverDirectory = enabled ? trusted : null
        };
        var result = await sut.RunWorkflowAsync(new(key, key, id), TestContext.Current.CancellationToken);
        Assert.True(result.Stage == "done", result.Note);
        Assert.Equal(2, agent.Worktrees.Count);
        Assert.Equal(enabled ? 3 : 0, result.Steps.Count(s => s.Tool == "tool" && s.Outcome == "TRANSIT"));
        Assert.All(result.Steps.Where(s => s.Tool == "tool"), s =>
        {
            var script = Assert.Single(s.Context?.Scripts ?? []);
            Assert.Equal(16, script.Version?.Length);
            Assert.Equal(1, script.Results);
            Assert.InRange(script.OutputChars ?? 0, 64L, 66L);
        });
    }

    [Theory]
    [InlineData("script")]
    [InlineData("signal")]
    [InlineData("interpreter")]
    public async Task ApprovedObserverRepeatsOnlyAnUnchangedDelayedWaitOnAReplacementWorker(string change)
    {
        Assert.True(new ProcessRunner().Locate("python3") != null, "Observer integration needs Python 3.");
        using var sample = await SampleRepository.CreateAsync(("parcel", "done"));
        var trusted = ConfigureTracking(sample);
        var token = TestContext.Current.CancellationToken;
        using var http = new HttpClient();
        var agent = new ScriptedAgent(("Observation: item-1 " + new string('a', 64), "TRANSIT"), ("Here", "ARRIVED"));
        var runner = new ProcessRunner();
        RemoteRunner Worker(McpDashboard server) => new(http, server.Server.Url, runner, NullLogger.Instance)
        {
            Agents = _ => agent, Clis = ["claude"], RegistryPath = null, ObserverDirectory = trusted
        };
        string id;
        await using (var first = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1)))
        {
            id = await NewCardAsync(first, sample);
            Assert.True(await Worker(first).RunOnceAsync(10, token));
            await UntilAsync(sample, id, j => j.Workflow?.NotBefore != null);
        }
        await using var restarted = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        Assert.True(await Worker(restarted).RunOnceAsync(10, token));
        var repeated = await UntilAsync(sample, id, j => j.Workflow?.Visit == 3 || j.Ended != null);
        Assert.Single(agent.Worktrees);
        Assert.Equal("tool", repeated.Steps.Last().Tool);
        Assert.Equal("TRANSIT", repeated.Steps.Last().Outcome);
        if (change == "script")
            File.WriteAllText(Path.Combine(trusted, "parcel.py"), "open('ran', 'w').close()\nprint('a'*64)");
        if (change == "signal") File.WriteAllText(Path.Combine(trusted, "signal"), "b");
        if (change == "interpreter") runner = ProcessRunner.Without("python3");
        Assert.True(await Worker(restarted).RunOnceAsync(10, token));
        var done = await UntilAsync(sample, id, j => j.Ended != null);
        Assert.Equal("done", done.Stage);
        Assert.Equal(2, agent.Worktrees.Count);
        Assert.False(File.Exists(Path.Combine(trusted, "ran")));
    }

    [Fact]
    public async Task Assignment_CarriesTheCardItsFilesAndTheBoardsVersion()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        SkillCatalog.EnsureGlobalSkills();
        var step = Path.Combine(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key), "steps", "work.yaml");
        File.WriteAllText(step, File.ReadAllText(step).Replace("    instructions: ./instructions/work.md",
            "    instructions: ./instructions/work.md\n    skills: [guidelines/project-stack, workflow/test-checks, workflow/pr-feedback, workflow/pr-approve, review/repository-health]"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(dashboard, sample);

        // Act
        var (status, text) = await PostAsync(dashboard, "take", new RunnerCall(Clis: ["claude"], ProtocolVersion: RunnerLimits.ProtocolVersion, WaitSeconds: 20, Owners: ["Test"]));
        var sut = JsonSerializer.Deserialize<StepAssignment>(text, BoardJson.Options)!;

        // Assert: nothing in it is a path of the server's machine.
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((sample.Workspace.Id, SampleRepository.Key, SampleRepository.Key, card), (sut.WorkspaceId, sut.Board, sut.HomeBoard, sut.Card));
        Assert.Equal(card, sut.State?.Id);
        Assert.Contains(sut.Files, file => file is { Root: RunnerFile.Version, Path: "board.yaml" });
        Assert.Contains(sut.Files, file => file is { Root: RunnerFile.Version, Path: "steps/work.yaml" });
        var version = sut.Files.Where(f => f.Root == RunnerFile.Version).ToDictionary(f => f.Path);
        foreach (var path in new[] { "guidelines/project-stack/detect.py", "guidelines/python/SKILL.md",
                     "guidelines/dotnet/SKILL.md", "guidelines/csharp-15/SKILL.md", "workflow/test-checks/results.py",
                     "workflow/test-checks/revision.py",
                     "workflow/pr-feedback/review_snapshot.py", "workflow/pr-approve/evidence.py", "review/code-health/measure.py",
                     "review/repository-health/score.py", "review/repository-health/card_repositories.py", "review/repository-health/review_plan.py", "review/repository-health/health_signals.py",
                     "review/repository-health/cohesion.py", "review/repository-health/checks.md",
                     "review/repository-health/requirements.txt" })
        {
            var content = Convert.FromBase64String(version["skills/" + path].Content);
            Assert.Equal(KuggSkills.Defaults().Single(file => file.RelativePath == path).Content, content);
        }
        Assert.Contains(sut.Files, file => file.Root == RunnerFile.Card);
        Assert.All(sut.Files, file => Assert.False(Path.IsPathRooted(file.Path)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Storage", "Regression")]
    public async Task RestartFinishesAnInterruptedFileDeltaAndDoesNotApplyItAgain(bool replacedHost)
    {
        using var sample = await SampleRepository.CreateAsync("binder", null, ("collate", "done"));
        var lease = TimeSpan.FromMinutes(2);
        string card, first, second;
        RunnerCall confirm;
        var head = new string('a', 40);
        await using (var before = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease))
        {
            card = await NewCardAsync(before, sample);
            var (_, text) = await PostAsync(before, "take", new RunnerCall(Clis: ["claude"], Owners: ["Test"], ProtocolVersion: RunnerLimits.ProtocolVersion, WaitSeconds: 20));
            var taken = JsonSerializer.Deserialize<StepAssignment>(text, BoardJson.Options)!;
            var state = taken.State!;
            state.Steps.Add(new() { AttemptId = Guid.NewGuid(), Step = "binder", Status = StepStatus.Done, CostUsd = 0.25m });
            var report = new RunnerCall(Assignment: taken.Assignment, LeaseId: taken.LeaseId, PublishedHead: head,
                Results: [new("binder", "completed", "Bound")], State: state,
                Files: [new(RunnerFile.Card, "first.md", Convert.ToBase64String("first"u8)),
                        new(RunnerFile.Card, "second.md", Convert.ToBase64String("second"u8))]);
            Assert.Equal(HttpStatusCode.OK, (await PostAsync(before, "prepare", report)).Status);
            Assert.Equal(HttpStatusCode.OK, (await PostAsync(before, "prepare", report)).Status);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(before, "prepare", report with { Files = [] })).Status);
            confirm = new(Assignment: taken.Assignment, LeaseId: taken.LeaseId, PublishedHead: head, Results: []);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(before, "report", confirm with { Files = [] })).Status);
            first = Path.Combine(sample.Store.JobDirectory(card), "first.md");
            second = Path.Combine(sample.Store.JobDirectory(card), "second.md");
            // A nonempty directory blocks only the second write, after the first reached disk.
            Directory.CreateDirectory(second);
            var obstacle = Path.Combine(second, "keep");
            File.WriteAllText(obstacle, "blocked");
            await Assert.ThrowsAsync<IOException>(() => before.Server.Queue.ReportAsync(taken.Assignment, taken.LeaseId, confirm, TestContext.Current.CancellationToken));
            Assert.Equal("first", File.ReadAllText(first));
            Assert.Null(sample.Card(card).PublishedHead);
            Assert.Empty(sample.Card(card).Steps);
            File.Delete(obstacle);
            Directory.Delete(second);
        }

        if (replacedHost)
            sample.Store.Board.UpdateJob(card, job => job.Owner = new(1, DateTime.UtcNow, "old-container"));
        await using var after = await McpDashboard.StartAsync(sample.Repo, runnerLease: lease);
        Assert.False(sample.Card(card).StoppedByOwner);
        var job = await UntilAsync(sample, card, job => job.Ended != null && job.Owner == null);
        Assert.Equal("done", job.Stage);
        Assert.Equal(head, job.PublishedHead);
        Assert.Equal(0.25m, Assert.Single(job.Steps).CostUsd);
        Assert.Equal("second", File.ReadAllText(second));
        File.WriteAllText(first, "later work");
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(after, "report", confirm)).Status);
        Assert.Equal("later work", File.ReadAllText(first));
        Assert.Empty(Directory.GetFiles(sample.Store.StateDirectory, "delivery-*.json"));
        Assert.Empty(Directory.GetFiles(sample.Store.StateDirectory, "publish-*.json"));
    }

    [Fact]
    public async Task Report_BringsTheCardAndItsFilesToTheServer_When_TheRunnerWorksInAnotherFolder()
    {
        // Arrange: a runner in a Kugg folder of its own took the step and made the card's title.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(dashboard, sample);
        var (_, text) = await PostAsync(dashboard, "take", new RunnerCall(Clis: ["claude"], ProtocolVersion: RunnerLimits.ProtocolVersion, WaitSeconds: 20, Owners: ["Test"]));
        var taken = JsonSerializer.Deserialize<StepAssignment>(text, BoardJson.Options)!;
        var state = taken.State!;
        var worktree = sample.Card(card).Worktree;
        (state.Title, state.Worktree) = ("A greeting for the front page", "/somewhere/on/the/runner");
        RunnerCall Report(params RunnerFile[] files) => new(Assignment: taken.Assignment, LeaseId: taken.LeaseId, State: state, Files: files,
            Results: [new("code", "completed", "Hello.\n")], Home: "another-machine:/home/runner/Kugg");

        // Act: a file that would land outside the card's folder is refused, and the step still waits.
        var outside = await PostAsync(dashboard, "report", Report(new RunnerFile(RunnerFile.Card, "../../escaped.md", Convert.ToBase64String("x"u8))));
        var accepted = await PostAsync(dashboard, "report", Report(new RunnerFile(RunnerFile.Card, "visit-1/code.md", Convert.ToBase64String("Hello.\n"u8))));
        var job = await UntilAsync(sample, card, j => j.Ended != null);

        // Assert: the server has the runner's title and file, and keeps its own worktree path.
        Assert.Equal(HttpStatusCode.BadRequest, outside.Status);
        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        Assert.Equal(("done", "A greeting for the front page", worktree), (job.Stage, job.Title, job.Worktree));
        Assert.Equal("Hello.\n", File.ReadAllText(Path.Combine(sample.Store.JobDirectory(card), "visit-1", "code.md")));
        Assert.False(File.Exists(Path.Combine(sample.Store.StateDirectory, "escaped.md")));
    }

    [Fact]
    public async Task Runner_PicksUpCardImmediately_WhenCheckoutIsRememberedWhilePolling()
    {
        // Arrange: a custom factory whose board knows repo A, and a separate checkout B registered only after the runner is already polling.
        using var sample = await SampleRepository.CreateAsync(("analyze", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var other = Path.Combine(sample.Root, "other-service");
        Directory.CreateDirectory(other);
        var remoteUrl = "https://dev.azure.com/unSquared/DemoProject/_git/other-service";
        foreach (var cmd in new[] { "init -b main", "config user.name Test", "config user.email test@example.com", $"remote add origin {remoteUrl}" })
            Assert.True((await git.RunAsync(other, cmd, token)).Succeeded);
        await File.WriteAllTextAsync(Path.Combine(other, "README.md"), "# Other\n", token);
        Assert.True((await git.RunAsync(other, "add .", token)).Succeeded);
        Assert.True((await git.RunAsync(other, "commit -m init", token)).Succeeded);

        await TestWorkspace.RedirectOriginAsync(other, remoteUrl);
        WorkspaceRepos.AttachRunner(sample.Workspace, RepoAddress.Normalize(remoteUrl));

        var registryDir = Path.Combine(sample.Root, "runner-home");
        Directory.CreateDirectory(registryDir);
        var registryPath = Path.Combine(registryDir, "repos.json");

        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var created = await dashboard.Client.CallToolAsync("create_card",
            new Dictionary<string, object?> { ["board"] = sample.BoardId, ["request"] = "Inspect other service", ["cli"] = "claude", ["repo"] = remoteUrl, ["startedBy"] = "Test" },
            cancellationToken: token);
        var createdText = ((ModelContextProtocol.Protocol.TextContentBlock)created.Content.Single()).Text;
        Assert.True(created.IsError != true, createdText);
        var cardId = JsonDocument.Parse(createdText).RootElement.GetProperty("card").GetString()!;

        var agent = new ScriptedAgent(("Inspected.\n", "completed"));
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var runner = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => agent, Clis = ["claude"], RegistryPath = registryPath, PulseEvery = TimeSpan.FromMilliseconds(100),
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var running = runner.RunAsync(stop.Token);
        try
        {
            // Give the runner a moment to enter its idle long-poll without knowing about `other`.
            await Task.Delay(300, token);
            Assert.Empty(agent.Worktrees);

            // Act: register `other` dynamically in repos.json while the runner is already polling — no restart.
            RepoRegistry.Remember(other, registryPath);

            // Assert: the runner wakes from its long-poll and completes the card in `other`.
            var store = CardStore.Runtime(sample.Workspace.Folder, SampleRepository.Key);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            while (store.Board.Find(cardId)?.Ended == null) await Task.Delay(50, limit.Token);
            var job = store.Board.Find(cardId)!;
            Assert.Equal("done", job.Stage);
            Assert.Single(agent.Worktrees);
        }
        finally
        {
            stop.Cancel();
            try { await running; } catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task RepoRegistry_Remember_IsIdempotent_And_DoesNotJoinAWorkspace()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var other = Path.Combine(sample.Root, "standalone");
        Directory.CreateDirectory(other);
        Assert.True((await git.RunAsync(other, "init -b main", token)).Succeeded);
        Assert.True((await git.RunAsync(other, "remote add origin https://dev.azure.com/unSquared/Store/_git/standalone", token)).Succeeded);
        var registryPath = Path.Combine(sample.Root, "reg", "repos.json");

        var first = RepoRegistry.Remember(other, registryPath);
        var second = RepoRegistry.Remember(other, registryPath);

        Assert.Equal(first, second);
        Assert.Single(RepoRegistry.All(registryPath));
        Assert.Equal("dev.azure.com/unsquared/store/_git/standalone", first.Address);
        Assert.Null(WorkspaceRepos.WorkspaceOf(other));
    }

    [Fact]
    public async Task CardWorktree_IsNeverRegisteredAsACheckout_WhenKuggStartsInsideIt()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        await git.RunAsync(sample.Repo, "remote remove origin", token);
        Assert.True((await git.RunAsync(sample.Repo, "remote add origin https://example.test/pond/heron.git", token)).Succeeded);
        WorkspaceRepos.Add(sample.Workspace, sample.Repo);
        var identity = WorkspaceRepo.At(sample.Repo).Identity;
        var worktree = Path.Combine(KuggHome.CardWorktrees, Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Assert.True((await git.EnsureWorktreeAsync(sample.Repo, worktree, "workspace/pond/001-heron", "main", token)).Succeeded);
            // The worktree answers to the repository's address, exactly as the real checkout does.
            Assert.Equal(identity, WorkspaceRepo.At(worktree).Identity);

            // An agent CLI running a step starts Kugg with the worktree as its repository.
            Kugg.Cli.Features.LocalServer.KuggLocalHost.TryRegisterRepo(worktree);
            Kugg.Cli.Features.LocalServer.KuggLocalHost.TryRegisterRepo(Path.Combine(worktree, "."));

            Assert.Throws<InvalidOperationException>(() => WorkspaceRepos.Add(sample.Workspace, worktree));
            Assert.Throws<InvalidOperationException>(() => RepoRegistry.Remember(worktree, Path.Combine(sample.Root, "reg", "repos.json")));
            Assert.True(KuggHome.IsCardWorktree(Path.Combine(worktree, "src")));
            Assert.False(KuggHome.IsCardWorktree(sample.Repo));
            Assert.False(KuggHome.IsCardWorktree(KuggHome.CardWorktrees));
            // The next step still finds the checkout the card started from.
            Assert.Equal(sample.Repo, WorkspaceRepos.CheckoutOf(sample.Workspace, identity));
            Assert.DoesNotContain(RepoRegistry.All(), repo => KuggHome.IsCardWorktree(repo.Path));
            Assert.Null(WorkspaceRepos.WorkspaceOf(worktree));
        }
        finally
        {
            await git.RunAsync(sample.Repo, $"worktree remove --force \"{worktree}\"", CancellationToken.None);
        }
    }

    [Fact]
    public async Task PrepareAsync_AllowsUnfinishedWorkForWriteStepAndRejectsForReadOnlyOrDivergedOrigin()
    {
        using var sample = await SampleRepository.CreateAsync(("craft", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        async Task<string> Run(string dir, string args)
        {
            var result = await git.RunAsync(dir, args, token);
            Assert.True(result.Succeeded, result.Combined);
            return result.Output.Trim();
        }
        await Run(sample.Root, "clone --bare repo origin.git");
        await Run(sample.Repo, $"remote add origin \"{Path.Combine(sample.Root, "origin.git")}\"");
        var card = new Card
        {
            Id = "201", Title = "Resume dirty tree", Branch = "workspace/sample/201",
            Base = await Run(sample.Repo, "branch --show-current"), Worktree = Path.Combine(sample.Root, "wt-201")
        };
        var sync = new RunnerBranch(git);
        var start = Assert.IsType<string>(await sync.PrepareAsync(sample.Repo, card, token, allowUnfinishedWork: true));
        var partial = Path.Combine(card.Worktree, "partial.txt");
        File.WriteAllText(partial, "written before timeout");

        // A read-only step refuses dirty work and names the worktree path.
        var roError = await Assert.ThrowsAsync<IOException>(() => sync.PrepareAsync(sample.Repo, card, token, allowUnfinishedWork: false));
        Assert.Contains(card.Worktree, roError.Message);

        // A resumed write step keeps the unfinished files and can commit and publish them.
        Assert.Equal(start, await sync.PrepareAsync(sample.Repo, card, token, allowUnfinishedWork: true));
        Assert.Equal("written before timeout", File.ReadAllText(partial));
        await Run(card.Worktree, "add partial.txt");
        await Run(card.Worktree, "commit -m partial");

        // Local unpushed commit on top of start is also preserved on another resume before publication.
        Assert.Equal(start, await sync.PrepareAsync(sample.Repo, card, token, allowUnfinishedWork: true));
        var head = Assert.IsType<string>(await sync.StageAsync(sample.Repo, card, start, "craft-1", token));
        await sync.PublishAsync(sample.Repo, card, "craft-1", head, token);
        card.PublishedHead = head;

        // If origin moves ahead while the worktree has uncommitted changes, even a write step refuses.
        File.WriteAllText(partial, "stale edit");
        await Run(sample.Repo, "commit --allow-empty -m moved-origin");
        await Run(sample.Repo, $"push --force origin HEAD:refs/heads/{card.Branch}");
        card.PublishedHead = await Run(sample.Repo, "rev-parse HEAD");
        var diverged = await Assert.ThrowsAsync<IOException>(() => sync.PrepareAsync(sample.Repo, card, token, allowUnfinishedWork: true));
        Assert.Contains(card.Worktree, diverged.Message);
    }

    private sealed class TimeoutThenFinishAgent(GitCli git) : IAgentRunner
    {
        private int _calls;
        public string Tool => "claude";
        public string? SecondPrompt { get; private set; }
        public bool SawPartialOnResume { get; private set; }

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken)
        {
            var call = Interlocked.Increment(ref _calls);
            var partial = Path.Combine(options.WorkingDirectory, "draft.txt");
            if (call == 1)
            {
                await File.WriteAllTextAsync(partial, "almost done", cancellationToken);
                Directory.CreateDirectory(Path.GetDirectoryName(options.LogBase)!);
                await File.WriteAllLinesAsync(options.LogBase + ".log", [
                    "[10:56:00] 💬 Simulated timeout while checking the draft",
                    "[10:56:01] ▶ powershell: Check the draft",
                    "[10:57:00] ▶ read_powershell",
                    "[10:58:00] ▶ read_powershell",
                ], cancellationToken);
                run.Recent.Add("▶ read_powershell");
                run.DurationMs = 3_600_000;
                run.Status = StepStatus.Timeout;
                flush(run);
                return -1;
            }
            SecondPrompt = await File.ReadAllTextAsync(options.PromptFile, cancellationToken);
            SawPartialOnResume = File.Exists(partial) && await File.ReadAllTextAsync(partial, cancellationToken) == "almost done";
            if (!File.Exists(partial)) await File.WriteAllTextAsync(partial, "fresh draft", cancellationToken);
            Assert.True((await git.RunAsync(options.WorkingDirectory, "add draft.txt", cancellationToken)).Succeeded);
            Assert.True((await git.RunAsync(options.WorkingDirectory, "commit -m finished", cancellationToken)).Succeeded);
            await File.WriteAllTextAsync(options.ReportFile!, "Finished from partial work.\n", cancellationToken);
            await File.WriteAllTextAsync(options.ReportFile! + ".outcome", "completed", cancellationToken);
            return 0;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Storage", "Regression")]
    public async Task CustomWriteStep_ResumesAfterTimeoutWithUnfinishedWorkPreserved(bool paired)
    {
        using var sample = await SampleRepository.CreateAsync(("craft", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var remote = Path.Combine(sample.Root, "origin.git");
        foreach (var cmd in new[] { $"clone --bare . \"{remote}\"", $"remote add origin \"{remote}\"" })
            Assert.True((await git.RunAsync(sample.Repo, cmd, token)).Succeeded);
        WorkspaceRepos.Add(sample.Workspace, sample.Repo);
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var agent = new TimeoutThenFinishAgent(git);
        using var http = new HttpClient();
        var key = paired ? RecoveryKey.Generate() : null;
        var sut = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => agent, Clis = ["claude"], RegistryPath = null, ReadRecoveryKey = () => key,
        };

        var card = await NewCardAsync(dashboard, sample, "Build custom craft step");
        Assert.True(await sut.RunOnceAsync(20, token));
        var failed = await UntilAsync(sample, card, j => j.Stage == Stage.Failed);
        Assert.Equal(paired, failed.Recovery != null);
        Assert.False(dashboard.Server.Queue.HasCleanupFor(new(Repositories: [failed.Repo!],
            AcceptCleanups: true, AcceptPendingCleanup: true)));
        Assert.Contains("after 60 min", failed.Note);
        Assert.Contains("💬 Simulated timeout while checking the draft", failed.Note);
        Assert.Contains("▶ powershell: Check the draft", failed.Note);
        Assert.Contains("▶ read_powershell", failed.Note);
        Assert.Contains("draft.txt", failed.Note);

        var resumed = await dashboard.Client.CallToolAsync("resume_card",
            new Dictionary<string, object?> { ["board"] = sample.BoardId, ["card"] = card }, cancellationToken: token);
        Assert.True(resumed.IsError != true);

        Assert.True(await sut.RunOnceAsync(20, token));
        var done = await UntilAsync(sample, card, j => j.Ended != null);

        Assert.Equal("done", done.Stage);
        Assert.True(agent.SawPartialOnResume);
        Assert.Contains("Unfinished changes from an earlier interrupted run", agent.SecondPrompt);
        Assert.NotNull(done.PublishedHead);
    }

    [Fact]
    public async Task CustomWriteStep_ResumesAfterBaseAdvancesWithUnfinishedWork()
    {
        using var sample = await SampleRepository.CreateAsync(("craft", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var remote = Path.Combine(sample.Root, "origin.git");
        foreach (var cmd in new[] { $"clone --bare . \"{remote}\"", $"remote add origin \"{remote}\"" })
            Assert.True((await git.RunAsync(sample.Repo, cmd, token)).Succeeded);
        WorkspaceRepos.Add(sample.Workspace, sample.Repo);
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var agent = new TimeoutThenFinishAgent(git);
        using var http = new HttpClient();
        var sut = Runner(dashboard, agent, http);

        var card = await NewCardAsync(dashboard, sample, "Build while main moves");
        Assert.True(await sut.RunOnceAsync(20, token));
        await UntilAsync(sample, card, j => j.Stage == Stage.Failed);

        // Another commit lands on origin/main while the card is paused with unpublished work in its worktree.
        await File.WriteAllTextAsync(Path.Combine(sample.Repo, "upstream.txt"), "newer main\n", token);
        foreach (var cmd in new[] { "add upstream.txt", "commit -m upstream", "push origin main" })
            Assert.True((await git.RunAsync(sample.Repo, cmd, token)).Succeeded);

        var resumed = await dashboard.Client.CallToolAsync("resume_card",
            new Dictionary<string, object?> { ["board"] = sample.BoardId, ["card"] = card, ["instructions"] = "Finish the draft using the updated base." },
            cancellationToken: token);
        Assert.True(resumed.IsError != true);

        Assert.True(await sut.RunOnceAsync(20, token));
        var done = await UntilAsync(sample, card, j => j.Ended != null);

        Assert.Equal("done", done.Stage);
        Assert.True(agent.SawPartialOnResume);
        Assert.Contains("draft.txt", agent.SecondPrompt);
        Assert.Contains("git status", agent.SecondPrompt);
        var instructions = Assert.Single(Directory.GetFiles(sample.Store.JobDirectory(card), "instructions-*.md"));
        Assert.Contains("Finish the draft using the updated base.", File.ReadAllText(instructions));
        Assert.Contains(Path.GetFileName(instructions), agent.SecondPrompt);
        Assert.NotNull(done.PublishedHead);
    }

    [Fact]
    public async Task DiscardUnfinishedWork_ResetsDirtyWorktreeAndRetriesCleanly()
    {
        using var sample = await SampleRepository.CreateAsync(("craft", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var remote = Path.Combine(sample.Root, "origin.git");
        foreach (var cmd in new[] { $"clone --bare . \"{remote}\"", $"remote add origin \"{remote}\"" })
            Assert.True((await git.RunAsync(sample.Repo, cmd, token)).Succeeded);
        WorkspaceRepos.Add(sample.Workspace, sample.Repo);
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var agent = new TimeoutThenFinishAgent(git);
        using var http = new HttpClient();
        var sut = Runner(dashboard, agent, http);

        var card = await NewCardAsync(dashboard, sample, "Reset broken draft");
        Assert.True(await sut.RunOnceAsync(20, token));
        await UntilAsync(sample, card, j => j.Stage == Stage.Failed);

        var resumed = await dashboard.Client.CallToolAsync("resume_card",
            new Dictionary<string, object?>
            {
                ["board"] = sample.BoardId,
                ["card"] = card,
                ["instructions"] = "Start fresh with a small patch.",
                ["discardUnfinishedWork"] = true,
            },
            cancellationToken: token);
        Assert.True(resumed.IsError != true);

        Assert.True(await sut.RunOnceAsync(20, token));
        var done = await UntilAsync(sample, card, j => j.Ended != null);

        Assert.Equal("done", done.Stage);
        Assert.False(agent.SawPartialOnResume);
        Assert.False(done.DiscardUnfinishedWork);
        var instructions = Assert.Single(Directory.GetFiles(sample.Store.JobDirectory(card), "instructions-*.md"));
        Assert.Contains("Start fresh with a small patch.", File.ReadAllText(instructions));
        Assert.Contains(Path.GetFileName(instructions), agent.SecondPrompt);
    }

    [Fact]
    public void FormatUnfinishedWork_SummarizesFilesAndTruncatesBeyondFour()
    {
        Assert.Null(StepDiagnostics.FormatUnfinishedWork(""));
        Assert.Equal("Unfinished work in worktree (1 file: Alpha.cs).", StepDiagnostics.FormatUnfinishedWork(" M src/Alpha.cs\n"));
        var many = StepDiagnostics.FormatUnfinishedWork(" M a/One.cs\n?? b/Two.cs\nR  old/X.cs -> c/Three.cs\n M d/Four.cs\n M e/Five.cs\n");
        Assert.Equal("Unfinished work in worktree (5 files: One.cs, Two.cs, Three.cs, Four.cs, +1 more).", many);
    }

    [Fact]
    public async Task RecoverySurvivesADeadWorkerAndServerRestartAndContinuesInAnotherClone()
    {
        using var sample = await SampleRepository.CreateAsync(("fold", "inspect"), ("inspect", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var remote = Path.Combine(sample.Root, "origin.git");
        var second = Path.Combine(sample.Root, "second");
        foreach (var cmd in new[] { $"clone --bare . \"{remote}\"", $"remote add origin \"{remote}\"", $"clone \"{remote}\" \"{second}\"" })
            Assert.True((await git.RunAsync(sample.Repo, cmd, token)).Succeeded);
        foreach (var cmd in new[] { "config user.name Test", "config user.email test@example.com" })
            Assert.True((await git.RunAsync(second, cmd, token)).Succeeded);
        WorkspaceRepos.Add(sample.Workspace, sample.Repo);
        var key = RecoveryKey.Generate();
        using var http = new HttpClient();
        var clock = new ManualClock();
        RemoteRunner Worker(McpDashboard server, string repo, IAgentRunner agent, RecoveryKey? recovery) =>
            new(http, server.Server.Url, new ProcessRunner(), NullLogger.Instance)
            {
                Agents = _ => agent, Clis = ["claude"], RegistryPath = null, Checkouts = [repo],
                Home = repo == second ? "laptop-b:/home/user/Kugg" : RunnerLimits.HomeOf(KuggHome.Directory),
                PulseEvery = TimeSpan.FromMilliseconds(100), ReadRecoveryKey = () => recovery,
                FirstRecoveryAfter = TimeSpan.FromMilliseconds(150), RecoveryEvery = TimeSpan.FromMilliseconds(350),
            };

        string card;
        RecoveryPoint point;
        StepLease old;
        var firstAgent = new ScriptedAgent(("Should be interrupted", "completed"))
        {
            OnWorktree = async (tree, ct) =>
            {
                await File.WriteAllTextAsync(Path.Combine(tree, "swish.txt"), "unfinished draft", ct);
                await File.WriteAllTextAsync(Path.Combine(tree, ".env"), "never transmit", ct);
                await Task.Delay(Timeout.Infinite, ct);
            }
        };
        // Restart the queue with its original URL, as on a stable ingress.
        int port;
        await using (var before = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(10), runnerClock: clock))
        {
            port = new Uri(before.Server.Url).Port;
            card = await NewCardAsync(before, sample, "A travelling draft");
            using var unplug = CancellationTokenSource.CreateLinkedTokenSource(token);
            var task = Worker(before, sample.Repo, firstAgent, key).RunOnceAsync(10, unplug.Token);
            var saved = await UntilAsync(sample, card, job => job.Recovery != null || job.RecoveryStatus == "skipped" || job.Stage == "failed");
            Assert.True(saved.Recovery != null, saved.Note ?? saved.RecoveryStatus);
            var firstPoint = saved.Recovery;
            await File.AppendAllTextAsync(Path.Combine(Assert.Single(firstAgent.Worktrees), "swish.txt"), " plus edits", token);
            saved = await UntilAsync(sample, card, job => job.Recovery != null && job.Recovery.Id != firstPoint.Id);
            old = saved.Assignment!;
            point = saved.Recovery!;
            Assert.True(old.RecoverySequence >= 2);
            var duplicate = await PostAsync(before, "recovery", new RunnerCall(Assignment: old.Id, LeaseId: old.LeaseId,
                Home: RunnerLimits.HomeOf(KuggHome.Directory), RecoveryKeyId: key.Id, RecoveryStatus: "skipped",
                RecoverySequence: old.RecoverySequence - 1));
            Assert.Equal(HttpStatusCode.Conflict, duplicate.Status);
            await unplug.CancelAsync();
            try { await task; } catch (OperationCanceledException) { }
            Assert.Empty((await git.RunAsync(remote, "branch --list workspace/*", token)).Output);
            Assert.Null(saved.PublishedHead);
            var boards = await http.GetStringAsync(before.Server.Url + "api/boards", token);
            Assert.DoesNotContain("ciphertext", boards, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("unfinished draft", boards);
            Assert.DoesNotContain(key.Export(), boards);
        }
        // The base can advance while A is gone. B must still apply the patch to its exact source.
        Assert.True((await git.RunAsync(sample.Repo, "commit --allow-empty -m advance", token)).Succeeded);
        Assert.True((await git.RunAsync(sample.Repo, "push origin HEAD", token)).Succeeded);
        clock.Advance(TimeSpan.FromMinutes(11));
        // Two clones of one origin occupy the same workspace slot in this single-process fixture.
        sample.ForgetCheckout();
        WorkspaceRepos.Add(sample.Workspace, second);
        await using var after = await McpDashboard.StartAsync(second, runnerLease: TimeSpan.FromMinutes(10), runnerClock: clock, port: port);
        await UntilAsync(sample, card, _ => after.Server.Queue.Snapshot().QueuedSteps.Count == 1);
        var stale = await PostAsync(after, "recovery", new RunnerCall(Assignment: old.Id, LeaseId: old.LeaseId,
            Home: RunnerLimits.HomeOf(KuggHome.Directory), RecoveryKeyId: key.Id, RecoveryStatus: "skipped", RecoverySequence: old.RecoverySequence + 1));
        Assert.Equal(HttpStatusCode.Conflict, stale.Status);
        Assert.False(await Worker(after, second, firstAgent, null).RunOnceAsync(0, token));
        Assert.False(await Worker(after, second, firstAgent, RecoveryKey.Generate()).RunOnceAsync(0, token));
        var rescue = new ScriptedAgent(("Rescued", "completed"))
        {
            OnWorktree = async (tree, ct) =>
            {
                Assert.NotEqual(Assert.Single(firstAgent.Worktrees), tree);
                Assert.Equal(point.BaseHead, (await git.RunAsync(tree, "rev-parse HEAD", ct)).Output);
                Assert.Equal("unfinished draft plus edits", await File.ReadAllTextAsync(Path.Combine(tree, "swish.txt"), ct));
                Assert.False(File.Exists(Path.Combine(tree, ".env")));
                Assert.True((await git.RunAsync(tree, "add swish.txt", ct)).Succeeded);
                Assert.True((await git.RunAsync(tree, "commit -m rescued", ct)).Succeeded);
            }
        };
        Assert.True(await Worker(after, second, rescue, key).RunOnceAsync(10, token));
        var job = await UntilAsync(sample, card, j => j.Stage is "inspect" or "failed");
        Assert.True(job.Stage == "inspect", job.Note);
        Assert.Null(job.Recovery);
        Assert.False(File.Exists(Path.Combine(KuggHome.Directory, "recovery-points", $"{point.Id:N}.json")));
        Assert.Equal("unfinished draft plus edits", (await git.RunAsync(remote, $"show {job.PublishedHead}:swish.txt", token)).Output);
        TestWorkspace.DeleteDirectory(Assert.Single(firstAgent.Worktrees));
    }

    private sealed class ManualClock : TimeProvider
    {
        private long ticks = DateTimeOffset.UtcNow.UtcTicks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
        public void Advance(TimeSpan span) => Interlocked.Add(ref ticks, span.Ticks);
    }
}
