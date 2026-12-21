using System.Net;
using System.Text;
using Kugg.Cli.Features.Updates;
using Spectre.Console;

namespace Kugg.UnitTests.Features.Updates;

public sealed class CliUpdateTests : CliTestHome
{
    [Theory]
    [InlineData("Kugg.Cli", "github")]
    [InlineData("Kugg.Runner", "github")]
    [InlineData("Kugg.Cli", "offline")]
    [InlineData("Kugg.Runner", "offline")]
    [InlineData("Kugg.Cli", "https://feed.example/index.json")]
    public async Task IndependentPinChecksOnlyTheExactPackageBeforeExposingAnInstallSource(string id, string source)
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = Encoding.UTF8.GetBytes("payload");
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        var name = $"{id}.1.2.3.nupkg";
        if (source == "offline")
        {
            source = Home;
            File.WriteAllBytes(Path.Combine(Home, name), bytes);
            File.WriteAllBytes(Path.Combine(Home, $"{id}.1.2.4.nupkg"), [0]);
        }
        var updater = new KuggUpdater(feed: source, httpFactory: () => new HttpClient(new StubHttpHandler(request =>
            request.RequestUri!.AbsoluteUri switch
            {
                GitHubRelease.Latest => JsonResponse($$"""{"version":"1.2.3","sha256":"{{hash}}"}"""),
                "https://api.github.com/repos/jnormen/kugg/releases/tags/v1.2.3" =>
                    JsonResponse($$"""{"assets":[{"name":"{{name}}","digest":"sha256:{{hash}}"}]}"""),
                "https://feed.example/index.json" => FeedIndex(),
                "https://packages.example/data/kugg.cli/index.json" => JsonResponse("""{"versions":["1.2.3"]}"""),
                var url when url == $"https://github.com/jnormen/kugg/releases/download/v1.2.3/{name}"
                    || url == "https://packages.example/data/kugg.cli/1.2.3/kugg.cli.1.2.3.nupkg" =>
                    new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) },
                _ => throw new InvalidOperationException("Unexpected source")
            })));
        if (source != Home) Assert.True((await updater.GetLatestStableAsync(ct)).Ok);
        foreach (var invalid in new[] { "bad pin", new string('0', 64) })
        {
            var rejected = Directory.CreateDirectory(Path.Combine(Home, invalid)).FullName;
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                updater.PrepareSourceAsync(rejected, id, new Version(1, 2, 3), invalid, ct));
            Assert.False(File.Exists(Path.Combine(rejected, "source.config")));
        }
        var folder = Directory.CreateDirectory(Path.Combine(Home, "source")).FullName;
        var config = await updater.PrepareSourceAsync(folder, id, new Version(1, 2, 3), hash, ct);
        Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(Directory.GetFiles(folder, "*.nupkg"))));
        Assert.Contains("source.config", config);
        Assert.Contains("<clear />", File.ReadAllText(Path.Combine(folder, "source.config")));
    }

    [Fact]
    public async Task InterruptedActivationRestoresStoreAndShimEvenAfterAPartialInstall()
    {
        var old = Directory.CreateDirectory(Path.Combine(Home, ".store", "kugg.cli", "0.1.2")).FullName;
        var shim = Path.Combine(Home, "kugg.exe");
        var dll = Path.Combine(old, "kugg.dll");
        File.WriteAllText(shim, "old command");
        File.WriteAllText(dll, "old tool");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            KuggLockedToolReplacer.ActivateAsync(Home, "0.1.2", () =>
            {
                Assert.False(File.Exists(shim));
                File.WriteAllText(shim, "incomplete command");
                throw new OperationCanceledException();
            }));
        Assert.Equal("old command", File.ReadAllText(shim));
        Assert.Equal("old tool", File.ReadAllText(dll));
    }

    [Fact]
    public void GlobalToolDetectionResolvesLinkedHomeAndExcludesOtherInstallations()
    {
        var toolHome = Path.Combine(Home, "home");
        var root = Directory.CreateDirectory(Path.Combine(toolHome, "tools")).FullName;
        var cli = Directory.CreateDirectory(Path.Combine(root, ".store", "kugg.cli")).FullName;
        Assert.True(KuggUpdater.IsGlobalInstallation(cli, root));
        Assert.False(KuggUpdater.IsGlobalInstallation(Path.Combine(root, ".store-other", "foo"), root));
        if (OperatingSystem.IsWindows()) return;
        var alias = Path.Combine(Home, "alias");
        Directory.CreateSymbolicLink(alias, toolHome);
        Assert.True(KuggUpdater.IsGlobalInstallation(cli, Path.Combine(alias, "tools")));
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
        var download = GitHubRelease.DownloadRunnerAsync(http, Home, new(0, 2, 70), token);
        if (correct)
        {
            await download;
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(Home, "Kugg.Runner.0.2.70.nupkg"), token));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => download);
            Assert.Empty(Directory.GetFiles(Home));
        }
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
        await Assert.ThrowsAsync<InvalidDataException>(() => wrongHash.DownloadAsync(http, Home, token));
        Assert.Empty(Directory.GetFiles(Home));
        await release.DownloadAsync(http, Home, token);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(Home, "Kugg.Cli.0.2.21.nupkg"), token));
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
            File.WriteAllText(Path.Combine(Home, package), "");
        var local = new KuggUpdater(feed: Home, httpFactory: NoNetwork);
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
    public void KuggLockedToolReplacer_moves_aside_and_restores_cleanly()
    {
        var toolsRoot = Path.Combine(Home, "tools");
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
}
