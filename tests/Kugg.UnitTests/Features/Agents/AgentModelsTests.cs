using Kugg.Features.Agents;
using Kugg.Infrastructure.Processes;

namespace Kugg.UnitTests.Features.Agents;

public sealed class AgentModelsTests
{
    [Fact]
    public void FromCodexCatalog_ListsVisibleSlugsInOrder_When_TheCatalogHidesSome()
    {
        // Arrange
        const string output = """
            warning: config is old
            {"models":[{"slug":"gpt-6.3-astra","visibility":"list"},{"slug":"gpt-reserve","visibility":"hide"},{"slug":"gpt-6.2-sol","visibility":"list"}]}
            """;

        // Act
        var sut = AgentModels.FromCodexCatalog(output);

        // Assert
        Assert.Equal(["gpt-6.3-astra", "gpt-6.2-sol"], sut);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"models\":{}}")]
    public void FromCodexCatalog_ReturnsNothing_When_TheOutputIsNotACatalog(string output)
    {
        // Arrange
        var text = output;

        // Act
        var sut = AgentModels.FromCodexCatalog(text);

        // Assert
        Assert.Empty(sut);
    }

    [Fact]
    public void FromCopilotConfigHelp_ListsTheModelChoices_When_OtherSettingsFollow()
    {
        // Arrange
        const string output = """
              `stayInAutopilot`: whether to stay in autopilot mode.
                - "true"

              `model`: AI model to use for Copilot CLI; can be changed with /model command or --model flag option.
                - "claude-sonnet-5.5"
                - "gpt-6.2-sol"
                - "bad name"

              `contextTier`: context window tier.
                - "default"
            """;

        // Act
        var sut = AgentModels.FromCopilotConfigHelp(output);

        // Assert
        Assert.Equal(["claude-sonnet-5.5", "gpt-6.2-sol"], sut);
    }

    [Fact]
    public void FromCopilotConfigHelp_ReturnsNothing_When_TheHelpHasNoModelSetting()
    {
        // Arrange
        const string output = "Usage: copilot config [OPTIONS] [key] [value]";

        // Act
        var sut = AgentModels.FromCopilotConfigHelp(output);

        // Assert
        Assert.Empty(sut);
    }

    [Fact]
    public async Task ListAsync_ReturnsTheDocumentedAliases_When_TheCliHasNoListCommand()
    {
        // Arrange
        var sut = new AgentModels(new ProcessRunner(), TimeProvider.System);

        // Act
        var models = await sut.ListAsync("claude", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(["fable", "opus", "sonnet", "haiku"], models);
    }
}
