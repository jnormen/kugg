using Kugg.Cli.Features.LocalServer;

namespace Kugg.UnitTests.Features.LocalServer;

public sealed class KuggConfigTests : CliTestHome
{
    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{ \"server\": \"https://kugg.team.example/\",, }")]
    public void Load_NamesTheFileAndLeavesIt_When_ItCannotBeUnderstood(string text)
    {
        // Arrange
        var path = KuggConfig.FilePathFor(Home);
        Directory.CreateDirectory(KuggConfig.DirectoryFor(Home));
        File.WriteAllText(path, text);

        // Act: this is how every command changes one setting.
        var error = Record.Exception(() => KuggConfig.Save(KuggConfig.Load(Home) with { McpClients = ["claude"] }, Home));

        // Assert
        Assert.Contains(path, Assert.IsAssignableFrom<InvalidOperationException>(error).Message);
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Fact]
    public void Load_ReportsTheFile_When_ItIsLocked()
    {
        // Arrange
        KuggConfig.Save(new(Server: "https://kugg.team.example/"), Home);
        var path = KuggConfig.FilePathFor(Home);

        // Act
        Exception? error;
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            error = Record.Exception(() => KuggConfig.Load(Home));

        // Assert
        Assert.Contains(path, Assert.IsAssignableFrom<InvalidOperationException>(error).Message);
        Assert.Equal("https://kugg.team.example/", KuggConfig.Load(Home).Server);
    }
}
