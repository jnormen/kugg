using Kugg.Features.Harnesses;

namespace Kugg.UnitTests.Features.Harnesses;

public sealed class HarnessProbeTests
{
    [Fact]
    public void ClaudeCatalogKeepsDistinctVersionsAndAcceptsExistingAliasPins()
    {
        const string output = """
            {"type":"control_response","response":{"subtype":"success","request_id":"catalog","response":{"models":[
              {"value":"default","resolvedModel":"claude-opus-5-5"},
              {"value":"fable","resolvedModel":"claude-fable-5-2"},
              {"value":"claude-fable-5-1","resolvedModel":"claude-fable-5-1"},
              {"value":"opus","resolvedModel":"claude-opus-5-5"},
              {"value":"bad id","resolvedModel":"--bad"},
              {"value":"custom-2.0"}
            ]}}}
            """;

        var sut = HarnessProbe.FromClaudeCatalog("warning: ignored\n" + output.ReplaceLineEndings(""));

        Assert.Equal(["claude-fable-5-2", "claude-fable-5-1", "claude-opus-5-5", "custom-2.0"], sut.Models);
        Assert.Equal(["fable", "opus"], sut.Aliases);
        Assert.Contains("opus", sut.Accepted);
        Assert.Contains("claude-fable-5-1", sut.Accepted);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"type":"control_response","response":{"subtype":"error","request_id":"catalog"}}""")]
    [InlineData("""{"type":"control_response","response":{"subtype":"success","request_id":"other","response":{"models":[{"value":"wrong"}]}}}""")]
    public void ClaudeCatalogIgnoresMissingOrUnrelatedResponses(string output)
    {
        var sut = HarnessProbe.FromClaudeCatalog(output);

        Assert.Empty(sut.Models);
        Assert.Empty(sut.Aliases);
    }

    [Theory]
    [InlineData(30, false, 1)]
    [InlineData(30, true, 30)]
    [InlineData(0, false, 0)]
    public void ShortenOnlyTheInitialWaitForOutstandingModelReports(int requested, bool complete, int expected)
    {
        var reports = new Dictionary<string, HarnessReport> { ["claude"] = new(["opus"], true) };
        if (complete) reports["codex"] = new([], false);

        var sut = HarnessProbe.PollSeconds(requested, ["claude", "codex", "custom"], reports);

        Assert.Equal(expected, sut);
        Assert.Equal(requested, HarnessProbe.PollSeconds(requested, ["claude"], null));
    }

    [Fact]
    public void FromCodexCatalog_ListsVisibleSlugsInOrder_When_TheCatalogHidesSome()
    {
        // Arrange
        const string output = """
            warning: config is old
            {"models":[{"slug":"gpt-6.3-astra","visibility":"list"},{"slug":"gpt-reserve","visibility":"hide"},{"slug":"gpt-6.2-sol","visibility":"list"}]}
            """;

        // Act
        var sut = HarnessProbe.FromCodexCatalog(output);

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
        var sut = HarnessProbe.FromCodexCatalog(text);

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
        var sut = HarnessProbe.FromCopilotConfigHelp(output);

        // Assert
        Assert.Equal(["claude-sonnet-5.5", "gpt-6.2-sol"], sut);
    }

    [Fact]
    public void FromCopilotConfigHelp_ReturnsNothing_When_TheHelpHasNoModelSetting()
    {
        // Arrange
        const string output = "Usage: copilot config [OPTIONS] [key] [value]";

        // Act
        var sut = HarnessProbe.FromCopilotConfigHelp(output);

        // Assert
        Assert.Empty(sut);
    }

    [Theory]
    [InlineData("{\"loggedIn\": true, \"email\": \"someone@example.com\"}", true)]
    [InlineData("{\"loggedIn\": false}", false)]
    [InlineData("Not logged in", false)]
    [InlineData(null, false)]
    public void FromClaudeAuthStatus_ReadsOnlyLoggedIn_When_TheStatusIsGiven(string? output, bool expected)
    {
        // Arrange
        var status = output;

        // Act
        var sut = HarnessProbe.FromClaudeAuthStatus(status);

        // Assert
        Assert.Equal(expected, sut);
    }
}
