using Kugg.Cli.Features.Checkouts;
using Kugg.Domain.Cards;
using Kugg.Features.Attachments;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using Kugg.Tests.Features.CardExecution;
using static Kugg.Tests.Features.Runners.RepositoryTeam;

namespace Kugg.Tests.Features.Runners;

/// <summary>The ways people work with repositories, from the request to the result. A colleague who takes
/// over before the push is in <see cref="RunnerLocalWorkTests"/>.</summary>
public sealed class RepositoryScenarioTests
{
    private static readonly GitCli Git = new(new ProcessRunner());

    [Fact]
    public async Task ADashboardJobGoesThroughPushParallelReviewsAndBackToTheSameBranch()
    {
        // Arrange: three connected repositories, of which the person marks two.
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
        await team.ConnectOtherAsync();
        var untouched = team.Address + "-third";
        WorkspaceRepos.AttachRunner(team.Sample.Workspace, untouched);
        var board = Workspaces.BoardFolder(team.Sample.Workspace, SampleRepository.Key);
        Step(board, "build", "  - id: code\n    instructions: ./instructions/work.md\n", ("completed", "share"));
        Step(board, "share", "  - id: code\n    skill: share\n", ("completed", "review"));
        Step(board, "review", "  - id: design\n    instructions: ./instructions/work.md\n    access: read-only\n  - id: security\n    instructions: ./instructions/work.md\n    access: read-only\n", ("completed", "decide"));
        Step(board, "decide", "  - id: code\n    instructions: ./instructions/work.md\n    access: read-only\n", ("approved", "done"), ("changes", "build"));
        File.WriteAllText(Path.Combine(board, "board.yaml"),
            "id: sample\nname: Sample\nstart: build\ncolumns:\n  - name: Work\n    steps: [./steps/build.yaml, ./steps/share.yaml, ./steps/review.yaml, ./steps/decide.yaml]\n    triggers: [mcp, dashboard]\n  - name: Finished\n    states: [done, failed, stopped]\n");
        List<(string Step, string[] Trees)> runs = [];
        var secondBuildSawTheReview = false;
        var sut = await team.ComputerAsync("one", new RecordingAgent(async (run, ct) =>
        {
            var trees = Worktrees(run);
            var visit = Path.GetFileName(run.Environment!["KUGG_VISIT_DIR"]);
            lock (runs) runs.Add((visit, [.. trees.Values]));
            if (visit is "visit-1" or "visit-5")
                foreach (var tree in trees.Values) await CommitAsync(tree, visit + ".txt", ct);
            if (visit == "visit-5") secondBuildSawTheReview = (await File.ReadAllTextAsync(run.PromptFile, ct)).Contains("visit-4", StringComparison.Ordinal);
            return visit switch { "visit-4" => "changes", "visit-8" => "approved", _ => "completed" };
        }));

        // Act
        var id = await team.StartInDashboardAsync("Show the delivery date", team.Address, team.OtherAddress);
        for (var step = 0; step < 4; step++) Assert.True(await sut.RunOnceAsync(5, token));
        var first = await team.Sample.CardWhenAsync(id, card => card.Stage == "build" && card.Assignment != null);
        for (var step = 0; step < 4; step++) Assert.True(await sut.RunOnceAsync(5, token));
        var ended = await team.Sample.CardWhenAsync(id, card => card.Ended != null);

        // Assert
        Assert.Equal("done", ended.Stage);
        Assert.Equal(2, runs.Count(run => run.Step == "visit-3"));
        Assert.True(secondBuildSawTheReview);
        Assert.All(runs, run => Assert.Equal(runs[0].Trees, run.Trees));
        Assert.Equal(first.Branch, ended.Branch);
        Assert.NotEqual(first.PublishedHead, ended.PublishedHead);
        Assert.True((await Git.RunAsync(team.Origin, $"merge-base --is-ancestor {first.PublishedHead} {ended.PublishedHead}", token)).Succeeded);
        foreach (var origin in new[] { team.Origin, team.OtherOrigin })
        {
            Assert.Equal(1, (await team.OriginRefsAsync(origin)).Split('\n').Count(line => line.StartsWith("workspace/", StringComparison.Ordinal)));
            Assert.Equal("visit-1.txt\nvisit-5.txt", (await Git.RunAsync(origin, $"ls-tree --name-only {ended.Branch}", token)).Output.Trim());
        }
        Assert.DoesNotContain(untouched, ended.OtherRepositories!.Select(other => other.Repo));
    }

    [Fact]
    public async Task AJobWithoutARepositoryKeepsItsFilesAndGoesOnWhenThePersonSaysSo()
    {
        // Arrange: the workspace has no repository. The second step wants one.
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
        WorkspaceRepos.DetachRunner(team.Sample.Workspace, team.Address);
        var board = Workspaces.BoardFolder(team.Sample.Workspace, SampleRepository.Key);
        File.AppendAllText(Path.Combine(board, "steps", "build.yaml"), "repository: none\n");
        var found = 0;
        var sut = await team.ComputerAsync("one", new RecordingAgent(async (run, ct) =>
        {
            var sketch = Path.Combine(run.WorkingDirectory, "sketch.svg");
            if (File.Exists(sketch)) found++;
            else await File.WriteAllTextAsync(sketch, "<svg/>", ct);
            return "completed";
        }));

        // Act
        var id = await team.StartInDashboardAsync("Draw the page", null);
        Assert.True(await sut.RunOnceAsync(5, token));
        var asks = await team.Sample.CardWhenAsync(id, card => card.AwaitingRepositoryAt != null);
        await team.PostAsync("api/workspace/answer", new { workspace = team.Sample.BoardId, job = id, visit = asks.Progress.Visit, answer = CardRepository.WithoutRepository });
        for (var step = 0; step < 2; step++) Assert.True(await sut.RunOnceAsync(5, token));
        var ended = await team.Sample.CardWhenAsync(id, card => card.Ended != null);

        // Assert
        Assert.Contains("continue without", asks.Note);
        Assert.Equal("done", ended.Stage);
        Assert.Equal(2, found);
        Assert.Null(ended.PublishedHead);
        Assert.True(ended.WithoutRepository);
        Assert.NotEmpty(Directory.EnumerateFiles(team.Sample.Store.JobDirectory(id), "sketch.svg", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task FactoryTakesThePersonsOwnWorkAlongAndLeavesTheirFolderAlone()
    {
        // Arrange: a commit and an edit only this person has, while a colleague has pushed.
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
        var sut = await team.ComputerAsync("one", new RecordingAgent(async (run, ct) =>
        {
            if (Path.GetFileName(run.Environment!["KUGG_VISIT_DIR"]) != "visit-1") return "completed";
            var patch = Assert.Single(Directory.GetFiles(run.Environment["KUGG_JOB_DIR"], CheckoutState.PatchName, SearchOption.AllDirectories));
            Assert.True((await Git.RunAsync(run.WorkingDirectory, $"apply --3way \"{patch}\"", ct)).Succeeded);
            await CommitAsync(run.WorkingDirectory, "built.txt", ct);
            Assert.True((await Git.RunAsync(run.WorkingDirectory, "commit -qam own --allow-empty", ct)).Succeeded);
            return "completed";
        }));
        var mine = Path.Combine(team.Sample.Root, "one");
        await PushAsColleagueAsync(team, "colleague.txt");
        await CommitAsync(mine, "committed.txt", token);
        await File.WriteAllTextAsync(Path.Combine(mine, "edited.txt"), "not committed", token);
        var before = await FolderAsync(mine);

        // Act: what the skill does with kugg checkout, kugg attach --own-work and create_card.
        var state = await CheckoutState.ReadAsync(mine, token);
        var patchFile = await CheckoutState.SaveOwnWorkAsync(mine, team.Sample.Root, token);
        using var upload = new ByteArrayContent(await File.ReadAllBytesAsync(patchFile, token));
        var attachment = System.Text.Json.JsonDocument.Parse(await team.PostAsync("api/workspace/attachment?name=" + CheckoutState.PatchName, upload)).RootElement.GetProperty("id").GetString();
        var id = await team.Sample.CreateCardAsync(team.Dashboard, team.Address, more: new() { ["baseBranch"] = state.BaseBranch, ["attachments"] = new[] { attachment } });
        for (var step = 0; step < 3; step++) Assert.True(await sut.RunOnceAsync(5, token));
        var ended = await team.Sample.CardWhenAsync(id, card => card.Ended != null);

        // Assert
        Assert.Equal((1, "edited.txt"), (state.OwnWork!.Unpushed, Assert.Single(state.OwnWork.Uncommitted)));
        Assert.Equal("done", ended.Stage);
        Assert.Equal("built.txt\ncolleague.txt\ncommitted.txt\nedited.txt", (await Git.RunAsync(team.Origin, $"ls-tree --name-only {ended.Branch}", token)).Output.Trim());
        Assert.Equal(before, await FolderAsync(mine));
    }

    [Fact]
    public async Task OwnWorkLeavesOutSecretsAndWhatTheIgnoreFileNames()
    {
        // Arrange: one file was forced in past .gitignore, and one that it names is already shared.
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
        await team.ComputerAsync("one", new RecordingAgent((_, _) => Task.FromResult("completed")));
        var mine = Path.Combine(team.Sample.Root, "one");
        async Task WriteAsync(string name, string text) { await File.WriteAllTextAsync(Path.Combine(mine, name), text, token); }
        async Task RunAsync(string arguments) => Assert.True((await Git.RunAsync(mine, arguments, token)).Succeeded, arguments);
        await WriteAsync(".gitignore", "*.local.json\n");
        await WriteAsync("shared.local.json", "1");
        await RunAsync("add -f .gitignore shared.local.json");
        await RunAsync("commit -qm base");
        await RunAsync("push -q origin HEAD:main");
        foreach (var name in new[] { "forced.local.json", "shared.local.json", ".env", "edited.txt" }) await WriteAsync(name, "text");
        await RunAsync("add -f forced.local.json");

        // Act
        var state = await CheckoutState.ReadAsync(mine, token);
        var patch = await File.ReadAllTextAsync(await CheckoutState.SaveOwnWorkAsync(mine, team.Sample.Root, token), token);

        // Assert
        Assert.Equal(["edited.txt", "shared.local.json"], state.OwnWork!.Uncommitted.Order(StringComparer.Ordinal));
        Assert.Equal([".env", "forced.local.json"], state.OwnWork.LeftOut.Order(StringComparer.Ordinal));
        Assert.Contains("edited.txt", patch);
        Assert.Contains("shared.local.json", patch);
        Assert.DoesNotContain("forced.local.json", patch);
        Assert.DoesNotContain(".env", patch);
    }

    [Fact]
    public async Task FourJobsInOneRepositoryWorkAtTheSameTimeWithoutTouchingEachOther()
    {
        // Arrange
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(60));
        var token = stop.Token;
        await using var team = await RepositoryTeam.StartAsync();
        var building = 0;
        var together = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var agent = new RecordingAgent(async (run, ct) =>
        {
            if (Path.GetFileName(run.Environment!["KUGG_VISIT_DIR"]) != "visit-1") return "completed";
            Assert.True(File.Exists(Path.Combine(run.WorkingDirectory, "latest.txt")));
            if (Interlocked.Increment(ref building) == 4) together.SetResult();
            await together.Task.WaitAsync(ct);
            await CommitAsync(run.WorkingDirectory, run.Environment["KUGG_JOB"] + ".txt", ct);
            return "completed";
        });
        var sut = await team.ComputerAsync("one", agent);
        await PushAsColleagueAsync(team, "latest.txt");
        List<string> ids = [await team.StartInDashboardAsync("Fourth", team.Address)];
        for (var i = 0; i < 3; i++) ids.Add(await team.Sample.CreateCardAsync(team.Dashboard, team.Address));

        // Act
        var work = sut.RunAsync(token);
        List<Card> ended = [];
        foreach (var id in ids) ended.Add(await team.Sample.CardWhenAsync(id, card => card.Ended != null));
        await stop.CancelAsync();
        await work;

        // Assert
        Assert.All(ended, card => Assert.Equal("done", card.Stage));
        Assert.Equal(4, agent.Worktrees.Distinct().Count());
        Assert.Equal(4, ended.Select(card => card.Branch).Distinct().Count());
        foreach (var card in ended)
            Assert.Equal(new[] { card.Id + ".txt", "latest.txt" }.Order(StringComparer.Ordinal),
                (await Git.RunAsync(team.Origin, $"ls-tree --name-only {card.Branch}", TestContext.Current.CancellationToken)).Output.Trim().Split('\n'));
    }

    [Fact]
    public async Task ARepositoryNoWorkspaceHasIsConnectedOnlyAfterAYes()
    {
        // Arrange: the person stands in a repository that only their computer knows.
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
        await team.ConnectOtherAsync();
        var sut = await team.ComputerAsync("one", new RecordingAgent());
        WorkspaceRepos.DetachRunner(team.Sample.Workspace, team.OtherAddress);
        await sut.RunOnceAsync(0, token);

        // Act
        var (listFailed, workspaces) = await CallAsync(team, "list_workspaces", []);
        var refused = await CallAsync(team, "create_card", Create(team));
        var unasked = await CallAsync(team, "attach_repository", new() { ["workspace"] = team.Sample.Workspace.Id, ["runnerRepository"] = team.OtherAddress });
        var connected = await CallAsync(team, "attach_repository", new() { ["workspace"] = team.Sample.Workspace.Id, ["runnerRepository"] = team.OtherAddress, ["confirmed"] = true });
        var created = await CallAsync(team, "create_card", Create(team));

        // Assert
        Assert.False(listFailed);
        Assert.Contains(team.Address, workspaces);
        Assert.DoesNotContain(team.OtherAddress, workspaces);
        Assert.True(refused.Failed);
        Assert.True(unasked.Failed);
        Assert.Contains("Ask the user", unasked.Text);
        Assert.False(connected.Failed, connected.Text);
        Assert.False(created.Failed, created.Text);
        Assert.Equal(team.OtherAddress, Assert.Single(team.Sample.Store.Board.Read().Jobs).Repo);
    }

    [Fact]
    public async Task AProposalInAWorkspaceWithRepositoriesIsSavedOnTheJob()
    {
        // Arrange: every step says that it works with files.
        var token = TestContext.Current.CancellationToken;
        await using var team = await RepositoryTeam.StartAsync();
        var board = Workspaces.BoardFolder(team.Sample.Workspace, SampleRepository.Key);
        foreach (var step in new[] { "build", "check", "share" }) File.AppendAllText(Path.Combine(board, "steps", step + ".yaml"), "repository: none\n");
        var sut = await team.ComputerAsync("one", new RecordingAgent(async (run, ct) =>
        {
            await File.WriteAllTextAsync(Path.Combine(run.WorkingDirectory, "proposal.html"), "<h1>Proposal</h1>", ct);
            return "completed";
        }));

        // Act
        var id = await team.StartInDashboardAsync("Propose a page", null);
        for (var step = 0; step < 3; step++) Assert.True(await sut.RunOnceAsync(5, token));
        var ended = await team.Sample.CardWhenAsync(id, card => card.Ended != null);

        // Assert
        Assert.Equal(("done", ""), (ended.Stage, ended.Branch));
        Assert.DoesNotContain("workspace/", await team.OriginRefsAsync());
        Assert.NotEmpty(Directory.EnumerateFiles(team.Sample.Store.JobDirectory(id), "proposal.html", SearchOption.AllDirectories));
    }

    private static Dictionary<string, object?> Create(RepositoryTeam team) => new()
        { ["board"] = team.Sample.BoardId, ["request"] = "Do the work", ["cli"] = "claude", ["startedBy"] = "Test", ["repo"] = team.OtherAddress };

    private static async Task<(bool Failed, string Text)> CallAsync(RepositoryTeam team, string tool, Dictionary<string, object?> arguments)
    {
        var result = await team.Dashboard.Client.CallToolAsync(tool, arguments, cancellationToken: TestContext.Current.CancellationToken);
        return (result.IsError == true, string.Join('\n', result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(block => block.Text)));
    }

    private static void Step(string board, string id, string agents, params (string Outcome, string To)[] routes) =>
        File.WriteAllText(Path.Combine(board, "steps", id + ".yaml"),
            $"id: {id}\nname: {id}\nexecution: parallel\nagents:\n{agents}routes:\n{string.Concat(routes.Select(route => $"  - outcome: {route.Outcome}\n    to: {route.To}\n" + (route.Outcome == "completed" ? "" : $"    when: The decision is {route.Outcome}.\n")))}");

    private static async Task PushAsColleagueAsync(RepositoryTeam team, string file)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Path.Combine(team.Sample.Root, "colleague");
        Assert.True((await Git.RunAsync(team.Sample.Root, "clone -q shared.git colleague", token)).Succeeded);
        foreach (var command in new[] { "config user.name Colleague", "config user.email colleague@example.com" })
            Assert.True((await Git.RunAsync(folder, command, token)).Succeeded);
        await CommitAsync(folder, file, token);
        Assert.True((await Git.RunAsync(folder, "push -q origin main", token)).Succeeded);
    }

    private static async Task<string> FolderAsync(string folder) =>
        (await Git.RunAsync(folder, "status --porcelain", TestContext.Current.CancellationToken)).Output +
        (await Git.RunAsync(folder, "rev-parse HEAD", TestContext.Current.CancellationToken)).Output;
}
