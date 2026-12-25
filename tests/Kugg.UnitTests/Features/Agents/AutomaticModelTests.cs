using Kugg.Features.Agents;

namespace Kugg.UnitTests.Features.Agents;

public sealed class AutomaticModelTests
{
    [Fact]
    public void CopilotKeepsNativeAutoUnlessItWouldRejectEffort()
    {
        string[] models = ["gpt-6.1-astra", "gpt-6.2-sol", "gpt-6.2-astra"];
        Assert.Equal("automatic", AutomaticModel.Select("copilot", models, null, false).Id);
        Assert.Equal("gpt-6.2-astra", AutomaticModel.Select("copilot", models, "high", false).Id);
        Assert.Throws<InvalidOperationException>(() => AutomaticModel.Select("copilot", [], "max", false));
    }

    [Fact]
    public void CopilotOnlyUsesEnabledModelsAdvertisingTheRequestedLevel()
    {
        const string catalog = """
            {"jsonrpc":"2.0","id":1,"result":{"models":[
                {"id":"gpt-6.1-astra","supportedReasoningEfforts":["low","high"],"policy":{"state":"enabled"}},
                {"id":"gpt-6.2-astra","supportedReasoningEfforts":["high"],"policy":{"state":"disabled"}},
                {"id":"gpt-6.2-sol","supportedReasoningEfforts":["low"]},
                {"id":"other","policy":{"state":"enabled"}}
            ]}}
            """;
        Assert.Equal(["gpt-6.1-astra"], CopilotModels.Supporting(catalog, "high"));
        Assert.Empty(CopilotModels.Supporting("""{"id":1,"result":{"models":[]}}""", "high"));
        Assert.Empty(CopilotModels.Supporting("""{"id":1,"error":{}}""", "high"));
    }

    [Theory]
    [InlineData("codex", "gpt-6.2-sol", "gpt-6.3-astra")]
    [InlineData("claude", "claude-sonnet-5-6", "claude-opus-5-6")]
    public void StrongerReasoningAndCrossRepositorySynthesisUseTheCapableFamily(string tool, string usual, string strong)
    {
        string[] models = ["automatic", "gpt-6.1-sol", "claude-opus-5-5", "claude-sonnet-5-5", strong, usual];
        Assert.Equal(usual, AutomaticModel.Select(tool, models, null, false).Id);
        Assert.Equal(strong, AutomaticModel.Select(tool, models, "high", false).Id);
        Assert.Equal(strong, AutomaticModel.Select(tool, models, null, true).Id);
        Assert.Equal("automatic", AutomaticModel.Select(tool, ["different"], null, true).Id);
    }

    [Fact]
    public void CrossRepositorySynthesisUsesScopeAndInputsOnly()
    {
        Assert.True(AutomaticModel.Broad(4, 5, "read-only"));
        Assert.True(AutomaticModel.Broad(2, 1, "write"));
        Assert.False(AutomaticModel.Broad(4, 1, "read-only"));
        Assert.False(AutomaticModel.Broad(1, 1, "read-only"));
    }

    [Fact]
    public void CopilotFallsBackToNativeAutoAndLogsTheMissingLevel()
    {
        var sut = AutomaticModel.Select("copilot", [], "high", false);

        Assert.Equal("automatic", sut.Id);
        Assert.True(sut.InheritEffort);
        Assert.Contains("High", sut.Reason);
        Assert.Contains("inherited", sut.Reason);
        Assert.False(AutomaticModel.Select("copilot", ["gpt-6.2-sol"], "high", false).InheritEffort);
        Assert.False(AutomaticModel.Select("codex", [], "high", false).InheritEffort);
    }
}
