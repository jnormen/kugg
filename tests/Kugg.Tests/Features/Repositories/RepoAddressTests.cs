using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Tests.Features.Repositories;

/// <summary>A repository is known by its git address, the same for every clone.</summary>
public sealed class RepoAddressTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("repo-address-tests-").FullName;

    public void Dispose()
    {
        foreach (var repo in Directory.EnumerateDirectories(_root).Where(r => WorkspaceRepos.WorkspaceOf(r) != null))
        {
            var state = BoardFolders.StateFolder(repo, "sample");
            if (Directory.Exists(state)) Directory.Delete(state, recursive: true);
        }
        TestWorkspace.DeleteCheckout(_root);
    }

    private async Task<string> CloneAsync(string name, string? origin)
    {
        var repo = Path.Combine(_root, name);
        Directory.CreateDirectory(repo);
        var git = new GitCli(new ProcessRunner());
        var commands = new List<string> { "init -q -b main", "config user.name Test", "config user.email test@example.com", "commit -q --allow-empty -m base" };
        if (origin != null) commands.Add($"remote add origin {origin}");
        foreach (var command in commands)
            Assert.True((await git.RunAsync(repo, command, TestContext.Current.CancellationToken)).Succeeded, command);
        return repo;
    }

    [Theory]
    [InlineData("https://dev.azure.com/unSquared/DemoProject/_git/Orders-Api", "dev.azure.com/unsquared/demoproject/_git/orders-api")]
    [InlineData("https://someone:secret@dev.azure.com/unSquared/DemoProject/_git/Orders-Api", "dev.azure.com/unsquared/demoproject/_git/orders-api")]
    [InlineData("git@ssh.dev.azure.com:v3/unSquared/DemoProject/Orders-Api", "dev.azure.com/unsquared/demoproject/_git/orders-api")]
    [InlineData("https://unsquared.visualstudio.com/DemoProject/_git/Orders-Api", "dev.azure.com/unsquared/demoproject/_git/orders-api")]
    [InlineData("https://github.com/Org/Repo.git", "github.com/org/repo")]
    [InlineData("git@github.com:Org/Repo.git", "github.com/org/repo")]
    [InlineData("ssh://git@github.com:22/Org/Repo/", "github.com/org/repo")]
    public void Normalize_GivesOneAddress_When_GitWritesTheRemoteInAnyForm(string url, string expected)
    {
        // Act
        var address = RepoAddress.Normalize(url);

        // Assert
        Assert.Equal(expected, address);
    }

    [Fact]
    public async Task Describe_GivesTwoClonesOneIdentityAndEachItsOwnPath()
    {
        // Arrange
        var first = await CloneAsync("first", "https://github.com/Org/Repo.git");
        var second = await CloneAsync("second", "git@github.com:Org/Repo.git");

        // Act
        var (a, b) = (RepoRegistry.Describe(first), RepoRegistry.Describe(second));

        // Assert
        Assert.Equal(("github.com/org/repo", "github.com/org/repo"), (a.Identity, b.Identity));
        Assert.NotEqual(a.Id, b.Id);
    }

    [Fact]
    public async Task Describe_UsesThePath_When_TheRepositoryHasNoRemote()
    {
        // Arrange
        var repo = await CloneAsync("local", origin: null);

        // Act
        var described = RepoRegistry.Describe(repo);

        // Assert
        Assert.Null(described.Address);
        Assert.Equal(described.Path, described.Identity);
    }

    [Fact]
    public void CheckoutDisappearsAfterConfigDiscovery()
    {
        var git = Directory.CreateDirectory(Path.Combine(_root, ".git"));
        var file = Path.Combine(git.FullName, "config");
        File.WriteAllText(file, "[remote \"origin\"]\nurl = https://example.test/team/service.git");
        Assert.Equal("example.test/team/service", RepoAddress.Of(_root));

        File.Delete(file);
        Assert.Null(RepoAddress.ReadConfig(file));
        git.Delete();
        Assert.Null(RepoAddress.ReadConfig(file));
    }

    [Fact]
    public async Task Of_ReadsTheOrigin_WhileAnotherHandleHasWriteAccess()
    {
        var repo = await CloneAsync("shared", "https://github.com/Org/Repo.git");
        using var config = File.Open(Path.Combine(repo, ".git", "config"), FileMode.Open,
            FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        Assert.Equal("github.com/org/repo", RepoAddress.Of(repo));
    }

    [Fact]
    public async Task Of_ReadsTheOrigin_When_TheCheckoutIsAWorktree()
    {
        // Arrange
        var repo = await CloneAsync("main", "https://github.com/Org/Repo.git");
        var worktree = Path.Combine(_root, "wt");
        Assert.True((await new GitCli(new ProcessRunner()).RunAsync(repo, $"worktree add -q -b side \"{worktree}\"", TestContext.Current.CancellationToken)).Succeeded);

        // Act
        var address = RepoAddress.Of(worktree);

        // Assert
        Assert.Equal("github.com/org/repo", address);
    }

    [Fact]
    public async Task Create_RecordsTheRepositoryTheCardWorksIn()
    {
        // Arrange
        var repo = await CloneAsync("cards", "https://github.com/Org/Repo.git");
        TestWorkspace.Join(repo);
        BoardInstaller.Create(repo, "sample");

        // Act
        var id = await Cards.CreateAsync(new(repo, "sample", "Add a filter") { Source = ColumnTrigger.Dashboard }, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("github.com/org/repo", CardStore.Runtime(repo, "sample").Board.Find(id)!.Repo);
    }
}
