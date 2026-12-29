using System.Diagnostics;
using Kugg.Features.Agents;
using Kugg.Infrastructure.Processes;

namespace Kugg.Tests.Infrastructure.Processes;

public sealed class ProcessRunnerTests
{
    [Fact]
    public async Task AToolInstalledInANewFolder_IsFoundAndSeesItsNeighbours_When_TheRunnerWasAlreadyRunning()
    {
        // Arrange: an npm launcher needs node from the same new PATH.
        var folder = Directory.CreateTempSubdirectory("installed-later-");
        try
        {
            var path = ProcessRunner.CurrentPath();
            var sut = ProcessRunner.WithPath(() => path);
            var windows = OperatingSystem.IsWindows();
            foreach (var (name, body) in new[] { ("kugg-late-node", "echo from node"), ("kugg-late-tool", "kugg-late-node") })
            {
                var file = Path.Combine(folder.FullName, windows ? name + ".cmd" : name);
                File.WriteAllText(file, windows ? "@" + body + "\r\n" : "#!/bin/sh\n" + body + "\n");
                if (!windows) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            Assert.Null(sut.Locate("kugg-late-tool"));

            // Act
            path = ProcessRunner.JoinPaths(path, folder.FullName);
            var result = await sut.CaptureAsync("kugg-late-tool", "", cancellationToken: TestContext.Current.CancellationToken);

            // Assert
            Assert.NotNull(sut.Locate("kugg-late-tool"));
            Assert.Equal(new ProcessResult(0, "from node", ""), result);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExitedParentCannotMakeRunnerWaitIndefinitelyForInheritedPipes(bool tail)
    {
        var runner = new ProcessRunner();
        var python = OperatingSystem.IsWindows() ? "python" : "python3";
        const string args = """-c "import subprocess,sys; subprocess.Popen([sys.executable,'-c','import time; time.sleep(10)']); print('parent finished')" """;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(7));
        var failure = await Assert.ThrowsAsync<IOException>(async () =>
        {
            if (tail) await runner.RunTailedAsync(python, args, null, _ => { }, stop.Token);
            else await runner.CaptureAsync(python, args, cancellationToken: stop.Token);
        });
        Assert.Contains("output", failure.Message);
    }

    [Fact]
    public async Task CaptureAsync_ReturnsThePrefixOfBothStreams_WhenTheChildWritesPastTheLimit()
    {
        var directory = Directory.CreateTempSubdirectory("capture-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "output.txt"), "one " + new string('x', 256 * 1024));
            File.WriteAllText(Path.Combine(directory.FullName, "error.txt"), "two " + new string('y', 256 * 1024));
            var (command, args) = OperatingSystem.IsWindows()
                ? ("cmd.exe", "/d /c \"type output.txt & type error.txt 1>&2\"")
                : ("/bin/sh", "-c \"cat output.txt; cat error.txt >&2\"");

            var result = await new ProcessRunner().CaptureAsync(command, args, directory.FullName,
                TestContext.Current.CancellationToken, maxCharsPerStream: 4);

            Assert.Equal(new ProcessResult(0, "one ", "two "), result);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task RunTailedAsync_StopsTheChildAndRethrows_When_TheLineCallbackThrows()
    {
        // Arrange: a child that prints one line and then stays alive for a minute.
        var (command, arguments) = OperatingSystem.IsWindows()
            ? ("cmd.exe", "/d /c \"echo started & ping -n 60 127.0.0.1 >nul\"")
            : ("/bin/sh", "-c \"echo started; sleep 60\"");
        var sut = new ProcessRunner();
        var clock = Stopwatch.StartNew();

        // Act
        var act = () => sut.RunTailedAsync(command, arguments, workingDirectory: null,
            _ => throw new InvalidOperationException("the board is locked"), TestContext.Current.CancellationToken);

        // Assert
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(act);
        Assert.Equal("the board is locked", thrown.Message);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"the child was left running: {clock.Elapsed}");
    }

    [Fact]
    public async Task RunShellAsync_ReturnsTheExitCodeAndTheOutput_When_TheCommandLineEndsInTime()
    {
        // Arrange
        var lines = new List<string>();
        var sut = new ProcessRunner();

        // Act
        var exit = await sut.RunShellAsync("echo one two&& exit 3", workingDirectory: null, line => { lock (lines) lines.Add(line.Trim()); },
            TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(3, exit);
        lock (lines) Assert.Equal(["one two"], lines);
    }

    [Fact]
    public async Task RunShellAsync_PassesTheEnvironmentToTheCommand_When_OneIsGiven()
    {
        // Arrange
        var lines = new List<string>();
        var environment = new Dictionary<string, string> { ["KUGG_TEST_VALUE"] = "from the caller" };
        var sut = new ProcessRunner();

        // Act
        var exit = await sut.RunShellAsync(OperatingSystem.IsWindows() ? "echo %KUGG_TEST_VALUE%" : "echo $KUGG_TEST_VALUE", workingDirectory: null,
            line => { lock (lines) lines.Add(line.Trim()); }, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken, environment);

        // Assert
        Assert.Equal(0, exit);
        lock (lines) Assert.Equal(["from the caller"], lines);
    }

    [Fact]
    public async Task RunTailedAsync_HidesAnInheritedVariable_When_ItIsListedAsUnset()
    {
        // The runner applies child-specific environment overrides before removing the listed names.
        const string name = "KUGG_TEST_UNSET_KEY";
        var environment = new Dictionary<string, string> { [name] = "inherited" };
        var (command, arguments) = OperatingSystem.IsWindows()
            ? ("cmd.exe", $"/d /c \"if defined {name} (echo present) else (echo absent)\"")
            : ("/bin/sh", $"-c \"if [ -n \\\"${name}\\\" ]; then echo present; else echo absent; fi\"");
        var lines = new List<string>();
        var sut = new ProcessRunner();

        var exit = await sut.RunTailedAsync(command, arguments, workingDirectory: null, line => { lock (lines) lines.Add(line.Trim()); },
            TestContext.Current.CancellationToken, environment, unset: [name]);

        Assert.Equal(0, exit);
        lock (lines) Assert.Equal(["absent"], lines);
    }

    [Theory]
    [InlineData("ANTHROPIC_FOUNDRY_API_KEY")]
    [InlineData("OPENAI_API_KEY")]
    [InlineData("KUGG_TOKEN_FILE")]
    [InlineData("Identity__ClientSecret")]
    public async Task CaptureRemovesPrivateSettingsAndKeepsTheObserverInput(string name)
    {
        var environment = new Dictionary<string, string> { ["KUGG_OBSERVE_KEY"] = "expected", [name] = "private" };
        var (command, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", $"/d /c \"if not defined {name} echo %KUGG_OBSERVE_KEY%\"")
            : ("/bin/sh", $"-c \"test -z \\\"${name}\\\" && echo $KUGG_OBSERVE_KEY\"");
        var result = await new ProcessRunner().CaptureAsync(command, args, environment: environment,
            unset: Kugg.Features.Agents.AgentCli.PrivateVariables(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded);
        Assert.Equal("expected", result.Output.Trim());
    }

    [Fact]
    public void ApiKeyVariables_CoverTheSupportedCloudLogins()
    {
        // Act
        var variables = Kugg.Features.Agents.AgentCli.ApiKeyVariables;

        // Assert
        Assert.Contains("ANTHROPIC_API_KEY", variables);
        Assert.Contains("ANTHROPIC_AUTH_TOKEN", variables);
        Assert.Contains("CLAUDE_CODE_USE_BEDROCK", variables);
        Assert.Contains("CLAUDE_CODE_USE_VERTEX", variables);
        Assert.Contains("OPENAI_API_KEY", variables);
        Assert.Contains("CODEX_API_KEY", variables);
    }

    [Fact]
    public async Task RunShellAsync_ReturnsNullAndStopsTheChild_When_TheCommandLineRunsOutOfTime()
    {
        // Arrange
        var sut = new ProcessRunner();
        var clock = Stopwatch.StartNew();

        // Act
        var exit = await sut.RunShellAsync(OperatingSystem.IsWindows() ? "ping -n 60 127.0.0.1" : "sleep 60", workingDirectory: null, _ => { },
            TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(exit);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"the child was left running: {clock.Elapsed}");
    }

    [Fact]
    public async Task RunTimedAsync_Throws_When_TheCallerCancels()
    {
        // Arrange
        var (command, arguments) = OperatingSystem.IsWindows()
            ? ("cmd.exe", "/d /c \"ping -n 60 127.0.0.1 >nul\"")
            : ("/bin/sh", "-c \"sleep 60\"");
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        caller.CancelAfter(TimeSpan.FromMilliseconds(300));
        var sut = new ProcessRunner();

        // Act
        var act = () => sut.RunTimedAsync(command, arguments, workingDirectory: null, _ => { }, TimeSpan.FromMinutes(1), caller.Token);

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(act);
    }
}
