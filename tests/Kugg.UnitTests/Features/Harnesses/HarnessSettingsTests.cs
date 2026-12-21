using Kugg.Features.Harnesses;

namespace Kugg.UnitTests.Features.Harnesses;

public sealed class HarnessSettingsTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("harnesses-");
    private string File => Path.Combine(folder.FullName, "harnesses.json");

    public void Dispose() => folder.Delete(true);

    [Fact]
    public void Load_AddsEverySupportedHarness_When_NothingWasSaved()
    {
        // Arrange
        var file = File;

        // Act
        var sut = HarnessSettings.Load(file);

        // Assert
        Assert.Equal(["claude", "codex", "copilot"], sut.Added);
    }

    [Fact]
    public void Remove_KeepsTheChoiceAfterReload_When_Saved()
    {
        // Arrange
        var sut = HarnessSettings.Load(File).Remove("codex");

        // Act
        sut.Save(File);
        var loaded = HarnessSettings.Load(File);

        // Assert
        Assert.Equal(["claude", "copilot"], loaded.Added);
    }

    [Fact]
    public void Add_PutsTheHarnessBack_When_ItWasRemoved()
    {
        // Arrange
        var sut = HarnessSettings.Load(File).Remove("codex");

        // Act
        var added = sut.Add("codex");

        // Assert
        Assert.Equal(["claude", "codex", "copilot"], added.Added);
    }

    [Theory]
    [InlineData("cursor")]
    [InlineData("")]
    [InlineData("../claude")]
    public void Add_Throws_When_KuggHasNoAdapterForTheHarness(string harness)
    {
        // Arrange
        var sut = HarnessSettings.Load(File);

        // Act
        var act = () => sut.Add(harness);

        // Assert
        Assert.Throws<InvalidDataException>(act);
    }

    [Fact]
    public void Load_IgnoresModelsSavedByAnEarlierVersion_When_TheFileHasThem()
    {
        // Arrange
        System.IO.File.WriteAllText(File, """{"added":["claude"],"models":{"codex":["gpt-6.2-sol"]}}""");

        // Act
        var sut = HarnessSettings.Load(File);

        // Assert
        Assert.Equal(["claude"], sut.Added);
    }

    [Fact]
    public void AddedIn_ListsTheSavedChoice_When_TheFileIsValid()
    {
        // Arrange
        HarnessSettings.Load(File).Remove("copilot").Save(File);

        // Act
        var sut = HarnessSettings.AddedIn(File);

        // Assert
        Assert.Equal(["claude", "codex"], sut);
    }

    [Fact]
    public void AddedIn_CountsEverySupportedHarness_When_TheFileIsNotValidJson()
    {
        // Arrange
        System.IO.File.WriteAllText(File, "{not json");

        // Act
        var sut = HarnessSettings.AddedIn(File);

        // Assert
        Assert.Equal(["claude", "codex", "copilot"], sut);
    }

    [Fact]
    public void Load_Throws_When_TheFileIsNotValidJson()
    {
        // Arrange
        System.IO.File.WriteAllText(File, "{not json");

        // Act
        var act = () => HarnessSettings.Load(File);

        // Assert
        Assert.Throws<InvalidDataException>(act);
    }
}
