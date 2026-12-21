using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Memory;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;

namespace Kugg.UnitTests.Features.Memory;

public sealed class BoardMemoryTests : IDisposable
{
    private readonly string _repo = TestWorkspace.NewCheckout("workspace-memory-tests-");
    public void Dispose() => TestWorkspace.DeleteCheckout(_repo);

    private static Card Card(string stage = Stage.NeedsHuman, string? failedAt = null) => new()
    {
        Id = "003-rate-limiting", Title = "Rate limiting\nwith a long request", Branch = "workspace/sample/003-rate-limiting", Base = "main",
        Stage = stage, FailedAt = failedAt,
        Workflow = new() { Workspace = "sample", Visit = 5, StepName = "Review", Destination = "build" },
    };

    [Fact]
    public void WorkerUsesOnlyDecisionsInItsCurrentAssignment()
    {
        var old = new RunnerFile(RunnerFile.Board, "memory/previous.md", Convert.ToBase64String("Previous decision"u8));
        var retained = old with { Path = "memory/current.md", Content = Convert.ToBase64String("Current decision"u8) };
        var first = BoardMemory.ForAgents(BoardMemory.FromAssignment([old, retained]), null);
        var next = BoardMemory.ForAgents(BoardMemory.FromAssignment([retained]), null);
        Assert.Contains("Previous decision", first);
        Assert.DoesNotContain("Previous decision", next);
        Assert.Contains("Current decision", next);
    }

    [Fact]
    public void Remember_WritesWhereTheDecisionCameFrom_When_AnAnswerIsKept()
    {
        // Arrange
        var job = Card();

        // Act
        var file = BoardMemory.Remember(_repo, "sample", job, "Polly or our own retry?", "Always Polly.");
        var sut = Assert.Single(BoardMemory.Notes(BoardFolders.DirectoryFor(_repo, "sample")));

        // Assert
        Assert.Equal("decision-003-5.md", Path.GetFileName(file));
        Assert.Equal(("decision-003-5", "003-rate-limiting", "Review", "Rate limiting"), (sut.Id, sut.Card, sut.Step, sut.Title));
        Assert.Equal(DateTime.Now.ToString("yyyy-MM-dd"), sut.Date);
        Assert.Equal("Polly or our own retry?", sut.Asked);
        Assert.Contains("Always Polly.", sut.Body);
        Assert.DoesNotContain("Polly or our own retry?", sut.Body);
    }

    [Fact]
    public void Remember_KeepsBothFiles_When_TheNameIsTaken()
    {
        // Arrange
        var job = Card();
        BoardMemory.Remember(_repo, "sample", job, "First?", "Yes.");

        // Act
        var sut = BoardMemory.Remember(_repo, "sample", job, "Second?", "No.");

        // Assert
        Assert.Equal("decision-003-5-2.md", Path.GetFileName(sut));
        Assert.Equal(2, BoardMemory.Notes(BoardFolders.DirectoryFor(_repo, "sample")).Count);
    }

    [Fact]
    public void ForAgents_GivesTheDecisionsWithoutHeaders_When_NotesExist()
    {
        // Arrange
        BoardMemory.Remember(_repo, "sample", Card(), "Polly or our own retry?", "Always Polly.");
        File.WriteAllText(Path.Combine(BoardFolders.DirectoryFor(_repo, "sample"), "memory", "by-hand.md"), "Never add a NuGet package without asking.\n");

        // Act
        var sut = BoardMemory.ForAgents(_repo, "sample");

        // Assert
        Assert.Contains("Standing decisions from the owner", sut);
        Assert.Contains("Always Polly.", sut);
        Assert.Contains("Never add a NuGet package without asking.", sut);
        Assert.DoesNotContain("card:", sut);
        Assert.DoesNotContain("Polly or our own retry?", sut);
    }

    [Fact]
    public void ForAgents_IsEmpty_When_NothingIsRemembered()
    {
        // Arrange
        Directory.CreateDirectory(BoardFolders.DirectoryFor(_repo, "sample"));

        // Act
        var sut = BoardMemory.ForAgents(_repo, "sample");

        // Assert
        Assert.Equal("", sut);
    }

    [Fact]
    public void Read_TreatsTheFileAsText_When_HeaderIsBroken()
    {
        // Arrange
        const string text = "---\ncard: 003\n## Title\nNever add a package without asking.\n";

        // Act
        var sut = MemoryNote.Read("by-hand", text);

        // Assert
        Assert.Null(sut.Card);
        Assert.Contains("Never add a package without asking.", sut.Body);
    }

    [Fact]
    public void Parse_Throws_When_HeaderIsNotClosed()
    {
        // Arrange
        const string text = "---\ncard: 003\n## Title\n";

        // Act
        var error = Record.Exception(() => MemoryNote.Parse("broken", text));

        // Assert
        Assert.IsType<InvalidDataException>(error);
    }

    [Fact]
    public void Available_OffersNewInstructions_When_CardFailedInAStep()
    {
        // Arrange
        var job = Card(Stage.Failed, failedAt: "build");

        // Act
        var sut = CardAction.Available(job, live: false);

        // Assert
        Assert.Equal(["resume", "instructions", "cancel"], sut.Select(a => a.Id));
    }

    [Fact]
    public void Available_OffersOnlyStop_When_CardIsRunning()
    {
        // Arrange
        var job = Card("build");

        // Act
        var sut = CardAction.Available(job, live: true);

        // Assert
        Assert.Equal(["stop"], sut.Select(a => a.Id));
    }
}
