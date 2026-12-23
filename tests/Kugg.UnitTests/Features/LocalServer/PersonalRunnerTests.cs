using Kugg.Cli.Features.LocalServer;

namespace Kugg.UnitTests.Features.LocalServer;

public sealed class PersonalRunnerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Selection_KeepsTheLastChoiceAndSaysWhyOnce_When_SettingsCannotBeRead(bool chosen)
    {
        // Arrange
        var readable = true;
        var reports = new List<string>();
        var sut = new PersonalRunner.Selection(() => readable ? chosen : throw new InvalidOperationException("config.json is damaged"), reports.Add);
        sut.Current();
        readable = false;

        // Act
        bool[] during = [sut.Current(), sut.Current()];
        readable = true;
        chosen = !chosen;
        var after = sut.Current();

        // Assert: a new choice counts as soon as it can be read.
        Assert.Equal([!chosen, !chosen], during);
        Assert.Equal(chosen, after);
        Assert.Equal(["config.json is damaged"], reports);
    }
}
