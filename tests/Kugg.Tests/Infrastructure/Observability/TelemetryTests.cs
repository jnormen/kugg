using Kugg.Cli.Infrastructure.Client;
using Kugg.Dashboard.Features.Insights;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Dashboard.Features.WorkspaceFolders;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.CardExecution;
using Kugg.Features.Repositories;
using Kugg.Infrastructure.Processes;

namespace Kugg.Tests.Infrastructure.Observability;

/// <summary>Agent telemetry from real CLI output trimmed to the events each scenario needs.</summary>
public sealed partial class TelemetryTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("factory-telemetry-");

    public void Dispose() => TestWorkspace.DeleteCheckout(_root);

    [Fact]
    public void HostedRunKeepsCoverageWhenReopenedWithoutCliOrLog()
    {
        var card = new Card { Id = "001", Title = "Map", Branch = "", Base = "" };
        var run = new StepRun { Step = "map", Tool = "cloud-x", TokensReported = true,
            InputTokens = 7, CacheReadTokens = 3, OutputTokens = 4, ThinkingTokens = 2,
            Skills = ["navigation"], CostUsd = 0 };
        card.Steps.Add(run);
        card.Steps.Add(new() { Step = "check", Tool = "cloud-y" });
        var reopened = System.Text.Json.JsonSerializer.Deserialize<Card>(
            System.Text.Json.JsonSerializer.Serialize(card, BoardJson.Options), BoardJson.Options)!;
        var report = System.Text.Json.JsonSerializer.SerializeToElement(
            InsightsTools.Learning(reopened, DateTimeOffset.UtcNow), BoardJson.Options);
        var runs = report.GetProperty("runs");
        Assert.Equal(14, runs[0].GetProperty("usage").GetProperty("tokens").GetInt64());
        Assert.Equal("reported", runs[0].GetProperty("usage").GetProperty("costSource").GetString());
        Assert.Equal("unavailable", runs[1].GetProperty("usage").GetProperty("costSource").GetString());
        Assert.Null(QualityMetrics.Measure(reopened).TotalTokens);
        Assert.Equal(14, Kugg.Cli.Infrastructure.Client.CardInspection.StepTokens(run));
        run.Ended = DateTimeOffset.UtcNow;
        run.Status = StepStatus.Done;
        Assert.Contains(new CardWaitStream(0, 0).CollectDelta(card, _root, false), line => line.Contains("14 tok"));
    }

    [Fact]
    public void ToolOutcomesCountCallsOnceEvenWhenAChangeTouchesTwoFiles()
    {
        var run = new StepRun { Step = "map" };
        var stream = new CodexStream { Trace = new ContextTrace(_root, null) };
        stream.Accept("""{"type":"item.started","item":{"type":"command_execution","id":"a","command":"rg secret"}}""", run);
        stream.Accept("""{"type":"item.completed","item":{"type":"command_execution","id":"a","exit_code":2}}""", run);
        stream.Accept("""{"type":"item.started","item":{"type":"mcp_tool_call","id":"b","tool":"read","arguments":{"path":"a.cs"}}}""", run);
        stream.Accept("""{"type":"item.completed","item":{"type":"file_change","changes":[{"path":"b.cs"},{"path":"c.cs"}]}}""", run);
        var summary = stream.Trace.Save(Path.Combine(_root, "map"), run.Started);
        Assert.Equal(2, summary.Writes);
        var data = System.Text.Json.JsonSerializer.SerializeToElement(summary, BoardJson.Options);
        var activity = data.GetProperty("activity");
        Assert.Equal(3, activity.GetProperty("calls").GetInt32());
        Assert.Equal(2, activity.GetProperty("results").GetInt32());
        Assert.Equal(1, activity.GetProperty("failures").GetInt32());
        Assert.Equal(1, activity.GetProperty("mcp").GetInt32());
        Assert.Equal(1, activity.GetProperty("inferred").GetInt32());
        Assert.Equal(1, activity.GetProperty("filesBeforeWrite").GetInt32());
        Assert.DoesNotContain("secret", data.ToString());
    }

    [Fact]
    public void ContextSurvivesSignalRotationWithoutCommandsOrOutsidePaths()
    {
        var run = new StepRun { Step = "custom" };
        var trace = new ContextTrace(_root, Path.Combine(_root, "board"));
        RecordToolActivity(trace, run);
        var path = Path.Combine(_root, "attempt");
        var summary = trace.Save(path, run.Started);
        Assert.True(summary.Saved);
        Assert.False(summary.Truncated);
        Assert.Equal(80, summary.Searches);
        Assert.Equal("custom", Assert.Single(summary.SkillReads!).Id);
        Assert.Equal(1, summary.OpaqueShell);
        Assert.NotNull(summary.FirstProjectWriteMs);
        Assert.Equal(64, run.Signals.Count);
        var json = File.ReadAllText(path + ".context.log");
        Assert.DoesNotContain("private", json);
        Assert.DoesNotContain("secret", json);
        var events = System.Text.Json.JsonSerializer.Deserialize<ContextEvent[]>(json, BoardJson.Options);
        Assert.NotNull(events);
        Assert.Equal(85, events.Length);
        Assert.Equal("skill", events[0].Source);
        Assert.NotNull(events[0].End);
        Assert.Equal("project", events[1].Source);
        Assert.True(events[2].Inferred);
        Assert.Equal("docs/notes.md", events[2].Path);
        var windows = new ContextTrace(_root, null);
        windows.Observe(run, "shell", null, command: """ "C:\Program Files\PowerShell\7\pwsh.exe" -Command "Get-Content -LiteralPath 'docs/my notes.md'" """);
        Assert.Equal(1, windows.Save(Path.Combine(_root, "powershell"), run.Started).Reads);
    }

    [Fact]
    public void TraceSeparatesReturnedReadsFromShellHintsFailuresAndSilence()
    {
        var trace = new ContextTrace(_root, null);
        var run = new StepRun { Step = "index" };
        trace.Observe(run, "Read", "book.md", "ok");
        trace.Observe(run, "Read", "missing.md", "failed");
        trace.Observe(run, "Read", "pending.md", "pending");
        trace.Observe(run, "shell", null, "hint", "cat index.md");
        trace.Observe(run, "shell", null, "script", """python3 -I -B "tools/check.py" --private secret > report.txt""");
        trace.Observe(run, "shell", null, "maybe", "false && python3 tools/check.py");
        trace.Observe(run, "shell", null, "redirect", "cat unseen.txt > copy.txt");
        foreach (var id in new[] { "ok", "hint", "failed", "script", "maybe" })
            trace.Complete(id, run.Started.AddSeconds(1), id == "failed");
        var summary = trace.Observations();
        Assert.Equal("tools/check.py", Assert.Single(summary.Scripts!).Path);
        Assert.Equal(2, summary.OpaqueShell);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(summary, BoardJson.Options);
        Assert.DoesNotContain("secret", json.GetRawText());
        Assert.Equal(1, json.GetProperty("possibleScripts").GetInt32());
        var reads = json.GetProperty("readEvidence");
        foreach (var field in new[] { "reported", "inferred", "failed", "unknown" })
            Assert.Equal(1, reads.GetProperty(field).GetInt32());
        Assert.False(trace.Save(Path.Combine(_root, "bad\0path"), run.Started).Saved);
    }

    [Fact]
    public void DiscoveryNeedsCompleteEvidenceAndAnExplicitExclusion()
    {
        var start = DateTimeOffset.UtcNow;
        var trace = new ContextTrace(_root, null);
        trace.Record(start, "search");
        trace.Record(start.AddSeconds(1), "read", "a.cs");
        trace.Record(start.AddSeconds(2), "read", "a.cs");
        trace.ReportedTokens = 55;
        trace.Record(start.AddSeconds(3), "read", "b.cs");
        var key = new DiscoveryKey(["b.cs"], ["a.cs"], []);
        var run = new StepRun { Step = "custom", Started = start, Log = "logs/run.log" };
        Directory.CreateDirectory(Path.Combine(_root, "card", "logs"));
        run.Context = trace.Save(Path.Combine(_root, "card", "logs", "run"), start);
        var hit = Discovery.Measure(key, _root, "card", run, 1);
        Assert.Equal(2, hit.Rank);
        Assert.Equal(1, hit.Searches);
        Assert.Equal(2, hit.ExcludedReads);
        Assert.Equal(3000, hit.ElapsedMs);
        Assert.Equal(55, hit.ReportedTokens);
        Assert.Null(Discovery.Measure(key with { Excluded = [] }, _root, "card", run, 1).ExcludedReads);
        Assert.False(DiscoveryKey.TryCreate("../private", null, null, out _));
        run.Context = run.Context with { Truncated = true };
        Assert.Null(Discovery.Measure(key, _root, "card", run, 1).Rank);
    }

    [Fact]
    public void ScriptGroupsCountReportedTextAndIdenticalInvocationsWithoutRetainingInputs()
    {
        var run = new StepRun { Step = "custom" };
        var stream = new CodexStream { Trace = new ContextTrace(_root, null) };
        foreach (var id in new[] { "one", "two", "three" })
        {
            var argument = id == "two" ? "private" : "secret";
            stream.Accept($$$"""{"type":"item.started","item":{"type":"command_execution","id":"{{{id}}}","command":"python3 tools/check.py {{{argument}}}"}}""", run);
            stream.Accept($$$"""{"type":"item.completed","item":{"type":"command_execution","id":"{{{id}}}","exit_code":0,"aggregated_output":"output secret"}}""", run);
        }
        stream.Trace.Observe(run, "shell", null, "other", "python3 tools/check.py secret && cat other.cs");
        var path = Path.Combine(_root, "batch");
        var data = System.Text.Json.JsonSerializer.SerializeToElement(stream.Trace.Save(path, run.Started), BoardJson.Options);
        Assert.Equal(3, data.GetProperty("activity").GetProperty("scriptResults").GetInt32());
        Assert.Equal(1, data.GetProperty("opaqueShell").GetInt32());
        var group = data.GetProperty("scripts")[0];
        Assert.Equal("tools/check.py", group.GetProperty("path").GetString());
        Assert.Equal(1, group.GetProperty("repeats").GetInt32());
        Assert.Equal(39, group.GetProperty("outputChars").GetInt64());
        var log = data.ToString() + File.ReadAllText(path + ".context.log");
        Assert.DoesNotContain("private", log);
        Assert.DoesNotContain("secret", log);
    }

    [Fact]
    public void ScriptTimingIgnoresArgumentsDuplicateResultsAndUnknownTokenDetails()
    {
        var trace = new ContextTrace(_root, null);
        var run = new StepRun { Step = "custom", TokensReported = true };
        Assert.False(run.ReportedDetails!.Reasoning);
        run.TokenDetails = new(true, true, true);
        Assert.True(run.ReportedDetails!.Reasoning);
        run.LastEventAt = run.Started;
        trace.Observe(run, "shell", null, "one", "python3 tools/check.py --private secret");
        trace.Complete("one", run.Started.AddMilliseconds(120), true);
        trace.Complete("one", run.Started.AddMilliseconds(200), false);
        var path = Path.Combine(_root, "script");
        var activity = Assert.IsType<ToolActivity>(trace.Save(path, run.Started).Activity);
        Assert.Equal((1, 1, 1, 120L), (activity.Scripts, activity.Results, activity.Failures, activity.ElapsedMs));
        Assert.Equal((1, 1, 1, 120L), (activity.ScriptResults, activity.ScriptFailures, activity.TimedScripts, activity.ScriptMs));
        var log = File.ReadAllText(path + ".context.log");
        Assert.Contains("tools/check.py", log);
        Assert.DoesNotContain("private", log);
        Assert.DoesNotContain("secret", log);
    }

    private static void RecordToolActivity(ContextTrace trace, StepRun run)
    {
        var stream = new ClaudeStream { Trace = trace };
        stream.Accept("""{"type":"assistant","message":{"content":[{"type":"tool_use","id":"a","name":"Read","input":{"file_path":"board/skills/custom/SKILL.md"}}]}}""", run);
        stream.Accept("""{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"a"}]}}""", run);
        stream.Accept("""{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Edit","input":{"file_path":"src/logic"}}]}}""", run);
        var codex = new CodexStream { Trace = trace };
        codex.Accept("""{"type":"item.started","item":{"type":"command_execution","command":"cat docs/notes.md"}}""", run);
        codex.Accept("""{"type":"item.started","item":{"type":"command_execution","command":"cat ../private.txt"}}""", run);
        codex.Accept("""{"type":"item.started","item":{"type":"command_execution","command":"echo secret | cat"}}""", run);
        for (var i = 0; i < 80; i++)
            codex.Accept("""{"type":"item.started","item":{"type":"command_execution","command":"rg secret"}}""", run);
    }

    [Fact]
    public void CopilotFailedWritesAndCappedHistoryRemainExplicit()
    {
        var trace = new ContextTrace(_root, null);
        var stream = new CopilotStream("unused") { Trace = trace };
        var run = new StepRun { Step = "note" };
        stream.Accept("""{"type":"tool.execution_start","data":{"toolCallId":"w","toolName":"edit","arguments":{"path":"notes"}}}""", run);
        stream.Accept("""{"type":"tool.execution_complete","data":{"toolCallId":"w","success":false}}""", run);
        for (var i = 0; i < 2050; i++) trace.Observe(run, "read", "notes");
        var summary = trace.Save(Path.Combine(_root, "long"), run.Started);
        Assert.True(summary.Truncated);
        Assert.Equal(2050, summary.Reads);
        Assert.Null(summary.FirstProjectWriteMs);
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

    [Fact]
    public void Render_WritesEverySettingWithItsDefault_SoItCanBeChanged()
    {
        // Arrange
        var config = RepoConfig.BoardDefaults.ReplaceLineEndings("\n");

        // Assert
        Assert.Contains($"- stallWarningSeconds: {RepoConfig.DefaultStallWarningSeconds}\n", config);
        Assert.Contains($"- stallTimeoutMinutes: {RepoConfig.DefaultStallTimeoutMinutes}\n", config);
        Assert.Contains($"- repeatLimit: {RepoConfig.DefaultRepeatLimit}\n", config);
        Assert.Contains("- agentTools: all\n", config);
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
    [InlineData("automatic", true)]
    [InlineData("AUTO", true)]
    [InlineData("opus", false)]
    [InlineData(null, false)]
    public void IsAutomaticModel_KnowsBothNames(string? model, bool expected)
    {
        // Act
        var sut = BoardDefinition.IsAutomaticModel(model);

        // Assert
        Assert.Equal(expected, sut);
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
