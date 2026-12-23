using System.Net;
using System.Text;
using System.Text.Json;
using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Features.Mcp;
using Kugg.Cli.Infrastructure.Client;

namespace Kugg.UnitTests.Features.Mcp;

public sealed class CliBridgeTests : CliTestHome
{
    [Fact]
    public async Task ToolCallsAreNeverReplayedAfterAnUncertainDelivery()
    {
        var calls = 0;
        using var http = new HttpClient(new StubHttpHandler(_ =>
        {
            calls++;
            throw new HttpRequestException("lost acknowledgement");
        }));
        var bridge = new McpStdioBridge(() => "http://127.0.0.1:5171/", (_, _) => Task.FromResult(true), http);
        var response = await bridge.ForwardMessageAsync("""{"id":7,"method":"tools/call","params":{"name":"create_card"}}""",
            TextWriter.Null, TestContext.Current.CancellationToken);
        Assert.Single(response);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task BridgeContinuesAfterTimeoutAndForwardsPingAndCancellationDuringAToolCall()
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new StubHttpHandler(async (request, token) =>
        {
            var body = await request.Content!.ReadAsStringAsync(token);
            if (body.Contains("tools/list")) throw new TaskCanceledException("timeout");
            if (body.Contains("notifications/cancelled"))
            {
                cancelled.SetResult();
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }
            if (body.Contains("ping")) ping.SetResult();
            if (body.Contains("tools/call"))
                await Task.WhenAll(ping.Task, cancelled.Task).WaitAsync(TimeSpan.FromSeconds(4), token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }));
        var bridge = new McpStdioBridge(() => "https://example.test/", (_, _) => Task.FromResult(true), http);
        using var output = new StringWriter();
        await bridge.RunAsync(new StringReader("""
            {"id":1,"method":"tools/list"}
            {"id":2,"method":"tools/call","params":{"name":"wait_card"}}
            {"id":3,"method":"ping"}
            {"method":"notifications/cancelled","params":{"requestId":2}}
            """), output, TextWriter.Null, TestContext.Current.CancellationToken);
        var messages = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line).RootElement).ToDictionary(m => m.GetProperty("id").GetInt32());
        Assert.True(messages[1].TryGetProperty("error", out _));
        Assert.Equal("tools/call", messages[2].GetProperty("method").GetString());
        Assert.Equal("ping", messages[3].GetProperty("method").GetString());
    }

    [Fact]
    public async Task Mcp_stdio_bridge_autostarts_local_server_parses_sse_and_retries_on_disconnect()
    {
        var startCalls = 0;
        var postCalls = 0;
        var retriedHadStaleSession = false;
        var handler = new StubHttpHandler(async (req, token) =>
        {
            postCalls++;
            if (postCalls == 2)
                throw new HttpRequestException("simulated local restart");
            if (postCalls == 3 && req.Headers.Contains("Mcp-Session-Id"))
                retriedHadStaleSession = true;

            if (postCalls == 1) return InitializedSession();

            // Notification returns 202 Accepted (must produce no stdout line)
            var body = await req.Content!.ReadAsStringAsync(token);
            if (body.Contains("notifications/initialized", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.Accepted);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"jsonrpc":"2.0","id":2,"result":{"recovered":true}}""", Encoding.UTF8, "application/json"),
            };
        });

        using var http = new HttpClient(handler);
        var bridge = new McpStdioBridge(
            resolveServerUrl: () => "http://127.0.0.1:5171/",
            ensureLocalServer: (_, _) => { startCalls++; return Task.FromResult(true); },
            httpClient: http);

        var input = new StringReader(
            """
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}
            {"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}
            {"jsonrpc":"2.0","method":"notifications/initialized","params":{}}
            """);
        var output = new StringWriter();
        var error = new StringWriter();

        var exit = await bridge.RunAsync(input, output, error, TestContext.Current.CancellationToken);
        Assert.Equal(0, exit);
        Assert.Equal(2, startCalls); // initial auto-start + transparent recovery after simulated disconnect
        Assert.False(retriedHadStaleSession); // stale session ID must be cleared before retrying against restarted local server

        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(2, lines.Length); // notification produced zero output lines
        using var r1 = JsonDocument.Parse(lines[0]);
        Assert.True(r1.RootElement.GetProperty("result").GetProperty("ok").GetBoolean());
        using var r2 = JsonDocument.Parse(lines[1]);
        Assert.True(r2.RootElement.GetProperty("result").GetProperty("recovered").GetBoolean());
    }

    private static HttpResponseMessage InitializedSession()
    {
        var sse = "event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"ok\":true}}\n\n";
        var resp = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(sse, Encoding.UTF8, "text/event-stream"),
        };
        resp.Headers.TryAddWithoutValidation("Mcp-Session-Id", "sess-42");
        return resp;
    }

    [Fact]
    public async Task OpenBridgeFollowsSavedDashboardWithoutSharingSessionIds()
    {
        var endpoints = new List<string>();
        var launches = 0;
        using var http = new HttpClient(new StubHttpHandler(request =>
        {
            Assert.False(request.Headers.Contains("Mcp-Session-Id"));
            endpoints.Add(request.RequestUri!.AbsoluteUri);
            var reply = new HttpResponseMessage(HttpStatusCode.Accepted);
            reply.Headers.Add("Mcp-Session-Id", "old-session");
            return reply;
        }));
        var bridge = new McpStdioBridge(() => KuggConfig.Load(Home).ResolveServerUrl(),
            (_, _) => { launches++; return Task.FromResult(true); }, http);
        foreach (var target in new[] { "local", "https://kugg.example.internal", "local" })
        {
            KuggConfig.Save(KuggConfig.Load(Home).WithTarget(target), Home);
            await bridge.ForwardMessageAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""",
                TextWriter.Null, TestContext.Current.CancellationToken);
        }
        Assert.Equal(2, launches);
        Assert.Equal(["http://127.0.0.1:5171/mcp", "https://kugg.example.internal/mcp", "http://127.0.0.1:5171/mcp"], endpoints);
    }

    [Fact]
    public async Task Bridge_AnswersWithTheFileToRepair_When_TheSavedServerCannotBeRead()
    {
        // Arrange
        Directory.CreateDirectory(KuggConfig.DirectoryFor(Home));
        File.WriteAllText(KuggConfig.FilePathFor(Home), "{");
        var launches = 0;
        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Accepted)));
        var sut = new McpStdioBridge(() => KuggConfig.Load(Home).ResolveServerUrl(),
            (_, _) => { launches++; return Task.FromResult(true); }, http);

        // Act
        var responses = await sut.ForwardMessageAsync("""{"jsonrpc":"2.0","id":7,"method":"tools/list","params":{}}""",
            TextWriter.Null, TestContext.Current.CancellationToken);

        // Assert: no local server starts in place of the saved one.
        using var reply = JsonDocument.Parse(Assert.Single(responses));
        Assert.Contains(KuggConfig.FilePathFor(Home), reply.RootElement.GetProperty("error").GetProperty("message").GetString());
        Assert.Equal(0, launches);
    }

    [Fact]
    public async Task Mcp_stdio_bridge_returns_jsonrpc_error_when_remote_server_unreachable()
    {
        var handler = new StubHttpHandler(_ => throw new HttpRequestException("connection refused"));
        using var http = new HttpClient(handler);
        var ensureCalled = false;
        var bridge = new McpStdioBridge(
            resolveServerUrl: () => "https://kugg.remote.invalid/",
            ensureLocalServer: (_, _) => { ensureCalled = true; return Task.FromResult(true); },
            httpClient: http);

        var responses = await bridge.ForwardMessageAsync(
            """{"jsonrpc":"2.0","id":7,"method":"tools/list","params":{}}""",
            new StringWriter(),
            TestContext.Current.CancellationToken);

        Assert.False(ensureCalled); // remote URLs must never try to spawn local kugg serve
        Assert.Single(responses);
        using var doc = JsonDocument.Parse(responses[0]);
        Assert.Equal(7, doc.RootElement.GetProperty("id").GetInt32());
        Assert.Equal(-32000, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Contains("kugg connect local", doc.RootElement.GetProperty("error").GetProperty("message").GetString());
    }

    private const string MultiLineSse = "event: message\ndata: {\"jsonrpc\":\"2.0\",\ndata: \"id\":9,\"result\":{\"ok\":true}}\n\n";

    [Fact]
    public void EventStreamJoinsMultilineJson()
    {
        var extracted = SseJsonParser.ExtractJsonLines(MultiLineSse);
        Assert.Single(extracted);
        using var doc = JsonDocument.Parse(extracted[0]);
        Assert.Equal(9, doc.RootElement.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task OneMultilineEventWritesOneCompleteJsonResponseToStdout()
    {
        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(MultiLineSse, Encoding.UTF8, "text/event-stream")
        }));
        var bridge = new McpStdioBridge(() => "https://example.test", (_, _) => Task.FromResult(true), http);
        using var output = new StringWriter();
        await bridge.RunAsync(new StringReader("""{"id":9,"method":"tools/call"}"""), output,
            TextWriter.Null, TestContext.Current.CancellationToken);
        using var lines = new StringReader(output.ToString());
        using var json = JsonDocument.Parse(lines.ReadLine()!);
        Assert.Equal(9, json.RootElement.GetProperty("id").GetInt32());
        Assert.True(json.RootElement.GetProperty("result").GetProperty("ok").GetBoolean());
        Assert.Null(lines.ReadLine());
    }

    [Fact]
    public async Task McpStdioBridge_streams_sse_progress_notifications_before_final_response()
    {
        var firstNotificationEmitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFinal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var http = new HttpClient(new StubHttpHandler(_ =>
        {
            var content = new StreamingSseContent(async writer =>
            {
                await writer.WriteAsync("event: message\ndata: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\",\"params\":{\"progressToken\":\"t1\",\"progress\":1,\"message\":\"▸ Build\"}}\n\n");
                await writer.FlushAsync();
                await releaseFinal.Task;
                await writer.WriteAsync("event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":7,\"result\":{\"status\":\"done\"}}\n\n");
                await writer.FlushAsync();
            });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }));

        var bridge = new McpStdioBridge(
            resolveServerUrl: () => "https://kugg.example.com",
            ensureLocalServer: (_, _) => Task.FromResult(true),
            httpClient: http);

        var received = new List<string>();
        using var err = new StringWriter();
        var forwardTask = bridge.ForwardMessageAsync(
            """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"wait_card"}}""",
            err,
            msg =>
            {
                received.Add(msg);
                if (msg.Contains("notifications/progress"))
                    firstNotificationEmitted.TrySetResult();
                return Task.CompletedTask;
            },
            TestContext.Current.CancellationToken);

        // Prove the progress notification was flushed BEFORE the final SSE response was even written.
        await firstNotificationEmitted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Single(received);
        Assert.False(forwardTask.IsCompleted);

        releaseFinal.SetResult();
        await forwardTask;

        Assert.Equal(2, received.Count);
        Assert.Contains("\"id\":7", received[1]);
    }

    private sealed class StreamingSseContent : HttpContent
    {
        private readonly Func<StreamWriter, Task> _produce;

        public StreamingSseContent(Func<StreamWriter, Task> produce)
        {
            _produce = produce;
            Headers.ContentType = new("text/event-stream");
        }

        protected override Task<Stream> CreateContentReadStreamAsync()
        {
            var pipe = new System.IO.Pipelines.Pipe();
            _ = Task.Run(async () =>
            {
                try
                {
                    await using var writer = new StreamWriter(pipe.Writer.AsStream(), Encoding.UTF8, leaveOpen: false);
                    await _produce(writer);
                    await writer.FlushAsync();
                }
                finally
                {
                    await pipe.Writer.CompleteAsync();
                }
            });
            return Task.FromResult(pipe.Reader.AsStream());
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await using var writer = new StreamWriter(stream, Encoding.UTF8, leaveOpen: true);
            await _produce(writer);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
