using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.UnitTests.Infrastructure.Storage;

public sealed class CardArchiveTests : IDisposable
{
    private const string Key = "orchard";
    private readonly string _root = TestWorkspace.NewCheckout("kugg-archive-");
    private readonly BoardRuntime _store;

    public CardArchiveTests()
    {
        TestWorkspace.CreateEmptyBoard(_root, WorkspaceRepos.WorkspaceOf(_root)!, Key);
        _store = CardStore.Runtime(_root, Key);
    }

    public void Dispose()
    {
        TestWorkspace.DeleteDirectory(BoardFolders.StateFolder(_root, Key));
        TestWorkspace.DeleteCheckout(_root);
    }

    private Card Add(Action<Card>? change = null)
    {
        var card = new Card { Id = "001-pears", Title = "Pears", Base = "", Branch = "", Stage = "work" };
        change?.Invoke(card);
        _store.Board.Update(state => state.Jobs.Add(card));
        return card;
    }

    [Fact]
    public void Add_MovesAnUnfinishedJobToTheArchiveAsCancelled()
    {
        // Arrange
        Add();

        // Act
        CardArchive.Add(_store, "001-pears", "Archived by the owner", _ => { });

        // Assert
        var archived = Assert.Single(CardArchive.Read(_store.StateDirectory));
        Assert.Empty(_store.Board.Read().Jobs);
        Assert.Equal("Pears", archived.Title);
        Assert.Equal(Stage.Rejected, archived.Stage);
        Assert.NotNull(archived.Ended);
        Assert.Contains(archived.Events, e => e.Text == "Archived by the owner");
    }

    [Fact]
    public void Add_KeepsTheResultOfAFinishedJob()
    {
        // Arrange
        Add(card => { card.Stage = "done"; card.Ended = DateTimeOffset.Now; });

        // Act
        CardArchive.Add(_store, "001-pears", "Archived by the owner", _ => { });

        // Assert
        Assert.Equal("done", Assert.Single(CardArchive.Read(_store.StateDirectory)).Stage);
    }

    [Fact]
    public async Task Add_TakesACancelledJobThatWasWithARunner()
    {
        // Arrange: the runner had the step when the server stopped.
        var card = Add(c =>
        {
            c.Workflow = new() { Workspace = Key };
            c.Assignment = new("grant", "work", 1, 1, "lease") { Expires = DateTimeOffset.UtcNow.AddMinutes(5) };
        });
        Directory.CreateDirectory(_store.JobDirectory(card.Id));

        // Act
        await CardRunner.CancelAsync(_store, card, new(Key, Key, null), TestContext.Current.CancellationToken);
        var cancelled = _store.Board.Find(card.Id)!;
        CardArchive.Add(_store, card.Id, "Archived by the owner", _ => { });

        // Assert
        Assert.Null(cancelled.Assignment);
        Assert.Equal("cancelled", Assert.Single(CardArchive.Read(_store.StateDirectory)).Decision);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Add_LooksAtTheRunnerOnlyWhileTheJobIsUnfinished(bool ended)
    {
        // Arrange: jobs cancelled by an earlier version still name their runner.
        Add(card =>
        {
            card.Assignment = new("grant", "work", 1, 1, "lease");
            card.Ended = ended ? DateTimeOffset.UtcNow : null;
        });

        // Act
        var sut = Record.Exception(() => CardArchive.Add(_store, "001-pears", "Archived", _ => { }));

        // Assert
        Assert.Equal(!ended, sut is InvalidOperationException);
        Assert.Equal(ended ? 0 : 1, _store.Board.Read().Jobs.Count);
    }

    [Fact]
    public void Add_LeavesTheJobOnTheBoard_When_AnAgentWorksOnIt()
    {
        // Arrange
        Add(card => card.Owner = JobOwner.Current());

        // Act
        var error = Assert.Throws<InvalidOperationException>(() => CardArchive.Add(_store, "001-pears", "Archived", _ => { }));

        // Assert
        Assert.Contains("Stop job 001-pears first", error.Message);
        Assert.Single(_store.Board.Read().Jobs);
        Assert.Empty(CardArchive.Read(_store.StateDirectory));
    }

    [Fact]
    public void Add_LeavesTheJobOnTheBoard_When_TheCheckRefuses()
    {
        // Arrange
        Add();

        // Act
        Assert.Throws<InvalidOperationException>(() =>
            CardArchive.Add(_store, "001-pears", "Archived", _ => throw new InvalidOperationException("Changed.")));

        // Assert
        Assert.Single(_store.Board.Read().Jobs);
        Assert.Empty(CardArchive.Read(_store.StateDirectory));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"id\":\"002-pl")]
    public void Read_KeepsTheOtherJobs_When_OneArchiveFileIsDamaged(string content)
    {
        // Arrange
        Add();
        CardArchive.Add(_store, "001-pears", "Archived by the owner", _ => { });
        var damaged = Path.Combine(_store.StateDirectory, ".deleted-card-00000000000000000000000000000000.json");
        File.WriteAllText(damaged, content);

        // Act
        var sut = CardArchive.Read(_store.StateDirectory);

        // Assert
        Assert.Equal("Pears", Assert.Single(sut).Title);
        Assert.Equal(content, File.ReadAllText(damaged));
    }
}
