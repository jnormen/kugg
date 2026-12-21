using Kugg.Evaluation.Prompts;

namespace Kugg.UnitTests.Evaluation.Prompts;

public sealed class PromptReportTests
{
    private const string Rule = "When assigned as a reviewer, report only findings supported by the change and cite the file.";

    [Fact]
    public void Repeats_CountsAParagraph_When_ThePromptAndASkillFileBothContainIt()
    {
        // Arrange
        string[] texts = [$"Intro.\n\n{Rule}\n\nMore.", $"# Skill\r\n\r\n  {Rule.Replace(" the change", "\nthe change", StringComparison.Ordinal)}\r\n"];

        // Act
        var sut = PromptReport.Repeats(texts);

        // Assert
        Assert.Equal([new RepeatedParagraph(Rule, 2)], sut);
    }

    [Fact]
    public void Repeats_IgnoresShortLines_When_HeadingsRepeat()
    {
        // Arrange
        string[] texts = ["## Report\n\nA.", "## Report\n\nB."];

        // Act
        var sut = PromptReport.Repeats(texts);

        // Assert
        Assert.Empty(sut);
    }

    [Theory]
    [InlineData("No assigned skills here.", 0)]
    [InlineData("Use the following assigned skills where applicable. Open the skill file before applying it:\nC:/a/SKILL.md\nC:/b/SKILL.md\n\nAbout this board", 2)]
    public void SkillsToOpen_ListsTheAssignedSkillFiles_When_ThePromptNamesThem(string prompt, int expected)
    {
        // Arrange
        var text = prompt;

        // Act
        var sut = PromptReport.SkillsToOpen(text);

        // Assert
        Assert.Equal(expected, sut.Count);
    }
}
