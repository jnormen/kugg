namespace Kugg.UnitTests;

public sealed class ArchitectureTests
{
    /// <summary>The engine runs cards on boards. A board is described without the engine, so what a
    /// board is can be read, checked and changed without knowing how its cards are run.</summary>
    [Fact]
    public void Boards_DoNotKnowTheEngine()
    {
        // Arrange
        var boards = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Kugg.Core", "Boards"));

        // Act
        var sut = Directory.EnumerateFiles(boards, "*.cs", SearchOption.AllDirectories)
            .Where(file => File.ReadAllText(file).Contains("Kugg.Engine", StringComparison.Ordinal))
            .Select(Path.GetFileName);

        // Assert
        Assert.Empty(sut);
    }
}
