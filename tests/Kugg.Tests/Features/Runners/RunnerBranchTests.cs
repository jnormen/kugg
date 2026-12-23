using Kugg.Domain.Cards;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;

namespace Kugg.Tests.Features.Runners;

public sealed class RunnerBranchTests
{
    private static readonly GitCli Git = new(new ProcessRunner());

    private static async Task<string> RunAsync(string dir, string args)
    {
        var result = await Git.RunAsync(dir, args, TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded, result.Combined);
        return result.Output.Trim();
    }

    private static async Task<Card> PublishedSampleAsync(SampleRepository sample, params (string File, string Text)[] shared)
    {
        foreach (var (file, text) in shared) File.WriteAllText(Path.Combine(sample.Repo, file), text);
        if (shared.Length > 0)
        {
            await RunAsync(sample.Repo, "add -A -f");
            await RunAsync(sample.Repo, "commit -m shared");
        }
        await RunAsync(sample.Root, "clone --bare repo origin.git");
        await RunAsync(sample.Repo, $"remote add origin \"{Path.Combine(sample.Root, "origin.git")}\"");
        return new() { Id = "123", Title = "Work", Branch = "workspace/sample/123", Base = "main", Worktree = Path.Combine(sample.Root, "tree") };
    }

    [Fact]
    public async Task Push_Continues_When_AnEarlierPushWasNeverRecorded()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var card = await PublishedSampleAsync(sample);
        var sut = new RunnerBranch(Git);
        var start = Assert.IsType<string>(await sut.PrepareAsync(sample.Repo, card, token));
        await RunAsync(card.Worktree!, "commit --allow-empty -m one");
        var first = await sut.PushAsync(sample.Repo, card, start, token);
        Assert.Equal(first, await sut.PushAsync(sample.Repo, card, start, token));
        await RunAsync(card.Worktree!, "commit --allow-empty -m two");

        var second = await sut.PushAsync(sample.Repo, card, start, token);

        Assert.NotEqual(first, second);
        Assert.StartsWith(second!, await RunAsync(sample.Repo, $"ls-remote origin refs/heads/{card.Branch}"));
    }

    [Fact]
    public async Task Push_LeavesABranchSomeoneElseMoved()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var card = await PublishedSampleAsync(sample);
        var sut = new RunnerBranch(Git);
        var start = Assert.IsType<string>(await sut.PrepareAsync(sample.Repo, card, token));
        await RunAsync(card.Worktree!, "commit --allow-empty -m mine");
        await RunAsync(sample.Repo, "commit --allow-empty -m theirs");
        await RunAsync(sample.Repo, $"push origin HEAD:refs/heads/{card.Branch}");
        var theirs = await RunAsync(sample.Repo, $"ls-remote origin refs/heads/{card.Branch}");

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.PushAsync(sample.Repo, card, start, token));

        Assert.Equal(theirs, await RunAsync(sample.Repo, $"ls-remote origin refs/heads/{card.Branch}"));
    }

    [Fact]
    public async Task Stage_StopsAFileOnTheListEvenWhenALaterCommitRemovedIt()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var card = await PublishedSampleAsync(sample);
        var sut = new RunnerBranch(Git, neverPush: new(NeverPush.Defaults));
        var start = Assert.IsType<string>(await sut.PrepareAsync(sample.Repo, card, token));
        File.WriteAllText(Path.Combine(card.Worktree!, ".env"), "KEY=1");
        await RunAsync(card.Worktree!, "add -f .env");
        await RunAsync(card.Worktree!, "commit -m secret");
        await RunAsync(card.Worktree!, "rm .env");
        await RunAsync(card.Worktree!, "commit -m removed");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.StageAsync(sample.Repo, card, start, "one", token));

        Assert.Contains(".env", error.Message);
        Assert.DoesNotContain("workspace/", await RunAsync(sample.Repo, "ls-remote origin"));
        Assert.DoesNotContain("kugg-pending", await RunAsync(sample.Repo, "ls-remote origin"));
    }

    [Fact]
    public async Task Prepare_HidesListedFilesFromGitWithoutChangingTheTeamsIgnoreFile()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var card = await PublishedSampleAsync(sample);
        var exclude = Path.Combine(sample.Repo, ".git", "info", "exclude");
        Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
        File.WriteAllText(exclude, "mine.txt\n");
        var start = Assert.IsType<string>(await new RunnerBranch(Git, neverPush: new([".env", "*.old"])).PrepareAsync(sample.Repo, card, token));

        var sut = new RunnerBranch(Git, neverPush: new([".env"]));
        await sut.PrepareAsync(sample.Repo, card, token);
        File.WriteAllText(Path.Combine(card.Worktree!, ".env"), "KEY=1");
        File.WriteAllText(Path.Combine(card.Worktree!, "a.old"), "kept");
        await RunAsync(card.Worktree!, "add -A");
        await RunAsync(card.Worktree!, "commit -m work");

        Assert.Equal("a.old", await RunAsync(card.Worktree!, "show --format= --name-only HEAD"));
        Assert.NotNull(await sut.StageAsync(sample.Repo, card, start, "one", token));
        Assert.StartsWith("mine.txt\n", File.ReadAllText(exclude));
        Assert.DoesNotContain("*.old", File.ReadAllText(exclude));
        Assert.False(File.Exists(Path.Combine(sample.Repo, ".gitignore")));
    }

    [Fact]
    public async Task Stage_LetsAFileThroughThatTheTeamAlreadyShares()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var card = await PublishedSampleAsync(sample, (".env.development", "PORT=1"));
        var sut = new RunnerBranch(Git, neverPush: new(NeverPush.Defaults));
        var start = Assert.IsType<string>(await sut.PrepareAsync(sample.Repo, card, token));
        File.WriteAllText(Path.Combine(card.Worktree!, ".env.development"), "PORT=2");
        await RunAsync(card.Worktree!, "commit -am port");

        Assert.NotNull(await sut.StageAsync(sample.Repo, card, start, "one", token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handoff_AcceptsRewrittenCommits_When_TheListNowStopsAFileInThem(bool stopped)
    {
        // Arrange: the job's accepted commit has a file that somebody then adds to the list.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var card = await PublishedSampleAsync(sample);
        var before = new RunnerBranch(Git, neverPush: new([]));
        var start = Assert.IsType<string>(await before.PrepareAsync(sample.Repo, card, token));
        File.WriteAllText(Path.Combine(card.Worktree!, "local.json"), "{}");
        File.WriteAllText(Path.Combine(card.Worktree!, "app.txt"), "work");
        await RunAsync(card.Worktree!, "add -A");
        await RunAsync(card.Worktree!, "commit -m work");
        card.LocalWork = new(await before.HandoffAsync(sample.Repo, card, start, token), "sample", "work");
        var sut = new RunnerBranch(Git, neverPush: new(stopped ? ["local.json"] : []));

        // Act: the file is taken out of the commits, as the message asks for.
        await RunAsync(card.Worktree!, "rm --cached local.json");
        File.Delete(Path.Combine(card.Worktree!, "local.json"));
        await RunAsync(card.Worktree!, "commit --amend -m work");
        var rewritten = await RunAsync(card.Worktree!, "rev-parse HEAD");

        // Assert: any other rewrite of accepted work is still refused.
        if (!stopped)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => sut.PrepareAsync(sample.Repo, card, token));
            await Assert.ThrowsAnyAsync<Exception>(() => sut.HandoffAsync(sample.Repo, card, card.LocalWork.Head!, token));
            return;
        }
        Assert.Equal(rewritten, await sut.HandoffAsync(sample.Repo, card, card.LocalWork.Head!, token));
        Assert.Equal(rewritten, await sut.PrepareAsync(sample.Repo, card, token));
        Assert.Equal(rewritten, await sut.PushAsync(sample.Repo, card, rewritten, token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Prepare_Continues_When_OriginRemovedTheBranchAfterItsMerge(bool merged)
    {
        // Arrange: this repository's change was delivered before another repository of the job.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var card = await PublishedSampleAsync(sample);
        var sut = new RunnerBranch(Git);
        var start = Assert.IsType<string>(await sut.PrepareAsync(sample.Repo, card, token));
        await RunAsync(card.Worktree!, "commit --allow-empty -m work");
        card.PublishedHead = await sut.PushAsync(sample.Repo, card, start, token);
        if (merged)
        {
            await RunAsync(sample.Repo, $"merge --no-ff -m merged {card.Branch}");
            await RunAsync(sample.Repo, "push origin main");
        }
        await RunAsync(sample.Repo, $"push origin --delete {card.Branch}");

        // Act
        if (!merged)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => sut.PrepareAsync(sample.Repo, card, token));
            return;
        }
        var ready = await sut.PrepareAsync(sample.Repo, card, token);
        await RunAsync(card.Worktree!, "merge --ff-only origin/main");
        var current = await sut.PushAsync(sample.Repo, card, ready!, token);

        // Assert
        Assert.Equal(card.PublishedHead, ready);
        Assert.StartsWith(current!, await RunAsync(sample.Repo, $"ls-remote origin refs/heads/{card.Branch}"));
    }
}
