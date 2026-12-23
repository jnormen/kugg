using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Kugg.Cli.Features.Checkouts;
using Kugg.Cli.Features.LocalServer;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Kugg.Tests.Features.Runners;

public sealed class RunnerAdvertisementTests : CliTestHome
{
    private const string Server = "https://team.example/";

    [Fact]
    public async Task RunnerDeclaresOptionalMeasurementsForAnyAdapter()
    {
        var sent = new List<RunnerCall>();
        using var http = new HttpClient(Capture(sent));
        var runner = new RemoteRunner(http, Server, new(), NullLogger.Instance)
        {
            RegistryPath = null, Clis = ["cloud-x", "codex", "other"],
            Measurements = id => id == "cloud-x" ? new(true, true, true, false, false) : AgentCli.Measurements(id)
        };
        await runner.RunOnceAsync(0, TestContext.Current.CancellationToken);
        var poll = Assert.Single(sent, call => call.Clis != null);
        var support = Assert.IsAssignableFrom<IReadOnlyDictionary<string, MeasurementSupport>>(poll.Measurements);
        Assert.True(support["cloud-x"].Cost);
        Assert.False(support["cloud-x"].Tools);
        Assert.False(support["codex"].Cost);
        Assert.DoesNotContain("other", support.Keys);
    }

    [Theory]
    [InlineData("?token=dummy")]
    [InlineData("#dummy")]
    public async Task ChangedOrNewUnsafeOriginNeverAppearsInRegistrationTakeOrCleanup(string suffix)
    {
        using var sample = await SampleRepository.CreateAsync(("fold", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var registry = Path.Combine(Home, "repos.json");
        var safe = $"example.test/{Guid.NewGuid():N}";
        Assert.True((await git.RunAsync(sample.Repo, $"remote add origin https://{safe}.git", token)).Succeeded);
        WorkspaceRepos.Add(sample.Workspace, sample.Repo);
        RepoRegistry.Remember(sample.Repo, registry);
        var sent = new List<RunnerCall>();
        using var http = new HttpClient(Capture(sent));
        var runner = new RemoteRunner(http, Server, new(), NullLogger.Instance)
            { Checkouts = [sample.Repo], RegistryPath = registry, Clis = ["claude"] };
        await runner.RunOnceAsync(0, token);
        Assert.Equal(2, sent.Count);
        Assert.All(sent, call => Assert.Contains(safe, call.Repositories!));
        sent.Clear();
        Assert.True((await git.RunAsync(sample.Repo, $"remote set-url origin \"https://{safe}.git{suffix}\"", token)).Succeeded);
        await Assert.ThrowsAsync<InvalidOperationException>(() => CheckoutCommand.ReadAsync(sample.Repo, new(), Home, true, token));
        var remote = Path.Combine(Home, "remote.json");
        RepoRegistry.TryRememberForRunner(sample.Repo, remote);
        Assert.False(File.Exists(remote));
        RepoRegistry.Remember(Home, registry);
        Assert.DoesNotContain("dummy", File.ReadAllText(registry));
        await runner.RunOnceAsync(0, token);
        Assert.Equal(2, sent.Count);
        Assert.All(sent, call => Assert.DoesNotContain(safe, JsonSerializer.Serialize(call)));
    }

    [Fact]
    public async Task PersonalRunnerNarrowsBothPollsToCurrentTokenWithoutAddingCheckouts()
    {
        using var a = await SampleRepository.CreateAsync(("fold", "done"));
        using var b = await SampleRepository.CreateAsync(("pack", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        Assert.True((await git.RunAsync(b.Repo, "config user.name Other", token)).Succeeded);
        var path = Path.Combine(Home, "token");
        var registry = Path.Combine(Home, "repos.json");
        RepoRegistry.Remember(a.Repo, registry);
        RepoRegistry.Remember(b.Repo, registry);
        var sent = new List<RunnerCall>();
        using var http = new HttpClient(new ServerAccess.Credentials(Server, path, Capture(sent)));
        var runner = new RemoteRunner(http, Server, new(), NullLogger.Instance)
            { RegistryPath = registry, Clis = ["claude"] };
        foreach (var (checkout, owner) in new[] { (a.Repo, "Test"), (b.Repo, "Other") })
        {
            sent.Clear();
            var identity = WorkspaceRepo.At(checkout).Identity;
            List<Claim> claims = [new("roles", "Kugg.Runner"), new("kugg_owner", owner), new("kugg_repository", identity)];
            if (owner == "Other") claims.Add(new("kugg_repository", "unavailable"));
            File.WriteAllText(path, new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(claims: claims)));
            await runner.RunOnceAsync(0, token);
            Assert.Equal(2, sent.Count);
            Assert.Equal([owner], sent[0].Owners!);
            Assert.All(sent, call =>
            {
                Assert.Equal([identity], call.Repositories!);
                Assert.Equal(new KeyValuePair<string, string>(identity, owner), Assert.Single(call.CheckoutOwners!));
            });
        }
        File.WriteAllText(path, "opaque");
        sent.Clear();
        await runner.RunOnceAsync(0, token);
        Assert.Equal(2, sent.Count);
        Assert.All(sent, call =>
        {
            Assert.Contains(a.Repo, call.Repositories!);
            Assert.Contains(b.Repo, call.Repositories!);
        });
    }

    [Fact]
    public async Task ChangedGitOwnerReplacesThePreviousIdentityOnBothRequests()
    {
        using var sample = await SampleRepository.CreateAsync(("fold", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var sent = new List<RunnerCall>();
        using var http = new HttpClient(Capture(sent));
        var runner = new RemoteRunner(http, Server, new(), NullLogger.Instance)
            { Checkouts = [sample.Repo], RegistryPath = null, Clis = ["fourth-cli"] };
        foreach (var owner in new[] { "owner-first", "owner-second" })
        {
            sent.Clear();
            Assert.True((await git.RunAsync(sample.Repo, $"config user.name {owner}", token)).Succeeded);
            await runner.RunOnceAsync(0, token);
            Assert.Equal(2, sent.Count);
            Assert.Contains(owner, sent[0].Owners!);
            var identity = WorkspaceRepo.At(sample.Repo).Identity;
            Assert.All(sent, call => Assert.Equal(owner, call.CheckoutOwners![identity]));
        }
        Assert.DoesNotContain("owner-first", sent[0].Owners!);
    }

    [Fact]
    public async Task Poll_OffersTheOtherRepositories_When_OneCheckoutCannotBeRead()
    {
        // Arrange
        using var locked = await SampleRepository.CreateAsync(("fold", "done"));
        using var readable = await SampleRepository.CreateAsync(("fold", "done"));
        var lockedId = WorkspaceRepo.At(locked.Repo).Identity;
        var readableId = WorkspaceRepo.At(readable.Repo).Identity;
        var sent = new List<RunnerCall>();
        using var http = new HttpClient(Capture(sent));
        var sut = new RemoteRunner(http, Server, new(), NullLogger.Instance)
            { Checkouts = [locked.Repo, readable.Repo], RegistryPath = null, Clis = ["claude"] };

        // Act
        using (File.Open(Path.Combine(locked.Repo, ".git", "config"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await sut.RunOnceAsync(0, TestContext.Current.CancellationToken);
        var during = sent[0].Repositories!;
        sent.Clear();
        await sut.RunOnceAsync(0, TestContext.Current.CancellationToken);

        // Assert: the checkout returns once it can be read.
        Assert.Contains(readableId, during);
        Assert.DoesNotContain(lockedId, during);
        Assert.Contains(lockedId, sent[0].Repositories!);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(null)]
    public async Task Runner_KeepsAskingForWork_When_APollFailsUnexpectedly(int? steps)
    {
        // Arrange: the first poll meets a folder this user may not read.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(30));
        var clock = new FakeTimeProvider();
        var polls = 0;
        var asked = false;
        using var http = new HttpClient(new StubHttpHandler(_ =>
        {
            asked = true;
            stop.Cancel();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }));
        var sut = new RemoteRunner(http, Server, new(), NullLogger.Instance)
        {
            Team = true, RegistryPath = null, Clis = ["claude"], Clock = clock, MaxConcurrentSteps = steps,
            Measurements = _ => Interlocked.Increment(ref polls) == 1 ? throw new UnauthorizedAccessException("denied") : null
        };

        // Act
        var running = sut.RunAsync(stop.Token);
        while (!running.IsCompleted)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(running, Task.Delay(10, CancellationToken.None));
        }
        await running;

        // Assert
        Assert.True(asked);
    }

    private static StubHttpHandler Capture(List<RunnerCall> sent) => new(async (request, token) =>
    {
        sent.Add(JsonSerializer.Deserialize<RunnerCall>(await request.Content!.ReadAsStringAsync(token), BoardJson.Options)!);
        if (request.RequestUri!.AbsolutePath.EndsWith("/cleanup", StringComparison.Ordinal))
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
        var response = new HttpResponseMessage(HttpStatusCode.NoContent);
        response.Headers.Add("X-Kugg-Cleanups", "1");
        return response;
    });
}
