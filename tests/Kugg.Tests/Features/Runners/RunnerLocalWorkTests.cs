using Kugg.Domain.Cards;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Tests.Features.CardExecution;

namespace Kugg.Tests.Features.Runners;

/// <summary>A board that says where to push keeps earlier commits on the computer that made them.</summary>
public sealed class RunnerLocalWorkTests
{
    private static readonly GitCli Git = new(new ProcessRunner());

    /// <summary>A repository with an origin, a board that builds, checks and shares, and two computers.</summary>
    private sealed class Team : IAsyncDisposable
    {
        public required SampleRepository Sample { get; init; }
        public required McpDashboard Dashboard { get; init; }
        public required string Address { get; init; }
        public string Origin => Path.Combine(Sample.Root, "shared.git");
        public RecordingLogger Log { get; } = new();
        public HttpClient Http { get; } = new() { Timeout = Timeout.InfiniteTimeSpan };

        public static async Task<Team> StartAsync()
        {
            var token = TestContext.Current.CancellationToken;
            var address = $"example.test/team/{Guid.NewGuid():N}";
            var sample = await SampleRepository.CreateAsync("code", $"https://{address}", ("build", "check"), ("check", "share"), ("share", "done"));
            Assert.True((await Git.RunAsync(sample.Root, "clone --bare repo shared.git", token)).Succeeded);
            await RedirectAsync(sample.Root, sample.Repo, address);
            var board = Workspaces.BoardFolder(sample.Workspace, SampleRepository.Key);
            Directory.CreateDirectory(Path.Combine(board, "skills", "share"));
            File.WriteAllText(Path.Combine(board, "skills", "share", "SKILL.md"), "---\nname: Share\naccess: write\npushes: true\n---\n\nShare the branch.\n");
            File.WriteAllText(Path.Combine(board, "steps", "share.yaml"),
                "id: share\nname: share\nagents:\n  - id: code\n    skill: share\nroutes:\n  - outcome: completed\n    to: done\n");
            // As for a team: the server keeps the board, and every computer has a checkout of its own.
            sample.ForgetCheckout();
            WorkspaceRepos.AttachRunner(sample.Workspace, address);
            return new() { Sample = sample, Address = address, Dashboard = await McpDashboard.StartAsync(sample.Home, runnerLease: TimeSpan.FromMinutes(1)) };
        }

        private static async Task RedirectAsync(string root, string checkout, string address) =>
            Assert.True((await Git.RunAsync(checkout, $"config url.{new Uri(Path.Combine(root, "shared.git")).AbsoluteUri}.insteadOf https://{address}", TestContext.Current.CancellationToken)).Succeeded);

        public async Task<RemoteRunner> ComputerAsync(string name, RecordingAgent agent, string? owner = null)
        {
            var token = TestContext.Current.CancellationToken;
            var checkout = Path.Combine(Sample.Root, name);
            Assert.True((await Git.RunAsync(Sample.Root, $"clone -q shared.git {name}", token)).Succeeded);
            foreach (var command in new[] { $"remote set-url origin https://{Address}", $"config user.name {owner ?? "Test"}", "config user.email test@example.com" })
                Assert.True((await Git.RunAsync(checkout, command, token)).Succeeded);
            await RedirectAsync(Sample.Root, checkout, Address);
            return new(Http, Dashboard.Server.Url, new ProcessRunner(), Log)
            {
                Agents = _ => agent, Clis = ["claude"], Home = name, Checkouts = [checkout],
                RegistryPath = Path.Combine(Sample.Root, name + ".json"),
            };
        }

        public async Task<string> OriginRefsAsync() =>
            (await Git.RunAsync(Origin, "for-each-ref --format=\"%(refname:short) %(objectname)\" refs/heads", TestContext.Current.CancellationToken)).Output;

        public async ValueTask DisposeAsync()
        {
            foreach (var entry in Log.Entries) TestContext.Current.TestOutputHelper?.WriteLine($"{entry.Message} {entry.Error}");
            Http.Dispose();
            await Dashboard.DisposeAsync();
            Sample.Dispose();
        }
    }

    private static async Task CommitAsync(string worktree, string file, CancellationToken token)
    {
        await File.WriteAllTextAsync(Path.Combine(worktree, file), "work", token);
        Assert.True((await Git.RunAsync(worktree, $"add {file}", token)).Succeeded);
        Assert.True((await Git.RunAsync(worktree, $"commit -q -m {file}", token)).Succeeded);
    }

    private static async Task<(bool Failed, string Text)> TakeOverAsync(Team team, string id, string startedBy, bool startOver)
    {
        var card = await team.Sample.CardWhenAsync(id, card => card.Assignment != null);
        var result = await team.Dashboard.Client.CallToolAsync("take_over_card", new Dictionary<string, object?>
        {
            ["board"] = team.Sample.BoardId, ["card"] = id, ["cli"] = "claude", ["startedBy"] = startedBy,
            ["queuedAssignment"] = card.Assignment!.Id, ["startOver"] = startOver,
        }, cancellationToken: TestContext.Current.CancellationToken);
        return (result.IsError == true, ((ModelContextProtocol.Protocol.TextContentBlock)result.Content.Single()).Text);
    }

    [Fact]
    public async Task AColleagueChoosesToStartOverOrWait_When_TheWorkIsNotPushed()
    {
        // Arrange: Johan has built, and nothing is pushed.
        var token = TestContext.Current.CancellationToken;
        await using var team = await Team.StartAsync();
        var johansWork = new RecordingAgent(async (run, ct) => { await CommitAsync(run.WorkingDirectory, "johan.txt", ct); return "completed"; });
        var johan = await team.ComputerAsync("one", johansWork, "Johan");
        var sawJohansFile = false;
        var lasse = await team.ComputerAsync("two", new RecordingAgent(async (run, ct) =>
        {
            sawJohansFile |= File.Exists(Path.Combine(run.WorkingDirectory, "johan.txt"));
            if (!File.Exists(Path.Combine(run.WorkingDirectory, "lasse.txt"))) await CommitAsync(run.WorkingDirectory, "lasse.txt", ct);
            return "completed";
        }), "Lasse");
        var id = await team.Sample.CreateCardAsync(team.Dashboard, team.Address, "Johan");
        Assert.True(await johan.RunOnceAsync(5, token));
        var built = await team.Sample.CardWhenAsync(id, card => card.Stage == "check" && card.Assignment != null);

        // Act
        var asked = await TakeOverAsync(team, id, "Lasse", startOver: false);
        var untouched = await team.Sample.CardWhenAsync(id, _ => true);
        var started = await TakeOverAsync(team, id, "Lasse", startOver: true);
        var restarted = await team.Sample.CardWhenAsync(id, card => card.Assignment != null);
        for (var step = 0; step < 3; step++) Assert.True(await lasse.RunOnceAsync(5, token));
        var ended = await team.Sample.CardWhenAsync(id, card => card.Ended != null);

        // Assert
        Assert.True(asked.Failed);
        Assert.Contains("Johan", asked.Text);
        Assert.Contains("startOver", asked.Text);
        Assert.Equal(("Johan", built.LocalWork), (untouched.StartedBy, untouched.LocalWork));
        Assert.False(started.Failed, started.Text);
        Assert.Equal(("Lasse", "build"), (restarted.StartedBy, restarted.Stage));
        Assert.Null(restarted.LocalWork);
        Assert.Equal("Johan", Assert.Single(restarted.LeftBehind!).Owner);
        Assert.False(sawJohansFile);
        Assert.NotNull(ended.PublishedHead);
        Assert.NotEqual(built.LocalWork!.Head, ended.PublishedHead);

        // Act: Johan's computer comes back, and Johan is asked about the work that only that computer has.
        await lasse.RunOnceAsync(0, token);
        await johan.RunOnceAsync(0, token);
        var asksJohan = await team.Sample.CardWhenAsync(id, card => card.OldWork is { Count: > 0 });
        var worktree = Assert.Single(johansWork.Worktrees);
        Assert.True(Directory.Exists(worktree));
        var thrown = await team.Dashboard.Client.CallToolAsync("settle_old_work", new Dictionary<string, object?>
            { ["board"] = team.Sample.BoardId, ["card"] = id, ["throwAway"] = true }, cancellationToken: token);
        Assert.True(thrown.IsError != true);
        await johan.RunOnceAsync(0, token);

        // Assert
        var old = Assert.Single(asksJohan.OldWork!);
        Assert.Equal("Johan", old.Owner);
        Assert.Contains("1 commit", old.Detail);
        Assert.False(Directory.Exists(worktree));
        Assert.DoesNotContain("workspace/", (await Git.RunAsync(Path.Combine(team.Sample.Root, "one"), "branch --list", token)).Output);
        Assert.Null((await team.Sample.CardWhenAsync(id, _ => true)).OldWork);
    }

    [Fact]
    public async Task StartingOverOnTheSameComputerKeepsTheOldWorktree()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var team = await Team.StartAsync();
        var agent = new RecordingAgent(async (run, ct) =>
        {
            Assert.False(File.Exists(Path.Combine(run.WorkingDirectory, "built.txt")));
            await CommitAsync(run.WorkingDirectory, "built.txt", ct);
            return "completed";
        });
        var sut = await team.ComputerAsync("one", agent);
        var id = await team.Sample.CreateCardAsync(team.Dashboard, team.Address);
        Assert.True(await sut.RunOnceAsync(5, token));
        await team.Sample.CardWhenAsync(id, card => card.Stage == "check" && card.Assignment != null);

        // Act
        var started = await TakeOverAsync(team, id, "Test", startOver: true);
        Assert.False(started.Failed, started.Text);
        Assert.True(await sut.RunOnceAsync(5, token));
        await team.Sample.CardWhenAsync(id, card => card.Stage == "check" && card.Assignment != null);

        // Assert
        Assert.Equal(2, agent.Worktrees.Distinct().Count());
        Assert.All(agent.Worktrees, worktree => Assert.True(File.Exists(Path.Combine(worktree, "built.txt"))));
    }

    [Fact]
    public async Task CommitsStayOnTheComputerUntilASkillAsksForThePush()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var team = await Team.StartAsync();
        var refsAtShare = "";
        var agent = new RecordingAgent(async (run, ct) =>
        {
            if (run.PromptFile.Contains("visit-1", StringComparison.Ordinal)) await CommitAsync(run.WorkingDirectory, "built.txt", ct);
            Assert.True(File.Exists(Path.Combine(run.WorkingDirectory, "built.txt")));
            if (run.PromptFile.Contains("visit-3", StringComparison.Ordinal)) refsAtShare = await team.OriginRefsAsync();
            return "completed";
        });
        var sut = await team.ComputerAsync("one", agent);
        var other = await team.ComputerAsync("two", agent);
        var id = await team.Sample.CreateCardAsync(team.Dashboard, team.Address);

        // Act
        Assert.True(await sut.RunOnceAsync(5, token));
        var built = await team.Sample.CardWhenAsync(id, card => card.Stage == "check" && card.Assignment != null);
        var refsAfterBuild = await team.OriginRefsAsync();
        var otherGotIt = await other.RunOnceAsync(0, token);
        Assert.True(await sut.RunOnceAsync(5, token));
        await team.Sample.CardWhenAsync(id, card => card.Stage == "share" && card.Assignment != null);
        Assert.True(await sut.RunOnceAsync(5, token));
        var shared = await team.Sample.CardWhenAsync(id, card => card.Ended != null);

        // Assert
        Assert.StartsWith("main ", refsAfterBuild);
        Assert.DoesNotContain("workspace/", refsAfterBuild);
        Assert.DoesNotContain("kugg-pending", refsAfterBuild);
        Assert.Null(built.PublishedHead);
        Assert.Equal("build", built.LocalWork?.Step);
        Assert.False(otherGotIt);
        Assert.Equal(built.LocalWork?.Head, shared.PublishedHead);
        Assert.Null(shared.LocalWork);
        Assert.Contains($"{shared.Branch} {shared.PublishedHead}", refsAtShare);
    }
}
