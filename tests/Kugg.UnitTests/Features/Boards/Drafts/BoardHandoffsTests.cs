using Kugg.Features.Boards.Definitions;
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
        var path = Path.Combine(sender, "steps", "work.yaml");
        var step = BoardDefinition.Parse<StepDefinition>(sender, "./steps/work.yaml", File.ReadAllText(path));
        step.Routes.Single().To = target;
        File.WriteAllText(path, BoardYamlWriter.Step(step));
        return new(_root, "receiver");
    }

    [Fact]
    public void NewHandoffsRequireAStepEvenWhenEditingYaml()
    {
        using var hold = Workspaces.Exclusive();
        Arrange("done");
        var sut = new BoardDraft(_root, "sender");
        var current = sut.Open();
        var path = "./steps/work.yaml";
        var yaml = current.Files.Single(f => f.Path == path).Text;

        var draft = sut.SaveText(current.Base, current.Model, path, yaml.Replace("to: done", "to: workspace/receiver"));

        Assert.Contains("workspace/receiver/", draft.Problem);
        Assert.Throws<InvalidDataException>(() => sut.Publish(draft.Base));
        var fixedDraft = sut.SaveText(draft.Base, draft.Model, path, yaml.Replace("to: done", "to: workspace/receiver/work"));
        Assert.Null(fixedDraft.Problem);
        sut.Publish(fixedDraft.Base);
        Assert.Equal("work", Assert.Single(BoardHandoffs.Into(_root, "receiver", "other")).Target);
    }

    [Fact]
    public void EditingAnotherSettingPreservesAnExistingBoardOnlyHandoff()
    {
        using var hold = Workspaces.Exclusive();
        Arrange("workspace/receiver");
        var sut = new BoardDraft(_root, "sender");
        var current = sut.Open();

        var draft = sut.Save(current.Base, current.Model with { Name = "Renamed" });

        Assert.Null(draft.Problem);
        sut.Publish(draft.Base);
        Assert.Equal("workspace/receiver", Assert.Single(sut.Open().Model.Steps[0].Step.Routes).To);
    }

    [Fact]
    public void Into_NamesTheStepThatSendsJobsHere()
    {
        // Arrange
        using var hold = Workspaces.Exclusive();
        Arrange("workspace/receiver/work");

        // Act
        var handoff = Assert.Single(BoardHandoffs.Into(_root, "receiver", "other"));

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
    public void Into_ProtectsThePublishedTargetOfAnOlderBoardOnlyHandoff()
    {
        // Arrange
        using var hold = Workspaces.Exclusive();
        Arrange("workspace/receiver");

        // Act
        var handoffs = BoardHandoffs.Into(_root, "receiver", "work");

        // Assert
        Assert.Equal("work", Assert.Single(handoffs).Target);
    }
}
