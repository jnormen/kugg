using System.Net;
using System.Text;
using System.Text.Json;
using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Infrastructure.Ui;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;
using Kugg.Tests.Features.Runners;

namespace Kugg.Tests.Features.LocalServer;

public sealed class CliServerTests : CliTestHome
{
    [Fact]
    public async Task LocalContainerRequiresOwnerAuthenticationAndOneTimeBrowserLogin()
    {
        using var sample = await SampleRepository.CreateAsync(("parcel", "done"));
        var token = TestContext.Current.CancellationToken;
        var key = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var (server, serving, _) = await DashboardTestHost.StartAsync(port => new DashboardServer(port, sample.Repo)
        { OwnRunner = false, RegisteredRepositories = () => [], LocalSession = Guid.NewGuid(), LocalKey = key }, stop.Token);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(server.Url) };
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/boards", token)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("/mcp", null, token)).StatusCode);
            var login = LocalAccess.Proof(key, "browser");
            async Task<HttpStatusCode> Redeem()
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/local-login");
                request.Headers.Add(LocalAccess.Header, login);
                return (await http.SendAsync(request, token)).StatusCode;
            }
            Assert.Equal(HttpStatusCode.NoContent, await Redeem());
            Assert.Equal(HttpStatusCode.Unauthorized, await Redeem());
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/boards", token)).StatusCode);
            using var cli = new HttpClient { BaseAddress = http.BaseAddress };
            cli.DefaultRequestHeaders.Add(LocalAccess.Header, LocalAccess.Proof(key, "GET /api/instance"));
            Assert.Equal(HttpStatusCode.OK, (await cli.GetAsync("/api/instance", token)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await cli.GetAsync("/api/instance", token)).StatusCode);
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }
    }

    [Fact]
    public async Task LegacyLockAllowsRepeatedConnectionsAndOnlyOneSuccessorAfterRelease()
    {
        var token = TestContext.Current.CancellationToken;
        var url = $"https://{Guid.NewGuid():N}.example";
        var folder = Directory.CreateDirectory(PersonalRunner.RemoteHome(url));
        var path = Path.Combine(folder.FullName, "personal-runner.lock");
        using (File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            await PersonalRunner.EnsureAsync(url, null, token);
            await PersonalRunner.EnsureAsync(url, null, token);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                PersonalRunner.EnsureAsync(url, null, token, ("kugg", new Version(100, 0))));
            Assert.Contains("kugg", error.Message);
            Assert.False(File.Exists(path + ".version"));
        }

        var starts = 0;
        FileStream? owner = null;
        async Task StartAsync()
        {
            starts++;
            await Task.Yield();
            owner = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            new PersonalRunner.RunnerVersion(path, new Version(100, 0)).Publish();
        }
        Task ConnectAsync() => PersonalRunner.EnsureStartedAsync(path, null, StartAsync, token);
        try
        {
            await Task.WhenAll(ConnectAsync(), ConnectAsync());
            Assert.Equal(1, starts);
        }
        finally { owner?.Dispose(); }
    }

    [Fact]
    public async Task StaleLocalSessionCannotReserveWorkOrCleanupOnAReplacementServer()
    {
        var token = TestContext.Current.CancellationToken;
        var session = Guid.NewGuid();
        using var sample = await SampleRepository.CreateAsync(("fold", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(10), localSession: session);
        var card = await RunnerQueueTests.NewCardAsync(server, sample);
        var cleanup = new BranchCleanup("repo", "workspace/work", "main", "one", null);
        server.Server.Queue.RequestCleanup(cleanup);
        using var stale = new HttpClient(new PersonalRunner.SessionHandler(Guid.NewGuid(), () => true));
        using var current = new HttpClient(new PersonalRunner.SessionHandler(session, () => true));
        async Task<string> PollAsync(HttpClient client, string action, object call)
        {
            using var content = new StringContent(JsonSerializer.Serialize(call), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync($"{server.Server.Url}api/runner/{action}", content, token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(token);
        }
        var take = new { protocolVersion = RunnerLimits.ProtocolVersion, clis = new[] { "claude" }, owners = new[] { "Test" }, waitSeconds = 10 };
        var clean = new { repositories = new[] { "repo" }, owners = new[] { "Test" }, acceptCleanups = true };
        await Assert.ThrowsAsync<HttpRequestException>(() => PollAsync(stale, "take", take));
        Assert.Null(sample.Card(card).Assignment?.LeaseId);
        await Assert.ThrowsAsync<HttpRequestException>(() => PollAsync(stale, "cleanup", clean));
        using var work = JsonDocument.Parse(await PollAsync(current, "take", take));
        Assert.Equal(sample.Card(card).Assignment!.LeaseId, work.RootElement.GetProperty("leaseId").GetString());
        using var cleanups = JsonDocument.Parse(await PollAsync(current, "cleanup", clean));
        Assert.Equal(cleanup.Id, Assert.Single(cleanups.RootElement.EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task UnresponsiveLocalServerIsStoppedOnlyByItsUniqueLabelledContainerId()
    {
        var tool = new LocalContainer("docker", 5171, null);
        var id = new string('a', 64);
        var calls = new List<string>();
        Task<bool> Attempt(string reply) => tool.StopUnresponsiveAsync((command, _) =>
        {
            calls.Add(command);
            return Task.FromResult(reply);
        }, TestContext.Current.CancellationToken);
        Assert.False(await Attempt(""));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Attempt("partial"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Attempt(id + "\n" + id));
        Assert.True(await Attempt(id));
        Assert.Equal($"stop {id}", calls[^1]);
        Assert.All(calls.SkipLast(1), command =>
        {
            Assert.Contains("--filter label=io.kugg.local=kugg-", command);
            Assert.Contains("-5171 ", command);
            Assert.Contains("--filter label=io.kugg.session", command);
            Assert.StartsWith("ps --no-trunc", command);
        });
    }

    [Fact]
    public void TwoMissedProbesAndARecoveryKeepThePersonalRunnerAliveButReplacementStopsIt()
    {
        var session = Guid.NewGuid();
        using var output = new StringWriter();
        var monitor = new PersonalRunner.SessionMonitor(session, output);
        Assert.True(monitor.Continue(null, TimeSpan.Zero));
        Assert.False(monitor.ShouldCheckContainer(TimeSpan.Zero));
        Assert.True(monitor.Continue(null, TimeSpan.FromSeconds(4)));
        Assert.True(monitor.ShouldCheckContainer(TimeSpan.FromSeconds(4)));
        Assert.False(monitor.ShouldCheckContainer(TimeSpan.FromSeconds(5)));
        Assert.Contains("unreachable", output.ToString());
        Assert.True(monitor.Continue(new("1", false, Session: session), TimeSpan.FromSeconds(5)));
        Assert.True(monitor.Continue(null, TimeSpan.FromMinutes(2)));
        Assert.False(monitor.ShouldCheckContainer(TimeSpan.FromMinutes(2)));
        Assert.False(monitor.Continue(new("1", false, Session: Guid.NewGuid()), TimeSpan.FromMinutes(2)));
    }

    [Fact]
    public void OnlyANewerCliCanRequestAnActivePersonalRunnerToGiveUpAcquisition()
    {
        var file = Path.Combine(Home, "runner.lock");
        var old = new PersonalRunner.RunnerVersion(file, new Version(1, 0, 0));
        var next = new PersonalRunner.RunnerVersion(file, new Version(1, 0, 1));
        old.Publish();
        Assert.False(old.RequestUpgrade());
        Assert.False(old.Superseded());
        Assert.True(next.RequestUpgrade());
        Assert.True(old.Superseded());
        next.Publish();
        Assert.False(old.RequestUpgrade());
        Assert.False(next.Superseded());
    }

    [Fact]
    public async Task CredentialsFollowRotationButNeverFollowAnUntrustedServerAddress()
    {
        var path = Path.Combine(Home, "access");
        var token = TestContext.Current.CancellationToken;
        var echo = new StubHttpHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(request.Headers.Authorization?.ToString() ?? ""),
        });
        using var http = new HttpClient(new ServerAccess.Credentials("https://kugg.example", path, echo));
        Assert.Empty(await http.GetStringAsync("http://kugg.example/", token));
        Assert.Empty(await http.GetStringAsync("https://kugg.example:444/", token));
        Assert.Empty(await http.GetStringAsync("https://other.example/", token));
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetStringAsync("https://kugg.example/mcp", token));
        await File.WriteAllTextAsync(path, "first", token);
        Assert.Equal("Bearer first", await http.GetStringAsync("https://kugg.example/mcp", token));
        await File.WriteAllTextAsync(path, "second", token);
        Assert.Equal("Bearer second", await http.GetStringAsync("https://kugg.example/api/runner/pulse", token));
    }

    [Theory]
    [InlineData("http://localhost:5171", "0.1.5+abc", true, true)]
    [InlineData("http://localhost:5171", "0.1.5+abc", false, false)]
    [InlineData("https://kugg.example", "0.1.5+abc", true, false)]
    [InlineData("http://localhost:5171", "99.0.0", true, false)]
    [InlineData("http://localhost:5171", "", true, false)]
    public void UpgradeOnlyOlderManagedLocalServer(string url, string version, bool managed, bool expected)
    {
        Assert.Equal(expected, KuggLocalHost.NeedsUpgrade(url, new(version, managed)));
        Assert.False(KuggLocalHost.NeedsUpgrade(url, new(KuggBanner.Version + "+abc", true)));
    }

    [Fact]
    public void ServerMenuAndRunnerConsentFollowOnlyTheSelectedHttpsOrigin()
    {
        Assert.Equal("server", KuggPalette.Match(KuggCommandsIndex.Commands, "server")[0].Name);
        var original = new KuggConfig().WithTarget("https://KUGG.example:443");
        const string url = "https://kugg.example/";
        var home = PersonalRunner.RemoteHome(url);
        Assert.Equal(home, PersonalRunner.RemoteHome(url, home));
        Assert.False(original.AllowsRunner(url));
        Assert.False(original.WithRunner(false).AllowsRunner(url));
        var trusted = original.WithRunner(true);
        var local = trusted.WithTarget("local");
        KuggConfig.Save(local, Home);
        Assert.False(local.AllowsRunner(url));
        var restored = KuggConfig.Load(Home).WithTarget(url);
        Assert.True(restored.AllowsRunner(url));
        Assert.Contains("enabled", ServerCommand.Summary(restored));
        Assert.False(restored.WithRunner(false).AllowsRunner(url));
        foreach (var other in new[] { "https://kugg.example:8443/", "https://kugg.example.org/" })
        {
            Assert.False(trusted.AllowsRunner(other));
            Assert.False((trusted with { Server = other }).AllowsRunner(other));
            Assert.False(trusted.WithTarget(other).AllowsRunner(other));
            Assert.NotEqual(PersonalRunner.RemoteHome(url), PersonalRunner.RemoteHome(other));
        }
        foreach (var invalid in new[] { "http://kugg.example", "http://localhost:5171", "https://kugg.example/path/" })
            Assert.Throws<InvalidOperationException>(() => original.WithTarget(invalid).WithRunner(true));
        foreach (var invalid in new[] { "https://user@kugg.example/", url + "?x=1", url + "#x" })
            Assert.Throws<InvalidOperationException>(() => original.WithTarget(invalid));
    }

    [Fact]
    public async Task SwitchingDuringATakeRejectsLateResponsesButAllowsFinalReports()
    {
        var selected = true;
        var calls = new List<string>();
        var handler = new PersonalRunner.SessionHandler(null, () => selected, new StubHttpHandler(request =>
        {
            Assert.False(request.Headers.Contains("X-Kugg-Session"));
            calls.Add(request.RequestUri!.AbsolutePath);
            selected = false;
            return new(HttpStatusCode.OK);
        }));
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://kugg.example/api/runner/") };
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<HttpRequestException>(() => client.PostAsync("take", null, ct));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.PostAsync("cleanup", null, ct));
        using var report = await client.PostAsync("report", null, ct);
        Assert.True(report.IsSuccessStatusCode);
        Assert.Equal(["/api/runner/take", "/api/runner/report"], calls);
    }

    [Fact]
    public async Task ManagedRunnerStillRejectsAReplacementLocalSession()
    {
        using var client = new HttpClient(new PersonalRunner.SessionHandler(Guid.NewGuid(), () => true,
            new StubHttpHandler(_ => new(HttpStatusCode.OK))));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.PostAsync(
            "http://127.0.0.1:5171/api/runner/take", null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ConfiguredLoopbackTunnelDoesNotStartOrUpgradeLocalServices()
    {
        const string url = "http://127.0.0.1:5180/";
        var config = new KuggConfig(url);
        Assert.False(config.AutoStart());
        Assert.False(new KuggConfig().AutoStart(url));
        Assert.True(config.AutoStart("local"));
        Assert.True(new KuggConfig().AutoStart());
        using var http = new HttpClient(new StubHttpHandler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(url + "api/instance", request.RequestUri!.AbsoluteUri);
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"dashboard":"kugg","version":"0.1.1","cliManaged":true}""")
            };
        }));
        var result = await KuggLocalHost.EnsureRunningAsync(http, url, null, Home, TestContext.Current.CancellationToken,
            requireCurrentBuild: true, autoStart: config.AutoStart());
        Assert.True(result.Ready);
        Assert.False(result.StartedNow);
        Assert.Null(result.Runtime);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Home));
    }

    [Fact]
    public void PackagedCliUsesMatchingRegistryVersionAndRequiresExternalWorkers()
    {
        var tool = new LocalContainer("docker", 5171, null);
        Assert.Equal($"ghcr.io/jnormen/kugg-server:{KuggBanner.Version}", tool.Image);
        var instance = new KuggLocalHost.Instance(KuggBanner.Version, false, Container: true, OwnRunner: false);
        Assert.True(instance.MatchesImage);
        Assert.False((instance with { Version = "99.0.0" }).MatchesImage);
        Assert.True((instance with { Version = "99.0.0" }).NewerContainer);
        Assert.False(instance.NewerContainer);
        Assert.False((instance with { OwnRunner = true }).MatchesImage);
        Assert.False((instance with { Container = false }).MatchesImage);
        File.WriteAllText(Path.Combine(Home, "Dockerfile"), "");
        File.WriteAllText(Path.Combine(Home, "Kugg.slnx"), "");
        Assert.Null(LocalContainer.SourceRoot(Path.Combine(Home, "tools", "net11.0", "any")));
        var bin = Path.Combine(Home, "src", "Kugg.Cli", "bin", "Release", "net11.0");
        Assert.Equal(Home, LocalContainer.SourceRoot(bin));
    }

    [Fact]
    public void UpgradeLegacyNativeServerUsingThisFactoryHome()
    {
        const string url = "http://localhost:5171";
        var old = new KuggLocalHost.Instance("0.1.6+abc", null, KuggHome.Directory);

        Assert.True(KuggLocalHost.NeedsUpgrade(url, old, requireCurrentBuild: true));
        Assert.False(KuggLocalHost.NeedsUpgrade(url, old with { Managed = false }, requireCurrentBuild: true));
        Assert.False(KuggLocalHost.NeedsUpgrade(url, old with { HomeDirectory = Home }, requireCurrentBuild: true));
        Assert.False(KuggLocalHost.NeedsUpgrade(url, old with { Version = "1.0.0" }, requireCurrentBuild: true));
        Assert.False(KuggLocalHost.NeedsUpgrade("https://kugg.example", old, requireCurrentBuild: true));
    }

    [Fact]
    public void OpeningLocalDashboardMatchesTheCliAndDashboardBuilds()
    {
        const string url = "http://localhost:5171";
        var current = new KuggLocalHost.Instance(DashboardServer.CurrentVersion, true, DashboardBuild: DashboardServer.DashboardBuild);

        Assert.False(KuggLocalHost.NeedsUpgrade(url, current, requireCurrentBuild: true));
        Assert.True(KuggLocalHost.NeedsUpgrade(url, current with { DashboardBuild = Guid.Empty }, requireCurrentBuild: true));
        Assert.True(KuggLocalHost.NeedsUpgrade(url, current with { Version = "0.1.9" }, requireCurrentBuild: true));
        Assert.True(KuggLocalHost.NeedsUpgrade(url, current with { Version = "99.0.0" }, requireCurrentBuild: true));
        Assert.False(KuggLocalHost.NeedsUpgrade(url, current with { Version = "99.0.0" }));
    }

    [Fact]
    public void Config_roundtrips_and_normalizes_local_and_remote_urls()
    {
        Assert.Equal("http://127.0.0.1:5171/", KuggConfig.Load(Home).ResolveServerUrl());

        var remote = new KuggConfig(Server: KuggConfig.NormalizeUrl("https://kugg.team.example"), Port: 6100, DefaultCli: "claude");
        KuggConfig.Save(remote, Home);

        var loaded = KuggConfig.Load(Home);
        Assert.Equal("https://kugg.team.example/", loaded.ResolveServerUrl());
        Assert.False(KuggConfig.IsLocal(loaded.ResolveServerUrl()));
        Assert.Equal("https://kugg.team.example", KuggConfig.DisplayUrl(loaded.ResolveServerUrl()));
        Assert.Equal("https://kugg.team.example/mcp", KuggConfig.McpEndpoint(loaded.ResolveServerUrl()));

        // "local" override switches back to loopback with configured port
        var localUrl = loaded.ResolveServerUrl("local");
        Assert.Equal("http://127.0.0.1:6100/", localUrl);
        Assert.True(KuggConfig.IsLocal(localUrl));
        Assert.Equal("http://localhost:6100", KuggConfig.DisplayUrl(localUrl));
        Assert.Equal("http://127.0.0.1:6100/mcp", KuggConfig.McpEndpoint(localUrl));

        Assert.Throws<InvalidOperationException>(() => KuggConfig.NormalizeUrl("ftp://invalid"));
    }
}
