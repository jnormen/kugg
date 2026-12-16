using Kugg.Boards;
using Kugg.Engine;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Kugg.Dashboard;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;

namespace Kugg.Tests;

/// <summary>Kugg.Server as a program of its own, started as a container starts it.</summary>
public sealed class ServerProgramTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("kugg-server-").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public async Task UpgradeCheckReportsOnlyActiveCardsWithBoardLevelRepositoryAndNeverRewritesThem()
    {
        var workspace = Path.Combine(_home, "workspaces", "fruit");
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "workspace.yaml"), "kind: Workspace\nname: Fruit\nboards: [garden, orchard]\n");
        string Store(string board) => Path.Combine(_home, "cards", KuggHome.ShortHash(Path.Combine(workspace, "boards", board)));
        string Freeze(string board, string yaml)
        {
            var staging = Directory.CreateTempSubdirectory("kugg-freeze-").FullName;
            File.WriteAllText(Path.Combine(staging, "board.yaml"), yaml);
            var version = BoardVersions.Hash(staging);
            var versions = Directory.CreateDirectory(Path.Combine(Store(board), "versions")).FullName;
            Directory.Move(staging, Path.Combine(versions, version));
            return version;
        }
        var current = Freeze("garden", "kind: Board\nsteps: [{repository: none}]\n");
        var old = Freeze("orchard", "kind: Board\n'repository': optional\n");
        var storage = new FileBoardStorage(Store("garden"));
        storage.Update(state =>
        {
            state.Jobs.Add(new() { Id = "active", Title = "", Base = "", Branch = "", BoardVersions = new() { ["garden"] = current, ["orchard"] = old } });
            state.Jobs.Add(new() { Id = "finished", Title = "", Base = "", Branch = "", Ended = DateTimeOffset.UtcNow, BoardVersions = new() { ["orchard"] = old } });
            state.Jobs.Add(new() { Id = "safe", Title = "", Base = "", Branch = "", BoardVersions = new() { ["garden"] = current } });
        });
        var path = Path.Combine(Store("garden"), "board.json");
        var original = File.ReadAllText(path);
        async Task<string> Check(int expected)
        {
            using var check = Start("check-upgrade");
            var output = await check.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            await check.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(expected, check.ExitCode);
            return output;
        }
        var result = await Check(1);
        Assert.Contains($"fruit/garden active orchard@{old}", result);
        Assert.DoesNotContain("finished", result);
        Assert.DoesNotContain("safe", result);
        Assert.Equal(original, File.ReadAllText(path));
        storage.Update(state => state.Jobs[0].Ended = DateTimeOffset.UtcNow);
        await Check(0);
        File.Delete(Path.Combine(Store("garden"), "versions", current, "board.yaml"));
        await Check(2);
    }

    [Theory]
    [InlineData(ColumnTrigger.Mcp)]
    [InlineData(ColumnTrigger.Dashboard)]
    public async Task VerifiedStarterTakesPrecedenceOverHostCheckoutAndCaller(string trigger)
    {
        using var sample = await SampleRepository.CreateAsync(("gather", "done"));
        var token = TestContext.Current.CancellationToken;
        var origin = new CardRepository.Origin("", "client hint", "");
        var launch = new McpCards.LaunchOptions("claude", null, null, false, "claimed", "verified");
        Assert.Equal("verified", launch.Starter(origin));
        var request = new NewCard(sample.Repo, SampleRepository.Key, "Gather leaves")
        {
            Tool = "claude", Source = trigger, Origin = origin, VerifiedStarter = launch.VerifiedStarter,
        };
        var id = await Cards.CreateAsync(request, token);
        Assert.Equal("verified", sample.Card(id).StartedBy);
        var local = await Cards.CreateAsync(request with { VerifiedStarter = null }, token);
        Assert.Equal("Test", sample.Card(local).StartedBy);
    }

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

    [Theory]
    [InlineData(null)]
    [InlineData("kugg.example.internal")]
    public async Task SharedListenerRejectsMissingIdentity(string? host)
    {
        using var server = StartWithIngress(host, "--port", FreePort().ToString(CultureInfo.InvariantCulture), "--runners", "--any-address", "--repo", _home);
        try
        {
            await server.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            Assert.Equal(1, server.ExitCode);
        }
        finally { if (!server.HasExited) server.Kill(entireProcessTree: true); }
    }

    [Fact]
    public async Task TlsIngressUsesOneHostForDashboardMcpLiveUpdatesAndRunner()
    {
        const string host = "kugg.example.internal";
        const string origin = "https://" + host;
        var port = FreePort().ToString(CultureInfo.InvariantCulture);
        var token = TestContext.Current.CancellationToken;
        const string issuer = "https://issuer.example.internal";
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test" };
        var metadata = new OpenIdConnectConfiguration { Issuer = issuer, AuthorizationEndpoint = issuer + "/authorize" };
        metadata.SigningKeys.Add(key);
        string Token(string role, string audience = "kugg-api", int minutes = 2) => new JwtSecurityTokenHandler().WriteToken(
            new JwtSecurityToken(issuer, audience, [new Claim("sub", "tester"), new Claim("roles", role),
                new Claim("kugg_owner", "Alice"), new Claim("kugg_repository", "project"), new Claim("kugg_workspace", "sample")],
                expires: DateTime.UtcNow.AddMinutes(minutes), signingCredentials: new SigningCredentials(key, SecurityAlgorithms.RsaSha256)));

        var server = new DashboardServer(int.Parse(port, CultureInfo.InvariantCulture), _home)
        {
            OwnRunner = false, AnyAddress = true, IngressHost = host, RegisteredRepositories = () => [],
            ConfigureHost = builder =>
            {
                builder.Configuration["Identity:Provider"] = "Keycloak";
                builder.Configuration["Identity:Authority"] = issuer;
                builder.Configuration["Identity:Audience"] = "kugg-api";
                builder.Configuration["Identity:ClientId"] = "kugg-web";
                builder.Configuration["Identity:ClientSecret"] = "test-only";
                builder.Services.Configure<JwtBearerOptions>("Bearer", o => o.Configuration = metadata);
                builder.Services.Configure<OpenIdConnectOptions>("OpenIdConnect", o => o.Configuration = metadata);
            },
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var serving = await server.StartAsync(stop.Token);
        var operatorToken = Token("Kugg.Operator");
        var runnerToken = Token("Kugg.Runner");
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri($"http://localhost:{port}/") };
        async Task<HttpStatusCode> Send(string path, string? from = null, string? body = null, string authority = host, string? access = null)
        {
            using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, path);
            request.Headers.Host = authority;
            if (access != "") request.Headers.Authorization = new("Bearer", access ?? operatorToken);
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
            using var login = new HttpRequestMessage(HttpMethod.Get, "/");
            login.Headers.Host = host;
            login.Headers.Accept.ParseAdd("text/html");
            using var redirect = await http.SendAsync(login, token);
            Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
            Assert.StartsWith(issuer + "/authorize?", redirect.Headers.Location!.AbsoluteUri);
            Assert.Contains(origin + "/signin-oidc", Uri.UnescapeDataString(redirect.Headers.Location.Query));
            Assert.Equal(HttpStatusCode.Unauthorized, await Send("mcp", body: "{}", access: ""));
            Assert.Equal(HttpStatusCode.Unauthorized, await Send("api/runner/take", body: "{}", access: ""));
            Assert.Equal(HttpStatusCode.Unauthorized, await Send("api/instance", access: Token("Kugg.Operator", "kugg-web")));
            Assert.Equal(HttpStatusCode.Unauthorized, await Send("api/instance", access: Token("Kugg.Operator", minutes: -5)));
            Assert.Equal(HttpStatusCode.Unauthorized, await Send("api/instance", access: operatorToken + "invalid"));
            Assert.Equal(HttpStatusCode.Unauthorized, await Send("live/boards/negotiate", origin, "", access: ""));
            Assert.Equal(HttpStatusCode.Forbidden, await Send("mcp", body: "{}", access: runnerToken));
            Assert.Equal(HttpStatusCode.Forbidden, await Send("api/runner/take", body: "{}"));
            Assert.Equal(HttpStatusCode.Forbidden, await Send("api/runner/take", body: """{"home":"pc","owners":["Bob"]}""", access: runnerToken));
            Assert.Equal(HttpStatusCode.Forbidden, await Send("api/runner/take", body: """{"home":"pc","team":true}""", access: runnerToken));
            Assert.Equal(HttpStatusCode.Forbidden, await Send("api/runner/take", body: """{"home":"pc","repositories":["other"]}""", access: runnerToken));
            Assert.Equal(HttpStatusCode.Forbidden, await Send("api/runner/cleanup", body: """{"home":"pc","checkoutOwners":{"project":"Bob"}}""", access: runnerToken));
            Assert.Equal(HttpStatusCode.OK, await Send("/"));
            Assert.Equal(HttpStatusCode.OK, await Send("api/instance", authority: host + ":443"));
            Assert.Equal(HttpStatusCode.BadRequest, await Send("api/boards", authority: "other.example"));
            Assert.Equal(HttpStatusCode.BadRequest, await Send("api/boards", authority: $"localhost:{port}"));
            Assert.Equal(HttpStatusCode.Forbidden, await Send("api/stop", body: "{}"));
            const string create = """{"name":"Ingress workspace","empty":true}""";
            Assert.Equal(HttpStatusCode.Forbidden, await Send("api/workspaces/create", "http://" + host, create));
            Assert.Equal(HttpStatusCode.Forbidden, await Send("api/workspaces/create", origin, create));
            Assert.Equal(HttpStatusCode.Forbidden, await Send("api/workspaces/create", "http://" + host, create, access: Token("Kugg.Admin")));
            Assert.Equal(HttpStatusCode.OK, await Send("api/workspaces/create", origin, create, access: Token("Kugg.Admin")));
            const string mcp = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""";
            Assert.Equal(HttpStatusCode.OK, await Send("mcp", body: mcp));
            Assert.Equal(HttpStatusCode.OK, await Send("mcp", origin, mcp));
            Assert.Equal(HttpStatusCode.Forbidden, await Send("mcp", "https://other.example", mcp));
            const string live = "live/boards/negotiate?negotiateVersion=1";
            Assert.Equal(HttpStatusCode.OK, await Send(live, origin, ""));
            Assert.Equal(HttpStatusCode.Forbidden, await Send(live, "https://other.example", ""));
            Assert.Equal(HttpStatusCode.NoContent, await Send("api/runner/take", body: $$"""{"home":"pc","owners":["Alice"],"protocolVersion":{{RunnerLimits.ProtocolVersion}},"waitSeconds":0}""", access: runnerToken));
            Assert.Equal(HttpStatusCode.Forbidden, await Send("api/runner/take", origin, "{}", access: runnerToken));
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
            var created = Kugg.Boards.Workspaces.All().FirstOrDefault(w => w.Name == "Ingress workspace");
            if (created != null) Kugg.Boards.Workspaces.Delete(created);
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
        if (arguments is not ["check-upgrade"]) process.BeginOutputReadLine();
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
