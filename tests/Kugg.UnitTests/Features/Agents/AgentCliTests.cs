using Kugg.Features.Agents;
using Kugg.Features.CardExecution;

namespace Kugg.UnitTests.Features.Agents;

public sealed class AgentCliTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("factory-telemetry-");

    public void Dispose() => TestWorkspace.DeleteCheckout(_root);

    [Fact]
    public void CodexDoesNotExpandSkillMentionsInFileNames()
    {
        var environment = new Dictionary<string, string>();
        const string path = "/work/$private/job.md";
        var sut = AgentCli.JobInstruction("codex", path, environment);
        Assert.DoesNotContain("$private", sut);
        Assert.Contains("KUGG_PROMPT_FILE", sut);
        Assert.Equal(path, environment["KUGG_PROMPT_FILE"]);
    }

    [Fact]
    public void CopilotDisablesEveryEnabledSourceIncludingBuiltIns()
    {
        var sut = CopilotJobProfile.Enabled("""
            [{"name":"personal","enabled":true},{"name":"builtin","enabled":true},
             {"name":"personal","enabled":true},{"name":"off","enabled":false}]
            """);
        Assert.Equal(["builtin", "personal"], sut.Order());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("[{\"name\":\"private\"}]")]
    [InlineData("[{\"enabled\":true}]")]
    public void AnUnknownCopilotCatalogCannotPassAsEmpty(string response) =>
        Assert.Throws<InvalidOperationException>(() => CopilotJobProfile.Enabled(response));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClaudeDisablesSkillDiscoveryOnceForEveryToolPolicy(bool lean)
    {
        var tools = AgentCli.ToolArguments("claude", "--strict-mcp-config --tools --disable-slash-commands",
            [], true, lean);
        var sut = AgentCli.Arguments("claude", "job", "usage", tools);
        Assert.Equal(2, sut.Split("--disable-slash-commands").Length);
    }

    [Fact]
    public void CodexKeepsTheJobPromptAndModelWithoutTheAutomaticSkillCatalog()
    {
        var sut = AgentCli.Arguments("codex", "job", "usage", "", "chosen");
        Assert.Contains("skills.include_instructions=false", sut);
        Assert.Contains("skills.bundled.enabled=false", sut);
        Assert.Contains("--disable plugins", sut);
        Assert.Contains("--model chosen", sut);
        Assert.EndsWith("\"job\"", sut);
    }

    [Fact]
    public void LongRunStaysActiveWhileCommandsStillStart()
    {
        var limit = TimeSpan.FromMinutes(20);
        var run = new StepRun { Step = "weave", Started = DateTimeOffset.UtcNow.AddMinutes(-38) };
        run.LastEventAt = run.Started.AddMinutes(19);
        var stream = new CodexStream();
        stream.Accept("""{"type":"item.started","item":{"type":"command_execution","id":"next","command":"dotnet test"}}""", run);

        Assert.False(AgentCli.IsStalled(run, limit, run.Started.AddMinutes(45)));
        Assert.True(AgentCli.IsStalled(run, limit, run.Started.AddMinutes(59)));
    }

    [Fact]
    public void ToolLists_KeepReportDecisionsOutOfProviderPermissions()
    {
        string[] tools = ["Read", "kugg_decide(card-type)"];
        const string flags = "--strict-mcp-config --tools --disable-builtin-mcps --available-tools";

        foreach (var cli in AgentCli.Supported)
        {
            var sut = AgentCli.ToolArguments(cli, flags, tools, true, false);
            Assert.Equal(AgentCli.ToolArguments(cli, flags, ["Read"], true, false), sut);
        }
        foreach (var cli in new[] { "claude", "copilot" })
            Assert.Throws<InvalidOperationException>(() =>
                AgentCli.ToolArguments(cli, flags, ["kugg_decide(card-type)"], false, false));
    }

    [Fact]
    public void ToolLists_AreTranslatedWithoutWeakeningExplicitLean()
    {
        string[] tools = ["Read", "Grep", "Glob"];
        Assert.Empty(AgentCli.ToolArguments("codex", null, tools, true, false));
        Assert.Throws<InvalidOperationException>(() => AgentCli.ToolArguments("codex", null, tools, true, true));
        Assert.Throws<InvalidOperationException>(() => AgentCli.ToolArguments("claude", null, tools, true, true));
        Assert.Throws<InvalidOperationException>(() => AgentCli.ToolArguments("claude", "--tools", tools, true, true));
        Assert.Equal("--strict-mcp-config --tools Read,Grep,Glob,Write",
            AgentCli.ToolArguments("claude", "--strict-mcp-config --tools", tools, true, false));
        Assert.Equal("--disable-builtin-mcps --available-tools view grep glob create",
            AgentCli.ToolArguments("copilot", "--disable-builtin-mcps --available-tools", tools, true, false));
    }

    [Theory]
    [InlineData("claude-code_2-1-332_agent", null, "claude")]
    [InlineData("github-copilot-cli", null, "copilot")]
    [InlineData("codex", null, "codex")]
    [InlineData(null, "1", "claude")]
    [InlineData("cursor-agent", null, null)]
    [InlineData(null, null, null)]
    public void Calling_NamesTheCliThisProcessWasStartedFrom(string? aiAgent, string? claudeCode, string? expected)
    {
        // Arrange
        var environment = new Dictionary<string, string?> { ["AI_AGENT"] = aiAgent, ["CLAUDECODE"] = claudeCode };

        // Act
        var tool = AgentCli.Calling(name => environment.GetValueOrDefault(name));

        // Assert
        Assert.Equal(expected, tool);
    }

    [Theory]
    [InlineData(false, false, nameof(AgentCli.StopReason.Timeout))]
    [InlineData(false, true, nameof(AgentCli.StopReason.Stalled))]
    [InlineData(true, false, nameof(AgentCli.StopReason.Looping))]
    [InlineData(true, true, nameof(AgentCli.StopReason.Looping))]
    public void WhyStopped_PutsLoopingBeforeStalledBeforeTimeout_When_SeveralApply(bool looping, bool wentQuiet, string expected)
    {
        // Act
        var sut = AgentCli.WhyStopped(looping, wentQuiet);

        // Assert
        Assert.Equal(Enum.Parse<AgentCli.StopReason>(expected), sut);
    }

    [Theory]
    [InlineData("copilot", "automatic", " --model auto")]
    [InlineData("copilot", "Auto", " --model auto")]
    [InlineData("claude", "automatic", null)]
    [InlineData("codex", "automatic", null)]
    [InlineData("claude", "opus", " --model opus")]
    [InlineData("claude", "claude-fable-5-1", " --model claude-fable-5-1")]
    [InlineData("copilot", "claude-opus-5.5", " --model claude-opus-5.5")]
    public void Arguments_LeavesTheChoiceToTheCli_When_TheModelIsAutomatic(string tool, string model, string? expected)
    {
        // Act
        var sut = AgentCli.Arguments(tool, "do it", "usage.json", "", model);

        // Assert
        if (expected is null) Assert.DoesNotContain("--model", sut);
        else Assert.Contains(expected, sut);
    }

    [Theory]
    [InlineData("")]
    [InlineData("--strict-mcp-config --tools Bash,Read")]
    public void Arguments_DeniesClaudeToolsThatOutliveTheRunOrLeaveItsWorktree_When_ToolsAreAllOrLean(string toolArguments)
    {
        // Act
        var sut = AgentCli.Arguments("claude", "do it", "usage.json", toolArguments);

        // Assert
        Assert.Contains(" --disallowedTools CronCreate,CronDelete,CronList,ScheduleWakeup,RemoteTrigger,EnterWorktree,ExitWorktree", sut);
        Assert.EndsWith(toolArguments, sut);
    }

    [Theory]
    [InlineData(nameof(AgentCli.StopReason.Timeout), "timeout")]
    [InlineData(nameof(AgentCli.StopReason.Stalled), "stalled")]
    [InlineData(nameof(AgentCli.StopReason.Looping), "looping")]
    public void Status_IsTheStringTheEngineReads_When_ARunWasStopped(string reason, string expected)
    {
        // Act
        var sut = AgentCli.Status(Enum.Parse<AgentCli.StopReason>(reason));

        // Assert
        Assert.Equal(expected, sut);
    }

    [Theory]
    [InlineData(nameof(AgentCli.StopReason.Looping), "Bash: dotnet test", "[factory] builder made the same call 12 times in a row and was stopped. Last: Bash: dotnet test")]
    [InlineData(nameof(AgentCli.StopReason.Stalled), "Bash: dotnet test", "[factory] builder did nothing for 20 min and was stopped. Last: Bash: dotnet test")]
    [InlineData(nameof(AgentCli.StopReason.Stalled), null, "[factory] builder did nothing for 20 min and was stopped. Last: nothing yet")]
    [InlineData(nameof(AgentCli.StopReason.Timeout), "Bash: dotnet test", "[factory] builder timed out after 60 min and was stopped.")]
    public void StopNote_SaysWhatStoppedTheRun_When_TheRunnerStoppedIt(string reason, string? lastAction, string expected)
    {
        // Arrange
        var options = new AgentRunOptions
        {
            Role = "builder", PromptFile = "prompt.txt", WorkingDirectory = _root, LogBase = Path.Combine(_root, "log"),
            Timeout = TimeSpan.FromMinutes(60), QuietLimit = TimeSpan.FromMinutes(20), RepeatLimit = 12,
        };

        // Act
        var sut = AgentCli.StopNote(Enum.Parse<AgentCli.StopReason>(reason), options, lastAction);

        // Assert
        Assert.Equal(expected, sut);
    }
}
