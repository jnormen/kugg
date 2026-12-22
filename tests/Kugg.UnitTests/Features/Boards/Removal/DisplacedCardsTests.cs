using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.Boards.Removal;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.UnitTests.Features.Boards.Removal;

public sealed class DisplacedCardsTests : IDisposable
{
    private const string Key = "orchard";
    private readonly string _root = TestWorkspace.NewCheckout("kugg-displaced-");
    private WorkspaceInfo Workspace => WorkspaceRepos.WorkspaceOf(_root)!;

    public void Dispose()
    {
        TestWorkspace.DeleteDirectory(BoardFolders.StateFolder(_root, Key));
        TestWorkspace.DeleteCheckout(_root);
    }

    // Pick leads to Wash, which leads to Done. The next version of the board has no Wash.
    private BoardDefinition Arrange(params Card[] cards)
    {
        var folder = TestWorkspace.CreateEmptyBoard(_root, Workspace, Key);
        Write(folder, "pick", "wash");
        Write(folder, "wash", "done");
        Manifest(folder, "pick", "wash");
        var version = BoardVersions.Save(_root, Key);
        CardStore.Runtime(_root, Key).Board.Update(state =>
        {
            foreach (var card in cards)
            {
                card.BoardVersions[Key] = version;
                state.Jobs.Add(card);
            }
        });
        Write(folder, "pick", "done");
        Manifest(folder, "pick");
        return BoardDefinition.Load(folder);
    }

    private static void Write(string folder, string id, string to) => File.WriteAllText(Path.Combine(folder, "steps", id + ".yaml"),
        $"id: {id}\nname: {id}\nrepository: none\nagents:\n  - id: worker\n    instructions: ./instructions/work-task.md\nroutes:\n  - outcome: completed\n    to: {to}\n");

    private static void Manifest(string folder, params string[] steps) => File.WriteAllText(Path.Combine(folder, "board.yaml"),
        $"id: {Key}\nname: Orchard\nstart: pick\ncolumns:\n"
        + string.Concat(steps.Select(id => $"  - name: Column {id}\n    steps: [./steps/{id}.yaml]\n"))
        + "  - name: Rest\n    states: [done, needs-human, failed, stopped, rejected]\n");

    private static Card Card(string id, string stage) => new()
    {
        Id = id, Title = id, Base = "", Branch = "", Stage = stage, Workflow = new() { Workspace = Key },
    };

    [Fact]
    public void Find_ReturnsJobsInAndOnTheirWayToTheRemovedColumn()
    {
        // Arrange
        using var hold = Workspaces.Exclusive();
        var waiting = Card("003-plums", Stage.NeedsHuman);
        waiting.Progress.PausedAt = "wash";
        var failed = Card("004-figs", Stage.Failed);
        failed.FailedAt = "wash";
        failed.Ended = DateTimeOffset.Now;
        var next = Arrange(Card("001-pears", "wash"), Card("002-apples", "pick"), waiting, failed);

        // Act
        var found = DisplacedCards.Find(Workspace, _root, Key, next);

        // Assert
        Assert.Equal([
            ("001-pears", "Column wash", null),
            ("002-apples", "Column pick", "Column wash"),
            ("003-plums", "Column wash", null),
            ("004-figs", "Column wash", null),
        ], found.Select(card => (card.Reference, card.Place, card.Next)));
    }

    [Fact]
    public void Find_LeavesFinishedJobsAlone_When_TheirColumnRemains()
    {
        // Arrange
        using var hold = Workspaces.Exclusive();
        var done = Card("001-pears", "done");
        done.Ended = DateTimeOffset.Now;
        var next = Arrange(done);

        // Act
        var found = DisplacedCards.Find(Workspace, _root, Key, next);

        // Assert
        Assert.Empty(found);
    }

    [Fact]
    public void Find_MarksAJobThatAnAgentWorksOn()
    {
        // Arrange
        using var hold = Workspaces.Exclusive();
        var working = Card("001-pears", "wash");
        working.Owner = JobOwner.Current();
        var next = Arrange(working);

        // Act
        var found = Assert.Single(DisplacedCards.Find(Workspace, _root, Key, next));

        // Assert
        Assert.True(found.Running);
    }
}
