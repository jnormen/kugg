using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.UnitTests.Features.WorkspaceFolders;

public sealed class RepositorySettingsTests : IDisposable
{
    private readonly WorkspaceInfo _workspace = new("team", "Team", Directory.CreateTempSubdirectory("kugg-settings-").FullName);

    public void Dispose() => Directory.Delete(_workspace.Folder, recursive: true);

    [Fact]
    public void AWorkspaceWithoutSettings_UsesTheDefaults()
    {
        var sut = RepositorySettings.Of(_workspace);

        Assert.Equal(NeverPush.Defaults, sut.NeverPushFor("example.org/team/api"));
    }

    [Fact]
    public void ARepositoryAddsToTheWorkspaceListAndCannotRemoveFromIt()
    {
        RepositorySettings.Save(_workspace, new([".env"], new() { ["example.org/team/api"] = ["*.sqlite"] }));
        var sut = RepositorySettings.Of(_workspace);

        Assert.Equal([".env", "*.sqlite"], sut.NeverPushFor("example.org/team/api"));
        Assert.Equal([".env"], sut.NeverPushFor("example.org/team/web"));
        Assert.Equal([".env"], sut.NeverPushFor(null));
        Assert.Throws<InvalidDataException>(() =>
            RepositorySettings.Save(_workspace, new([".env"], new() { ["example.org/team/api"] = ["!.env"] })));
    }

    [Fact]
    public void AnEmptyWorkspaceListStaysEmpty()
    {
        RepositorySettings.Save(_workspace, new([], []));

        Assert.Empty(RepositorySettings.Of(_workspace).NeverPushFor(null));
    }

    [Fact]
    public void UnreadableSettingsStopThePushInsteadOfDroppingTheList()
    {
        File.WriteAllText(Path.Combine(_workspace.Folder, RepositorySettings.FileName), "{ broken");

        var error = Assert.Throws<InvalidDataException>(() => RepositorySettings.Of(_workspace));

        Assert.Contains(RepositorySettings.FileName, error.Message);
    }
}
