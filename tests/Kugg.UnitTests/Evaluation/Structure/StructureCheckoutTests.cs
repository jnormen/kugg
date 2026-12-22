using Kugg.Evaluation.Structure;

namespace Kugg.UnitTests.Evaluation.Structure;

public sealed class StructureCheckoutTests
{
    [Fact]
    public void AgentEnvironment_KeepsTheOwnersPath_When_TheCliHomeIsTemporary()
    {
        // Arrange
        var sut = new StructureCheckout(Path.Combine(Path.GetTempPath(), "kugg-structure-example"));

        // Act
        var environment = sut.AgentEnvironment;

        // Assert
        Assert.StartsWith(sut.Folder, environment["DOTNET_CLI_HOME"]);
        Assert.Equal("0", environment["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"]);
    }
}
