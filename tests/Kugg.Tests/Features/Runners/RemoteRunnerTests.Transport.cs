using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kugg.Cli.Features.LocalServer;
using Kugg.Dashboard.Features.Runners;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Kugg.Tests.Features.Agents;
using static Kugg.Tests.Features.Runners.RunnerQueueTests;

namespace Kugg.Tests.Features.Runners;

public sealed partial class RemoteRunnerTests
{
    [Fact]
    public async Task HungGitNetworkCommandFailsAndRespectsCallerCancellation()
    {
        using var sample = await SampleRepository.CreateAsync(("draft", "done"));
        var bin = Directory.CreateDirectory(Path.Combine(sample.Root, "bin")).FullName;
        var script = Path.Combine(bin, OperatingSystem.IsWindows() ? "git.cmd" : "git");
        File.WriteAllText(script, OperatingSystem.IsWindows() ? "@echo off\r\nping -n 30 127.0.0.1 >nul\r\n" : "#!/bin/sh\nsleep 30\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var git = new GitCli(ProcessRunner.WithFirstOnPath(bin)) { NetworkTimeout = TimeSpan.FromMilliseconds(250) };
        var result = await git.RunAsync(sample.Repo, "fetch origin", TestContext.Current.CancellationToken);
        Assert.False(result.Succeeded);
        Assert.Contains("timed out", result.Error);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => git.RunAsync(sample.Repo, "push origin", new CancellationToken(true)));
    }

    [Fact]
    public async Task KestrelAcceptsALargeReportButRejectsLargeControlCalls()
    {
        using var sample = await SampleRepository.CreateAsync(("weave", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(server, sample);
        var take = await RunnerAsync(server, "take", new { protocolVersion = RunnerLimits.ProtocolVersion, clis = new[] { "claude" }, owners = new[] { "Test" } });
        Assert.Equal(HttpStatusCode.OK, take.Status);
        var binary = new byte[1024 * 1024 + 1];
        new Random(42).NextBytes(binary);
        var file = new RunnerFile(RunnerFile.Card, "result.bin", Convert.ToBase64String(binary, Base64FormattingOptions.InsertLineBreaks));
        var report = new RunnerCall(Assignment: take.Body.GetProperty("assignment").GetString(),
            LeaseId: take.Body.GetProperty("leaseId").GetString(), Results: [new("code", "completed", "Done")], Files: [file]);
        // Exceed the Kestrel default without storing a 31 MiB report on the card.
        var payload = new byte[31 * 1024 * 1024];
        Array.Fill(payload, (byte)' ');
        JsonSerializer.SerializeToUtf8Bytes(report, BoardJson.Options).CopyTo(payload, 0);
        using var http = new HttpClient { BaseAddress = new Uri(server.Server.Url) };
        http.DefaultRequestHeaders.ExpectContinue = true;
        async Task<HttpStatusCode> Post(string action, int length)
        {
            using var content = new ByteArrayContent(payload, 0, length);
            content.Headers.ContentType = new("application/json");
            using var response = await http.PostAsync("api/runner/" + action, content, TestContext.Current.CancellationToken);
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await Post("take", 2 * 1024 * 1024));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await Post("pulse", 5 * 1024 * 1024));
        Assert.Equal(HttpStatusCode.OK, await Post("report", payload.Length));
        Assert.Equal("done", (await UntilAsync(sample, card, c => c.Ended != null)).Stage);
        Assert.Equal(binary, File.ReadAllBytes(Path.Combine(sample.Store.JobDirectory(card), "result.bin")));
    }

    [Fact]
    public async Task BusyUploadsRejectBeforeReadingButAllowPulsesAndSmallReportsAndReleaseOnCancellation()
    {
        static HttpRequest Request(Stream body, int size)
        {
            var request = new DefaultHttpContext().Request;
            request.Method = HttpMethods.Post;
            request.Body = body;
            request.ContentLength = size;
            return request;
        }

        using var sample = await SampleRepository.CreateAsync(("outline", "done"));
        var api = new RunnerApi(new RunnerQueue(cleanupDirectory: Path.Combine(sample.Root, "cleanups")));
        var token = TestContext.Current.CancellationToken;
        var pipe = new Pipe();
        await using var waiting = pipe.Reader.AsStream();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var uploading = api.ReportAsync(Request(waiting, RunnerLimits.MaxTransferBytes), stop.Token);
        Assert.False(uploading.IsCompleted);
        try
        {
            using var next = new MemoryStream("{}"u8.ToArray());
            var request = Request(next, 2 * 1024 * 1024);
            Assert.Equal(429, (await api.PrepareAsync(request, token)).Item1);
            Assert.Equal("2", request.HttpContext.Response.Headers.RetryAfter.ToString());
            Assert.Equal(0, next.Position);
            using var small = new MemoryStream("""{"assignment":"missing","leaseId":"expired","error":"test"}"""u8.ToArray());
            using var pulse = new MemoryStream("""{"assignment":"missing","leaseId":"expired"}"""u8.ToArray());
            using var poll = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { protocolVersion = RunnerLimits.ProtocolVersion, waitSeconds = 0 }));
            // The queue checked the leases and serviced a poll while the large reader was blocked.
            Assert.Equal(409, (await api.ReportAsync(Request(small, (int)small.Length), token)).Item1);
            Assert.Equal(409, (await api.PulseAsync(Request(pulse, (int)pulse.Length), token)).Item1);
            Assert.Equal(204, (await api.TakeAsync(Request(poll, (int)poll.Length), token)).Item1);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => uploading);
        }
        finally
        {
            await pipe.Writer.CompleteAsync();
        }
        using var retry = new MemoryStream("{}"u8.ToArray());
        Assert.Equal(400, (await api.ReportAsync(Request(retry, RunnerLimits.MaxTransferBytes), token)).Item1);
    }

    [Fact]
    public async Task MoreThan512LongPollsLeaveControlRequestsAvailable()
    {
        static HttpRequest Request(RunnerCall call)
        {
            var request = new DefaultHttpContext().Request;
            request.Method = HttpMethods.Post;
            request.Body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(call, BoardJson.Options));
            request.ContentLength = request.Body.Length;
            return request;
        }

        using var sample = await SampleRepository.CreateAsync(("outline", "done"));
        var api = new RunnerApi(new RunnerQueue(cleanupDirectory: Path.Combine(sample.Root, "cleanups")));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var polls = Enumerable.Range(1, 513).Select(i =>
            api.TakeAsync(Request(new(Home: $"runner-{i}", ProtocolVersion: RunnerLimits.ProtocolVersion, WaitSeconds: 30)), stop.Token)).ToArray();
        try
        {
            Assert.All(polls, poll => Assert.False(poll.IsCompleted));
            Assert.Equal(204, (await api.TakeAsync(Request(new(ProtocolVersion: RunnerLimits.ProtocolVersion, WaitSeconds: 0)), stop.Token)).Item1);
            Assert.Equal(200, (await api.CleanupAsync(Request(new()), stop.Token)).Item1);
        }
        finally
        {
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(polls));
        }
    }

    [Fact]
    public void FileBudgetIncludesTheWholeBundleAndEmptyEntries()
    {
        var files = new RunnerFileBudget();
        for (var i = 0; i < 5; i++) files.Charge(RunnerLimits.MaxFileBytes);
        Assert.Throws<InvalidDataException>(() => files.Charge(1));
        var empty = new RunnerFileBudget();
        for (var i = 0; i < RunnerLimits.MaxFiles; i++) empty.Charge(0);
        Assert.Throws<InvalidDataException>(() => empty.Charge(0));
    }

    private sealed class LatePulseFailure() : DelegatingHandler(new HttpClientHandler())
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri?.AbsolutePath == "/api/runner/pulse")
            {
                Started.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw new IOException("Connection broke at the end of the step.");
                }
            }
            return await base.SendAsync(request, token);
        }
    }

    [Fact]
    public async Task LatePulseFailureDoesNotReplaceACompletedReport()
    {
        using var sample = await SampleRepository.CreateAsync(("outline", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(server, sample);
        using var fault = new LatePulseFailure();
        using var http = new HttpClient(fault);
        var agent = new ScriptedAgent(("Outlined", "completed"))
        {
            OnWorktree = (_, ct) => fault.Started.Task.WaitAsync(ct),
        };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        Assert.True(await Runner(server, agent, http).RunOnceAsync(10, limit.Token));
        Assert.Single(agent.Worktrees);
        Assert.Equal("done", (await UntilAsync(sample, card, c => c.Ended != null)).Stage);
        Assert.False(File.Exists(Path.Combine(sample.Store.JobDirectory(card), RunnerAuthorization.FileName)));
    }

    private sealed class SlowLink : MemoryStream
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            for (var offset = 0; offset < buffer.Length; offset += 65536)
                await Task.Delay(300, cancellationToken);
            await base.WriteAsync(buffer, cancellationToken);
        }
    }

    private sealed class PacedReport() : DelegatingHandler(new HttpClientHandler())
    {
        internal int Attempts { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri?.AbsolutePath == "/api/runner/report" && ++Attempts == 1)
            {
                using var link = new SlowLink();
                await request.Content!.CopyToAsync(link, token);
                Assert.Equal(request.Content.Headers.ContentLength, link.Length);
            }
            return await base.SendAsync(request, token);
        }
    }

    [Fact]
    public async Task AnAdvancingReportCanTakeLongerThanTheIdleTimeoutWithoutRestarting()
    {
        using var sample = await SampleRepository.CreateAsync(("outline", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(server, sample);
        using var handler = new PacedReport();
        using var http = new HttpClient(handler) { Timeout = RunnerLimits.ClientTimeout };
        var agent = new ScriptedAgent((new string('a', 512 * 1024), "completed"));
        var runner = new RemoteRunner(http, server.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Clis = ["claude"], Agents = _ => agent, RegistryPath = null,
            TransferTimeout = TimeSpan.FromSeconds(2), ReportAgainAfter = TimeSpan.Zero,
        };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        Assert.True(await runner.RunOnceAsync(10, limit.Token));
        Assert.Equal(1, handler.Attempts);
        Assert.Equal("done", (await UntilAsync(sample, card, c => c.Ended != null)).Stage);
    }

    private sealed class RegisterAfterGrant(string path) : DelegatingHandler(new HttpClientHandler())
    {
        private readonly TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Segments.Last() == "cleanup") _wake.TrySetResult();
            var response = await base.SendAsync(request, token);
            if (request.RequestUri.Segments.Last() == "take" && response.StatusCode == HttpStatusCode.OK)
            {
                File.WriteAllText(path, "[]");
                await _wake.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            }
            return response;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PrivateCopyExpiresAfterDeliveryEvenWhenRegistryChangesDuringGrant(bool changeRegistry)
    {
        using var sample = await SampleRepository.CreateAsync(("fold", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var remote = Path.Combine(sample.Root, "origin.git");
        Assert.True((await git.RunAsync(sample.Repo, $"clone --bare . \"{remote}\"", token)).Succeeded);
        Assert.True((await git.RunAsync(sample.Repo, $"remote add origin \"{remote}\"", token)).Succeeded);
        WorkspaceRepos.Add(sample.Workspace, sample.Repo);
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(server, sample);
        var registry = Path.Combine(sample.Root, "registry.json");
        using var http = new HttpClient(changeRegistry ? new RegisterAfterGrant(registry) : new HttpClientHandler());
        var agent = new ScriptedAgent(("Finished", "completed"));
        var runner = new RemoteRunner(http, server.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Clis = ["claude"], Agents = _ => agent, Home = "other:/home/Kugg", RegistryPath = changeRegistry ? registry : null,
        };
        Assert.True(await runner.RunOnceAsync(10, token));
        Assert.Equal("done", (await UntilAsync(sample, card, c => c.Ended != null)).Stage);
        Assert.NotNull(agent.ReportPath);
        Assert.False(File.Exists(agent.ReportPath));
        Assert.Contains(Directory.GetFiles(sample.Store.JobDirectory(card), "*", SearchOption.AllDirectories),
            path => Path.GetFileName(path) == Path.GetFileName(agent.ReportPath));
    }

    private sealed class CleanupWithWork() : DelegatingHandler(new HttpClientHandler())
    {
        internal List<string> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var action = request.RequestUri!.Segments.Last();
            if (action is "take" or "cleanup" or "report") Calls.Add(action);
            if (action == "cleanup") return new(HttpStatusCode.OK) { Content = new StringContent("[]") };
            var response = await base.SendAsync(request, token);
            if (action == "take" && response.StatusCode == HttpStatusCode.OK)
                response.Headers.TryAddWithoutValidation("X-Kugg-Cleanups", "1");
            return response;
        }
    }

    [Fact]
    public async Task CleanupWaitsUntilTheLeasedStepHasReported()
    {
        using var sample = await SampleRepository.CreateAsync(("outline", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        await NewCardAsync(server, sample);
        using var handler = new CleanupWithWork();
        using var http = new HttpClient(handler);
        var runner = Runner(server, new ScriptedAgent(("Outlined", "completed")), http);
        var token = TestContext.Current.CancellationToken;
        Assert.True(await runner.RunOnceAsync(10, token));
        await runner.RunOnceAsync(0, token);
        Assert.Equal(["take", "report", "cleanup", "take"], handler.Calls.Take(4));
    }

    private sealed class UnexpectedReportFault(CancellationTokenSource stopPolling) : DelegatingHandler(new HttpClientHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri?.AbsolutePath != "/api/runner/report") return base.SendAsync(request, token);
            stopPolling.Cancel();
            throw new InvalidOperationException("unexpected failure while reporting");
        }
    }

    [Fact]
    public async Task ConcurrentSlotRecordsUnexpectedFailureDuringShutdown()
    {
        using var sample = await SampleRepository.CreateAsync(("fold", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(server, sample);
        using var stop = new CancellationTokenSource();
        using var log = new RecordingLogger();
        using var http = new HttpClient(new UnexpectedReportFault(stop));
        var runner = Runner(server, new ScriptedAgent(("Finished", "completed")), http, log);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        await runner.RunConcurrentLoopAsync(limit.Token, stop.Token);
        Assert.Contains(log.Entries, entry => entry.Message.Contains(card) &&
            entry.Error is InvalidOperationException { Message: "unexpected failure while reporting" });
    }

    private sealed class FirstReportFault(int status) : DelegatingHandler(new HttpClientHandler())
    {
        internal List<RunnerCall> Reports { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri?.AbsolutePath == "/api/runner/report")
            {
                Reports.Add((await request.Content!.ReadFromJsonAsync<RunnerCall>(BoardJson.Options, token))!);
                if (Reports.Count == 1)
                {
                    if (status == 0) await Task.Delay(Timeout.Infinite, token);
                    return new((HttpStatusCode)status);
                }
            }
            return await base.SendAsync(request, token);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(413)]
    public async Task TimedOutReportIsRetriedButOversizedReportBecomesACompactFailure(int status)
    {
        using var sample = await SampleRepository.CreateAsync(("outline", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await NewCardAsync(server, sample);
        using var fault = new FirstReportFault(status);
        using var http = new HttpClient(fault) { Timeout = Timeout.InfiniteTimeSpan };
        var agent = new ScriptedAgent(("Outlined", "completed"));
        var runner = new RemoteRunner(http, server.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Clis = ["claude"], Agents = _ => agent, RegistryPath = null,
            TransferTimeout = TimeSpan.FromSeconds(2), ReportAgainAfter = TimeSpan.Zero,
        };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        Assert.True(await runner.RunOnceAsync(10, limit.Token));
        Assert.Single(agent.Worktrees);
        Assert.Equal(2, fault.Reports.Count);
        var retry = fault.Reports[1];
        Assert.Equal(fault.Reports[0].LeaseId, retry.LeaseId);
        if (status != 413)
        {
            Assert.Equal(fault.Reports[0].Results, retry.Results);
            Assert.Equal("done", (await UntilAsync(sample, card, c => c.Ended != null)).Stage);
        }
        else
        {
            Assert.Null(retry.State);
            Assert.Null(retry.Files);
            Assert.Null(retry.Results);
            Assert.Contains("transfer limit", retry.Error);
            await UntilAsync(sample, card, c => c.Stage == Stage.Failed);
        }
    }
}
