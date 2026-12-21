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
    public void ModelsOf_StartsWithAutomaticThenTheAdapterAndOwnModels_When_AModelWasAdded()
    {
        // Arrange
        var sut = HarnessSettings.Load(File).AddModel("codex", "gpt-6.2-sol");

        // Act
        var models = sut.ModelsOf("codex");

        // Assert
        Assert.Equal("automatic", models[0]);
        Assert.Contains("gpt-6.2-sol", models);
        Assert.Equal(["gpt-6.2-sol"], sut.OwnModels("codex"));
    }

    [Fact]
    public void AddModel_KeepsOneEntry_When_TheModelIsAddedTwice()
    {
        // Arrange
        var sut = HarnessSettings.Load(File).AddModel("claude", "claude-opus-5-5");

        // Act
        var twice = sut.AddModel("claude", "claude-opus-5-5");

        // Assert
        Assert.Equal(["claude-opus-5-5"], twice.OwnModels("claude"));
    }

    [Theory]
    [InlineData("two words")]
    [InlineData("automatic")]
    [InlineData("opus")]
    public void AddModel_Throws_When_TheNameIsInvalidOrAlreadyOffered(string model)
    {
        // Arrange
        var sut = HarnessSettings.Load(File);

        // Act
        var act = () => sut.AddModel("claude", model);

        // Assert
        Assert.Throws<InvalidDataException>(act);
    }

    [Fact]
    public void RemoveModel_DropsOnlyThatModel_When_SeveralWereAdded()
    {
        // Arrange
        var sut = HarnessSettings.Load(File).AddModel("copilot", "gpt-5.5").AddModel("copilot", "claude-sonnet-5.5");

        // Act
        var removed = sut.RemoveModel("copilot", "gpt-5.5");

        // Assert
        Assert.Equal(["claude-sonnet-5.5"], removed.OwnModels("copilot"));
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
