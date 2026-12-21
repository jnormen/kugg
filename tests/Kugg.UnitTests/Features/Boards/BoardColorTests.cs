using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Drafts;
using Kugg.Infrastructure.Home;

namespace Kugg.UnitTests.Features.Boards;

/// <summary>A board's colour and a column's own background: read, checked and written by the editor.</summary>
public sealed class BoardColorTests : IDisposable
{
    private const string Key = "sample";
    private readonly string _repo = TestWorkspace.NewCheckout("board-color-tests-");

    public void Dispose()
    {
        var state = BoardFolders.StateFolder(_repo, Key);
        if (Directory.Exists(state)) Directory.Delete(state, recursive: true);
        TestWorkspace.DeleteCheckout(_repo);
    }

    private string Folder => BoardFolders.DirectoryFor(_repo, Key);

    private void Rewrite(string file, string old, string replacement)
    {
        var path = Path.Combine(Folder, file);
        var text = File.ReadAllText(path).ReplaceLineEndings("\n");
        Assert.Contains(old, text);
        File.WriteAllText(path, text.Replace(old, replacement));
    }

    [Fact]
    public void Load_ReadsTheBoardColourAndAColumnsOwnBackground()
    {
        // Arrange
        TestWorkspace.WriteTemplate(Folder, Key);
        Rewrite("columns/spec.yaml", "name: Spec\n", "name: Spec\nbackground: \"#6fae8f\"\n");

        // Act
        var board = BoardDefinition.Load(Folder).Board;

        // Assert
        Assert.Equal("#19222e", board.Color);
        Assert.Equal("#6fae8f", board.Columns.Single(c => c.Name == "Spec").Background);
        Assert.Equal("#513906", board.Columns.Single(c => c.Name == "Needs you").Background);
        Assert.Null(board.Columns.Single(c => c.Name == "Intake").Background);
    }

    [Theory]
    [InlineData("board.yaml", "color: \"#19222e\"", "color: blue", "Invalid color on the board")]
    [InlineData("columns/spec.yaml", "name: Spec\n", "name: Spec\nbackground: url(x)\n", "Invalid background on column 'Spec'")]
    public void Load_Refuses_When_AColourIsNotHexOrAThemeColour(string file, string old, string replacement, string expected)
    {
        // Arrange
        TestWorkspace.WriteTemplate(Folder, Key);
        Rewrite(file, old, replacement);

        // Act
        var error = Record.Exception(() => BoardDefinition.Load(Folder));

        // Assert
        Assert.Contains(expected, Assert.IsType<InvalidDataException>(error).Message);
    }

    [Fact]
    public void Editor_WritesTheColours_When_TheyChange()
    {
        // Arrange
        TestWorkspace.WriteTemplate(Folder, Key);
        var sut = new BoardDraft(_repo, Key);
        var opened = sut.Open();
        var model = opened.Model with { Color = "#c2a85a" };
        model.Columns.Single(c => c.Name == "Spec").Background = "var(--good)";

        // Act
        var saved = sut.Save(opened.Base, model);
        sut.Publish(saved.Base);

        // Assert
        var board = BoardDefinition.Load(Folder).Board;
        Assert.Equal("#c2a85a", board.Color);
        Assert.Equal("var(--good)", board.Columns.Single(c => c.Name == "Spec").Background);
        Assert.DoesNotContain("background", File.ReadAllText(Path.Combine(Folder, "columns", "intake.yaml")));
    }
}
