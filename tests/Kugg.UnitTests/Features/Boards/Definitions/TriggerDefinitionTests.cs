using Kugg.Features.Boards.Definitions;
using Kugg.Features.Connections;

namespace Kugg.UnitTests.Features.Boards.Definitions;

/// <summary>A trigger says what must happen. Triggers saved before events existed said how Kugg would look for it.</summary>
public sealed class TriggerDefinitionTests
{
    private static string Yaml(string what) =>
        $"kind: Trigger\nid: harvest\nspec:\n  name: Harvest\n{what}  connection: garden\n  interval: 5m\n";

    [Theory]
    [InlineData("  type: polling\n")]
    [InlineData("  event: issue-matched\n")]
    [InlineData("  type: polling\n  event: issue-matched\n")]
    public void Parse_GivesTheEvent_ForOldAndNewTriggers(string what)
    {
        // Act
        var sut = TriggerDefinition.Parse(Yaml(what));

        // Assert
        Assert.Equal((TriggerSpec.IssueMatched, null), (sut.Spec.Event, sut.Spec.Type));
        sut.Validate([new("Connection", "garden", new("Garden", "azure-devops", "Store", Organization: "retail"))]);
    }

    [Fact]
    public void Write_ReplacesTheRetiredType()
    {
        // Arrange
        var sut = TriggerDefinition.Parse(Yaml("  type: polling\n"));

        // Act
        var yaml = ConnectionDefinition.Writer.Serialize(sut);

        // Assert
        Assert.Contains("event: issue-matched", yaml);
        Assert.DoesNotContain("type:", yaml);
        Assert.Equal(sut, TriggerDefinition.Parse(yaml));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  type: webhook\n")]
    [InlineData("  event: message-received\n")]
    [InlineData("  type: polling\n  event: message-received\n")]
    public void Parse_Refuses_When_TheEventIsMissingOrUnknown(string what)
    {
        // Act
        var error = Record.Exception(() => TriggerDefinition.Parse(Yaml(what)));

        // Assert
        Assert.Contains("issue-matched", Assert.IsType<InvalidDataException>(error).Message);
    }
}
