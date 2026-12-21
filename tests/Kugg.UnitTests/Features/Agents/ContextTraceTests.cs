using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;

namespace Kugg.UnitTests.Features.Agents;

public sealed class ContextTraceTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("factory-telemetry-");

    public void Dispose() => TestWorkspace.DeleteCheckout(_root);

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
}
