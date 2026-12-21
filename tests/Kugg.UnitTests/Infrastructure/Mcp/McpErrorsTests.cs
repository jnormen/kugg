using System.Text.Json;
using Kugg.Dashboard.Infrastructure.Mcp;
using ModelContextProtocol;

namespace Kugg.UnitTests.Infrastructure.Mcp;

/// <summary>Which errors of a tool reach the agent in the engine's own words.</summary>
public sealed class McpErrorsTests
{
    public static TheoryData<Exception> Refusals => new()
    {
        new InvalidDataException("The board does not load."),
        new InvalidOperationException("The card is in another state."),
        new IOException("The file is in use."),
        new UnauthorizedAccessException("The folder cannot be written."),
        new JsonException("board.json is not JSON."),
        new ArgumentException("No such step."),
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Explained_GivesTheAgentTheEnginesWords_When_TheEngineRefuses(Exception refusal)
    {
        // Act
        var sut = Assert.Throws<McpException>(() => McpErrors.Explained<string>(() => throw refusal));

        // Assert
        Assert.Equal(refusal.Message, sut.Message);
        Assert.Same(refusal, sut.InnerException);
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task ExplainedAsync_GivesTheAgentTheEnginesWords_When_TheEngineRefuses(Exception refusal)
    {
        // Act
        var sut = await Assert.ThrowsAsync<McpException>(() => McpErrors.ExplainedAsync<string>(() => Task.FromException<string>(refusal)));

        // Assert
        Assert.Equal(refusal.Message, sut.Message);
    }

    [Fact]
    public void Explained_LeavesAFaultOfTheServerAsItIs()
    {
        // Act
        var act = () => McpErrors.Explained<string>(() => throw new NullReferenceException("a fault"));

        // Assert
        Assert.Throws<NullReferenceException>(act);
    }

    [Fact]
    public void Explained_KeepsWhatAToolAlreadySaysToTheAgent()
    {
        // Arrange
        var said = new McpException("No board 'x'. Ask list_boards for the IDs.");

        // Act
        var sut = Assert.Throws<McpException>(() => McpErrors.Explained<string>(() => throw said));

        // Assert
        Assert.Same(said, sut);
    }

    [Fact]
    public void Explained_ReturnsTheAnswer_When_NothingIsRefused()
    {
        // Act
        var sut = McpErrors.Explained(() => "answer");

        // Assert
        Assert.Equal("answer", sut);
    }
}
