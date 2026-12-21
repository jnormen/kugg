using Kugg.Features.Boards.Definitions;

namespace Kugg.UnitTests.Features.Boards.Definitions;

public sealed class BoardDefinitionTests
{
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
