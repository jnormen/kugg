using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Kugg.Dashboard;
namespace Kugg.Tests;

/// <summary>Kugg.Server as a program of its own, started as a container starts it.</summary>
public sealed class ServerProgramTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("kugg-server-").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public async Task Probe_ExitsWithZero_When_TheServerIsHealthy_And_WithOne_When_NoServerAnswers()
    {
        // Arrange
        var port = FreePort().ToString(CultureInfo.InvariantCulture);
        using var server = Start("--port", port, "--repo", _home);
        try
        {
            await AnswersAsync(server, port);

            // Act
            var healthy = await ProbeAsync(port);
            server.Kill(entireProcessTree: true);
            await server.WaitForExitAsync(TestContext.Current.CancellationToken);
            var gone = await ProbeAsync(port);

            // Assert
            Assert.Equal((0, 1), (healthy, gone));
        }
        finally
        {
            if (!server.HasExited) server.Kill(entireProcessTree: true);
            await server.WaitForExitAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("*.internal")]
    [InlineData("https://kugg.internal")]
    [InlineData("kugg.internal:5171")]
    [InlineData("kugg.internal/other")]
    [InlineData("foo.internal,bar.internal")]
    [InlineData("127.0.0.1")]
    public void IngressRequiresAnExactDnsNameAndSeparateWorkers(string host)
    {
        Assert.False(DashboardServer.ValidIngress(host, true, false));
        Assert.False(DashboardServer.ValidIngress("kugg.internal", true, true));
        Assert.False(DashboardServer.ValidIngress("kugg.internal", false, false));
    }

    [Fact]
    public async Task TlsIngressUsesOneHostForDashboardMcpLiveUpdatesAndRunner()
    {
        const string host = "kugg.example.internal";
        const string origin = "https://" + host;
        var port = FreePort().ToString(CultureInfo.InvariantCulture);
        var token = TestContext.Current.CancellationToken;
        using var server = StartWithIngress(host, "--port", port, "--runners", "--any-address", "--repo", _home);
        using var http = new HttpClient { BaseAddress = new Uri($"http://localhost:{port}/") };
        async Task<HttpStatusCode> Send(string path, string? from = null, string? body = null, string authority = host)
        {
            using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, path);
            request.Headers.Host = authority;
            request.Headers.Add("X-Forwarded-Host", host);
            request.Headers.Add("X-Forwarded-Proto", "https");
            request.Headers.Add(DashboardServer.StopHeader, path == "api/stop" ? "stop" : "workspace");
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            if (from != null) request.Headers.Add("Origin", from);
            if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var reply = await http.SendAsync(request, token);
            return reply.StatusCode;
        }

        try
        {
            await AnswersAsync(server, port);
            Assert.Equal(0, await ProbeAsync(port));
            Assert.Equal(HttpStatusCode.OK, await Send("/"));
            Assert.Equal(HttpStatusCode.OK, await Send("api/instance", authority: host + ":443"));
            Assert.Equal(HttpStatusCode.BadRequest, await Send("api/boards", authority: "other.example"));
            Assert.Equal(HttpStatusCode.BadRequest, await Send("api/boards", authority: $"localhost:{port}"));
            Assert.Equal(HttpStatusCode.Forbidden, await Send("api/stop", body: "{}"));
            const string create = """{"name":"Ingress workspace","empty":true}""";
            Assert.Equal(HttpStatusCode.Forbidden, await Send("api/workspaces/create", "http://" + host, create));
            Assert.Equal(HttpStatusCode.OK, await Send("api/workspaces/create", origin, create));
            const string mcp = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""";
            Assert.Equal(HttpStatusCode.OK, await Send("mcp", body: mcp));
            Assert.Equal(HttpStatusCode.OK, await Send("mcp", origin, mcp));
            Assert.Equal(HttpStatusCode.Forbidden, await Send("mcp", "https://other.example", mcp));
            const string live = "live/boards/negotiate?negotiateVersion=1";
            Assert.Equal(HttpStatusCode.OK, await Send(live, origin, ""));
            Assert.Equal(HttpStatusCode.Forbidden, await Send(live, "https://other.example", ""));
            Assert.Equal(HttpStatusCode.NoContent, await Send("api/runner/take", body: """{"waitSeconds":0}"""));
            Assert.Equal(HttpStatusCode.Forbidden, await Send("api/runner/take", origin, "{}"));
        }
        finally
        {
            if (!server.HasExited) server.Kill(entireProcessTree: true);
            await server.WaitForExitAsync(CancellationToken.None);
        }
    }

    private Process Start(params string[] arguments) => StartWithIngress(null, arguments);

    [Fact]
    public async Task McpFailureReachesAllThreeOtlpSignalsWithoutClientInput()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(35));
        await using var receiver = await OtlpReceiver.StartAsync(limit.Token);
        var port = FreePort().ToString(CultureInfo.InvariantCulture);
        using var server = StartConfigured(null, receiver.Endpoint, "--port", port, "--repo", _home);
        var console = new System.Collections.Concurrent.ConcurrentQueue<string>();
        server.OutputDataReceived += (_, line) => console.Enqueue(line.Data ?? "");
        server.ErrorDataReceived += (_, line) => console.Enqueue(line.Data ?? "");
        try
        {
            await AnswersAsync(server, port);
            using var http = new HttpClient { BaseAddress = new Uri($"http://localhost:{port}/") };
            http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            http.DefaultRequestHeaders.UserAgent.ParseAdd("private_canary");
            foreach (var (method, name) in new[] { ("tools/call", "get_insights"), ("private_canary", ""),
                         ("prompts/get", "private_canary"), ("tools/call", "private_canary") })
            {
                var json = System.Text.Json.JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0", id = 1, method,
                    @params = new { name, arguments = new { board = "private_canary", days = 0 } },
                });
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var reply = await http.PostAsync("mcp?secret=private_canary", content, limit.Token);
                Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
            }
            while (!receiver.Found("traces", "tools/call unknown") || !receiver.Found("logs", "ToolFailed")
                || !receiver.Found("metrics", "kugg.mcp.calls") || !receiver.Found("metrics", "unknown"))
                await Task.Delay(100, limit.Token);
            Assert.DoesNotContain(console, line => line.Contains("private_canary", StringComparison.Ordinal));
            Assert.True(receiver.Found("traces", "tools/call get_insights"));
            Assert.True(receiver.Found("traces", "prompts/get"));
            Assert.True(receiver.Found("traces", "tool_error"));
            Assert.True(receiver.Found("metrics", "kugg.runner.online"));
            foreach (var signal in new[] { "logs", "traces", "metrics" })
            {
                Assert.True(receiver.Found(signal, "sample-pod"));
                Assert.True(receiver.Found(signal, "sample-cluster"));
                Assert.False(receiver.Found(signal, "private_canary"), signal);
            }
        }
        finally
        {
            if (!server.HasExited) server.Kill(entireProcessTree: true);
            await server.WaitForExitAsync(CancellationToken.None);
        }
    }

    private Process StartWithIngress(string? host, params string[] arguments) => StartConfigured(host, null, arguments);

    private Process StartConfigured(string? host, string? receiver, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { RunnerProgramTests.Built("src/Kugg.Server", "Kugg.Server.dll") },
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = _home,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["KUGG_FACTORY_HOME"] = _home;
        start.Environment["KUGG_INGRESS_HOST"] = host;
        OtlpReceiver.Configure(start, receiver);
        var process = Process.Start(start) ?? throw new InvalidOperationException("Kugg.Server did not start.");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private async Task<int> ProbeAsync(string port)
    {
        using var probe = Start("probe", "--port", port);
        await probe.WaitForExitAsync(TestContext.Current.CancellationToken);
        return probe.ExitCode;
    }

    private static async Task AnswersAsync(Process server, string port)
    {
        using var http = new HttpClient();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        while (true)
        {
            Assert.False(server.HasExited, "Kugg.Server ended before it answered.");
            try
            {
                using var answer = await http.GetAsync($"http://localhost:{port}/alive", limit.Token);
                if (answer.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }
            await Task.Delay(100, limit.Token);
        }
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
