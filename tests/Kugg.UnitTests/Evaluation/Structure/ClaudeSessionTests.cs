using Kugg.Evaluation.Structure;

namespace Kugg.UnitTests.Evaluation.Structure;

public sealed class ClaudeSessionTests
{
    [Fact]
    public void Arguments_ConfineTheAgent_When_AStructureRunStarts()
    {
        // Arrange
        const string model = "claude-sonnet-5-5";

        // Act
        var sut = ClaudeSession.Arguments(model).ToList();

        // Assert
        Assert.Equal(model, sut[sut.IndexOf("--model") + 1]);
        Assert.Equal("acceptEdits", sut[sut.IndexOf("--permission-mode") + 1]);
        Assert.Equal("Bash,Read,Grep,Glob,Edit,Write", sut[sut.IndexOf("--tools") + 1]);
        Assert.Contains("--strict-mcp-config", sut);
        Assert.DoesNotContain(sut, a => a.Contains("bypass", StringComparison.OrdinalIgnoreCase) || a.Contains("dangerously", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Bash(dotnet:*)", true)]
    [InlineData("Bash(git diff:*)", true)]
    [InlineData("Bash(git:*)", false)]
    [InlineData("Bash(git push:*)", false)]
    public void Arguments_AllowOnlyReadingGit_When_TheCheckoutSharesRemotes(string rule, bool allowed)
    {
        // Arrange
        var arguments = ClaudeSession.Arguments("m").ToList();

        // Act
        var sut = arguments[arguments.IndexOf("--allowedTools") + 1].Split(',');

        // Assert
        Assert.Equal(allowed, sut.Contains(rule));
    }
}
