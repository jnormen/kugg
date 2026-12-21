using Kugg.Features.Repositories;

namespace Kugg.UnitTests.Features.Boards;

public sealed class BoardConfigTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("workspace-config-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Parse_ReadsTheSettings_When_TheyAreUnderTheSettingsHeading()
    {
        // Arrange
        const string config = "## Test commands\n- dotnet test\n\n## Settings\n- stallWarningSeconds: 600\n- StallTimeoutMinutes: 45\n- other: x\n";

        // Act
        var sut = RepoConfig.Parse(config);

        // Assert
        Assert.Equal(600, sut.StallWarningSeconds);
        Assert.Equal(TimeSpan.FromMinutes(45), sut.StallTimeout);
    }

    [Theory]
    [InlineData("")]                                                                              // a config.md from before the settings existed
    [InlineData("## Test commands\n- dotnet test\n\n## Settings\n- other: x\n")]
    [InlineData("## Settings\n- stallWarningSeconds: 0\n- stallTimeoutMinutes: soon\n- repeatLimit: -1\n")]
    [InlineData("## Notes\n- stallWarningSeconds: 600\n- stallTimeoutMinutes: 45\n- repeatLimit: 3\n")]
    public void Parse_UsesTheDefaults_When_ASettingIsMissingOrNotUsable(string config)
    {
        // Act
        var sut = RepoConfig.Parse(config);

        // Assert
        Assert.Equal(RepoConfig.DefaultStallWarningSeconds, sut.StallWarningSeconds);
        Assert.Equal(TimeSpan.FromMinutes(RepoConfig.DefaultStallTimeoutMinutes), sut.StallTimeout);
        Assert.Equal(RepoConfig.DefaultRepeatLimit, sut.RepeatLimit);
    }

    [Theory]
    [InlineData("## Settings\n- repeatLimit: 5\n", 5)]
    [InlineData("## Settings\n- repeatLimit: 0\n", 0)]
    [InlineData("## Settings\n- repeatLimit: many\n", RepoConfig.DefaultRepeatLimit)]
    [InlineData("", RepoConfig.DefaultRepeatLimit)]
    public void Parse_ReadsTheRepeatLimit_When_ConfigHasOne(string config, int expected)
    {
        // Act
        var sut = RepoConfig.Parse(config);

        // Assert
        Assert.Equal(expected, sut.RepeatLimit);
    }

    [Theory]
    [InlineData("some")]
    [InlineData("laen")]
    [InlineData("")]
    public void Parse_RejectsInvalidToolPolicy(string value)
    {
        var error = Assert.Throws<InvalidDataException>(() => RepoConfig.Parse($"## Settings\n- agentTools: {value}\n"));
        Assert.Contains("agentTools", error.Message);
    }

    [Theory]
    [InlineData("", false)]                                                 // default is all tools, consistent across CLIs
    [InlineData("## Settings\n- agentTools: lean\n", true)]
    [InlineData("## Settings\n- agentTools: LEAN\n", true)]
    [InlineData("## Settings\n- agentTools: All\n", false)]
    public void Parse_UsesAllAgentToolsByDefault_AndEnablesLeanWhenConfigured(string config, bool lean)
    {
        // Act
        var sut = RepoConfig.Parse(config);

        // Assert
        Assert.Equal(lean, sut.LeanAgents);
    }

    [Fact]
    public void Parse_ReadsEachListUnderItsHeading_AndStripsBackticks()
    {
        // Arrange
        const string config = "# Config\n- not in a section\n\n## Solutions\n- `Service.slnx`\n\n## test commands\nRun in order.\n- `dotnet test Service.slnx`\n-  cd web && npm test \n\n## Protected paths\n- `factory/*`\n\n## Other\n- x\n";

        // Act
        var sut = RepoConfig.Parse(config);

        // Assert
        Assert.Equal(["Service.slnx"], sut.Solutions);
        Assert.Equal(["dotnet test Service.slnx", "cd web && npm test"], sut.TestCommands);
        Assert.Equal(["factory/*"], sut.ProtectedPaths);
    }

    [Fact]
    public void Load_ReadsTheFile_When_ItExists()
    {
        // Arrange
        var path = Path.Combine(_root, "config.md");
        File.WriteAllText(path, "## Test commands\r\n- `dotnet test`\r\n\r\n## Settings\r\n- stallTimeoutMinutes: 7\r\n");

        // Act
        var sut = RepoConfig.Load(path);

        // Assert
        Assert.Equal(["dotnet test"], sut.TestCommands);
        Assert.Equal(TimeSpan.FromMinutes(7), sut.StallTimeout);
    }

    [Fact]
    public void Load_ReadsAnEmptyConfig_When_TheFileIsMissing()
    {
        // Arrange
        var path = Path.Combine(_root, "missing", "config.md");

        // Act
        var sut = RepoConfig.Load(path);

        // Assert
        Assert.Empty(sut.TestCommands);
        Assert.Empty(sut.ProtectedPaths);
        Assert.Empty(sut.Solutions);
        Assert.False(sut.LeanAgents);
    }
}
