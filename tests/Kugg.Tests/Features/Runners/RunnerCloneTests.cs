using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using Kugg.Tests.Features.CardExecution;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kugg.Tests.Features.Runners;

public sealed class RunnerCloneTests
{
    private static readonly GitCli Git = new(new ProcessRunner());

    [Fact]
    public async Task ARunnerWithoutTheRepositoryClonesItOnceAndWorksInIt()
    {
        using var sample = await SampleRepository.CreateAsync(("analyze", "done"));
        var token = TestContext.Current.CancellationToken;
        var address = $"example.test/team/{Guid.NewGuid():N}";
        var bare = Path.Combine(sample.Root, "shared.git");
        Assert.True((await Git.RunAsync(sample.Root, "clone --bare repo shared.git", token)).Succeeded);
        WorkspaceRepos.AttachRunner(sample.Workspace, address);
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var agent = new RecordingAgent();
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var sut = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => agent, Clis = ["claude"], RegistryPath = Path.Combine(sample.Root, "repos.json"),
            Clones = new(new ProcessRunner(), Path.Combine(sample.Root, "clones"))
                { Options = $"-c \"url.{new Uri(bare).AbsoluteUri}.insteadOf=https://{address}\"" },
        };
        var cards = new List<string>();
        for (var i = 0; i < 2; i++)
        {
            cards.Add(await sample.CreateCardAsync(dashboard, address));
            Assert.True(await sut.RunOnceAsync(5, token));
        }

        foreach (var id in cards)
        {
            var card = await sample.CardWhenAsync(id, card => card.Ended != null);
            Assert.Equal(("done", "main"), (card.Stage, card.Base));
        }
        Assert.Equal(2, agent.Worktrees.Distinct().Count());
        var clone = Assert.Single(Directory.GetDirectories(Path.Combine(sample.Root, "clones", "example.test", "team")));
        Assert.Equal(address, RepoAddress.Of(clone));
    }

    [Fact]
    public async Task AFailedCloneSaysWhatToDoAndLeavesNothingBehind()
    {
        var folder = Directory.CreateTempSubdirectory("clone-fails-").FullName;
        try
        {
            RepoClones sut = new(new ProcessRunner(), folder) { Options = $"-c \"url.{new Uri(Path.Combine(folder, "missing.git")).AbsoluteUri}.insteadOf=https://example.test/team/none\"", UseSsh = false };

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.EnsureAsync("example.test/team/none", TestContext.Current.CancellationToken));

            Assert.Contains("example.test/team/none", error.Message);
            Assert.Contains("sign in", error.Message);
            Assert.Empty(Directory.GetDirectories(Path.Combine(folder, "example.test", "team")));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
