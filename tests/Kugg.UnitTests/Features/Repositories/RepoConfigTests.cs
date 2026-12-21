using Kugg.Features.Repositories;

namespace Kugg.UnitTests.Features.Repositories;

public sealed class RepoConfigTests
{
    [Fact]
    public void Render_WritesEverySettingWithItsDefault_SoItCanBeChanged()
    {
        // Arrange
        var config = RepoConfig.BoardDefaults.ReplaceLineEndings("\n");

        // Assert
        Assert.Contains($"- stallWarningSeconds: {RepoConfig.DefaultStallWarningSeconds}\n", config);
        Assert.Contains($"- stallTimeoutMinutes: {RepoConfig.DefaultStallTimeoutMinutes}\n", config);
        Assert.Contains($"- repeatLimit: {RepoConfig.DefaultRepeatLimit}\n", config);
        Assert.Contains("- agentTools: all\n", config);
    }
}
