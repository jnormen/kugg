using Kugg.Features.Agents;
using Kugg.Features.CardExecution;

namespace Kugg.UnitTests.Features.CardExecution;

public sealed class RepeatDetectorTests
{
    private static string ToolUse(string command) =>
        """{"type":"assistant","message":{"id":"m","content":[{"type":"tool_use","name":"Bash","input":{"command":"COMMAND"}}]}}"""
            .Replace("COMMAND", command);

    [Fact]
    public void Observe_CountsTheRun_When_TheSameCallRepeats()
    {
        // Arrange
        var sut = new RepeatDetector();

        // Act
        foreach (var call in new[] { "read a", "test", "test", "test" }) sut.Observe(call);

        // Assert
        Assert.Equal(3, sut.Repeats);
    }

    [Fact]
    public void Observe_CountsThePair_When_TwoCallsTakeTurns()
    {
        // Arrange
        var sut = new RepeatDetector();

        // Act
        foreach (var call in new[] { "edit", "test", "edit", "test", "edit", "test" }) sut.Observe(call);

        // Assert
        Assert.Equal(3, sut.Repeats);
    }

    [Fact]
    public void Observe_StartsOver_When_TheAgentDoesSomethingElse()
    {
        // Arrange
        var sut = new RepeatDetector();
        foreach (var call in new[] { "test", "test", "test", "test" }) sut.Observe(call);

        // Act
        sut.Observe("read b");

        // Assert
        Assert.Equal(1, sut.Repeats);
    }

    [Fact]
    public void Observe_KeepsCounting_When_TheRunIsLongerThanItsHistory()
    {
        // Arrange
        var sut = new RepeatDetector();

        // Act
        for (var i = 0; i < 500; i++) sut.Observe("test");

        // Assert
        Assert.True(sut.Repeats >= 100);
    }

    [Fact]
    public void Accept_ComparesTheWholeInput_When_TheReadableLineIsTheSame()
    {
        // Arrange
        var sut = AgentStream.For("claude");
        var run = new StepRun { Step = "builder" };

        // Act
        sut.Accept(ToolUse("dotnet test"), run);
        sut.Accept(ToolUse("dotnet test"), run);
        var same = sut.Repeats;
        sut.Accept(ToolUse("dotnet test --filter Other"), run);

        // Assert
        Assert.Equal(2, same);
        Assert.Equal(1, sut.Repeats);
    }

    [Fact]
    public void Accept_CountsShellCommands_When_TheCliIsCodex()
    {
        // Arrange
        var sut = AgentStream.For("codex");
        var run = new StepRun { Step = "builder" };
        const string started = """{"type":"item.started","item":{"id":"i1","type":"command_execution","command":"dotnet test"}}""";
        const string message = """{"type":"item.completed","item":{"id":"i2","type":"agent_message","text":"Trying again."}}""";

        // Act
        foreach (var line in new[] { started, message, started, message, started }) sut.Accept(line, run);

        // Assert
        Assert.Equal(3, sut.Repeats);
    }
}
