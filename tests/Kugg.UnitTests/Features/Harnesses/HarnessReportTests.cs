using Kugg.Features.Harnesses;

namespace Kugg.UnitTests.Features.Harnesses;

public sealed class HarnessReportTests
{
    [Fact]
    public void Offered_KeepsBothVersionsOfOneAliasAcrossRunners()
    {
        IReadOnlyDictionary<string, HarnessReport>[] runners =
        [
            new Dictionary<string, HarnessReport> { ["claude"] = new(["claude-fable-5-2"], true) { Aliases = ["fable"] } },
            new Dictionary<string, HarnessReport> { ["claude"] = new(["claude-fable-5-1"], true) { Aliases = ["fable"] } }
        ];

        var sut = HarnessReport.Offered("claude", runners);

        Assert.Equal(["automatic", "claude-fable-5-2", "claude-fable-5-1"], sut);
        Assert.Contains("fable", HarnessReport.Offered("claude", runners, includeAliases: true));
    }

    [Fact]
    public void Offered_JoinsEveryRunnersModelsAfterAutomatic_When_RunnersDiffer()
    {
        // Arrange
        IReadOnlyDictionary<string, HarnessReport>[] runners =
        [
            new Dictionary<string, HarnessReport> { ["copilot"] = new(["gpt-6.2-sol", "claude-opus-5.5"], null) },
            new Dictionary<string, HarnessReport> { ["copilot"] = new(["claude-opus-5.5", "auto", "gemini-4-neon"], null), ["codex"] = new(["gpt-6.3-astra"], true) },
        ];

        // Act
        var sut = HarnessReport.Offered("copilot", runners);

        // Assert
        Assert.Equal(["automatic", "gpt-6.2-sol", "claude-opus-5.5", "gemini-4-neon"], sut);
    }

    [Fact]
    public void Offered_IsOnlyAutomatic_When_NoRunnerReportsTheHarness()
    {
        // Arrange
        IReadOnlyDictionary<string, HarnessReport>[] runners = [new Dictionary<string, HarnessReport> { ["codex"] = new(["gpt-6.3-astra"], true) }];

        // Act
        var sut = HarnessReport.Offered("claude", runners);

        // Assert
        Assert.Equal(["automatic"], sut);
    }
}
