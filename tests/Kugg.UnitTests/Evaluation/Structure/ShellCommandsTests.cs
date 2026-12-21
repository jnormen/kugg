using Kugg.Evaluation.Structure;

namespace Kugg.UnitTests.Evaluation.Structure;

public sealed class ShellCommandsTests
{
    [Theory]
    [InlineData("rg -n \"Card\" src", true)]
    [InlineData("git grep -n Card", true)]
    [InlineData("Get-ChildItem -Recurse -Filter *.cs", true)]
    [InlineData("Get-ChildItem src", false)]
    [InlineData("Select-String -Path src/*.cs -Pattern Card", true)]
    [InlineData("cat src/Program.cs", false)]
    [InlineData("git status", false)]
    public void IsSearch_RecognisesCodeSearches_When_TheCommandNamesASearchTool(string command, bool expected)
    {
        // Arrange
        var words = ShellCommands.Segments(command).Single();

        // Act
        var sut = ShellCommands.IsSearch(words);

        // Assert
        Assert.Equal(expected, sut);
    }

    [Theory]
    [InlineData("sed -n '1,200p' src/Kugg.Core/Card.cs", "src/Kugg.Core/Card.cs")]
    [InlineData("Get-Content -Path src\\Kugg.Core\\Card.cs -TotalCount 80", "src/Kugg.Core/Card.cs")]
    [InlineData("head -n 40 ./README.md", "README.md")]
    [InlineData("nl -ba tests/x.cs", "tests/x.cs")]
    public void ReadTargets_NamesTheFileRead_When_OptionsCarryValues(string command, string expected)
    {
        // Arrange
        var words = ShellCommands.Segments(command).Single();

        // Act
        var sut = ShellCommands.ReadTargets(words);

        // Assert
        Assert.Equal([expected], sut);
    }

    [Fact]
    public void Segments_UnwrapsPowerShellAndSplitsPipelines_When_ACommandIsCompound()
    {
        // Arrange
        var command = "\"C:\\Program Files\\PowerShell\\7\\pwsh.exe\" -Command 'Get-Content a.cs | Select-String Card; rg -l Stage src'";

        // Act
        var sut = ShellCommands.Segments(command).Select(words => words[0]).ToArray();

        // Assert
        Assert.Equal(["Get-Content", "Select-String", "rg"], sut);
    }

    [Fact]
    public void Segments_UnwrapsBash_When_TheShellRunsAScript()
    {
        // Arrange
        var command = "/bin/bash -lc \"cat a.cs && grep -n x b.cs\"";

        // Act
        var sut = ShellCommands.Segments(command).Select(words => string.Join(' ', words)).ToArray();

        // Assert
        Assert.Equal(["cat a.cs", "grep -n x b.cs"], sut);
    }

    [Fact]
    public void ReadTargets_IsEmpty_When_TheCommandOnlyFiltersAPipe()
    {
        // Arrange
        var words = ShellCommands.Segments("rg Card src | head -n 5").Last();

        // Act
        var sut = ShellCommands.ReadTargets(words);

        // Assert
        Assert.Empty(sut);
    }
}
