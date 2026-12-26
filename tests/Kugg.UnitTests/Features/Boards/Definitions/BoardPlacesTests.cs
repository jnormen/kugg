using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;

namespace Kugg.UnitTests.Features.Boards.Definitions;

public sealed class BoardPlacesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("kugg-board-places-").FullName;

    public void Dispose() => TestWorkspace.DeleteDirectory(_root);

    private BoardDefinition Load(string name, IEnumerable<(string Path, string Text)> files)
    {
        var folder = Path.Combine(_root, name);
        foreach (var (relative, text) in files)
        {
            var path = Path.Combine(folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        return BoardDefinition.Load(folder);
    }

    private BoardDefinition Board(string states, string settings = "") => Load("sample",
    [
        ("board.yaml", $"id: sample\nname: Sample\nstart: work\n{settings}columns:\n  - name: Work\n    steps: [./steps/work.yaml]\n  - name: Rest\n    states: [{states}]\n"),
        ("steps/work.yaml", "id: work\nname: Work\nrepository: none\nagents:\n  - id: worker\n    instructions: ./task.md\nroutes:\n  - outcome: completed\n    to: done\n"),
        ("task.md", "Work.\n"),
    ]);

    [Theory]
    [InlineData("done, failed, stopped, rejected", "needs-human")]
    [InlineData("done, needs-human, stopped, rejected", "failed")]
    [InlineData("done, needs-human, failed, rejected", "stopped")]
    [InlineData("done, needs-human, failed, stopped", "rejected")]
    public void CheckPlaces_NamesTheMissingState_When_NoColumnShowsIt(string states, string missing)
    {
        // Arrange
        var sut = Board(states);

        // Act
        var error = Assert.Throws<InvalidDataException>(sut.CheckPlaces);

        // Assert
        Assert.Contains($"'{missing}'", error.Message);
    }

    [Theory]
    [InlineData("done, needs-human, failed, stopped, rejected", "")]
    [InlineData("done, failed, stopped, rejected", "questionColumn: Work\n")]
    public void CheckPlaces_Accepts_When_EveryJobHasAColumn(string states, string settings)
    {
        // Arrange
        var sut = Board(states, settings);

        // Act
        var error = Record.Exception(sut.CheckPlaces);

        // Assert
        Assert.Null(error);
    }

    [Fact]
    public void QuestionsUseTheBoardWaitingColumnEvenOnOlderBoards()
    {
        // Arrange
        var sut = Board("done, failed, stopped, rejected", "questionColumn: Rest\nresumeAfterQuestion: work\n");
        var step = new StepDefinition { Id = "sort", QuestionColumn = "Work", ResumeAfterQuestion = "work" };

        // Act
        var place = step.WaitingColumn(sut.Board);
        var question = step.QuestionOutcome;

        // Assert
        Assert.Equal("Rest", place);
        Assert.Equal("ASK", question);
    }

    public static TheoryData<string> ShippedBoards => [.. BoardTemplate.Ids];

    [Theory]
    [MemberData(nameof(ShippedBoards))]
    public void ShippedBoards_HaveAPlaceForEveryJob(string board)
    {
        // Arrange
        var sut = Load(board, BoardTemplate.Files(board));

        // Act
        var error = Record.Exception(sut.CheckPlaces);

        // Assert
        Assert.Null(error);
        AssertRejectionAsks(sut);
        AssertQuestions(sut);
    }

    [Fact]
    public void EnterpriseBoards_HaveAPlaceForEveryJob()
    {
        // Arrange
        var boards = BoardTemplate.Materialize("enterprise", demo: false)
            .Select(item => Load("enterprise-" + item.Board, item.Files.Select(file => (file.Key, file.Value)))).ToList();

        // Act
        var errors = boards.Select(sut => Record.Exception(sut.CheckPlaces)).OfType<Exception>().ToList();

        // Assert
        Assert.NotEmpty(boards);
        Assert.Empty(errors);
        Assert.All(boards, AssertRejectionAsks);
        Assert.All(boards, AssertQuestions);
    }

    private static void AssertQuestions(BoardDefinition sut)
    {
        var waiting = Assert.Single(sut.Board.Columns, column => column.States.Contains("needs-human"));
        Assert.All(sut.Steps.Values, step =>
        {
            Assert.Equal(waiting.Name, step.WaitingColumn(sut.Board));
            Assert.Null(step.QuestionColumn);
            Assert.DoesNotContain(step.Routes, route => route.Outcome == BoardDefinition.Ask);
        });
    }

    /// <summary>An agent may suggest a rejection. The owner decides, and an answer sends the job back to the same step.</summary>
    private static void AssertRejectionAsks(BoardDefinition board) => Assert.All(
        board.Steps.Values.SelectMany(step => step.Routes.Where(route => route.To == "rejected").Select(route => (step.Id, route.Approval))),
        route =>
        {
            Assert.Equal("always", route.Approval?.Mode);
            Assert.Equal(route.Id, route.Approval?.OnRework);
        });
}
