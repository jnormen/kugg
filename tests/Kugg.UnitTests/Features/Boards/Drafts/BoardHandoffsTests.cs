using Kugg.Features.Boards.Drafts;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;

namespace Kugg.UnitTests.Features.Boards.Drafts;

public sealed class BoardHandoffsTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("kugg-handoffs-");

    public void Dispose()
    {
        foreach (var key in new[] { "sender", "receiver" }) TestWorkspace.DeleteDirectory(BoardFolders.StateFolder(_root, key));
        TestWorkspace.DeleteCheckout(_root);
    }

    private BoardDraft Arrange(string target)
    {
        var workspace = WorkspaceRepos.WorkspaceOf(_root)!;
        TestWorkspace.CreateEmptyBoard(_root, workspace, "receiver");
        var sender = TestWorkspace.CreateEmptyBoard(_root, workspace, "sender");
        var step = Path.Combine(sender, "steps", "work.yaml");
        File.WriteAllText(step, File.ReadAllText(step).Replace("to: done", "to: " + target));
        return new(_root, "receiver");
    }

    [Fact]
    public void Into_NamesTheStepThatSendsJobsHere()
    {
        // Arrange
        using var hold = Workspaces.Exclusive();
        Arrange("workspace/receiver/work");

        // Act
        var handoff = Assert.Single(BoardHandoffs.Into(_root, "receiver"));

        // Assert
        Assert.Equal(("sender", "work", "completed", "work"), (handoff.Board, handoff.Step, handoff.Outcome, handoff.Target));
    }

    [Fact]
    public void Save_RefusesABoardWithoutTheStepAnotherBoardNames()
    {
        // Arrange
        using var hold = Workspaces.Exclusive();
        var sut = Arrange("workspace/receiver/work");
        var opened = sut.Open();
        var model = opened.Model;
        model.Steps[0].Step.Id = "sort";
        model.Columns.Single(c => c.Name == "Work").Steps = ["sort"];

        // Act
        var saved = sut.Save(opened.Base, model with { Start = "sort" });

        // Assert
        Assert.Contains("work", saved.Problem);
        Assert.Contains("Sample", saved.Problem);
    }

    [Fact]
    public void Into_IsEmpty_When_TheHandoffLeavesTheStepToTheBoard()
    {
        // Arrange
        using var hold = Workspaces.Exclusive();
        Arrange("workspace/receiver");

        // Act
        var handoffs = BoardHandoffs.Into(_root, "receiver");

        // Assert
        Assert.Empty(handoffs);
    }
}
