using Kugg.Domain.Cards;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using Kugg.Tests.Features.CardExecution;
using static Kugg.Tests.Features.Runners.RepositoryTeam;

namespace Kugg.Tests.Features.Runners;

/// <summary>A board that says where to push keeps earlier commits on the computer that made them.</summary>
public sealed class RunnerLocalWorkTests
{
    private static readonly GitCli Git = new(new ProcessRunner());

    [Fact]
    public async Task OneJobChangesSeveralRepositories()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
        await team.ConnectOtherAsync();
        string[] paths = [];
        var agent = new RecordingAgent(async (run, ct) =>
        {
            var trees = Worktrees(run);
            paths = [.. trees.Values];
            Assert.Equal(run.WorkingDirectory, trees[team.Address]);
            Assert.Contains(trees[team.OtherAddress], await File.ReadAllTextAsync(run.PromptFile, ct));
            if (run.PromptFile.Contains("visit-1", StringComparison.Ordinal))
                foreach (var tree in trees.Values) await CommitAsync(tree, "built.txt", ct);
            Assert.All(trees.Values, tree => Assert.True(File.Exists(Path.Combine(tree, "built.txt"))));
            return "completed";
        });
        var sut = await team.ComputerAsync("one", agent);
        var id = await team.Sample.CreateCardAsync(team.Dashboard, team.Address, more: new() { ["otherRepositories"] = new[] { team.OtherAddress } });

        // Act
        Assert.True(await sut.RunOnceAsync(5, token));
        var built = await team.Sample.CardWhenAsync(id, card => card.Stage == "check" && card.Assignment != null);
        var refsAfterBuild = await team.OriginRefsAsync(team.OtherOrigin);
        Assert.True(await sut.RunOnceAsync(5, token));
        await team.Sample.CardWhenAsync(id, card => card.Stage == "share" && card.Assignment != null);
        Assert.True(await sut.RunOnceAsync(5, token));
        var shared = await team.Sample.CardWhenAsync(id, card => card.Ended != null);

        // Assert
        Assert.DoesNotContain("workspace/", refsAfterBuild);
        var changes = await File.ReadAllTextAsync(Path.Combine(team.Sample.Store.JobDirectory(id), CardChanges.FileName), token);
        Assert.All(new[] { team.Address, team.OtherAddress }, address => Assert.Contains($"b/{address.Split('/')[^1]}/built.txt", changes));
        Assert.NotNull(Assert.Single(built.OtherRepositories!).LocalHead);
        var other = Assert.Single(shared.OtherRepositories!);
        Assert.Null(other.LocalHead);
        Assert.Contains($"{shared.Branch} {shared.PublishedHead}", await team.OriginRefsAsync());
        Assert.Contains($"{shared.Branch} {other.PublishedHead}", await team.OriginRefsAsync(team.OtherOrigin));

        // Act: the finished job gives back a worktree in each repository.
        await sut.RunOnceAsync(0, token);

        // Assert
        Assert.All(paths, tree => Assert.False(Directory.Exists(tree)));
        Assert.Null((await team.Sample.CardWhenAsync(id, _ => true)).OldWork);
    }

    [Fact]
    public async Task AJobWithoutABaseBranchStartsFromTheDefaultBranch_When_TheCheckoutIsOnAnother()
    {
        // Arrange: the person works on a branch of their own that nobody else has.
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
        var sut = await team.ComputerAsync("one", new RecordingAgent(async (run, ct) => { await CommitAsync(run.WorkingDirectory, "built.txt", ct); return "completed"; }));
        var own = Path.Combine(team.Sample.Root, "one");
        Assert.True((await Git.RunAsync(own, "switch -q -c mine", token)).Succeeded);
        await CommitAsync(own, "mine.txt", token);
        var id = await team.Sample.CreateCardAsync(team.Dashboard, team.Address);

        // Act
        Assert.True(await sut.RunOnceAsync(5, token));
        var built = await team.Sample.CardWhenAsync(id, card => card.Stage == "check" && card.Assignment != null);

        // Assert
        Assert.Equal("main", built.Base);
        Assert.False(File.Exists(Path.Combine(built.Worktree ?? "", "mine.txt")));
        Assert.Equal("mine", await Git.CurrentBranchAsync(own, token));
    }

    [Fact]
    public async Task CommitsStayOnTheComputer_When_TheBoardTheJobGoesToAsksForThePush()
    {
        // Arrange: this board builds and hands the same card to another board, which shares it.
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
        var board = Workspaces.BoardFolder(team.Sample.Workspace, SampleRepository.Key);
        var next = TestWorkspace.CreateEmptyBoard(team.Sample.Home, team.Sample.Workspace, "next");
        Directory.CreateDirectory(Path.Combine(next, "skills", "share"));
        File.Copy(Path.Combine(board, "skills", "share", "SKILL.md"), Path.Combine(next, "skills", "share", "SKILL.md"));
        File.Copy(Path.Combine(board, "steps", "share.yaml"), Path.Combine(next, "steps", "share.yaml"));
        File.WriteAllText(Path.Combine(next, "board.yaml"),
            "id: next\nname: Next\nstart: share\ncolumns:\n  - name: Work\n    steps: [./steps/share.yaml]\n  - name: Finished\n    states: [done, failed, stopped]\n");
        File.WriteAllText(Path.Combine(board, "board.yaml"),
            "id: sample\nname: Sample\nstart: build\ncolumns:\n  - name: Work\n    steps: [./steps/build.yaml, ./steps/check.yaml]\n    triggers: [mcp, dashboard]\n  - name: Finished\n    states: [done, failed, stopped]\n");
        File.WriteAllText(Path.Combine(board, "steps", "check.yaml"),
            "id: check\nname: check\nagents:\n  - id: code\n    instructions: ./instructions/work.md\nroutes:\n  - outcome: completed\n    to: workspace/next/share\n");
        var sut = await team.ComputerAsync("one", new RecordingAgent(async (run, ct) =>
        {
            if (run.PromptFile.Contains("visit-1", StringComparison.Ordinal)) await CommitAsync(run.WorkingDirectory, "built.txt", ct);
            return "completed";
        }));
        var id = await team.Sample.CreateCardAsync(team.Dashboard, team.Address);

        // Act
        Assert.True(await sut.RunOnceAsync(5, token));
        await team.Sample.CardWhenAsync(id, card => card.Stage == "check" && card.Assignment != null);
        Assert.True(await sut.RunOnceAsync(5, token));
        await team.Sample.CardWhenAsync(id, card => card.Stage == "share" && card.Assignment != null);
        var before = await team.OriginRefsAsync();
        Assert.True(await sut.RunOnceAsync(5, token));
        var shared = await team.Sample.CardWhenAsync(id, card => card.Ended != null);

        // Assert
        Assert.DoesNotContain("workspace/", before);
        Assert.Contains($"{shared.Branch} {shared.PublishedHead}", await team.OriginRefsAsync());
    }

    [Fact]
    public async Task APushedBranchIsKeptCurrent_When_ALaterStepAddsCommits()
    {
        // Arrange: a step after the push brings the branch up to date. No step after it asks for a push.
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
        var board = Workspaces.BoardFolder(team.Sample.Workspace, SampleRepository.Key);
        File.WriteAllText(Path.Combine(board, "steps", "build.yaml"),
            "id: build\nname: build\nagents:\n  - id: code\n    instructions: ./instructions/work.md\nroutes:\n  - outcome: completed\n    to: share\n");
        File.WriteAllText(Path.Combine(board, "steps", "share.yaml"),
            "id: share\nname: share\nagents:\n  - id: code\n    skill: share\nroutes:\n  - outcome: completed\n    to: check\n");
        File.WriteAllText(Path.Combine(board, "steps", "check.yaml"),
            "id: check\nname: check\nagents:\n  - id: code\n    instructions: ./instructions/work.md\nroutes:\n  - outcome: completed\n    to: done\n");
        var sut = await team.ComputerAsync("one", new RecordingAgent(async (run, ct) =>
        {
            var visit = Path.GetFileName(run.Environment!["KUGG_VISIT_DIR"]);
            if (visit is "visit-1" or "visit-3") await CommitAsync(run.WorkingDirectory, visit + ".txt", ct);
            return "completed";
        }));
        var id = await team.Sample.CreateCardAsync(team.Dashboard, team.Address);

        // Act
        for (var step = 0; step < 3; step++) Assert.True(await sut.RunOnceAsync(5, token));
        var ended = await team.Sample.CardWhenAsync(id, card => card.Ended != null);

        // Assert
        Assert.Null(ended.LocalWork);
        Assert.Equal("visit-1.txt\nvisit-3.txt", (await Git.RunAsync(team.Origin, $"ls-tree --name-only {ended.Branch}", token)).Output.Trim());
    }

    [Fact]
    public async Task ARenamedComputerContinuesItsUnpushedWork()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
        var agent = new RecordingAgent(async (run, ct) =>
        {
            if (!File.Exists(Path.Combine(run.WorkingDirectory, "built.txt"))) await CommitAsync(run.WorkingDirectory, "built.txt", ct);
            return "completed";
        });
        var computer = await team.ComputerAsync("one", agent);
        var home = Directory.CreateDirectory(Path.Combine(team.Sample.Root, "one-home")).FullName;
        RemoteRunner Named(string machine) => new(team.Http, team.Dashboard.Server.Url, new ProcessRunner(), team.Log)
        {
            Agents = _ => agent, Clis = ["claude"], Checkouts = computer.Checkouts, RegistryPath = computer.RegistryPath,
            Home = RunnerIdentity.Of(home, machine, "machine-1"),
        };
        var id = await team.Sample.CreateCardAsync(team.Dashboard, team.Address);
        Assert.True(await Named("studio").RunOnceAsync(5, token));
        await team.Sample.CardWhenAsync(id, card => card is { Stage: "check", LocalWork: not null, Assignment: not null });

        // Act
        var sut = Named("studio-2");

        // Assert
        Assert.True(await sut.RunOnceAsync(3, token), team.Sample.Card(id).Events[^1].Text);
        Assert.True(await sut.RunOnceAsync(5, token));
        Assert.Equal("done", (await team.Sample.CardWhenAsync(id, card => card.Ended != null)).Stage);
    }

    [Theory]
    [InlineData("merged")]
    [InlineData("no-main")]
    [InlineData("not-merged")]
    public async Task AnEndedJobGivesBackItsBranch_Only_When_MainOnOriginHasItsCommits(string how)
    {
        // Arrange: the person works on a branch of their own and has not pulled main.
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
        var sut = await team.ComputerAsync("one", new RecordingAgent(async (run, ct) =>
        {
            if (!File.Exists(Path.Combine(run.WorkingDirectory, "built.txt"))) await CommitAsync(run.WorkingDirectory, "built.txt", ct);
            return "completed";
        }));
        var own = Path.Combine(team.Sample.Root, "one");
        Assert.True((await Git.RunAsync(own, "switch -q -c mine", token)).Succeeded);
        if (how == "no-main") Assert.True((await Git.RunAsync(own, "branch -q -D main", token)).Succeeded);
        var id = await team.Sample.CreateCardAsync(team.Dashboard, team.Address);
        for (var step = 0; step < 3; step++) Assert.True(await sut.RunOnceAsync(5, token));
        var ended = await team.Sample.CardWhenAsync(id, card => card.Ended != null);
        if (how != "not-merged") Assert.True((await Git.RunAsync(team.Origin, $"update-ref refs/heads/main {ended.PublishedHead}", token)).Succeeded);

        // Act
        await sut.RunOnceAsync(0, token);

        // Assert
        var branches = (await Git.RunAsync(own, "branch --list", token)).Output;
        if (how == "not-merged") Assert.Contains(ended.Branch, branches);
        else Assert.DoesNotContain(ended.Branch, branches);
        Assert.DoesNotContain(team.Log.Entries, entry => entry.Error != null);
    }

    [Fact]
    public async Task AReadOnlyStepLeavesNothingInAnyRepository()
    {
        // Arrange: the checking step may only read, and writes a file in the second repository anyway.
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
        await team.ConnectOtherAsync();
        var board = Workspaces.BoardFolder(team.Sample.Workspace, SampleRepository.Key);
        Directory.CreateDirectory(Path.Combine(board, "skills", "look"));
        File.WriteAllText(Path.Combine(board, "skills", "look", "SKILL.md"), "---\nname: Look\naccess: read-only\n---\n\nLook at the work.\n");
        File.WriteAllText(Path.Combine(board, "steps", "check.yaml"),
            "id: check\nname: check\nagents:\n  - id: code\n    skill: look\nroutes:\n  - outcome: completed\n    to: share\n");
        var stray = "";
        var sut = await team.ComputerAsync("one", new RecordingAgent(async (run, ct) =>
        {
            var tree = Worktrees(run)[team.OtherAddress];
            if (run.PromptFile.Contains("visit-1", StringComparison.Ordinal)) await CommitAsync(tree, "built.txt", ct);
            if (run.PromptFile.Contains("visit-2", StringComparison.Ordinal)) await File.WriteAllTextAsync(stray = Path.Combine(tree, "stray.txt"), "stray", ct);
            return "completed";
        }));
        var id = await team.Sample.CreateCardAsync(team.Dashboard, team.Address, more: new() { ["otherRepositories"] = new[] { team.OtherAddress } });

        // Act
        Assert.True(await sut.RunOnceAsync(5, token));
        await team.Sample.CardWhenAsync(id, card => card.Stage == "check" && card.Assignment != null);
        Assert.True(await sut.RunOnceAsync(5, token));
        await team.Sample.CardWhenAsync(id, card => card.Stage == "share" && card.Assignment != null);

        // Assert
        Assert.NotEmpty(stray);
        Assert.False(File.Exists(stray));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(stray)!, "built.txt")));
    }

    [Fact]
    public async Task ARepositoryThatIsNotConnectedIsRefused()
    {
        await using var team = await RepositoryTeam.StartAsync();

        var result = await team.Dashboard.Client.CallToolAsync("create_card", new Dictionary<string, object?>
        {
            ["board"] = team.Sample.BoardId, ["request"] = "Do the work", ["cli"] = "claude", ["startedBy"] = "Test",
            ["repo"] = team.Address, ["otherRepositories"] = new[] { team.OtherAddress },
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        Assert.Contains("not connected", ((ModelContextProtocol.Protocol.TextContentBlock)result.Content.Single()).Text);
        Assert.Empty(CardStore.Runtime(team.Sample.Workspace.Folder, SampleRepository.Key).Board.Read().Jobs);
    }

    [Fact]
    public async Task ARepositoryTheJobDidNotChangeGetsNoBranch()
    {
        // Arrange: only the second repository is changed.
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
        await team.ConnectOtherAsync();
        var sut = await team.ComputerAsync("one", new RecordingAgent(async (run, ct) =>
        {
            if (run.PromptFile.Contains("visit-1", StringComparison.Ordinal)) await CommitAsync(Worktrees(run)[team.OtherAddress], "built.txt", ct);
            return "completed";
        }));
        var id = await team.Sample.CreateCardAsync(team.Dashboard, team.Address, more: new() { ["otherRepositories"] = new[] { team.OtherAddress } });

        // Act
        Assert.True(await sut.RunOnceAsync(5, token));
        var built = await team.Sample.CardWhenAsync(id, card => card.Stage == "check" && card.Assignment != null);
        for (var step = 0; step < 2; step++)
        {
            Assert.True(await sut.RunOnceAsync(5, token));
            await team.Sample.CardWhenAsync(id, card => card.Stage != (step == 0 ? "check" : "share") && (card.Assignment != null || card.Ended != null));
        }
        var shared = await team.Sample.CardWhenAsync(id, card => card.Ended != null);

        // Assert
        Assert.Equal("build", built.LocalWork?.Step);
        Assert.Null(built.LocalWork?.Head);
        Assert.Null(shared.PublishedHead);
        Assert.DoesNotContain("workspace/", await team.OriginRefsAsync());
        Assert.Contains($"{shared.Branch} ", await team.OriginRefsAsync(team.OtherOrigin));
    }

    private static async Task<(bool Failed, string Text)> TakeOverAsync(RepositoryTeam team, string id, string startedBy, bool startOver)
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
        await using var team = await RepositoryTeam.StartAsync();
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
        Assert.Contains(asksJohan.Branch, old.Detail);
        Assert.DoesNotContain(worktree, old.Detail + string.Concat(asksJohan.Events.Select(entry => entry.Text)));
        Assert.False(Directory.Exists(worktree));
        Assert.DoesNotContain("workspace/", (await Git.RunAsync(Path.Combine(team.Sample.Root, "one"), "branch --list", token)).Output);
        Assert.Null((await team.Sample.CardWhenAsync(id, _ => true)).OldWork);
    }

    [Fact]
    public async Task StartingOverOnTheSameComputerKeepsTheOldWorktree()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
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
        await using var team = await RepositoryTeam.StartAsync();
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
