using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.Boards.Removal;
using Kugg.Features.CardExecution;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.UnitTests.Features.Boards.Removal;

public sealed class BoardRemovalTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("kugg-board-removal-");
    private WorkspaceInfo Workspace => WorkspaceRepos.WorkspaceOf(_root)!;

    public void Dispose()
    {
        foreach (var key in new[] { "orchard", "garden", FirstStart.DefaultBoard })
            TestWorkspace.DeleteDirectory(BoardFolders.StateFolder(_root, key));
        TestWorkspace.DeleteCheckout(_root);
    }

    private string Create(string key)
    {
        var folder = TestWorkspace.CreateEmptyBoard(_root, Workspace, key);
        WorkspaceDocuments.Export(Workspace, key);
        return folder;
    }

    [Theory]
    [InlineData("orchard", "orchard")]
    [InlineData("garden", "Sample")]
    public void ArchiveUsesTheDisplayedNameEvenWhenABoardDoesNotLoad(string broken, string displayed)
    {
        using var hold = Workspaces.Exclusive();
        var orchard = Create("orchard");
        var garden = Create("garden");
        File.WriteAllText(Path.Combine(Workspaces.BoardFolder(Workspace, broken), "board.yaml"), "[");
        Assert.Throws<InvalidOperationException>(() => BoardRemoval.Archive(Workspace, "orchard", displayed.ToUpperInvariant()));
        Assert.True(Directory.Exists(orchard));
        BoardRemoval.Archive(Workspace, "orchard", displayed);
        Assert.False(Directory.Exists(orchard));
        Assert.True(Directory.Exists(garden));
    }

    [Fact]
    public void ArchiveIdentifiesPortableBoardsEvenWhenASpecIsMalformed()
    {
        using var hold = Workspaces.Exclusive();
        Create("orchard");
        Create("garden");
        var target = Path.Combine(Workspace.Folder, "board-orchard.yaml");
        var sibling = Path.Combine(Workspace.Folder, "board-garden.yaml");
        File.AppendAllText(target, "---\nkind: Step\nboard: orchard\nid: a\nspec:\n  name: [\n");
        File.AppendAllText(sibling, "---\nkind: Step\nboard: garden\nid: b\nspec:\n  name: [\n");
        var original = File.ReadAllText(sibling);
        Assert.ThrowsAny<YamlDotNet.Core.YamlException>(() => WorkspaceDocuments.Lint(Workspace));
        BoardRemoval.Archive(Workspace, "orchard", "Sample");
        Assert.False(File.Exists(target));
        Assert.Equal(original, File.ReadAllText(sibling));
        Assert.Equal(["garden"], Workspaces.Boards(Workspace));
    }

    [Fact]
    public void BrokenManifestCannotHideAnIncomingRoute()
    {
        using var hold = Workspaces.Exclusive();
        var orchard = Create("orchard");
        var garden = Create("garden");
        File.WriteAllText(Path.Combine(garden, "board.yaml"), "[");
        File.WriteAllText(Path.Combine(garden, "steps", "work.yaml"),
            "id: work\nname: Work\nroutes:\n  - outcome: completed\n    to: workspace/orchard\n");
        var error = Assert.Throws<InvalidOperationException>(() => BoardRemoval.Archive(Workspace, "orchard", "Sample"));
        Assert.Contains("handoff", error.Message);
        Assert.True(Directory.Exists(orchard));
    }

    [Fact]
    public void ArchiveKeepsSharedDocumentsAndSeparatesOldCardsAndDraftsFromAReusedId()
    {
        using var hold = Workspaces.Exclusive();
        var ws = Workspace;
        var orchard = Create("orchard");
        var garden = Create("garden");
        var combined = Workspaces.ManifestPath(ws.Folder);
        foreach (var key in new[] { "orchard", "garden" })
        {
            var file = Path.Combine(ws.Folder, $"board-{key}.yaml");
            File.AppendAllText(combined, "---\n" + File.ReadAllText(file));
            File.Delete(file);
        }
        var store = CardStore.Runtime(_root, "orchard");
        var job = new Card { Id = "001-pears", Title = "Pears", Base = "", Branch = "" };
        Directory.CreateDirectory(store.JobDirectory(job.Id));
        store.Board.Update(state => state.Jobs.Add(job));
        var draft = new BoardDraft(_root, "orchard");
        var view = draft.Open();
        draft.Save(view.Base, view.Model with { Name = "Next year" });
        BoardRemoval.Archive(ws, "orchard", "Sample");

        WorkspaceDocuments.LoadLocal(ws);
        Assert.False(Directory.Exists(orchard));
        Assert.Equal(["garden"], Workspaces.Boards(ws));
        Assert.Equal("garden", BoardDefinition.Load(garden).Board.Id);
        Assert.DoesNotContain("orchard", File.ReadAllText(combined));
        var archive = Assert.Single(Directory.GetDirectories(store.StateDirectory, ".deleted-*"));
        Assert.Equal(job.Title, new BoardStore(archive).Find(job.Id)?.Title);
        Assert.True(File.Exists(Path.Combine(archive, "board-draft.json")));
        Create("orchard");
        Assert.Empty(store.Board.Read().Jobs);
        Assert.False(draft.Open().Drafted);
        Assert.Equal("002-pears", store.NextJobId("Pears"));
    }

    [Fact]
    public void ActiveOrTransferredCardsAndUnreadableStoresPreventRemoval()
    {
        using var hold = Workspaces.Exclusive();
        var ws = Workspace;
        var folder = Create("orchard");
        Create("garden");
        var store = CardStore.Runtime(_root, "orchard");
        var job = new Card { Id = "001-pears", Title = "Pears", Base = "", Branch = "", Owner = JobOwner.Current() };
        store.Board.Update(state => state.Jobs.Add(job));
        Assert.Throws<InvalidOperationException>(() => BoardRemoval.Archive(ws, "orchard", "Sample"));
        store.Board.UpdateJob(job.Id, card =>
        {
            card.Owner = null;
            card.Workflow = new() { Workspace = "orchard", CurrentWorkspace = "garden" };
        });
        Assert.Throws<InvalidOperationException>(() => BoardRemoval.Archive(ws, "orchard", "Sample"));
        Assert.Throws<InvalidOperationException>(() => BoardRemoval.Archive(ws, "garden", "Sample"));
        File.WriteAllText(Path.Combine(store.StateDirectory, "board.json"), "{");
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => BoardRemoval.Archive(ws, "orchard", "Sample"));
        Assert.True(Directory.Exists(folder));
        Assert.Equal(["orchard", "garden"], Workspaces.Boards(ws));
    }

    [Fact]
    public void RefusingAnEmbeddedCheckoutRestoresTheCardStore()
    {
        using var hold = Workspaces.Exclusive();
        var folder = Create("orchard");
        Directory.CreateDirectory(Path.Combine(folder, ".git"));
        var store = CardStore.Runtime(_root, "orchard");
        store.Board.Update(state => state.Jobs.Add(new() { Id = "fruit", Title = "Fruit", Base = "", Branch = "" }));
        Assert.Throws<InvalidOperationException>(() => BoardRemoval.Archive(Workspace, "orchard", "Sample"));
        Assert.NotNull(store.Board.Find("fruit"));
        Assert.True(Directory.Exists(Path.Combine(folder, ".git")));
        Assert.Equal(["orchard"], Workspaces.Boards(Workspace));
    }

    [Fact]
    public void RemovingTheLastFollowedBoardSurvivesReload()
    {
        using var hold = Workspaces.Exclusive();
        var ws = Workspace;
        Workspaces.SetMode(ws, Workspaces.FollowTemplateMode, [FirstStart.DefaultBoard]);
        FirstStart.Refresh(ws);
        BoardRemoval.Archive(ws, FirstStart.DefaultBoard, "Dark Factory");
        Assert.Equal(Workspaces.LocalMode, Workspaces.Settings(ws).Mode);
        WorkspaceDocuments.LoadLocal(ws);
        Assert.Empty(Workspaces.Boards(ws));
    }
}
