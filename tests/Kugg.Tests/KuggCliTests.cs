using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kugg.Boards;
using Kugg.Cli.Client;
using Kugg.Cli.Commands;
using Kugg.Cli.Mcp;
using Kugg.Cli.Server;
using Kugg.Cli.Tooling;
using Kugg.Cli.Ui;
using Kugg.Dashboard;
using Kugg.Engine;
using Spectre.Console;

namespace Kugg.Tests;

public sealed class KuggCliTests : IDisposable
{
    private readonly string _tempHome = Path.Combine(Path.GetTempPath(), $"kugg-cli-test-{Guid.NewGuid():N}");

    public KuggCliTests() => Directory.CreateDirectory(_tempHome);

    [Fact]
    public void GlobalToolDetectionResolvesLinkedHomeAndExcludesOtherInstallations()
    {
        var root = Directory.CreateDirectory(Path.Combine(_tempHome, "home", "tools")).FullName;
        var cli = Directory.CreateDirectory(Path.Combine(root, ".store", "kugg.cli")).FullName;
        Assert.True(KuggUpdater.IsGlobalInstallation(cli, root));
        Assert.False(KuggUpdater.IsGlobalInstallation(Path.Combine(root, ".store-other", "foo"), root));
        if (OperatingSystem.IsWindows()) return;
        var alias = Path.Combine(_tempHome, "alias");
        Directory.CreateSymbolicLink(alias, Path.GetDirectoryName(root)!);
        Assert.True(KuggUpdater.IsGlobalInstallation(cli, Path.Combine(alias, "tools")));
    }

    [Fact]
    public async Task CheckoutUsesGitRootWithoutOriginAndRegistersOnlyForTheApprovedRunner()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateDirectory(Path.Combine(_tempHome, "Demo project", "subfolder")).FullName;
        var empty = await CheckoutCommand.ReadAsync(folder, new(), _tempHome, false, token);
        Assert.Null(empty.Repo);
        Assert.False(empty.CanRegister);
        Assert.False(Directory.Exists(Path.Combine(folder, ".git")));

        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var nested = Directory.CreateDirectory(Path.Combine(sample.Repo, "inner")).FullName;
        var root = (await KuggServerClient.DetectGitContextAsync(nested, token)).Root!;
        var remote = new KuggConfig("https://team.example/");
        var unpaired = await CheckoutCommand.ReadAsync(nested, remote, _tempHome, false, token);
        Assert.Equal(root, unpaired.Repo);
        Assert.False(unpaired.CanRegister);
        await Assert.ThrowsAsync<InvalidOperationException>(() => CheckoutCommand.ReadAsync(nested, remote, _tempHome, true, token));
        var selected = remote.WithRunner(true);
        var found = await CheckoutCommand.ReadAsync(nested, selected, _tempHome, true, token);
        Assert.Equal(root, found.Repo);
        Assert.NotEmpty(found.BaseBranch!);
        var registry = Path.Combine(PersonalRunner.RemoteHome(remote.Server!, _tempHome), "repos.json");
        Assert.Equal(found.Repo, Assert.Single(RepoRegistry.All(registry)).Identity);
        Assert.False(File.Exists(Path.Combine(_tempHome, "repos.json")));

        var git = new Kugg.Processes.ProcessRunner();
        Assert.True((await git.CaptureAsync("git", "remote add origin https://user:secret@example.com/team/project.git", root, token)).Succeeded);
        var local = await CheckoutCommand.ReadAsync(nested, new(), _tempHome, true, token);
        Assert.Equal("example.com/team/project", local.Repo);
        Assert.Equal(local.Repo, Assert.Single(RepoRegistry.All(Path.Combine(_tempHome, "repos.json"))).Identity);
    }

    [Fact]
    public void RefreshUpdatesManagedLaunchersAndPreservesCustomInstructionsAndMcpSettings()
    {
        KuggMcpSetup.InstallFactorySkill(_tempHome);
        var launcher = Path.Combine(_tempHome, ".agents", "skills", "factory", "SKILL.md");
        var custom = Path.Combine(_tempHome, ".codex", "skills", "factory", "SKILL.md");
        var mcp = Path.Combine(_tempHome, ".codex", "config.toml");
        File.WriteAllText(mcp, "custom settings");
        var expected = File.ReadAllText(launcher);
        File.WriteAllText(custom, "my launcher");
        File.WriteAllText(launcher, "old launcher");
        File.WriteAllText(launcher + ".kugg-sha256", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(launcher))));
        var check = KuggMcpSetup.InstallFactorySkill(_tempHome, refresh: true, checkOnly: true);
        Assert.Equal(2, check.Count(s => !s.Ok));
        Assert.Equal("old launcher", File.ReadAllText(launcher));
        var applied = KuggMcpSetup.InstallFactorySkill(_tempHome, refresh: true);
        Assert.Single(applied, s => !s.Ok);
        Assert.Equal(expected, File.ReadAllText(launcher));
        Assert.Equal("my launcher", File.ReadAllText(custom));
        Assert.Equal("custom settings", File.ReadAllText(mcp));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunnerDownloadPinsTheTagAndRejectsChangedBytes(bool correct)
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = Encoding.UTF8.GetBytes("runner");
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        using var http = new HttpClient(new StubHttpHandler(request => request.RequestUri!.AbsoluteUri switch
        {
            "https://api.github.com/repos/jnormen/kugg/releases/tags/v0.2.70" =>
                JsonResponse($$"""{"assets":[{"name":"Kugg.Runner.0.2.70.nupkg","digest":"sha256:{{hash}}"}]}"""),
            "https://github.com/jnormen/kugg/releases/download/v0.2.70/Kugg.Runner.0.2.70.nupkg" =>
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(correct ? bytes : [0]) },
            _ => throw new InvalidOperationException("Unexpected release URL"),
        }));
        var download = GitHubRelease.DownloadRunnerAsync(http, _tempHome, new(0, 2, 70), token);
        if (correct)
        {
            await download;
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(_tempHome, "Kugg.Runner.0.2.70.nupkg"), token));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => download);
            Assert.Empty(Directory.GetFiles(_tempHome));
        }
    }

    [Fact]
    public void UnrelatedCheckoutDoesNotBindACardOrSupplyItsBranch()
    {
        var board = new BoardSnapshot("team/desk", "", "Desk", "desk", "team", "Team", "Desk", null, null, null, []);
        var git = new GitContext("/elsewhere", "https://example.com/other.git", "topic", "Pat");
        var request = RunCommand.BuildCreateRequest(board, "Observe", new RunSettings { Cli = "codex" }, git);
        Assert.Null(request.Repo);
        Assert.Null(request.BaseBranch);
        Assert.Equal("Pat", request.StartedBy);
    }

    [Fact]
    public void CardCarriesOnlyTheSelectedRepositoryAndItsBranch()
    {
        var board = new BoardSnapshot("team/desk", "", "Desk", "desk", "team", "Team", "Desk", null, null, null, [])
            { Repositories = [new("example.com/team/project")] };
        var settings = new RunSettings { Cli = "codex" };
        var git = new GitContext("/repo", "https://user:secret@example.com/team/project.git", "topic", "Pat");
        var here = RunCommand.BuildCreateRequest(board, "Observe", settings, git);
        Assert.Equal(("example.com/team/project", "topic"), (here.Repo, here.BaseBranch));
        var elsewhere = RunCommand.BuildCreateRequest(board, "Observe", new RunSettings { Cli = "codex", Repo = "example.com/team/other" }, git);
        Assert.Equal(("example.com/team/other", null), (elsewhere.Repo, elsewhere.BaseBranch));
        var outside = RunCommand.BuildCreateRequest(board, "Observe", settings, new(null, null, null, null));
        Assert.Null(outside.Repo);
        Assert.Null(outside.BaseBranch);
    }

    [Fact]
    public async Task WatchRetriesOnlyTransientReadsAndUsesTheBroadcastRevision()
    {
        var attempts = 0;
        using var http = new HttpClient(new StubHttpHandler(request =>
        {
            Assert.Equal(attempts == 1 ? "/api/boards" : "/api/boards?revision=12", request.RequestUri!.PathAndQuery);
            return ++attempts switch
            {
                1 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                2 => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"repos":[]}""") },
                _ => new HttpResponseMessage(HttpStatusCode.Unauthorized),
            };
        }));
        var watch = new LiveCardWatcher(new(http, "https://kugg.example"), AnsiConsole.Console);
        Assert.Empty((await watch.ReadBoardsAsync(12, TestContext.Current.CancellationToken)).SafeRepos);
        await Assert.ThrowsAsync<HttpRequestException>(() => watch.ReadBoardsAsync(12, TestContext.Current.CancellationToken));
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task WatchSurvivesAServiceRestartAndAllowsDetachingDuringBackoff()
    {
        var attempts = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var http = new HttpClient(new StubHttpHandler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            if (++attempts <= 4) throw new HttpRequestException("Server unavailable");
            if (attempts == 5)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"repos":[]}""") };
            if (attempts == 6) throw new HttpRequestException(HttpRequestError.UserAuthenticationError, "Bad credentials");
            stop.CancelAfter(TimeSpan.FromMilliseconds(50));
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }));
        var watcher = new LiveCardWatcher(new(http, "https://kugg.example"), AnsiConsole.Console);
        Assert.Empty((await watcher.ReadBoardsAsync(null, stop.Token)).SafeRepos);
        await Assert.ThrowsAsync<HttpRequestException>(() => watcher.ReadBoardsAsync(null, stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watcher.ReadBoardsAsync(null, stop.Token));
        Assert.Equal(7, attempts);
    }

    [Fact]
    public async Task CredentialsFollowRotationButNeverFollowAnUntrustedServerAddress()
    {
        var path = Path.Combine(_tempHome, "access");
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

    public void Dispose()
    {
        try { Directory.Delete(_tempHome, recursive: true); } catch { }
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
        KuggConfig.Save(local, _tempHome);
        Assert.False(local.AllowsRunner(url));
        var restored = KuggConfig.Load(_tempHome).WithTarget(url);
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
        var result = await KuggLocalHost.EnsureRunningAsync(http, url, null, _tempHome, TestContext.Current.CancellationToken,
            requireCurrentBuild: true, autoStart: config.AutoStart());
        Assert.True(result.Ready);
        Assert.False(result.StartedNow);
        Assert.Null(result.Runtime);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempHome));
    }

    [Fact]
    public void PackagedCliUsesMatchingRegistryVersionAndRequiresExternalWorkers()
    {
        var tool = new LocalContainer("docker", 5171, null);
        Assert.Equal($"ghcr.io/jnormen/kugg-server:{KuggBanner.Version}", tool.Image);
        var instance = new KuggLocalHost.Instance(KuggBanner.Version, false, Container: true, OwnRunner: false);
        Assert.True(instance.MatchesImage);
        Assert.False((instance with { Version = "99.0.0" }).MatchesImage);
        Assert.False((instance with { OwnRunner = true }).MatchesImage);
        Assert.False((instance with { Container = false }).MatchesImage);
        File.WriteAllText(Path.Combine(_tempHome, "Dockerfile"), "");
        File.WriteAllText(Path.Combine(_tempHome, "Kugg.slnx"), "");
        Assert.Null(LocalContainer.SourceRoot(Path.Combine(_tempHome, "tools", "net11.0", "any")));
        var bin = Path.Combine(_tempHome, "src", "Kugg.Cli", "bin", "Release", "net11.0");
        Assert.Equal(_tempHome, LocalContainer.SourceRoot(bin));
    }

    [Fact]
    public void UpgradeLegacyNativeServerUsingThisFactoryHome()
    {
        const string url = "http://localhost:5171";
        var old = new KuggLocalHost.Instance("0.1.6+abc", null, KuggHome.Directory);

        Assert.True(KuggLocalHost.NeedsUpgrade(url, old, requireCurrentBuild: true));
        Assert.False(KuggLocalHost.NeedsUpgrade(url, old with { Managed = false }, requireCurrentBuild: true));
        Assert.False(KuggLocalHost.NeedsUpgrade(url, old with { HomeDirectory = _tempHome }, requireCurrentBuild: true));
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
    public void RunOffersOnlyBoardsThatReceiveMcpCards()
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Interactive = InteractionSupport.No, Out = new AnsiConsoleOutput(output) });
        var snapshot = JsonSerializer.Deserialize<BoardsSnapshot>("""
            {"repos":[
                {"id":"sample/archive","name":"sample","columns":[{"triggers":[]}]},
                {"id":"sample/desk","name":"sample","columns":[{"triggers":[{"source":"dashboard"}]}]},
                {"id":"sample/mail","name":"sample","columns":[{},{"triggers":[{"source":"mcp"}]}]}
            ]}
            """, BoardJson.Options)!;
        Assert.Equal("sample/mail", CommandHelpers.ResolveBoard(snapshot, console, null)?.Id);
        Assert.Equal("sample/mail", CommandHelpers.ResolveBoard(snapshot, console, "sample")?.Id);
        Assert.Null(CommandHelpers.ResolveBoard(snapshot, console, "sample/desk"));
        Assert.Contains("mcp trigger", output.ToString());
        var closed = snapshot with { Repos = [snapshot.SafeRepos[0]] };
        Assert.Null(CommandHelpers.ResolveBoard(closed, console, null));
        var legacy = snapshot with { Repos = [snapshot.SafeRepos[0] with { Columns = null }] };
        Assert.Equal("sample/archive", CommandHelpers.ResolveBoard(legacy, console, null)?.Id);
    }

    [Fact]
    public void WatchFollowsTheOriginCardAcrossBoardsWithCollidingIds()
    {
        BoardSnapshot Board(string team, string key, params string[] ids) => new($"{team}/{key}", "", key, key, team, team, key,
            null, null, null, ids.Select(id => new CardSnapshot(new Card { Id = id, Title = id, Branch = "", Base = "" }, false, [], [])).ToList());
        var snapshot = new BoardsSnapshot(DateTimeOffset.Now,
            [Board("other", "start", "001"), Board("team", "start"), Board("team", "finish", "001", "001~start")], true, true);
        var moved = LiveCardWatcher.FindTrackedCard(snapshot, "team", "start", "001");
        Assert.Equal("team/finish", moved.Board?.Id);
        Assert.Equal("001~start", moved.Card?.Job.Id);
        var returned = snapshot with { Repos = [Board("team", "finish", "001"), Board("team", "start", "001")] };
        Assert.Equal("team/start", LiveCardWatcher.FindTrackedCard(returned, "team", "start", "001").Board?.Id);
    }

    [Fact]
    public void Config_roundtrips_and_normalizes_local_and_remote_urls()
    {
        Assert.Equal("http://127.0.0.1:5171/", KuggConfig.Load(_tempHome).ResolveServerUrl());

        var remote = new KuggConfig(Server: KuggConfig.NormalizeUrl("https://kugg.team.example"), Port: 6100, DefaultCli: "claude");
        KuggConfig.Save(remote, _tempHome);

        var loaded = KuggConfig.Load(_tempHome);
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

    [Fact]
    public void Setup_installs_factory_skill_and_registers_copilot_and_codex_idempotently()
    {
        // Pre-populate unrelated servers to prove we merge without clobbering.
        Directory.CreateDirectory(Path.Combine(_tempHome, ".copilot"));
        File.WriteAllText(
            Path.Combine(_tempHome, ".copilot", "mcp-config.json"),
            """{"mcpServers":{"other":{"type":"local","command":"other-mcp","args":[]}}}""");

        Directory.CreateDirectory(Path.Combine(_tempHome, ".codex"));
        File.WriteAllText(
            Path.Combine(_tempHome, ".codex", "config.toml"),
            "[mcp_servers.other]\ncommand = \"other-mcp\"\n");

        var skillResults = KuggMcpSetup.InstallFactorySkill(_tempHome);
        Assert.NotEmpty(skillResults);
        Assert.All(skillResults, r => Assert.True(r.Ok, r.Detail));
        Assert.True(File.Exists(Path.Combine(_tempHome, ".claude", "skills", "factory", "SKILL.md")));
        Assert.True(File.Exists(Path.Combine(_tempHome, ".copilot", "skills", "factory", "SKILL.md")));
        Assert.True(File.Exists(Path.Combine(_tempHome, ".codex", "skills", "factory", "SKILL.md")));
        Assert.True(File.Exists(Path.Combine(_tempHome, ".agents", "skills", "factory", "SKILL.md")));

        // Copilot: stdio registration preserves sibling server
        var copilot = KuggMcpSetup.RegisterCopilot(_tempHome, explicitHttpUrl: null);
        Assert.True(copilot.Ok, copilot.Detail);
        var copilotJson = JsonNode.Parse(File.ReadAllText(Path.Combine(_tempHome, ".copilot", "mcp-config.json")))!.AsObject();
        var servers = copilotJson["mcpServers"]!.AsObject();
        Assert.NotNull(servers["other"]);
        Assert.Equal("kugg", servers["kugg"]!["command"]!.GetValue<string>());
        Assert.Equal("mcp", servers["kugg"]!["args"]![0]!.GetValue<string>());

        // Codex: register stdio twice and then switch to HTTP — must not leave orphaned args = ["mcp"] lines
        Assert.True(KuggMcpSetup.RegisterCodex(_tempHome, explicitHttpUrl: null).Ok);
        Assert.True(KuggMcpSetup.RegisterCodex(_tempHome, explicitHttpUrl: null).Ok);
        var tomlStdio = File.ReadAllText(Path.Combine(_tempHome, ".codex", "config.toml"));
        Assert.Contains("[mcp_servers.other]", tomlStdio);
        Assert.Equal(1, CountOccurrences(tomlStdio, "[mcp_servers.kugg]"));
        Assert.Equal(1, CountOccurrences(tomlStdio, "args = [\"mcp\"]"));

        Assert.True(KuggMcpSetup.RegisterCodex(_tempHome, explicitHttpUrl: "https://kugg.example.com/").Ok);
        var tomlHttp = File.ReadAllText(Path.Combine(_tempHome, ".codex", "config.toml"));
        Assert.Contains("[mcp_servers.other]", tomlHttp);
        Assert.Contains("url = \"https://kugg.example.com/mcp\"", tomlHttp);
        Assert.DoesNotContain("args = [\"mcp\"]", tomlHttp);
    }

    [Fact]
    public void RegisterCodex_replaces_the_table_Codex_has_indented()
    {
        // Codex rewrites config.toml with nested tables indented. A second table with the same name stops Codex from starting.
        var path = Path.Combine(_tempHome, ".codex", "config.toml");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,
            "[tui]\n  theme = \"dark\"\n\n  [mcp_servers.kugg]\n    command = \"kugg\"\n    args = [\"mcp\"]\n\n"
            + "  [mcp_servers.rider]\n    url = \"http://127.0.0.1:1/stream\"\n\n[desktop]\n  mode = \"x\"\n");

        Assert.True(KuggMcpSetup.CheckStatus(_tempHome).Single(r => r.Target == "Codex CLI MCP").Ok);
        Assert.True(KuggMcpSetup.RegisterCodex(_tempHome, "https://kugg.example.com/").Ok);

        var toml = File.ReadAllText(path);
        Assert.Equal(1, CountOccurrences(toml, "[mcp_servers.kugg]"));
        Assert.Contains("url = \"https://kugg.example.com/mcp\"", toml);
        Assert.DoesNotContain("args = [\"mcp\"]", toml);
        Assert.Contains("[mcp_servers.rider]\n    url = \"http://127.0.0.1:1/stream\"", toml);
        Assert.Contains("[desktop]\n  mode = \"x\"", toml);
    }

    [Fact]
    public async Task Mcp_stdio_bridge_autostarts_local_server_parses_sse_and_retries_on_disconnect()
    {
        var startCalls = 0;
        var postCalls = 0;
        var retriedHadStaleSession = false;
        var handler = new StubHttpHandler(req =>
        {
            postCalls++;
            if (postCalls == 2)
                throw new HttpRequestException("simulated local restart");
            if (postCalls == 3 && req.Headers.Contains("Mcp-Session-Id"))
                retriedHadStaleSession = true;

            if (postCalls == 1)
            {
                // Return SSE-wrapped JSON-RPC response
                var sse = "event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"ok\":true}}\n\n";
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sse, Encoding.UTF8, "text/event-stream"),
                };
                resp.Headers.TryAddWithoutValidation("Mcp-Session-Id", "sess-42");
                return resp;
            }

            // Notification returns 202 Accepted (must produce no stdout line)
            var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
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

    [Fact]
    public void ResumeHereRequiresTheSelectedPersonalRunner()
    {
        const string server = "https://kugg.example.internal/";
        var local = new KuggConfig();
        var remote = local.WithTarget(server);
        Assert.Equal(KuggHome.Directory, McpStdioBridge.SelectedHome(local.ResolveServerUrl(), null, local));
        Assert.Null(McpStdioBridge.SelectedHome(server, null, remote));
        var approved = remote.WithRunner(true);
        Assert.Equal(PersonalRunner.RemoteHome(server), McpStdioBridge.SelectedHome(server, null, approved));
        Assert.Null(McpStdioBridge.SelectedHome(server, server, approved));
        Assert.Null(McpStdioBridge.SelectedHome(server, null, local));
        Assert.Null(McpStdioBridge.SelectedHome(local.ResolveServerUrl(), null, remote));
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
        var bridge = new McpStdioBridge(() => KuggConfig.Load(_tempHome).ResolveServerUrl(),
            (_, _) => { launches++; return Task.FromResult(true); }, http);
        foreach (var target in new[] { "local", "https://kugg.example.internal", "local" })
        {
            KuggConfig.Save(KuggConfig.Load(_tempHome).WithTarget(target), _tempHome);
            await bridge.ForwardMessageAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""",
                TextWriter.Null, TestContext.Current.CancellationToken);
        }
        Assert.Equal(2, launches);
        Assert.Equal(["http://127.0.0.1:5171/mcp", "https://kugg.example.internal/mcp", "http://127.0.0.1:5171/mcp"], endpoints);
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

    [Fact]
    public void SelfInvocation_handles_global_tool_and_dotnet_dll_modes()
    {
        var toolExe = Path.Combine(_tempHome, "tools", OperatingSystem.IsWindows() ? "kugg.exe" : "kugg");
        var toolDll = Path.Combine(_tempHome, "tools", "kugg.dll");
        var (exe1, args1) = KuggLocalHost.SelfInvocation(toolExe, toolDll);
        Assert.Equal(toolExe, exe1);
        Assert.Empty(args1);

        var dotnetExe = Path.Combine(_tempHome, "dotnet", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        var appDll = Path.Combine(_tempHome, "bin", "kugg.dll");
        var (exe2, args2) = KuggLocalHost.SelfInvocation(dotnetExe, appDll);
        Assert.Equal(dotnetExe, exe2);
        Assert.Equal([appDll], args2);
    }

    [Fact]
    public void Shell_tokenizer_palette_matching_and_brand_art_frames_work()
    {
        var tokens = KuggInteractiveShell.Tokenize("""run "Fix Orders pagination" --board dark-factory""");
        Assert.Equal(["run", "Fix Orders pagination", "--board", "dark-factory"], tokens);

        var matches = KuggPalette.Match(KuggCommandsIndex.Commands, "wat");
        Assert.NotEmpty(matches);
        Assert.Equal("watch", matches[0].Name);

        // Verify every animation frame (growing factory, smoke wisp, star bloom, twinkle) produces valid Spectre markup.
        for (var starFrame = 0; starFrame <= KuggMarkArt.TwinkleStarFrame; starFrame++)
        {
            var rows = KuggMarkArt.Render(visibleFactoryPixels: 16, starFrame: starFrame);
            Assert.Equal(KuggMarkArt.Rows, rows.Length);
            var banner = KuggBanner.RenderFrame(new KuggBanner.BannerFrame(10, 40, WithMark: true, FactoryPixels: 16, StarFrame: starFrame));
            Assert.NotNull(banner);
        }
    }

    [Fact]
    public async Task Boards_client_deserializes_real_Card_steps_workflow_visit_and_custom_end_states()
    {
        var realCard = new Card
        {
            Id = "007-fix-auth",
            Title = "Fix [auth] middleware",
            Branch = "kugg/007-fix-auth",
            Base = "main",
            Stage = Stage.NeedsHuman,
            Note = "Confirm token lifetime?",
            Workflow = new WorkflowProgress { Workspace = "default", StepName = "Clarify", Visit = 3 },
            Steps =
            [
                new StepRun
                {
                    Step = "spec",
                    Agent = "analyst",
                    Status = StepStatus.Done,
                    Models = ["claude-sonnet-4"],
                    InputTokens = 1200,
                    OutputTokens = 300,
                    CostUsd = 0.04m,
                    Ended = DateTimeOffset.UtcNow,
                    Recent = ["Read: Program.cs", "Write: spec.md"],
                },
            ],
        };
        var customFinishedCard = new Card
        {
            Id = "008-published",
            Title = "Publish release notes",
            Branch = "kugg/008-published",
            Base = "main",
            Stage = "shipped-to-prod",
            Ended = DateTimeOffset.UtcNow,
        };
        var cancelledCard = new Card
        {
            Id = "009-aborted",
            Title = "Old idea",
            Branch = "kugg/009-aborted",
            Base = "main",
            Stage = Stage.Rejected,
        };

        var payload = JsonSerializer.Serialize(new
        {
            Now = DateTimeOffset.UtcNow,
            Workspaces = true,
            Runners = false,
            Repos = new[]
            {
                new
                {
                    Id = "ws-1",
                    RepositoryId = "repo-1",
                    Name = "Custom Board",
                    WorkspaceId = "custom",
                    TeamId = "team-1",
                    TeamName = "Team",
                    WorkspaceName = "Custom",
                    Color = "#19222e",
                    Purpose = "Custom workflow",
                    ConfigurationError = (string?)null,
                    Jobs = new object[]
                    {
                        new { Job = realCard, Live = true, Files = Array.Empty<object>(), Actions = Array.Empty<object>() },
                        new { Job = customFinishedCard, Live = false, Files = Array.Empty<object>(), Actions = Array.Empty<object>() },
                        new { Job = cancelledCard, Live = false, Files = Array.Empty<object>(), Actions = Array.Empty<object>() },
                    },
                },
            },
        }, BoardJson.Options);

        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        }));
        var client = new KuggServerClient(http, "http://127.0.0.1:5171");
        var snap = await client.GetBoardsAsync(cancellationToken: TestContext.Current.CancellationToken);

        var board = Assert.Single(snap.SafeRepos);
        Assert.Equal(3, board.SafeJobs.Count);

        var active = board.SafeJobs[0].Job;
        Assert.True(CardInspection.IsActive(active));
        Assert.Equal(3, CardInspection.CurrentVisit(active));
        Assert.Equal(1500, CardInspection.TotalTokens(active));
        Assert.Equal(0.04m, CardInspection.TotalCostUsd(active));
        Assert.Equal("Write: spec.md", CardInspection.LatestActivity(active));
        Assert.Equal("claude-sonnet-4", CardInspection.LatestModel(active.Steps[0]));
        Assert.Equal(KuggTheme.WarnHex, KuggTheme.StageColor(active));

        // Board-agnostic terminal detection: custom end state with Ended != null & Stage.Rejected
        Assert.True(CardInspection.IsTerminal(board.SafeJobs[1].Job));
        Assert.Equal(KuggTheme.GoodHex, KuggTheme.StageColor(board.SafeJobs[1].Job));
        Assert.True(CardInspection.IsTerminal(board.SafeJobs[2].Job));
        Assert.True(CardInspection.IsCancelled(board.SafeJobs[2].Job));
        Assert.Equal(KuggTheme.MutedHex, KuggTheme.StageColor(board.SafeJobs[2].Job));

        // Escaping prevents Spectre Markup crash when card stage/title contains [brackets]
        var choice = CommandHelpers.FormatCardChoice((board, board.SafeJobs[0]));
        _ = new Markup(choice);
    }

    [Fact]
    public void Palette_enter_preserves_command_arguments_and_sse_handles_multiline_frames_and_session_reset()
    {
        var runSuggestions = KuggPalette.Match(KuggCommandsIndex.Commands, "run");
        Assert.Equal("run \"Fix Orders\"", KuggPalette.ResolveEnterCommand("/run \"Fix Orders\"", selected: 0, runSuggestions));
        Assert.Equal("watch 001", KuggPalette.ResolveEnterCommand("/watch 001", selected: 0, KuggPalette.Match(KuggCommandsIndex.Commands, "watch")));
        Assert.Equal("watch", KuggPalette.ResolveEnterCommand("/wat", selected: 0, KuggPalette.Match(KuggCommandsIndex.Commands, "wat")));

        var multiLineSse = "event: message\ndata: {\"jsonrpc\":\"2.0\",\ndata: \"id\":9,\"result\":{\"ok\":true}}\n\n";
        var extracted = SseJsonParser.ExtractJsonLines(multiLineSse);
        Assert.Single(extracted);
        using var doc = JsonDocument.Parse(extracted[0]);
        Assert.Equal(9, doc.RootElement.GetProperty("id").GetInt32());

        // Codex TOML escaping preserves '$' and escapes quotes
        Assert.True(KuggMcpSetup.RegisterCodex(_tempHome, "https://kugg.example.com/$team").Ok);
        var toml = File.ReadAllText(Path.Combine(_tempHome, ".codex", "config.toml"));
        Assert.Contains("url = \"https://kugg.example.com/$team/mcp\"", toml);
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

    [Fact]
    public async Task KuggUpdater_reads_latest_stable_version_and_handles_auth_and_missing_package()
    {
        var okUpdater = new KuggUpdater(
            feed: "https://feed.example/nuget/v3/index.json",
            currentVersion: new Version(0, 1, 2),
            httpFactory: () => new HttpClient(new StubHttpHandler(req =>
            {
                Assert.Null(req.Headers.Authorization);
                return req.RequestUri!.ToString() switch
                {
                    "https://feed.example/nuget/v3/index.json" => FeedIndex(),
                    "https://packages.example/data/kugg.cli/index.json" => JsonResponse("""{"versions":["0.1.0","0.1.3","0.2.0-preview.1"]}"""),
                    _ => throw new InvalidOperationException("Unexpected request"),
                };
            })));

        var latest = await okUpdater.GetLatestStableAsync(TestContext.Current.CancellationToken);
        Assert.True(latest.Ok);
        Assert.Equal(new Version(0, 1, 3), latest.Version);

        foreach (var (status, failure) in new[] {
            (HttpStatusCode.Unauthorized, KuggFeedFailure.SignInRequired),
            (HttpStatusCode.NotFound, KuggFeedFailure.NotPublished) })
        {
            var updater = new KuggUpdater(feed: "https://feed.example/index.json",
                httpFactory: () => new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(status))));
            Assert.Equal(failure, (await updater.GetLatestStableAsync(TestContext.Current.CancellationToken)).Failure);
        }
    }

    private static HttpResponseMessage FeedIndex() => JsonResponse(
        """{"resources":[{"@type":"PackageBaseAddress/3.0.0","@id":"https://packages.example/data/"}]}""");

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    [Fact]
    public async Task GitHub_release_pins_the_checked_version_and_validates_the_package_before_install()
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = Encoding.UTF8.GetBytes("a release");
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        using var http = new HttpClient(new StubHttpHandler(request =>
        {
            Assert.Null(request.Headers.Authorization);
            return request.RequestUri!.ToString() switch
            {
                "https://github.com/jnormen/kugg/releases/latest/download/kugg.json" =>
                    JsonResponse($$"""{"version":"0.2.21","sha256":"{{hash}}"}"""),
                "https://github.com/jnormen/kugg/releases/download/v0.2.21/Kugg.Cli.0.2.21.nupkg" =>
                    new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) },
                _ => throw new InvalidOperationException("Unexpected release URL"),
            };
        }));
        var release = Assert.IsType<GitHubRelease>(await GitHubRelease.ReadAsync(http, token));
        var wrongHash = release with { Sha256 = new string('0', 64) };
        await Assert.ThrowsAsync<InvalidDataException>(() => wrongHash.DownloadAsync(http, _tempHome, token));
        Assert.Empty(Directory.GetFiles(_tempHome));
        await release.DownloadAsync(http, _tempHome, token);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(_tempHome, "Kugg.Cli.0.2.21.nupkg"), token));
    }

    [Theory]
    [InlineData("0.2.21", true)]
    [InlineData("0.2.21-rc", false)]
    [InlineData("../other", false)]
    [InlineData("0.2.21.1", false)]
    public async Task GitHub_manifest_requires_a_stable_version(string version, bool valid)
    {
        var hash = new string('a', 64);
        var updater = new KuggUpdater(feed: "github", httpFactory: () => new HttpClient(new StubHttpHandler(
            _ => JsonResponse($$"""{"version":"{{version}}","sha256":"{{hash}}"}"""))));
        Assert.Equal(valid, (await updater.GetLatestStableAsync(TestContext.Current.CancellationToken)).Ok);
    }

    [Theory]
    [InlineData("github")]
    [InlineData("https://jnormen.github.io/kugg/index.json")]
    public async Task GitHub_manifest_requires_a_hash_and_never_falls_back_to_other_feeds(string source)
    {
        var updater = new KuggUpdater(feed: source, httpFactory: () => new HttpClient(new StubHttpHandler(req =>
        {
            Assert.Equal(GitHubRelease.Latest, req.RequestUri!.AbsoluteUri);
            return JsonResponse("""{"version":"0.2.21"}""");
        })));
        Assert.Equal(KuggFeedFailure.NotPublished, (await updater.GetLatestStableAsync(TestContext.Current.CancellationToken)).Failure);
    }

    [Fact]
    public async Task Update_source_can_be_disabled_and_supports_offline_packages()
    {
        var token = TestContext.Current.CancellationToken;
        static HttpClient NoNetwork() => throw new InvalidOperationException("No feed request expected.");
        var unconfigured = new KuggUpdater(feed: "off", httpFactory: NoNetwork);
        Assert.Equal(KuggFeedFailure.NotConfigured, (await unconfigured.GetLatestStableAsync(token)).Failure);
        foreach (var package in new[] { "Kugg.Cli.1.2.3.nupkg", "Kugg.Cli.2.0.0-rc.nupkg", "Other.4.0.0.nupkg" })
            File.WriteAllText(Path.Combine(_tempHome, package), "");
        var local = new KuggUpdater(feed: _tempHome, httpFactory: NoNetwork);
        Assert.Equal(new Version(1, 2, 3), (await local.GetLatestStableAsync(token)).Version);
    }

    [Fact]
    public async Task KuggUpdateGate_continues_cleanly_when_current_or_offline()
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(output),
        });

        var upToDate = new KuggUpdater(
            feed: "https://feed.example/nuget/v3/index.json",
            currentVersion: new Version(0, 1, 3),
            httpFactory: () => new HttpClient(new StubHttpHandler(req => req.RequestUri!.Host == "feed.example"
                ? FeedIndex() : JsonResponse("""{"versions":["0.1.3"]}"""))));

        var currentRes = await KuggUpdateGate.EnsureLatestAsync(console, updater: upToDate, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(KuggUpdateGateResult.Continue, currentRes);
        Assert.Contains("up to date", output.ToString());

        var offline = new KuggUpdater(feed: "https://feed.example/index.json",
            httpFactory: () => new HttpClient(new StubHttpHandler(_ => throw new HttpRequestException())));
        var offlineRes = await KuggUpdateGate.EnsureLatestAsync(console, updater: offline, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(KuggUpdateGateResult.Continue, offlineRes);
        Assert.Contains("Update check skipped", output.ToString());
        var failed = KuggUpdateGate.Finish(console, new(1, "", "Download failed [503]"), new Version(2, 0), new Version(1, 0));
        Assert.Equal(KuggUpdateGateResult.Continue, failed);
        Assert.Contains("Download failed [503]", output.ToString());
        Assert.Contains("Continuing this session on v1.0", output.ToString());
    }

    [Fact]
    public void KuggMcpSetup_IsSetupNeeded_becomes_false_after_install()
    {
        Assert.True(KuggMcpSetup.IsSetupNeeded(_tempHome));
        KuggMcpSetup.InstallFactorySkill(_tempHome);
        KuggMcpSetup.RegisterCopilot(_tempHome, explicitHttpUrl: null);
        KuggMcpSetup.RegisterCodex(_tempHome, explicitHttpUrl: null);
        Assert.False(KuggMcpSetup.IsSetupNeeded(_tempHome));
    }

    [Fact]
    public void KuggLockedToolReplacer_moves_aside_and_restores_cleanly()
    {
        var toolsRoot = Path.Combine(_tempHome, "tools");
        var storeDir = Path.Combine(toolsRoot, ".store", "kugg.cli", "0.1.2");
        Directory.CreateDirectory(storeDir);
        var shim = Path.Combine(toolsRoot, "kugg.exe");
        var dll = Path.Combine(storeDir, "kugg.dll");
        File.WriteAllText(shim, "shim");
        File.WriteAllText(dll, "dll");

        var moved = KuggLockedToolReplacer.MoveAside(toolsRoot, "Kugg.Cli", "0.1.2", "kugg");
        Assert.False(File.Exists(shim));
        Assert.False(File.Exists(dll));

        KuggLockedToolReplacer.Restore(moved);
        Assert.True(File.Exists(shim));
        Assert.True(File.Exists(dll));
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

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var idx = 0;
        while ((idx = text.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += needle.Length;
        }
        return count;
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
