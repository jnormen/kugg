using Kugg.Cli.Features.Checkouts;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;

namespace Kugg.Tests.Features.Checkouts;

public sealed class OwnWorkTests : CliTestHome
{
    private readonly GitCli _git = new(new ProcessRunner());
    private string Mine => Path.Combine(Home, "mine");
    private string Origin => Path.Combine(Home, "origin.git");

    [Fact]
    public async Task ACleanCheckoutHasNoOwnWorkAndStartsFromItsBranch()
    {
        // Arrange
        await CloneAsync();

        // Act
        var sut = await CheckoutState.ReadAsync(Mine, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new CheckoutState("main", "main", null, null), sut);
    }

    [Fact]
    public async Task UnpushedAndUncommittedWorkIsShownAndGoesOnTopOfTheLatestVersion()
    {
        // Arrange: a branch only this computer has, more edits, and a file that never leaves it. Meanwhile main moved on.
        await CloneAsync();
        await RunAsync(Mine, "checkout -q -b idea");
        Write(Mine, "app.txt", "one\ntwo\nthree\nmine\n");
        await RunAsync(Mine, "commit -qam mine");
        Write(Mine, "new å.txt", "new\n");
        File.WriteAllBytes(Path.Combine(Mine, "picture.bin"), [0, 1, 2, 255]);
        File.WriteAllBytes(Path.Combine(Mine, "latin.txt"), [0xE5, 0xE4, 10]);
        Write(Mine, ".env", "SECRET=1\n");
        var colleague = Path.Combine(Home, "colleague");
        await RunAsync(Home, $"clone -q \"{Origin}\" colleague");
        Write(colleague, "app.txt", "zero\none\ntwo\nthree\n");
        await CommitAsync(colleague, "theirs");
        await RunAsync(colleague, "push -q origin main");
        var before = await StateAsync(Mine);

        // Act
        var sut = await CheckoutState.ReadAsync(Mine, TestContext.Current.CancellationToken);
        var patch = await CheckoutState.SaveOwnWorkAsync(Mine, Home, TestContext.Current.CancellationToken);

        // Assert: it starts from the shared branch, and the person's folder is untouched.
        Assert.Equal(("main", "main", null), (sut.BaseBranch, sut.DefaultBranch, sut.PushProblem));
        Assert.Equal(1, sut.OwnWork!.Unpushed);
        Assert.Equal(["latin.txt", "new å.txt", "picture.bin"], sut.OwnWork.Uncommitted.Order(StringComparer.Ordinal));
        Assert.Equal([".env"], sut.OwnWork.LeftOut);
        Assert.Equal(before, await StateAsync(Mine));
        Assert.DoesNotContain("SECRET", File.ReadAllText(patch));
        Assert.True(System.Text.Unicode.Utf8.IsValid(File.ReadAllBytes(patch)));
        await RunAsync(colleague, $"apply --3way \"{patch}\"");
        Assert.Equal("zero\none\ntwo\nthree\nmine\n", File.ReadAllText(Path.Combine(colleague, "app.txt")));
        Assert.Equal([0, 1, 2, 255], File.ReadAllBytes(Path.Combine(colleague, "picture.bin")));
        Assert.Equal([0xE5, 0xE4, 10], File.ReadAllBytes(Path.Combine(colleague, "latin.txt")));
        Assert.True(File.Exists(Path.Combine(colleague, "new å.txt")));
    }

    [Fact]
    public async Task ABranchThatWasMergedAndRemovedStartsFromTheDefaultBranch()
    {
        // Arrange: this computer still remembers the branch origin has removed.
        await CloneAsync();
        await RunAsync(Mine, "checkout -q -b done");
        await RunAsync(Mine, "push -q -u origin done");
        await RunAsync(Origin, "branch -D done");

        // Act
        var sut = await CheckoutState.ReadAsync(Mine, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new CheckoutState("main", "main", null, null), sut);
    }

    [Fact]
    public async Task ASharedBranchIsTheStartAndTheDefaultIsNamed()
    {
        await CloneAsync();
        await RunAsync(Mine, "checkout -q -b release");
        await RunAsync(Mine, "push -q -u origin release");

        var sut = await CheckoutState.ReadAsync(Mine, TestContext.Current.CancellationToken);

        Assert.Equal(("release", "main"), (sut.BaseBranch, sut.DefaultBranch));
    }

    [Fact]
    public async Task ARefusedPushIsReportedBeforeTheJobStarts()
    {
        // Arrange: this computer can read from origin but not push to it.
        await CloneAsync();
        await RunAsync(Mine, $"remote set-url --push origin \"{Path.Combine(Home, "missing.git")}\"");

        // Act
        var sut = await CheckoutState.ReadAsync(Mine, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(sut.PushProblem);
        Assert.Equal("main", sut.BaseBranch);
    }

    [Fact]
    public async Task WithoutARemoteOnlyUncommittedWorkIsAskedAbout()
    {
        await RunAsync(Home, "init -q -b trunk mine");
        Write(Mine, "app.txt", "one\n");
        await CommitAsync(Mine, "first");
        Write(Mine, "app.txt", "two\n");

        var sut = await CheckoutState.ReadAsync(Mine, TestContext.Current.CancellationToken);

        Assert.Equal(("trunk", 0, null), (sut.BaseBranch, sut.OwnWork!.Unpushed, sut.PushProblem));
        Assert.Equal(["app.txt"], sut.OwnWork.Uncommitted);
    }

    private async Task CloneAsync()
    {
        await RunAsync(Home, "init -q --bare -b main origin.git");
        await RunAsync(Home, $"clone -q \"{Origin}\" mine");
        await RunAsync(Mine, "checkout -q -B main");
        Write(Mine, "app.txt", "one\ntwo\nthree\n");
        await CommitAsync(Mine, "base");
        await RunAsync(Mine, "push -q -u origin main");
    }

    private async Task CommitAsync(string folder, string message)
    {
        await RunAsync(folder, "add -A");
        await RunAsync(folder, $"-c user.name=Test -c user.email=test@example.com commit -qm {message}");
    }

    private async Task<string> StateAsync(string folder) =>
        (await _git.RunAsync(folder, "status --porcelain", TestContext.Current.CancellationToken)).Output +
        (await _git.RunAsync(folder, "rev-parse HEAD", TestContext.Current.CancellationToken)).Output;

    private async Task RunAsync(string folder, string arguments)
    {
        if (arguments.StartsWith("commit ", StringComparison.Ordinal)) arguments = "-c user.name=Test -c user.email=test@example.com " + arguments;
        var result = await _git.RunAsync(folder, arguments, TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded, $"git {arguments}: {result.Combined}");
    }

    private static void Write(string folder, string name, string text) => File.WriteAllText(Path.Combine(folder, name), text);
}
