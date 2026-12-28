using Kugg.Features.Runners;

namespace Kugg.UnitTests.Features.Runners;

public sealed class RunnerIdentityTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("kugg-identity-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Home(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    [Fact]
    public void Of_KeepsTheFirstName_When_TheComputerIsRenamed()
    {
        // Arrange
        var home = Home("home");
        var before = RunnerIdentity.Of(home, "studio", "machine-1");

        // Act
        var sut = RunnerIdentity.Of(home, "studio-2", "machine-1");

        // Assert
        Assert.Equal($"studio:{home}", before);
        Assert.Equal(before, sut);
    }

    [Fact]
    public void Of_TellsAnotherComputerApart_When_ItGotACopyOfTheFolder()
    {
        // Arrange: the folder has the same path on both, as after a migration to a new computer.
        var home = Home("home");
        var original = RunnerIdentity.Of(home, "studio", "machine-1");

        // Act
        var sut = RunnerIdentity.Of(home, "laptop", "machine-2");

        // Assert
        Assert.Equal($"laptop:{home}", sut);
        Assert.Equal(original, RunnerIdentity.Of(home, "renamed", "machine-1"));
        Assert.Equal(sut, RunnerIdentity.Of(home, "renamed", "machine-2"));
    }

    [Fact]
    public void Of_TellsFoldersOnOneComputerApart_When_OneIsACopyOfTheOther()
    {
        // Arrange
        var home = Home("home");
        RunnerIdentity.Of(home, "studio", "machine-1");
        var copy = Home("copy");
        foreach (var file in Directory.EnumerateFiles(home)) File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));

        // Act
        var sut = RunnerIdentity.Of(copy, "studio", "machine-1");

        // Assert
        Assert.Equal($"studio:{copy}", sut);
    }

    [Fact]
    public void Of_FollowsTheName_When_TheComputerCannotBeRecognized()
    {
        // Arrange: a container has no identity of its own, and its operator chooses the name.
        var home = Home("home");
        RunnerIdentity.Of(home, "pod-1", null);

        // Act
        var sut = RunnerIdentity.Of(home, "pod-2", null);

        // Assert
        Assert.Equal($"pod-2:{home}", sut);
        Assert.Empty(Directory.EnumerateFileSystemEntries(home));
    }

    [Theory]
    [InlineData("studio")]
    [InlineData("studio:/another/folder")]
    public void Of_UsesTheCurrentName_When_TheSavedOneIsDamaged(string damage)
    {
        // Arrange
        var home = Home("home");
        RunnerIdentity.Of(home, "studio", "machine-1");
        foreach (var file in Directory.EnumerateFiles(home)) File.WriteAllText(file, damage);

        // Act
        var sut = RunnerIdentity.Of(home, "studio-2", "machine-1");

        // Assert: the damaged file stays for inspection.
        Assert.Equal($"studio-2:{home}", sut);
        Assert.All(Directory.EnumerateFiles(home), file => Assert.Equal(damage, File.ReadAllText(file)));
    }

    [Fact]
    public void Of_SavesTheName_When_AnEarlierStartStoppedBeforeWritingIt()
    {
        // Arrange
        var home = Home("home");
        RunnerIdentity.Of(home, "studio", "machine-1");
        File.WriteAllText(Directory.EnumerateFiles(home).Single(), "");

        // Act
        var sut = RunnerIdentity.Of(home, "studio", "machine-1");

        // Assert
        Assert.Equal(sut, RunnerIdentity.Of(home, "studio-2", "machine-1"));
    }

    [Fact]
    public void Of_GivesEveryProcessOneAnswer_When_TheyStartTogether()
    {
        // Arrange
        var home = Home("home");

        // Act
        var sut = Enumerable.Range(0, 16).AsParallel().WithDegreeOfParallelism(8)
            .Select(n => RunnerIdentity.Of(home, $"name-{n}", "machine-1")).ToList();

        // Assert
        Assert.Single(sut.Distinct());
        Assert.Single(Directory.EnumerateFileSystemEntries(home));
    }

    [Fact]
    public void Of_StartsWithTheNameServersAlreadyKnow()
    {
        // Arrange
        var home = Home("home");

        // Act
        var sut = RunnerLimits.HomeOf(home);

        // Assert: jobs, schedules and cleanups from before this was saved still find the computer.
        Assert.Equal($"{Environment.MachineName}:{home}", sut);
        Assert.Equal(sut, RunnerLimits.HomeOf(home));
        if (OperatingSystem.IsMacOS()) Assert.Equal(sut, File.ReadAllText(Assert.Single(Directory.EnumerateFiles(home))));
    }
}
