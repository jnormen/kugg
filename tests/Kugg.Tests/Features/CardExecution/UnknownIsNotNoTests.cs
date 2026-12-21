using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;

namespace Kugg.Tests.Features.CardExecution;

/// <summary>A question that got no answer is not answered "no". Each test here asks something that
/// cannot be answered (git fails, a list cannot be read) and checks that nothing is concluded from it:
/// no folder deleted, no list rewritten, no "clean" or "up to date" reported.</summary>
public sealed class UnknownIsNotNoTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("unknown-").FullName;
    private readonly GitCli _git = new(new ProcessRunner());

    public void Dispose() => TestWorkspace.DeleteDirectory(_root);

    private async Task<string> RepositoryAsync(int commits = 1)
    {
        var repo = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        foreach (var command in new[] { "init -q -b main", "config user.name Test", "config user.email test@example.com" }
            .Concat(Enumerable.Range(1, commits).Select(n => $"commit -q --allow-empty -m commit-{n}")))
            Assert.True((await _git.RunAsync(repo, command, TestContext.Current.CancellationToken)).Succeeded, command);
        return repo;
    }

    private async Task<string> HeadAsync(string repo) =>
        (await _git.RunAsync(repo, "rev-parse HEAD", TestContext.Current.CancellationToken)).Output.Trim();

    [Fact]
    public async Task ExistingWorktree_MustBelongToTheCardBranchAndRepository()
    {
        var token = TestContext.Current.CancellationToken;
        var repo = await RepositoryAsync();
        var tree = Path.Combine(_root, "tree");
        Assert.True((await _git.EnsureWorktreeAsync(repo, tree, "card", "main", token)).Succeeded);
        Assert.True((await _git.EnsureWorktreeAsync(repo, tree, "card", "main", token)).Succeeded);
        var other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        Assert.True((await _git.RunAsync(other, "init -q -b main", token)).Succeeded);
        Assert.False((await _git.EnsureWorktreeAsync(other, tree, "card", "main", token)).Succeeded);
        Assert.True((await _git.RunAsync(tree, "switch -q -c personal", token)).Succeeded);
        Assert.False((await _git.EnsureWorktreeAsync(repo, tree, "card", "main", token)).Succeeded);
        Assert.Contains("kept", await _git.ReleaseAsync(repo, tree, "card", "main", token));
        Assert.Equal("personal", await _git.CurrentBranchAsync(tree, token));
    }

    [Fact]
    public async Task MissingGitMarker_CannotUseTheParentRepository()
    {
        var repo = await RepositoryAsync();
        var tree = Directory.CreateDirectory(Path.Combine(repo, "empty")).FullName;
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<InvalidOperationException>(() => _git.CleanHeadAsync(tree, token));
        var head = await HeadAsync(repo);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _git.RestoreAsync(tree, head, token));
    }

    [Fact]
    public async Task EnsureWorktree_LeavesTheFolder_When_ItHeldFilesAndIsNotAWorktree()
    {
        // Arrange: a card's folder that lost its .git, with the only copy of some work in it.
        var repo = await RepositoryAsync();
        var worktree = Directory.CreateDirectory(Path.Combine(_root, "wt")).FullName;
        var draft = Path.Combine(worktree, "draft.txt");
        File.WriteAllText(draft, "the only copy");

        // Act
        var sut = await _git.EnsureWorktreeAsync(repo, worktree, "work/001-card", "main", TestContext.Current.CancellationToken);

        // Assert: the checkout fails, says why, and the work is still there.
        Assert.False(sut.Succeeded);
        Assert.Contains("holds files but is not a Git worktree, so it was left as it is", sut.Error);
        Assert.Equal("the only copy", File.ReadAllText(draft));
    }

    [Fact]
    public async Task EnsureWorktree_RemovesTheFolderItMade_When_TheCheckoutFails()
    {
        // Arrange: there is no such base branch, so the checkout fails in a folder that was not there.
        var repo = await RepositoryAsync();
        var worktree = Path.Combine(_root, "wt");

        // Act
        var sut = await _git.EnsureWorktreeAsync(repo, worktree, "work/001-card", "no-such-base", TestContext.Current.CancellationToken);

        // Assert
        Assert.False(sut.Succeeded);
        Assert.False(Directory.Exists(worktree));
    }

    [Fact]
    public async Task CleanHead_Throws_When_GitCannotReadTheFolder()
    {
        // Arrange: a folder that is no repository. "It has changes" would be a guess.
        var folder = Directory.CreateDirectory(Path.Combine(_root, "plain")).FullName;

        // Act
        var sut = await Assert.ThrowsAsync<InvalidOperationException>(() => _git.CleanHeadAsync(folder, TestContext.Current.CancellationToken));

        // Assert
        Assert.StartsWith("could not read the worktree:", sut.Message);
    }

    [Fact]
    public async Task CleanHead_IsNull_When_TheWorktreeHasChanges()
    {
        // Arrange
        var repo = await RepositoryAsync();
        File.WriteAllText(Path.Combine(repo, "draft.txt"), "x");

        // Act
        var sut = await _git.CleanHeadAsync(repo, TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(sut);
    }

    [Fact]
    public async Task Restore_PutsTheBranchBack_When_ItWasMovedToAnOlderCommit()
    {
        // Arrange: no new commits and no changed files, and still not where it was.
        var repo = await RepositoryAsync(commits: 2);
        var head = await HeadAsync(repo);
        Assert.True((await _git.RunAsync(repo, "reset -q --hard HEAD~1", TestContext.Current.CancellationToken)).Succeeded);

        // Act
        var sut = await _git.RestoreAsync(repo, head, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("a branch moved to another commit", sut);
        Assert.Equal(head, await HeadAsync(repo));
    }

    [Fact]
    public async Task ReleasePreservesBranchWhenTheBaseCannotBeCompared()
    {
        // Arrange
        var repo = await RepositoryAsync();

        // Act
        var token = TestContext.Current.CancellationToken;
        Assert.True((await _git.RunAsync(repo, "branch work/one", token)).Succeeded);
        await Assert.ThrowsAsync<IOException>(() => _git.ReleaseAsync(repo, null, "work/one", "no-such-base", token));
        Assert.True((await _git.RunAsync(repo, "show-ref --verify refs/heads/work/one", token)).Succeeded);
    }

    [Theory]
    [InlineData("[{ damaged")]
    [InlineData("null")]
    [InlineData("[null]")]
    public void AssignKeepsTheOriginalLinkWhenTheDestinationListCannotBeRead(string invalid)
    {
        var source = TestWorkspace.Join(Directory.CreateDirectory(Path.Combine(_root, "checkout")).FullName);
        var destination = new WorkspaceInfo("other", "Other", Directory.CreateDirectory(Path.Combine(_root, "other")).FullName);
        var path = Assert.Single(WorkspaceRepos.Of(source)).Path;
        var list = Path.Combine(destination.Folder, "repos.json");
        File.WriteAllText(list, invalid);
        try
        {
            Assert.Throws<InvalidDataException>(() => WorkspaceRepos.Assign(destination, path));
            Assert.Equal(path, Assert.Single(WorkspaceRepos.Of(source)).Path);
            Assert.Equal(invalid, File.ReadAllText(list));
        }
        finally { TestWorkspace.DeleteCheckout(path); }
    }

    [Fact]
    public void AssignRestoresTheOriginalLinkIfTheDestinationWriteFails()
    {
        var path = Directory.CreateDirectory(Path.Combine(_root, "checkout")).FullName;
        var source = TestWorkspace.Join(path);
        var missing = new WorkspaceInfo("other", "Other", Path.Combine(_root, "missing"));
        try
        {
            Assert.Throws<DirectoryNotFoundException>(() => WorkspaceRepos.Assign(missing, path));
            Assert.Equal(path, Assert.Single(WorkspaceRepos.Of(source)).Path);
            Assert.Equal(source.Id, WorkspaceRepos.WorkspaceOf(path)?.Id);
        }
        finally { TestWorkspace.DeleteCheckout(path); }
    }

    [Fact]
    public void Add_ThrowsAndLeavesTheList_When_TheListCannotBeRead()
    {
        // Arrange: a workspace whose list of repositories is damaged.
        var first = Directory.CreateDirectory(Path.Combine(_root, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(_root, "second")).FullName;
        var workspace = TestWorkspace.Join(first);
        var list = Path.Combine(workspace.Folder, "repos.json");
        File.WriteAllText(list, "[{ damaged");
        try
        {
            // Act
            var sut = Assert.Throws<InvalidDataException>(() => WorkspaceRepos.Add(workspace, second));

            // Assert: the list is not replaced by one that holds only the new repository.
            Assert.Contains("cannot be read, so it was not changed", sut.Message);
            Assert.Equal("[{ damaged", File.ReadAllText(list));
        }
        finally
        {
            // The fixture's own teardown reads the list.
            File.WriteAllText(list, "[]");
            TestWorkspace.DeleteCheckout(first);
        }
    }

    [Fact]
    public void Remember_ThrowsAndLeavesTheRegistry_When_TheRegistryCannotBeRead()
    {
        // Arrange
        var repo = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        var registry = Path.Combine(_root, "repos.json");
        File.WriteAllText(registry, "[{ damaged");

        // Act
        var sut = Assert.Throws<InvalidDataException>(() => RepoRegistry.Remember(repo, registry));

        // Assert
        Assert.Contains("cannot be read, so it was not changed", sut.Message);
        Assert.Equal("[{ damaged", File.ReadAllText(registry));
    }

    [Fact]
    public void HasContent_IsFalse_When_TheReportHoldsOnlyBlankLines()
    {
        // Arrange
        var report = Path.Combine(_root, "report.md");
        File.WriteAllText(report, "\n  \n");

        // Act
        var sut = StepRunner.HasContent(report);

        // Assert
        Assert.False(sut);
    }

    [Fact]
    public async Task Load_Throws_When_TheHeaderOfAMembersSkillCannotBeRead()
    {
        // Arrange: a skill that asks for read-only access, in a header with a mistake in it.
        using var sample = await SampleRepository.CreateAsync(("inspect", "done"));
        var folder = Workspaces.BoardFolder(sample.Workspace, SampleRepository.Key);
        Directory.CreateDirectory(Path.Combine(folder, "skills", "inspector"));
        File.WriteAllText(Path.Combine(folder, "skills", "inspector", "SKILL.md"), "---\nname: Inspector\naccess: sometimes\n---\nInspect the change.\n");
        File.WriteAllText(Path.Combine(folder, "steps", "inspect.yaml"), "id: inspect\nname: inspect\nagents:\n  - skill: inspector\nroutes:\n  - outcome: completed\n    to: done\n");

        // Act
        var sut = Assert.Throws<InvalidDataException>(() => BoardDefinition.Load(folder));

        // Assert: the board is refused, not run with write access and every tool.
        Assert.Contains("The header of skill 'inspector' on 'inspector' in ./steps/inspect.yaml cannot be read, so its access and tools are unknown", sut.Message);
    }
}
