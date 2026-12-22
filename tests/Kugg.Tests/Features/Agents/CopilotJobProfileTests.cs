using System.Text.Json;
using Kugg.Features.Agents;
using Kugg.Features.CardExecution;
using Kugg.Infrastructure.Processes;

namespace Kugg.Tests.Features.Agents;

public sealed class CopilotJobProfileTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("kugg-copilot-job-");

    public void Dispose() => TestWorkspace.DeleteCheckout(_root);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CopilotMustVerifyTheTemporaryProfileBeforeRunning(bool acceptsExclusions)
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "personal")).FullName;
        const string state = """{"loggedInUsers":[{"login":"test"}],"installedPlugins":["private"]}""";
        File.WriteAllText(Path.Combine(source, "config.json"), state);
        File.WriteAllText(Path.Combine(source, "settings.json"), """{"skillsLocations":["private"]}""");
        var bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        var script = Path.Combine(bin, OperatingSystem.IsWindows() ? "copilot.cmd" : "copilot");
        File.WriteAllText(script, OperatingSystem.IsWindows() ? """
            @echo off
            echo %COPILOT_HOME%>profile
            if "%1"=="skill" goto list
            copy "%COPILOT_HOME%\settings.json" captured.json >nul
            copy "%COPILOT_HOME%\config.json" account.json >nul
            exit /b 0
            :list
            findstr /C:"fixture" "%COPILOT_HOME%\settings.json" >nul
            if not errorlevel 1 if "%ACCEPT%"=="yes" (
              echo []
              exit /b 0
            )
            echo [{"name":"fixture","enabled":true}]
            """ : """
            #!/bin/sh
            echo "$COPILOT_HOME" >profile
            if [ "$1" != skill ]; then
              cp "$COPILOT_HOME/settings.json" captured.json
              cp "$COPILOT_HOME/config.json" account.json
            elif grep -q fixture "$COPILOT_HOME/settings.json" && [ "$ACCEPT" = yes ]; then
              echo '[]'
            else
              echo '[{"name":"fixture","enabled":true}]'
            fi
            """);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var sut = new AgentCli("copilot", ProcessRunner.WithFirstOnPath(bin));
        var options = new AgentRunOptions
        {
            Role = "author", PromptFile = Path.Combine(_root, "task.md"), WorkingDirectory = _root,
            LogBase = Path.Combine(_root, "logs", "run"), Timeout = TimeSpan.FromMinutes(1), QuietLimit = TimeSpan.FromMinutes(1),
            Environment = new Dictionary<string, string> { ["COPILOT_HOME"] = source, ["ACCEPT"] = acceptsExclusions ? "yes" : "no" }
        };
        Task<int> Run() => sut.RunAsync(options, new StepRun { Step = "draft" }, _ => { }, TestContext.Current.CancellationToken);
        var captured = Path.Combine(_root, "captured.json");
        if (acceptsExclusions)
        {
            Assert.Equal(0, await Run());
            using var settings = JsonDocument.Parse(File.ReadAllText(captured));
            Assert.Contains("fixture", settings.RootElement.GetProperty("disabledSkills").Deserialize<string[]>()!);
            Assert.Contains(Path.Combine(_root, ".agents", "skills"),
                settings.RootElement.GetProperty("ignoredSkillsLocations").Deserialize<string[]>()!);
            var account = File.ReadAllText(Path.Combine(_root, "account.json"));
            Assert.Contains("loggedInUsers", account);
            Assert.DoesNotContain("private", account);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(Run);
            Assert.False(File.Exists(captured));
        }
        Assert.False(Directory.Exists(File.ReadAllText(Path.Combine(_root, "profile")).Trim()));
        Assert.Equal(state, File.ReadAllText(Path.Combine(source, "config.json")));
        Assert.Contains("private", File.ReadAllText(Path.Combine(source, "settings.json")));
        Assert.Equal(source, options.Environment["COPILOT_HOME"]);
    }
}
