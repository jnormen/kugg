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

    [Fact]
    public void Markdown_NamesTheMissingSkillFile_When_AnAssignedSkillCannotBeFound()
    {
        // Arrange
        MemberPrompt[] prompts = [new("github", "github", "review", "security", 400, 0, 0, [], ["skills/security/SKILL.md"])];

        // Act
        var sut = PromptReport.Markdown(prompts);

        // Assert
        Assert.Contains("github / review / security: skills/security/SKILL.md", sut);
    }

    [Fact]
    public void Markdown_AveragesPerMember_When_ATemplateHasSeveralMembers()
    {
        // Arrange
        MemberPrompt[] prompts = [new("bug", "bug", "fix", "builder", 4000, 1, 800, [], []), new("bug", "bug", "check", "verifier", 2000, 0, 0, [], [])];

        // Act
        var sut = PromptReport.Markdown(prompts);

        // Assert
        Assert.Contains("| bug | 2 | 750 | 100 | 0 |", sut);
    }
}
