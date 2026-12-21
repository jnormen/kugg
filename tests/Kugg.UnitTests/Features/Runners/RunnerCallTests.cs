using System.Text.Json;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Harnesses;
using Kugg.Features.Runners;

namespace Kugg.UnitTests.Features.Runners;

public sealed class RunnerCallTests
{
    [Fact]
    public void Serialize_SendsHarnessReportsAndReadsThemBack_When_TheRunnerHasThem()
    {
        // Arrange
        var sut = new RunnerCall(Clis: ["codex", "copilot"])
        {
            Harnesses = new Dictionary<string, HarnessReport>
            {
                ["codex"] = new(["gpt-6.3-astra"], true),
                ["copilot"] = new(["claude-opus-5.5"], null),
            },
        };

        // Act
        var json = JsonSerializer.Serialize(sut, BoardJson.Options);
        var read = JsonSerializer.Deserialize<RunnerCall>(json, BoardJson.Options);

        // Assert
        using var sent = JsonDocument.Parse(json);
        var codex = sent.RootElement.GetProperty("harnesses").GetProperty("codex");
        Assert.Equal("gpt-6.3-astra", codex.GetProperty("models")[0].GetString());
        Assert.True(codex.GetProperty("signedIn").GetBoolean());
        Assert.Equal(["claude-opus-5.5"], read?.Harnesses?["copilot"].Models);
        Assert.Null(read?.Harnesses?["copilot"].SignedIn);
    }

    [Fact]
    public void Serialize_LeavesHarnessesOut_When_TheRunnerDoesNotProbe()
    {
        // Arrange
        var sut = new RunnerCall(Clis: ["codex"]);

        // Act
        var json = JsonSerializer.Serialize(sut, BoardJson.Options);

        // Assert
        Assert.DoesNotContain("harnesses", json);
    }
}
