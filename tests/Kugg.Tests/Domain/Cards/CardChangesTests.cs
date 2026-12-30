using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Tests.Domain.Cards;

public sealed class CardChangesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("factory-").FullName;
    private readonly GitCli _git = new(new ProcessRunner());

    private string Repo => Path.Combine(_root, "repo");
    private string Tree => Path.Combine(_root, "tree");

    public void Dispose()
    {
        // git writes its objects read-only, which Directory.Delete refuses on Windows.
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData("--ff-only")]
    [InlineData("--no-ff --no-edit")]
    public async Task Capture_KeepsWhatTheJobChanged_When_ItsBranchIsMergedLocally(string how)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var (sut, card) = await JobWithOneCommitAsync();
        await CardChanges.CaptureAsync(sut, card, _git, token);
        await RunAsync(Repo, $"merge -q {how} {card.Branch}");

        // Act
        await CardChanges.CaptureAsync(sut, card, _git, token);

        // Assert
        Assert.Contains("b/built.txt", Saved(sut, card).Patch);
    }

    [Fact]
    public async Task Capture_ShowsNoChange_When_TheJobTookItsCommitBack()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var (sut, card) = await JobWithOneCommitAsync();
        await CardChanges.CaptureAsync(sut, card, _git, token);
        await RunAsync(Tree, "reset -q --hard main");

        // Act
        await CardChanges.CaptureAsync(sut, card, _git, token);

        // Assert
        Assert.Empty(Saved(sut, card).Patch);
    }

    private static CardChanges Saved(BoardRuntime store, Card card) =>
        JsonSerializer.Deserialize<CardChanges>(File.ReadAllText(Path.Combine(store.JobDirectory(card.Id), CardChanges.FileName)), BoardJson.Options)!;

    private async Task<(BoardRuntime Store, Card Card)> JobWithOneCommitAsync()
    {
        Directory.CreateDirectory(Repo);
        foreach (var arguments in new[] { "init -q -b main", "config user.email factory@example.com", "config user.name factory", "commit -q --allow-empty -m init" })
            await RunAsync(Repo, arguments);
        var card = new Card { Id = "001-x", Title = "x", Branch = "workspace/001-x", Base = "main", Worktree = Tree };
        Assert.True((await _git.EnsureWorktreeAsync(Repo, Tree, card.Branch, card.Base, TestContext.Current.CancellationToken)).Succeeded);
        await File.WriteAllTextAsync(Path.Combine(Tree, "built.txt"), "built\n", TestContext.Current.CancellationToken);
        await RunAsync(Tree, "add -A");
        await RunAsync(Tree, "commit -q -m built");
        var store = new BoardRuntime(Repo, Path.Combine(_root, "state"));
        Directory.CreateDirectory(store.JobDirectory(card.Id));
        return (store, card);
    }

    private async Task RunAsync(string folder, string arguments)
    {
        var result = await _git.RunAsync(folder, arguments, TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded, result.Combined);
    }
}
