using Kugg.Features.Boards.Drafts;
using Kugg.Features.Boards.Removal;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.UnitTests.Features.Boards.Installation;

public sealed class BoardTemplateTests : IDisposable
{
    private const string Ux = "ux-factory";
    private static readonly string[] WithoutUx = ["orchestrator", "bug-factory", "dark-factory"];
    private readonly WorkspaceInfo _workspace = WorkspaceSetup.Create("Shop " + Guid.NewGuid().ToString("N"), template: "enterprise", inherit: true);

    public void Dispose() => TestWorkspace.DeleteWorkspace(_workspace);

    private void RemoveUxFactory()
    {
        var draft = new BoardDraft(_workspace.Folder, "orchestrator");
        var view = draft.Open();
        foreach (var route in view.Model.Steps.SelectMany(step => step.Step.Routes)
            .Where(route => route.To.StartsWith("workspace/" + Ux, StringComparison.Ordinal)))
            route.To = "workspace/dark-factory/spec";
        view = draft.Save(view.Base, view.Model);
        draft.Publish(view.Base);
        BoardRemoval.Archive(_workspace, Ux, "UX Factory");
    }

    private void RecordOrchestrator(string revision)
    {
        var revisions = Workspaces.Inheritance(_workspace);
        revisions["orchestrator"] = revision;
        Workspaces.RecordRevisions(_workspace, revisions);
    }

    [Fact]
    public void Refresh_LeavesADeletedUxFactoryOut_When_KuggStartsAgain()
    {
        // Arrange
        RemoveUxFactory();
        var orchestrator = File.ReadAllText(Path.Combine(_workspace.Folder, "board-orchestrator.yaml"));

        // Act
        FirstStart.Refresh(_workspace);
        FirstStart.Refresh(_workspace);

        // Assert
        Assert.Equal(WithoutUx, Workspaces.Boards(_workspace));
        Assert.DoesNotContain(Ux, Workspaces.Inheritance(_workspace).Keys);
        Assert.Equal(orchestrator, File.ReadAllText(Path.Combine(_workspace.Folder, "board-orchestrator.yaml")));
    }

    [Fact]
    public void Refresh_LeavesADeletedUxFactoryOut_When_ALaterReleaseUpdatesTheOrchestrator()
    {
        // Arrange
        RemoveUxFactory();
        RecordOrchestrator("previous");

        // Act
        FirstStart.Refresh(_workspace);

        // Assert
        Assert.Equal(WithoutUx, Workspaces.Boards(_workspace));
        Assert.Equal(64, Workspaces.Inheritance(_workspace)["orchestrator"].Length);
    }

    [Fact]
    public void Refresh_LeavesADeletedUxFactoryOut_When_AnotherComputerHasOnlyTheWorkspaceFiles()
    {
        // Arrange: the record of the deletion stays in the first computer's state folder.
        RemoveUxFactory();
        TestWorkspace.DeleteDirectory(Workspaces.StateFolderOf(Workspaces.BoardFolder(_workspace, Ux)));

        // Act
        FirstStart.Refresh(_workspace);

        // Assert
        Assert.Equal(WithoutUx, Workspaces.Boards(_workspace));
    }

    [Fact]
    public void Edit_BringsADeletedUxFactoryBack_When_TheOwnerChoosesTheTemplateAgain()
    {
        // Arrange
        RemoveUxFactory();

        // Act
        WorkspaceSetup.Edit(_workspace, _workspace.Name, Workspaces.FollowTemplateMode, ["enterprise"], null, [.. WithoutUx, Ux]);
        FirstStart.Refresh(_workspace);

        // Assert
        Assert.Equal(["orchestrator", Ux, "bug-factory", "dark-factory"], Workspaces.Boards(_workspace));
        Assert.Equal(64, Workspaces.Inheritance(_workspace)[Ux].Length);
    }
}
