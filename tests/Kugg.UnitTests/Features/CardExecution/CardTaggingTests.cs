using Kugg.Dashboard.Features.Runners;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;

namespace Kugg.UnitTests.Features.CardExecution;

public sealed class CardTaggingTests : IDisposable
{
    private readonly WorkspaceInfo _workspace = WorkspaceSetup.Create("Tags " + Guid.NewGuid().ToString("N"), template: "dark-factory");

    public void Dispose() => TestWorkspace.DeleteWorkspace(_workspace);

    private StepDelivery.MemberTask Task(Card job, string? step = null)
    {
        var board = BoardDefinition.Load(Workspaces.BoardFolder(_workspace, "dark-factory"));
        var place = board.Steps[step ?? board.Board.Start];
        var folder = CardStore.Runtime(_workspace.Folder, "dark-factory").JobDirectory(job.Id);
        return new(board, job, place, place.Agents[0], Directory.CreateDirectory(Path.Combine(folder, "visit-1")).FullName);
    }

    private static Card NewCard() => new() { Id = "001", Title = "Export", Type = "bug", Base = "", Branch = "", Workflow = new() };

    [Fact]
    public void Instructions_OfferTheBoardsOwnTags_When_TheCardHasNone()
    {
        // Arrange
        var job = NewCard();
        job.TagChoices = ["Security", "UX"];

        // Act
        var sut = CardTagging.Instructions(Task(job));

        // Assert
        Assert.Contains("{{output}}.tags", sut);
        Assert.Contains("Security, UX", sut);
    }

    [Fact]
    public void Instructions_ReachTheFirstStepOfEveryShippedBoard()
    {
        // Arrange
        var workspace = WorkspaceSetup.Create("Tags " + Guid.NewGuid().ToString("N"), template: "enterprise");
        try
        {
            var boards = Workspaces.Boards(workspace).Select(key => BoardDefinition.Load(Workspaces.BoardFolder(workspace, key))).ToList();

            // Act
            var silent = boards.Where(board => CardTagging.Instructions(new(board, NewCard(), board.Steps[board.Board.Start],
                board.Steps[board.Board.Start].Agents[0], workspace.Folder)).Length == 0).Select(board => board.Board.Name);

            // Assert
            Assert.NotEmpty(boards);
            Assert.Empty(silent);
        }
        finally { TestWorkspace.DeleteWorkspace(workspace); }
    }

    [Fact]
    public void Instructions_AreEmpty_When_ThePersonOrTheTicketHasTagged()
    {
        // Arrange
        var job = NewCard();
        job.Tags = ["Payments"];

        // Act
        var sut = CardTagging.Instructions(Task(job));

        // Assert
        Assert.Empty(sut);
    }

    [Fact]
    public void Instructions_AreEmpty_When_TheStepIsNotTheFirst()
    {
        // Arrange
        var task = Task(NewCard());
        var later = task.Definition.Steps.Values.First(step => !task.Definition.IsEntry(step.Id) && step.Agents.Count > 0);

        // Act
        var sut = CardTagging.Instructions(Task(NewCard(), later.Id));

        // Assert
        Assert.Empty(sut);
    }

    [Theory]
    [InlineData("security, Exports\nignored", new[] { "Security", "Exports" })]
    [InlineData("", null)]
    [InlineData("<>", null)]
    public void Read_TakesWhatCanBeUsed_AndNeverFails(string written, string[]? expected)
    {
        // Arrange
        var job = NewCard();
        job.TagChoices = ["Security"];
        var task = Task(job);
        File.WriteAllText(task.Output + ".tags", written);

        // Act
        var sut = CardTagging.Read(task);

        // Assert
        Assert.Equal(expected, sut);
    }

    [Fact]
    public void Read_IsNull_When_TheAgentWroteNoFile()
    {
        // Act
        var sut = CardTagging.Read(Task(NewCard()));

        // Assert
        Assert.Null(sut);
    }

    [Fact]
    public void MergeState_FillsInTagsFromTheRunner_ButKeepsThePersonsOwn()
    {
        // Arrange
        var untagged = NewCard();
        var tagged = NewCard();
        tagged.Tags = ["Payments"];
        var state = NewCard();
        state.Tags = ["Security", "<script>", "UX", "Fourth"];

        // Act
        RunnerStepFiles.MergeState(untagged, state, usesRepository: false);
        RunnerStepFiles.MergeState(tagged, state, usesRepository: false);

        // Assert
        Assert.Equal(["Security", "script"], untagged.Tags);
        Assert.Equal(["Payments"], tagged.Tags);
    }
}
