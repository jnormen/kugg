using Kugg.Features.Connections;

namespace Kugg.UnitTests.Features.Connections;

public sealed class CredentialStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "kugg-credentials-" + Guid.NewGuid().ToString("N"));
    private static readonly ConnectionDefinition Garden = new("Connection", "garden", new("Garden", "jira", "SD", "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"));
    private static readonly SignIn Given = new("api-token", "pear@example.com", "pear-secret");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public void Read_GivesWhatWasSaved_AndTheFilesDoNotShowIt()
    {
        // Arrange
        new CredentialStore(_root).Save("orchard", Garden, Given);

        // Act
        var sut = new CredentialStore(_root).Read("orchard", Garden);

        // Assert
        Assert.Equal(Given, sut);
        var files = Directory.GetFiles(_root, "*", SearchOption.AllDirectories);
        Assert.Equal(2, files.Length);
        Assert.All(files, file => Assert.DoesNotContain("pear-secret", File.ReadAllText(file)));
        if (OperatingSystem.IsWindows()) return;
        foreach (var file in files) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
    }

    [Fact]
    public void Read_GivesNothing_When_TheConnectionPointsSomewhereElse()
    {
        // Arrange
        var sut = new CredentialStore(_root);
        sut.Save("orchard", Garden, Given);

        // Act
        var site = sut.Read("orchard", Garden with { Spec = Garden.Spec with { CloudId = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb" } });
        var workspace = sut.Read("meadow", Garden);
        var project = sut.Read("orchard", Garden with { Spec = Garden.Spec with { Project = "OPS", Name = "Renamed" } });

        // Assert
        Assert.Null(site);
        Assert.Null(workspace);
        Assert.Equal(Given, project);
    }

    [Fact]
    public void Read_GivesNothing_When_TheFileIsDamagedOrTheKeyIsGone()
    {
        // Arrange
        var sut = new CredentialStore(_root);
        sut.Save("orchard", Garden, Given);
        var file = Path.Combine(_root, "orchard", "garden.json");
        var saved = File.ReadAllText(file);

        // Act
        File.WriteAllText(file, "{");
        var damaged = sut.Read("orchard", Garden);
        File.WriteAllText(file, saved);
        File.Delete(Path.Combine(_root, "key"));
        var locked = sut.Read("orchard", Garden);

        // Assert
        Assert.Null(damaged);
        Assert.Null(locked);
    }

    [Fact]
    public void Delete_ForgetsOneConnection_AndDeleteAllTheWorkspace()
    {
        // Arrange
        var sut = new CredentialStore(_root);
        var second = Garden with { Id = "greenhouse" };
        sut.Save("orchard", Garden, Given);
        sut.Save("orchard", second, Given);

        // Act
        sut.Delete("orchard", "garden");
        sut.Delete("meadow", "garden");

        // Assert
        Assert.Null(sut.Read("orchard", Garden));
        Assert.Equal(Given, sut.Read("orchard", second));
        sut.DeleteAll("orchard");
        Assert.False(sut.Any("orchard"));
    }

    [Theory]
    [InlineData("../orchard", "garden")]
    [InlineData("orchard", "../garden")]
    public void Save_RefusesAPathOutsideItsFolder(string workspace, string connection)
    {
        // Act
        var act = () => new CredentialStore(_root).Save(workspace, Garden with { Id = connection }, Given);

        // Assert
        Assert.Throws<InvalidDataException>(act);
    }
}
