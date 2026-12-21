using System.Web;
using Kugg.Dashboard.Features.Guide;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.UnitTests.Features.Guide;

public sealed class DashboardGuideTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 2, 10, 0, 0, TimeSpan.Zero);

    private static JobEvent Event(int minute, string text, string? workspace = null) => new(Start.AddMinutes(minute), text, Workspace: workspace);

    [Fact]
    public void Parse_AsksForTheBoardList_When_TheQueryIsEmpty()
    {
        // Arrange
        var query = HttpUtility.ParseQueryString("");

        // Act
        var sut = GuideApi.GuideQuery.Parse(query);

        // Assert
        Assert.Equal(new GuideApi.GuideQuery(null, null, null, null, false, null, false, false), sut);
    }

    [Fact]
    public void Parse_ReadsEveryParameter_When_AllAreGiven()
    {
        // Arrange
        var query = HttpUtility.ParseQueryString("id=ab12%2Fdark-factory&skill=security-review&memory=kept&format=readme&job=001-x~dark-factory&draft=1");

        // Act
        var sut = GuideApi.GuideQuery.Parse(query);

        // Assert
        Assert.Equal("ab12/dark-factory", sut.Board);
        Assert.Equal("security-review", sut.Skill);
        Assert.Equal("kept", sut.Memory);
        Assert.True(sut.Readme);
        Assert.Equal("001-x~dark-factory", sut.Card);
        Assert.Null(sut.References);
        Assert.False(sut.StructureOnly);
        Assert.True(sut.Draft);
    }

    [Theory]
    [InlineData("id=b&skill=s&view=references&file=a.md&file=sub%2Fb.md", new[] { "a.md", "sub/b.md" })]
    [InlineData("id=b&skill=s&view=references", new string[0])]
    [InlineData("id=b&skill=s&file=a.md", null)]
    [InlineData("id=b&skill=s&view=structure&file=a.md", null)]
    public void Parse_ReadsTheReferenceTrail_OnlyWhen_TheViewIsReferences(string queryString, string[]? expected)
    {
        // Arrange
        var query = HttpUtility.ParseQueryString(queryString);

        // Act
        var sut = GuideApi.GuideQuery.Parse(query);

        // Assert
        Assert.Equal(expected, sut.References);
    }

    [Theory]
    [InlineData("id=b&view=structure", true, false)]
    [InlineData("id=b&view=references", false, false)]
    [InlineData("id=b&format=readme", false, true)]
    [InlineData("id=b&format=README", false, false)]
    [InlineData("id=b", false, false)]
    public void Parse_ReadsTheViewAndTheFormat_When_TheyAreTheOnesItKnows(string queryString, bool structureOnly, bool readme)
    {
        // Arrange
        var query = HttpUtility.ParseQueryString(queryString);

        // Act
        var sut = GuideApi.GuideQuery.Parse(query);

        // Assert
        Assert.Equal(structureOnly, sut.StructureOnly);
        Assert.Equal(readme, sut.Readme);
    }

    [Theory]
    [InlineData("id=b", true)]
    [InlineData("id=b&memory=kept", false)]
    [InlineData("id=b&view=memory", false)]
    [InlineData("id=b&view=structure", false)]
    [InlineData("id=b&view=signals", false)]
    [InlineData("id=b&skill=s", false)]
    [InlineData("id=b&format=readme", false)]
    [InlineData("id=b&view=structure&job=001-x~b", true)]
    [InlineData("id=b&skill=s&job=001-x~b", true)]
    [InlineData("id=b&format=readme&job=001-x~b", true)]
    public void ReadsCards_IsTrue_When_TheAnswerListsTheCardsOrIsAboutOne(string queryString, bool expected)
    {
        // Arrange
        var sut = GuideApi.GuideQuery.Parse(HttpUtility.ParseQueryString(queryString));

        // Act
        var readsCards = sut.ReadsCards;

        // Assert
        Assert.Equal(expected, readsCards);
    }

    [Fact]
    public void At_FollowsTheBoardEachEventNames_When_EventsCarryTheirBoard()
    {
        // Arrange: the wording says nothing about boards.
        JobEvent[] events = [Event(0, "Card made", "first"), Event(2, "Waiting for a response: Go on?"), Event(5, "Card moved", "second"), Event(7, "Waiting for a response: And now?")];
        var sut = new BoardTrail(events);

        // Act
        string?[] boards = [sut.At(Start.AddMinutes(-1)), sut.At(Start), sut.At(Start.AddMinutes(3)), sut.At(Start.AddMinutes(5)), sut.At(Start.AddMinutes(9))];

        // Assert
        Assert.Equal([null, "first", "first", "second", "second"], boards);
    }

    [Fact]
    public void At_IsNull_When_TheBeginningOfTheTimelineHasExpired()
    {
        // Arrange
        JobEvent[] events = [Event(2, "Waiting for a response: Go on?"), Event(5, "Transferred from first to second", "second")];
        var sut = new BoardTrail(events);

        // Act
        string?[] boards = [sut.At(Start.AddMinutes(3)), sut.At(Start.AddMinutes(6))];

        // Assert
        Assert.Equal([null, "second"], boards);
    }

    [Fact]
    public void EventsOn_ShowsTheMoveOnBothBoards_When_TheCardWentFromOneToTheOther()
    {
        // Arrange
        var created = Event(0, "Created in Dark Factory", "first");
        var asked = Event(2, "Waiting for a response: Go on?");
        var moved = Event(5, "Transferred from first to second", "second");
        var entered = Event(6, "Entered intake", "second");
        var answered = Event(7, "Human answered: yes");
        var sut = new BoardTrail([created, asked, moved, entered, answered]);

        // Act
        var first = sut.EventsOn("first").ToList();
        var second = sut.EventsOn("second").ToList();

        // Assert
        Assert.Equal([created, asked, moved], first);
        Assert.Equal([moved, entered, answered], second);
    }

    [Fact]
    public void EventsOn_LeavesOutWhatCameBeforeTheFirstKnownBoard_When_TheBeginningOfTheTimelineHasExpired()
    {
        // Arrange
        var asked = Event(2, "Waiting for a response: Go on?");
        var entered = Event(6, "Entered intake", "second");
        var answered = Event(7, "Human answered: yes");
        var sut = new BoardTrail([asked, entered, answered]);

        // Act
        var first = sut.EventsOn("first").ToList();
        var second = sut.EventsOn("second").ToList();

        // Assert
        Assert.Empty(first);
        Assert.Equal([entered, answered], second);
    }

    [Fact]
    public void Purpose_ReadsTheBoardsInstructions_When_BoardYamlNamesThem()
    {
        // Arrange
        var repo = TestWorkspace.NewCheckout("dashboard-guide-tests-");
        try
        {
            Kugg.Features.Boards.Installation.BoardInstaller.Create(repo, "sample");
            var folder = Kugg.Infrastructure.Home.BoardFolders.DirectoryFor(repo, "sample");
            var manifest = Path.Combine(folder, "board.yaml");
            File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("instructions: ./instructions.md", ""));
            var without = GuideApi.Purpose(Kugg.Features.Boards.Definitions.BoardDefinition.Load(folder));
            File.AppendAllText(Path.Combine(folder, "board.yaml"), "\ninstructions: ./instructions.md\n");
            File.WriteAllText(Path.Combine(folder, "instructions.md"), "Bugs in the order service only.\n");

            // Act
            var sut = GuideApi.Purpose(Kugg.Features.Boards.Definitions.BoardDefinition.Load(folder));

            // Assert
            Assert.Null(without);
            Assert.Equal("Bugs in the order service only.", sut);
        }
        finally { TestWorkspace.DeleteCheckout(repo); }
    }

    [Fact]
    public void GuidePage_KeepsMermaidSourceWithAnOfflineRenderer()
    {
        // Act
        var page = Handbook.Render("default-board-routes")!;

        // Assert
        Assert.Contains("<code class=\"language-mermaid\">flowchart TD", page);
        Assert.Contains("src=\"/guide/mermaid-diagrams.js\"", page);
        Assert.DoesNotContain("class=\"on-dark\"", page);
        Assert.DoesNotContain(typeof(GuideApi).Assembly.GetManifestResourceNames(), name => name.StartsWith("Kugg.Dashboard.diagrams/", StringComparison.Ordinal));
    }
}
