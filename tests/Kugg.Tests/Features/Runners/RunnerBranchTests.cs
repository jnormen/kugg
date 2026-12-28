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
    public async Task Stage_StopsASecretFileEvenWhenALaterCommitRemovedIt()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var card = await PublishedSampleAsync(sample);
        var sut = new RunnerBranch(Git);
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
    public async Task Prepare_HidesSecretFilesFromGitWithoutChangingTheRepositorysIgnoreFile()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var card = await PublishedSampleAsync(sample);
        var exclude = Path.Combine(sample.Repo, ".git", "info", "exclude");
        Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
        // The block an earlier version wrote is replaced.
        File.WriteAllText(exclude, "mine.txt\n# Kugg: files that jobs never push. Change the list in the workspace's repository settings.\n*.old\n# Kugg: end\n");
        var sut = new RunnerBranch(Git);
        var start = Assert.IsType<string>(await sut.PrepareAsync(sample.Repo, card, token));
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
        var sut = new RunnerBranch(Git);
        var start = Assert.IsType<string>(await sut.PrepareAsync(sample.Repo, card, token));
        File.WriteAllText(Path.Combine(card.Worktree!, ".env.development"), "PORT=2");
        await RunAsync(card.Worktree!, "commit -am port");

        Assert.NotNull(await sut.StageAsync(sample.Repo, card, start, "one", token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handoff_AcceptsRewrittenCommits_When_TheIgnoreFileNowStopsAFileInThem(bool stopped)
    {
        // Arrange: the job's accepted commit has a file that somebody then adds to .gitignore on the base branch.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var card = await PublishedSampleAsync(sample);
        var sut = new RunnerBranch(Git);
        var start = Assert.IsType<string>(await sut.PrepareAsync(sample.Repo, card, token));
        File.WriteAllText(Path.Combine(card.Worktree!, "local.json"), "{}");
        File.WriteAllText(Path.Combine(card.Worktree!, "app.txt"), "work");
        await RunAsync(card.Worktree!, "add -A");
        await RunAsync(card.Worktree!, "commit -m work");
        card.LocalWork = new(await sut.HandoffAsync(sample.Repo, card, start, token), "sample", "work");
        if (stopped)
        {
            File.WriteAllText(Path.Combine(sample.Repo, ".gitignore"), "local.json\n");
            await RunAsync(sample.Repo, "add .gitignore");
            await RunAsync(sample.Repo, "commit -m ignore");
            await RunAsync(sample.Repo, $"push origin HEAD:refs/heads/{card.Base}");
            await RunAsync(sample.Repo, $"update-ref refs/remotes/origin/{card.Base} HEAD~1");
        }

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
        Assert.Equal(rewritten, await sut.PrepareAsync(sample.Repo, card, token));
        Assert.Equal(rewritten, await sut.HandoffAsync(sample.Repo, card, card.LocalWork.Head!, token));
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

    // Somebody cleaned the history of main and pushed it with force.
    private static async Task<string> RewriteBaseAsync(SampleRepository sample)
    {
        var origin = Path.Combine(sample.Root, "origin.git");
        var rewritten = await RunAsync(sample.Repo, $"-c user.name=Test -c user.email=test@example.com --git-dir=\"{origin}\" commit-tree refs/heads/main^{{tree}} -m rewritten");
        await RunAsync(origin, $"update-ref refs/heads/main {rewritten}");
        return rewritten;
    }

    [Fact]
    public async Task Prepare_StartsFromTheBaseOnOrigin_When_ItsHistoryWasRewritten()
    {
        // Arrange: this computer has fetched the old history for an earlier job.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var earlier = await PublishedSampleAsync(sample);
        var sut = new RunnerBranch(Git);
        await sut.PrepareAsync(sample.Repo, earlier, token);
        var rewritten = await RewriteBaseAsync(sample);
        var card = new Card { Id = "124", Title = "Next", Branch = "workspace/sample/124", Base = "main", Worktree = Path.Combine(sample.Root, "next") };

        // Act
        var start = await sut.PrepareAsync(sample.Repo, card, token);

        // Assert
        Assert.Equal(rewritten, start);
        Assert.Equal(rewritten, await RunAsync(card.Worktree!, "rev-parse HEAD"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AJobWithASharedBranch_KeepsItsProtection_When_TheBaseWasRewritten(bool branchToo)
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var card = await PublishedSampleAsync(sample);
        var sut = new RunnerBranch(Git);
        var start = Assert.IsType<string>(await sut.PrepareAsync(sample.Repo, card, token));
        await RunAsync(card.Worktree!, "commit --allow-empty -m one");
        card.PublishedHead = await sut.PushAsync(sample.Repo, card, start, token);
        await RunAsync(sample.Repo, "fetch -q origin");
        var rewritten = await RewriteBaseAsync(sample);
        if (branchToo) await RunAsync(Path.Combine(sample.Root, "origin.git"), $"update-ref refs/heads/{card.Branch} {rewritten}");

        // Act and assert: only the base may have a new history. A job branch that someone rewrote is still refused.
        if (branchToo)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => sut.PrepareAsync(sample.Repo, card, token));
            Assert.StartsWith(rewritten, await RunAsync(sample.Repo, $"ls-remote origin refs/heads/{card.Branch}"));
            return;
        }
        Assert.Equal(card.PublishedHead, await sut.PrepareAsync(sample.Repo, card, token));
        await RunAsync(card.Worktree!, "commit --allow-empty -m two");
        var second = await sut.PushAsync(sample.Repo, card, card.PublishedHead!, token);
        Assert.StartsWith(second!, await RunAsync(sample.Repo, $"ls-remote origin refs/heads/{card.Branch}"));
    }

    [Fact]
    public async Task Push_StopsAForcedFileThatTheSharedIgnoreFileNames()
    {
        // Arrange: the team ignores two files. The job forces both in and removes the rule in its own branch.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.Combine(sample.Repo, "web"));
        var card = await PublishedSampleAsync(sample, (".gitignore", "secrets.json\n*.dat\n!open.dat\nshared.cfg\n"), (Path.Combine("web", ".gitignore"), "local/\n"), ("shared.cfg", "1"));
        File.AppendAllText(Path.Combine(sample.Repo, ".git", "info", "exclude"), "mine.txt\n");
        var sut = new RunnerBranch(Git);
        var start = Assert.IsType<string>(await sut.PrepareAsync(sample.Repo, card, token));
        Directory.CreateDirectory(Path.Combine(card.Worktree!, "web", "local"));
        foreach (var file in new[] { "secrets.json", "a.dat", "open.dat", "shared.cfg", "mine.txt", Path.Combine("web", "local", "note.txt") })
            File.WriteAllText(Path.Combine(card.Worktree!, file), "2");
        File.WriteAllText(Path.Combine(card.Worktree!, ".gitignore"), "");
        await RunAsync(card.Worktree!, "add -A -f");
        await RunAsync(card.Worktree!, "commit -m forced");

        // Act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.PushAsync(sample.Repo, card, start, token));

        // Assert: a file the team shares already, an exception and the person's own list do not count.
        Assert.Contains("secrets.json", error.Message);
        Assert.Contains("a.dat", error.Message);
        Assert.Contains("web/local/note.txt", error.Message);
        Assert.DoesNotContain("open.dat", error.Message);
        Assert.DoesNotContain("shared.cfg", error.Message);
        Assert.DoesNotContain("mine.txt", error.Message);
        Assert.DoesNotContain("workspace/", await RunAsync(sample.Repo, "ls-remote origin"));
    }

    [Fact]
    public async Task Push_FollowsTheDefaultBranchsIgnoreFile_When_TheJobStartsFromAnother()
    {
        // Arrange: the rule was merged to main after the release branch left it.
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        await RunAsync(sample.Repo, "branch release/1");
        var card = await PublishedSampleAsync(sample, (".gitignore", "local.json\n"));
        card.Base = "release/1";
        var sut = new RunnerBranch(Git);
        var start = Assert.IsType<string>(await sut.PrepareAsync(sample.Repo, card, token));
        File.WriteAllText(Path.Combine(card.Worktree!, "local.json"), "2");
        await RunAsync(card.Worktree!, "add -A");
        await RunAsync(card.Worktree!, "commit -m work");

        // Act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.PushAsync(sample.Repo, card, start, token));

        // Assert
        Assert.Contains("local.json", error.Message);
    }
}
