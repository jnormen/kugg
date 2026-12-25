using Kugg.Dashboard.Features.Insights;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;

namespace Kugg.UnitTests.Features.Agents;

/// <summary>Agent telemetry from real CLI output trimmed to the events each scenario needs.</summary>
public sealed class AgentStreamTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("factory-telemetry-");

    public void Dispose() => TestWorkspace.DeleteCheckout(_root);

    [Fact]
    public void AutomaticSelectionDoesNotIdentifyTheModel()
    {
        // Arrange
        var sut = AgentStream.ForReplay("copilot")!;
        var run = new StepRun { Step = "inspect", RequestedModel = "automatic" };

        // Act
        sut.Accept("""{"type":"session.model_change","data":{"newModel":"auto"}}""", run);
        var before = run.Snapshot();
        sut.Accept("""{"type":"assistant.message","data":{"model":"test-model"}}""", run);

        // Assert
        Assert.Empty(before.Models);
        Assert.Equal(["test-model"], run.Models);
    }

    [Theory]
    [InlineData("claude", """{"type":"system","subtype":"init","model":"test-model","effort":"high"}""")]
    [InlineData("copilot", """{"type":"assistant.message","data":{"model":"test-model","reasoningEffort":"high"}}""")]
    [InlineData("codex", """{"type":"turn.started","model":"test-model","reasoning_effort":"high"}""")]
    public void ReportsOnlyObservedEffort(string cli, string reported)
    {
        // Arrange
        var sut = AgentStream.ForReplay(cli)!;
        var run = new StepRun { Step = "inspect", RequestedModel = "automatic" };

        // Act
        sut.Accept("""{"type":"item.completed","item":{"type":"agent_message","text":"effort high"}}""", run);
        var before = run.Snapshot();
        sut.Accept(reported, run);

        // Assert
        Assert.Empty(before.Models);
        var original = System.Text.Json.JsonSerializer.SerializeToElement(before, BoardJson.Options);
        Assert.False(original.TryGetProperty("reportedEffort", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String);
        Assert.Equal(["test-model"], run.Models);
        var saved = System.Text.Json.JsonSerializer.SerializeToElement(run, BoardJson.Options);
        Assert.Equal("high", saved.GetProperty("reportedEffort").GetString());
    }

    [Fact]
    public void MissingTurnUsageCannotBecomeAZeroTokenSample()
    {
        var stream = new CodexStream();
        var run = new StepRun { Step = "map", Tool = "codex" };
        var job = new Card { Id = "001", Title = "Map", Base = "", Branch = "", Steps = [run] };
        const string zero = """{"type":"turn.completed","usage":{"input_tokens":0,"output_tokens":0}}""";
        stream.Accept(zero, run);
        Assert.Equal(0L, QualityMetrics.Measure(job).TotalTokens);
        stream.Accept("""{"type":"turn.completed"}""", run);
        stream.Accept(zero, run);
        Assert.Equal(3, run.Turns);
        Assert.Null(QualityMetrics.Measure(job).TotalTokens);
    }

    [Fact]
    public void SeparateModelsKeepCacheAndUsageSamplesWithoutDuplicatingTheSession()
    {
        var run = new StepRun { Step = "map" };
        var stream = new ClaudeStream();
        const string message = """{"type":"assistant","message":{"id":"m","usage":{"input_tokens":5,"output_tokens":1}}}""";
        stream.Accept(message, run);
        stream.Accept(message, run);
        stream.Accept("""{"type":"system","subtype":"compact_boundary"}""", run);
        stream.Accept("""{"type":"result","modelUsage":{"east":{"inputTokens":5,"cacheReadInputTokens":8,"outputTokens":1,"contextWindow":4096},"west":{"inputTokens":4,"outputTokens":2,"contextWindow":8192}}}""", run);
        Assert.Equal(20, run.CountedTokens());
        Assert.Null(run.ContextWindow);
        Assert.Equal(1, run.Compactions);
        Assert.Equal(1, run.UsageSamples);
        var persisted = System.Text.Json.JsonSerializer.SerializeToElement(run, BoardJson.Options);
        Assert.Equal(14, persisted.GetProperty("modelUsage")[0].GetProperty("tokens").GetInt64());
        Assert.Equal(8192, persisted.GetProperty("modelUsage")[1].GetProperty("contextWindow").GetInt64());
    }

    [Fact]
    public void EmptyModelUsageDoesNotEstablishTokenCoverage()
    {
        var run = new StepRun { Step = "map" };
        var stream = new ClaudeStream();
        stream.Accept("""{"type":"result","modelUsage":{}}""", run);
        Assert.False(run.TokensReported);
        stream.Accept("""{"type":"assistant","message":{"id":"m","usage":{"input_tokens":5,"output_tokens":1}}}""", run);
        stream.Accept("""{"type":"result","modelUsage":{}}""", run);
        Assert.True(run.TokensReported);
        Assert.Equal(5, run.InputTokens);
    }

    [Fact]
    public void PartialModelUsageDoesNotEstablishTokenCoverage()
    {
        var file = Path.Combine(_root, "usage.json");
        File.WriteAllText(file, """
            {"modelMetrics":{"a":{"usage":{"inputTokens":12,"outputTokens":3}},"b":{"usage":{"inputTokens":1}}}}
            """);
        var run = new StepRun { Step = "map" };
        new CopilotStream(file).Finish(run);
        Assert.False(run.TokensReported);
    }

    [Fact]
    public void ClaudeStream_CountsUsageOncePerMessage_AndTakesCostFromTheResult()
    {
        var run = new StepRun { Step = "builder" };
        var stream = new ClaudeStream();

        // Before the result: running sums, one count per message id.
        stream.Accept("""{"type":"system","subtype":"init","session_id":"a93ab6cb","model":"claude-haiku-4-5-20251001"}""", run);
        stream.Accept("""{"type":"system","subtype":"thinking_tokens","estimated_tokens":50}""", run);
        stream.Accept("""{"type":"assistant","message":{"id":"msg_1","model":"claude-haiku-4-5-20251001","content":[{"type":"thinking","thinking":"…"}],"usage":{"input_tokens":10,"cache_creation_input_tokens":11227,"cache_read_input_tokens":14848,"output_tokens":3}}}""", run);
        stream.Accept("""{"type":"assistant","message":{"id":"msg_1","model":"claude-haiku-4-5-20251001","content":[{"type":"text","text":"Hi!"}],"usage":{"input_tokens":10,"cache_creation_input_tokens":11227,"cache_read_input_tokens":14848,"output_tokens":3}}}""", run);
        stream.Accept("""{"type":"assistant","message":{"id":"msg_2","model":"claude-haiku-4-5-20251001","content":[{"type":"tool_use","name":"Bash","input":{"command":"dotnet test Demo.slnx","description":"Run the tests"}}],"usage":{"input_tokens":5,"output_tokens":20}}}""", run);
        Assert.Equal(15, run.InputTokens);
        Assert.Equal(23, run.OutputTokens);
        Assert.Null(run.CostUsd);
        Assert.Equal("▶ Bash: Run the tests", run.Recent[^1]);

        stream.Accept("not json at all", run);
        stream.Accept("""{"type":"result","subtype":"success","is_error":false,"total_cost_usd":0.0250388,"duration_ms":2986,"num_turns":1,"session_id":"a93ab6cb","modelUsage":{"claude-haiku-4-5-20251001":{"inputTokens":10,"outputTokens":218,"cacheReadInputTokens":14848,"cacheCreationInputTokens":11227,"thinkingTokens":189,"costUSD":0.0250388}}}""", run);

        Assert.Equal(0.0250388m, run.CostUsd);
        Assert.Equal(10, run.InputTokens);
        Assert.Equal(218, run.OutputTokens);
        Assert.Equal(14848, run.CacheReadTokens);
        Assert.Equal(11227, run.CacheWriteTokens);
        Assert.Equal(189, run.ThinkingTokens);
        Assert.Equal(2986, run.DurationMs);
        Assert.Equal(1, run.Turns);
        Assert.Equal("a93ab6cb", run.SessionId);
        Assert.Equal(["claude-haiku-4-5-20251001"], run.Models);
        Assert.True(run.TokensReported);
        Assert.NotNull(run.LastEventAt);
    }

    [Fact]
    public void Signals_KeepExplicitToolAndFileEventsAcrossPolls()
    {
        var run = new StepRun { Step = "custom-review" };
        new ClaudeStream().Accept("""{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Read","input":{"file_path":"spec.md"}},{"type":"tool_use","name":"Bash","input":{"command":"cat other.md"}}]}}""", run);
        var earlier = run.Snapshot();
        new CopilotStream("unused").Accept("""{"type":"tool.execution_start","data":{"toolName":"view","arguments":{"path":"memory/decision.md"}}}""", run);
        var codex = new CodexStream();
        codex.Accept("""{"type":"item.completed","item":{"type":"file_change","changes":[{"path":"src/a.cs"},{"path":"src/b.cs"}]}}""", run);
        Assert.Equal(["spec.md", null], earlier.Signals.Select(s => s.Path));
        Assert.Equal(["Read", "Bash", "view", "file change", "file change"], run.Signals.Select(s => s.Tool));
        Assert.Equal(["spec.md", null, "memory/decision.md", "src/a.cs", "src/b.cs"], run.Signals.Select(s => s.Path));
        for (var i = 0; i < 70; i++)
            codex.Accept("""{"type":"item.started","item":{"type":"command_execution","command":"dotnet test"}}""", run);
        Assert.Equal(64, run.Signals.Count);
        Assert.Equal(75, run.Signals[^1].Sequence);
    }

    [Theory]
    [InlineData("/workspace/definition/skills/review/SKILL.md", "skills/review/SKILL.md", true)]
    [InlineData("/workspace/definition-copy/skills/review/SKILL.md", "/workspace/definition-copy/skills/review/SKILL.md", false)]
    public void Signals_IdentifyFilesInTheActualBoardSnapshot(string file, string expected, bool boardFile)
    {
        var run = new StepRun { Step = "custom-review", DefinitionRoot = "/workspace/definition" };
        new ClaudeStream().Accept($$$"""{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Read","input":{"file_path":"{{{file}}}"}}]}}""", run);
        var signal = Assert.Single(run.Signals);
        Assert.Equal(expected, signal.Path);
        Assert.Equal(boardFile, signal.BoardFile);
    }

    [Fact]
    public void ClaudeStream_HeartbeatsAreNotActivity_SoAHungCommandShowsAsQuiet()
    {
        var run = new StepRun { Step = "builder" };
        var stream = new ClaudeStream();
        stream.Accept("""{"type":"assistant","message":{"id":"m1","content":[{"type":"tool_use","name":"Bash","input":{"command":"timeout 900 dotnet run --project tests/Api.E2E.Tests/Api.E2E.Tests.csproj"}}]}}""", run);
        Assert.NotNull(run.LastEventAt);
        var started = DateTimeOffset.UtcNow.AddMinutes(-21);
        run.LastEventAt = started;

        for (var beat = 1; beat <= 3; beat++)
            stream.Accept($$"""{"type":"tool_progress","tool_name":"Bash","elapsed_time_seconds":{{beat * 30}},"heartbeat":true}""", run);

        Assert.Equal(started, run.LastEventAt);
        Assert.False(AgentCli.IsStalled(run, TimeSpan.FromMinutes(20), started.AddMinutes(19)));
        Assert.True(AgentCli.IsStalled(run, TimeSpan.FromMinutes(20), started.AddMinutes(21)));
    }

    [Fact]
    public void CodexStream_SumsTurns_SplitsCachedInput_AndReportsNoCost()
    {
        string[] lines =
        [
            """{"type":"thread.started","thread_id":"01a211f0-a80b"}""",
            """{"type":"turn.started"}""",
            """{"type":"item.started","item":{"id":"item_1","type":"command_execution","command":"pwsh -Command 'echo hello'","aggregated_output":"","exit_code":null,"status":"in_progress"}}""",
            """{"type":"item.completed","item":{"id":"item_2","type":"agent_message","text":"done"}}""",
            """{"type":"turn.completed","usage":{"input_tokens":51099,"cached_input_tokens":39296,"cache_write_input_tokens":0,"output_tokens":53,"reasoning_output_tokens":7}}""",
        ];
        var run = new StepRun { Step = "code" };
        var stream = new CodexStream();

        foreach (var line in lines)
            stream.Accept(line, run);

        Assert.Equal("01a211f0-a80b", run.SessionId);
        Assert.Equal(51099 - 39296, run.InputTokens);
        Assert.Equal(39296, run.CacheReadTokens);
        Assert.Equal(53, run.OutputTokens);
        Assert.Equal(7, run.ThinkingTokens);
        Assert.Null(run.CostUsd);
        Assert.Equal("codex reports no cost", run.CostNote);
        Assert.Contains("▶ shell: pwsh -Command 'echo hello'", run.Recent);
        Assert.Equal("💬 done", run.Recent[^1]);
    }

    [Fact]
    public void CopilotStream_ReadsActivityLive_AndTokensAndPremiumRequestsFromTheUsageFile()
    {
        var usage = Path.Combine(_root, "usage.json");
        File.WriteAllText(usage, """
            { "totalPremiumRequestCost": 1, "totalApiDurationMs": 983,
              "modelMetrics": { "claude-sonnet-5.5": { "usage": { "inputTokens": 32448, "outputTokens": 13, "cacheReadTokens": 0, "cacheWriteTokens": 32444, "reasoningTokens": 0 } } } }
            """);
        string[] lines =
        [
            """{"type":"session.start","data":{"sessionId":"e0801057"}}""",
            """{"type":"session.model_change","data":{"newModel":"claude-sonnet-5.5"}}""",
            """{"type":"tool.execution_start","data":{"toolName":"powershell","arguments":{"command":"echo hello","description":"Echo hello"}}}""",
            """{"type":"assistant.message","data":{"model":"claude-sonnet-5.5","content":"Hi! How can I help you today?","toolRequests":[]}}""",
            """{"type":"assistant.turn_end","data":{"turnId":"0"}}""",
            """{"type":"result"}""",
        ];
        var run = new StepRun { Step = "test" };
        var stream = new CopilotStream(usage);

        foreach (var line in lines)
            stream.Accept(line, run);
        Assert.False(run.TokensReported);
        stream.Finish(run);

        Assert.Equal("e0801057", run.SessionId);
        Assert.Equal(["claude-sonnet-5.5"], run.Models);
        Assert.Equal(4, run.InputTokens);
        Assert.Equal(13, run.OutputTokens);
        Assert.Equal(32444, run.CacheWriteTokens);
        Assert.Equal(983, run.DurationMs);
        Assert.Equal(1, run.Turns);
        Assert.Null(run.CostUsd);
        Assert.Equal("1 premium request", run.CostNote);
        Assert.Equal(["▶ powershell: Echo hello", "💬 Hi! How can I help you today?"], run.Recent);
    }

    [Fact]
    public void CopilotStream_TakesGitHubAiCredits_When_TheUsageFileReportsThem()
    {
        // Arrange: trimmed from a real copilot 1.0.116 usage file, which reports both units.
        var usage = Path.Combine(_root, "usage.json");
        File.WriteAllText(usage, """
            { "totalPremiumRequestCost": 1, "totalNanoAiu": 15638240000, "aiCreditsStatus": "complete", "totalApiDurationMs": 31302,
              "modelMetrics": { "claude-sonnet-5.5": { "usage": { "inputTokens": 484314, "outputTokens": 3882, "cacheReadTokens": 455504, "cacheWriteTokens": 28784, "reasoningTokens": 553 } } } }
            """);
        var run = new StepRun { Step = "builder" };
        var sut = new CopilotStream(usage);

        // Act
        sut.Finish(run);

        // Assert
        Assert.Equal(15.63824m, run.Credits);
        Assert.Null(run.CostNote);
        Assert.Null(run.CostUsd);
        Assert.Equal(26, run.InputTokens);
    }

    [Fact]
    public void PhasesStayWithOneAttemptAfterRecentLinesRollOver()
    {
        var run = new StepRun { Step = "farm" };
        var stream = new ClaudeStream();
        void Send(string value) => stream.Accept($$$"""{"type":"assistant","message":{"content":[{"type":"text","text":"{{{value}}}"}]}}""", run);
        Send("Example Phase: not a phase");
        Send("Phase: Count pears");
        Send("Phase: Count pears");
        var first = run.Snapshot();
        Send("Phase: Sort");
        for (var i = 0; i < 20; i++) Send("Continuing");
        var json = System.Text.Json.JsonSerializer.SerializeToElement(run);
        Assert.True(json.TryGetProperty("Phases", out var phases));
        Assert.Equal(["Count pears", "Sort"], phases.EnumerateArray().Select(p => p.GetString()));
        Assert.Equal(1, System.Text.Json.JsonSerializer.SerializeToElement(first).GetProperty("Phases").GetArrayLength());
        Assert.True(json.TryGetProperty("PhaseStartedMs", out var times));
        Assert.Equal(2, times.GetArrayLength());
        Assert.True(times[1].GetInt64() >= times[0].GetInt64());
        for (var i = 0; i < 21; i++) Send($"Phase: box {i}");
        var last = System.Text.Json.JsonSerializer.SerializeToElement(run);
        Assert.Equal(20, last.GetProperty("PhaseStartedMs").GetArrayLength());
        Assert.Equal("box 1", run.Phases[0]);
        Assert.Equal(1, System.Text.Json.JsonSerializer.SerializeToElement(first).GetProperty("PhaseStartedMs").GetArrayLength());
        var replay = new StepRun { Step = "farm" };
        stream.ReplayEvent("""{"type":"assistant","message":{"content":[{"type":"text","text":"Phase: Old"}]}}""", replay);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, System.Text.Json.JsonSerializer.SerializeToElement(replay).GetProperty("PhaseStartedMs")[0].ValueKind);
    }

    [Fact]
    public void Recent_KeepsOnlyTheLastFewLines()
    {
        var run = new StepRun { Step = "builder" };
        var stream = new ClaudeStream();
        for (var i = 0; i < 10; i++)
            stream.Accept($$$"""{"type":"assistant","message":{"id":"m{{{i}}}","content":[{"type":"text","text":"line {{{i}}}"}]}}""", run);

        Assert.Equal(AgentStream.RecentLines, run.Recent.Count);
        Assert.Equal("💬 line 9", run.Recent[^1]);
    }

    [Fact]
    public void ClaudeStream_AddsUpTurnsAndTime_When_TheSessionEndsItsTurnMoreThanOnce()
    {
        // Arrange: a builder that waited for a background test run sends a result per turn end.
        // Cost and tokens in each cover the whole session; turns and duration only that part.
        string[] lines =
        [
            """{"type":"result","subtype":"success","is_error":false,"total_cost_usd":5.3162,"duration_ms":884896,"num_turns":73,"modelUsage":{"claude-opus-5-5":{"inputTokens":118,"outputTokens":87471,"cacheReadInputTokens":9182899,"cacheCreationInputTokens":216214}}}""",
            """{"type":"result","subtype":"success","is_error":false,"total_cost_usd":5.7304,"duration_ms":64779,"num_turns":4,"modelUsage":{"claude-opus-5-5":{"inputTokens":128,"outputTokens":94674,"cacheReadInputTokens":10113858,"cacheCreationInputTokens":226701}}}""",
        ];
        var run = new StepRun { Step = "builder" };
        var sut = new ClaudeStream();

        // Act
        foreach (var line in lines)
            sut.Accept(line, run);

        // Assert
        Assert.Equal(77, run.Turns);
        Assert.Equal(884896 + 64779, run.DurationMs);
        Assert.Equal(5.7304m, run.CostUsd);
        Assert.Equal(94674, run.OutputTokens);
        Assert.Equal(10113858, run.CacheReadTokens);
    }

    [Theory]
    [InlineData("""{"type":"assistant"}""")]
    [InlineData("""{"type":"assistant","message":"text"}""")]
    [InlineData("""{"type":"assistant","message":{"id":"m1","usage":7,"content":{}}}""")]
    public void Accept_ReadsNothing_When_AnAssistantEventHasAnUnknownShape(string line)
    {
        // Arrange
        var run = new StepRun { Step = "builder" };
        var sut = new ClaudeStream();

        // Act
        var readable = sut.Accept(line, run);

        // Assert
        Assert.Null(readable);
        Assert.Empty(run.Recent);
        Assert.Equal(0, run.InputTokens);
    }

    [Fact]
    public void Accept_CutsTheFraction_When_AResultReportsTimeAndTurnsAsFractions()
    {
        // Arrange
        var run = new StepRun { Step = "builder" };
        var sut = new ClaudeStream();

        // Act
        sut.Accept("""{"type":"result","subtype":"success","total_cost_usd":0.25,"duration_ms":2986.7,"num_turns":3.0}""", run);

        // Assert
        Assert.Equal(2986, run.DurationMs);
        Assert.Equal(3, run.Turns);
        Assert.Equal(0.25m, run.CostUsd);
    }

    [Theory]
    [InlineData("[1, 2]")]
    [InlineData("\"usage\"")]
    [InlineData("{ \"modelMetrics\": ")]
    public void Finish_NotesAnUnreadableUsageFile_When_ItIsNotAUsageObject(string content)
    {
        // Arrange
        var usage = Path.Combine(_root, "usage.json");
        File.WriteAllText(usage, content);
        var run = new StepRun { Step = "builder" };
        var sut = new CopilotStream(usage);

        // Act
        sut.Finish(run);

        // Assert
        Assert.Equal("copilot usage file unreadable", run.CostNote);
        Assert.False(run.TokensReported);
    }

    [Fact]
    public void Finish_CutsTheFraction_When_TheUsageFileReportsTimeAsAFraction()
    {
        // Arrange
        var usage = Path.Combine(_root, "usage.json");
        File.WriteAllText(usage, """{ "totalApiDurationMs": 983.5, "totalPremiumRequestCost": 2 }""");
        var run = new StepRun { Step = "builder" };
        var sut = new CopilotStream(usage);

        // Act
        sut.Finish(run);

        // Assert
        Assert.Equal(983, run.DurationMs);
        Assert.Equal("2 premium requests", run.CostNote);
    }
}
