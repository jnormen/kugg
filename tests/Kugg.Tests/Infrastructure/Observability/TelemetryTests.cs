using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Infrastructure.Processes;

namespace Kugg.Tests.Infrastructure.Observability;

/// <summary>Agent telemetry from real CLI output trimmed to the events each scenario needs.</summary>
public sealed partial class TelemetryTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("factory-telemetry-");

    public void Dispose() => TestWorkspace.DeleteCheckout(_root);
    [Theory]
    [InlineData(true, 1, "error")]
    [InlineData(false, 0, "done")]
    public async Task AgentCli_UsesTheLastResultWhenTheProcessExitsZero(bool lastFailed, int expected, string status)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        var windows = OperatingSystem.IsWindows();
        var script = Path.Combine(bin, windows ? "claude.cmd" : "claude");
        string Emit(bool error)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new { type = "result", is_error = error });
            return windows ? $"echo {json}\r\n" : $"echo '{json}'\n";
        }
        File.WriteAllText(script, (windows ? "@echo off\r\n" : "#!/bin/sh\n") + Emit(!lastFailed) + Emit(lastFailed));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var run = new StepRun { Step = "weave" };
        var exit = await new AgentCli("claude", ProcessRunner.WithFirstOnPath(bin)).RunAsync(new()
        {
            Role = "weaver", PromptFile = Path.Combine(_root, "task.md"), WorkingDirectory = _root,
            LogBase = Path.Combine(_root, "logs", "weave"), Timeout = TimeSpan.FromMinutes(1), QuietLimit = TimeSpan.FromMinutes(1),
        }, run, _ => { }, TestContext.Current.CancellationToken);
        Assert.Equal(expected, exit);
        Assert.Equal(status, run.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AgentCli_TemporaryProgressWriteFailureDoesNotAbortTheAgent(bool failAtEnd)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        var script = Path.Combine(bin, OperatingSystem.IsWindows() ? "claude.cmd" : "claude");
        File.WriteAllText(script, OperatingSystem.IsWindows()
            ? "@echo off\r\necho {\"type\":\"result\",\"is_error\":false}\r\n"
            : "#!/bin/sh\necho '{\"type\":\"result\",\"is_error\":false}'\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var run = new StepRun { Step = "weave" };
        StepRun? saved = null;
        void Save(StepRun snapshot)
        {
            if (failAtEnd && snapshot.Ended != null) throw new UnauthorizedAccessException("Final save denied");
            if (!failAtEnd && snapshot.Ended == null) throw new IOException("Board is locked");
            saved = snapshot;
        }
        var log = Path.Combine(_root, "logs", "weave");
        var exit = await new AgentCli("claude", ProcessRunner.WithFirstOnPath(bin)).RunAsync(new()
        {
            Role = "weaver", PromptFile = Path.Combine(_root, "task.md"), WorkingDirectory = _root,
            LogBase = log, Timeout = TimeSpan.FromMinutes(1), QuietLimit = TimeSpan.FromMinutes(1),
        }, run, Save, TestContext.Current.CancellationToken);
        Assert.Equal(0, exit);
        Assert.Equal(StepStatus.Done, run.Status);
        Assert.NotNull(run.Ended);
        Assert.Equal(failAtEnd ? StepStatus.Running : StepStatus.Done, saved?.Status);
        Assert.Contains("Progress save delayed", File.ReadAllText(log + ".log"));
    }

    [Fact]
    public async Task AgentCli_StopsAStepThatGoesQuiet_AsStalled()
    {
        // "claude" here is a script that prints one event and then hangs, like a hung test run.
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        if (OperatingSystem.IsWindows())
            File.WriteAllText(Path.Combine(bin, "claude.cmd"),
                "@echo off\r\necho {\"type\":\"assistant\",\"message\":{\"id\":\"m1\",\"content\":[{\"type\":\"tool_use\",\"name\":\"Bash\",\"input\":{\"command\":\"dotnet test\"}}]}}\r\nping -n 60 127.0.0.1 >nul\r\n");
        else
        {
            var script = Path.Combine(bin, "claude");
            File.WriteAllText(script, "#!/bin/sh\necho '{\"type\":\"assistant\",\"message\":{\"id\":\"m1\",\"content\":[{\"type\":\"tool_use\",\"name\":\"Bash\",\"input\":{\"command\":\"dotnet test\"}}]}}'\nsleep 60\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var run = new StepRun { Step = "builder" };
        var logBase = Path.Combine(_root, "logs", "builder-r1");
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var exit = await new AgentCli("claude", ProcessRunner.WithFirstOnPath(bin)).RunAsync(new()
        {
            Role = "builder", PromptFile = Path.Combine(_root, "prompt.md"), WorkingDirectory = _root, LogBase = logBase,
            Timeout = TimeSpan.FromMinutes(5), QuietLimit = TimeSpan.FromSeconds(2),
        }, run, _ => { }, TestContext.Current.CancellationToken);

        Assert.Equal(-1, exit);
        Assert.Equal("stalled", run.Status);
        Assert.True(run.FirstActivityMs >= 0);
        var persisted = System.Text.Json.JsonSerializer.SerializeToElement(run.Snapshot(), BoardJson.Options);
        Assert.True(persisted.GetProperty("resources").GetProperty("samples").GetInt32() > 0);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"took {clock.Elapsed}");
        Assert.Contains("did nothing for", File.ReadAllText(logBase + ".log"));
    }

    [Fact]
    public async Task RunAsync_RefusesUnrestrictedLaunch_When_TheCliHelpNamesNone()
    {
        // Arrange: "claude" here is a script that answers everything, --help too, with one result event.
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        if (OperatingSystem.IsWindows())
            File.WriteAllText(Path.Combine(bin, "claude.cmd"), "@echo off\r\necho {\"type\":\"result\",\"subtype\":\"success\"}\r\n");
        else
        {
            var script = Path.Combine(bin, "claude");
            File.WriteAllText(script, "#!/bin/sh\necho '{\"type\":\"result\",\"subtype\":\"success\"}'\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var logBase = Path.Combine(_root, "logs", "builder-r1");
        var sut = new AgentCli("claude", ProcessRunner.WithFirstOnPath(bin));
        // Act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.RunAsync(new()
        {
            Role = "builder", PromptFile = Path.Combine(_root, "prompt.md"), WorkingDirectory = _root, LogBase = logBase,
            Timeout = TimeSpan.FromMinutes(1), QuietLimit = TimeSpan.FromMinutes(1), Lean = true,
        }, new StepRun { Step = "builder" }, _ => { }, TestContext.Current.CancellationToken));

        Assert.Contains("cannot enforce", error.Message);
        Assert.False(File.Exists(logBase + ".log"));
    }
}
