namespace Kugg.UnitTests;

public sealed class ArchitectureTests
{
    private static readonly string Core = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Kugg.Core"));

    /// <summary>The engine runs cards on boards. A board is described without the engine, so what a
    /// board is can be read, checked and changed without knowing how its cards are run.</summary>
    [Theory]
    [InlineData("Features/Boards/Definitions")]
    [InlineData("Features/Boards/Drafts")]
    [InlineData("Features/Connections")]
    [InlineData("Infrastructure/Home")]
    public void BoardDefinitions_DoNotKnowHowCardsRun(string folder)
    {
        // Arrange
        string[] execution = ["Kugg.Domain.Cards", "Kugg.Features.CardExecution", "Kugg.Features.Runners", "Kugg.Features.Agents", "Kugg.Infrastructure.Storage", "Kugg.Infrastructure.Git"];
        var files = Directory.EnumerateFiles(Path.Combine(Core, folder), "*.cs", SearchOption.AllDirectories).ToList();

        // Act
        var sut = files.Where(file => execution.Any(File.ReadAllText(file).Contains)).Select(Path.GetFileName);

        // Assert
        Assert.NotEmpty(files);
        Assert.Empty(sut);
    }
}
