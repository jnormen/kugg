using Kugg.Features.Runners;

namespace Kugg.UnitTests.Features.Runners;

public sealed class LocalAccessTests
{
    private static Uri Server(int port) => new($"http://127.0.0.1:{port}/");

    [Fact, Trait("Category", "Unit")]
    public async Task RotateAsync_KeepsTheKeyOfTheRunningServer_When_TheNewOneDoesNotStart()
    {
        // Arrange
        const int port = 61201;
        string? running = null;
        await LocalAccess.RotateAsync(port, key => { running = key; return Task.CompletedTask; });

        // Act
        var sut = () => LocalAccess.RotateAsync(port, _ => throw new InvalidOperationException("The name is in use."));

        // Assert
        await Assert.ThrowsAsync<InvalidOperationException>(sut);
        Assert.Equal(running, LocalAccess.Read(Server(port)));
    }

    [Fact, Trait("Category", "Unit")]
    public async Task RotateAsync_SavesTheKeyTheServerGot_When_ItStarts()
    {
        // Arrange
        const int port = 61202;
        await LocalAccess.RotateAsync(port, _ => Task.CompletedTask);
        string? sut = null;

        // Act
        await LocalAccess.RotateAsync(port, key => { sut = key; return Task.CompletedTask; });

        // Assert
        Assert.Equal(sut, LocalAccess.Read(Server(port)));
    }
}
