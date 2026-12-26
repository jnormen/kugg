using Kugg.Features.Boards.Definitions;

namespace Kugg.UnitTests.Features.Boards.Definitions;

public sealed class BoardDefinitionTests
{
    private static BoardDefinition Example() => new()
    {
        Folder = "", ReadSource = _ => "",
        Board = new("garden", "Garden", "prune", [
            new() { Name = "Waiting", States = ["needs-human"] },
            new() { Name = "Start", Steps = ["sow", "water"] },
            new() { Name = "Later", Steps = ["prune"], Triggers = [new() { Source = "mcp" }, new() { Source = "dashboard" }] }
        ], 20, null),
        Steps = new() { ["prune"] = new(), ["water"] = new(), ["sow"] = new() }
    };

    [Theory]
    [InlineData(null, "sow")]
    [InlineData("water", "water")]
    [InlineData("prune", "prune")]
    public void McpUsesBoardOrderUnlessGivenAnExactStep(string? step, string expected)
    {
        var sut = Example();

        var entry = sut.McpEntryStep(step);

        Assert.Equal(expected, entry);
        Assert.Equal("prune", sut.EntryStep("dashboard"));
    }

    [Theory]
    [InlineData("needs-human")]
    [InlineData("Start")]
    [InlineData("")]
    [InlineData("unknown")]
    public void McpRejectsInvalidStepsInsteadOfFallingBack(string step)
    {
        var sut = Example();

        Assert.Throws<InvalidDataException>(() => sut.McpEntryStep(step));
    }

    [Theory]
    [InlineData("automatic", true)]
    [InlineData("AUTO", true)]
    [InlineData("opus", false)]
    [InlineData(null, false)]
    public void IsAutomaticModel_KnowsBothNames(string? model, bool expected)
    {
        // Act
        var sut = BoardDefinition.IsAutomaticModel(model);

        // Assert
        Assert.Equal(expected, sut);
    }
}
