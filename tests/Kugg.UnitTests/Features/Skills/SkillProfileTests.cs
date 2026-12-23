using Kugg.Features.Skills;

namespace Kugg.UnitTests.Features.Skills;

public sealed class SkillProfileTests
{
    [Theory]
    [InlineData("pushes: true", true)]
    [InlineData("pushes: false", false)]
    [InlineData("access: write", false)]
    public void Parse_ReadsWhetherTheSkillNeedsAPushedBranch(string header, bool expected)
    {
        // Arrange
        var text = $"---\nname: Share\n{header}\n---\n\nShare the branch.";

        // Act
        var sut = SkillProfile.Parse(text);

        // Assert
        Assert.Equal(expected, sut.Pushes);
    }
}
