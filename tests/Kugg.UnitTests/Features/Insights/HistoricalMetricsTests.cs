using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Insights;

namespace Kugg.UnitTests.Features.Insights;

public sealed class HistoricalMetricsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("kugg-saved-metrics-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private Card Fixture(string raw, string adapter = "codex")
    {
        Directory.CreateDirectory(Path.Combine(_root, "001", "logs"));
        File.WriteAllText(Path.Combine(_root, "001", "logs", "run.jsonl"), raw);
        Directory.CreateDirectory(Path.Combine(_root, "001", "visit-5"));
        File.WriteAllText(Path.Combine(_root, "001", "visit-5", "map.prompt.txt"), "secret prompt");
        return new Card { Id = "001", Title = "Map", Base = "", Branch = "custom", Worktree = _root,
            Steps = [new() { Step = "map", Tool = adapter, Status = StepStatus.Done, Log = "logs/run.log",
                WorkspaceRun = new(5, "find", "Find", null, false) }] };
    }

    private const string Events = """
        {"type":"item.started","item":{"type":"command_execution","id":"a","command":"python3 tools/check.py secret"}}
        {"type":"item.completed","item":{"type":"command_execution","id":"a","exit_code":1,"aggregated_output":"secret"}}
        {"type":"turn.completed","usage":{"input_tokens":10,"cached_input_tokens":3,"output_tokens":4}}
        """;

    [Fact]
    public void OfflineReadsAreRepeatableAndNeverInventTimeOrOverwriteOriginals()
    {
        var card = Fixture("Reading additional input from stdin...\n" + Events);
        var before = JsonSerializer.Serialize(card, BoardJson.Options);
        var sample = Assert.Single(new HistoricalMetrics().Read(card, _root, TestContext.Current.CancellationToken));
        Assert.Equal("replayed", sample.Source);
        Assert.Equal(14, sample.Tokens);
        Assert.Equal(13, sample.PromptChars);
        Assert.Null(sample.CostUsd);
        var summary = Assert.IsType<ContextUsage>(sample.Context);
        Assert.Equal(1, summary.Activity?.Calls);
        Assert.Equal(1, summary.Activity?.Failures);
        Assert.Equal(0, summary.Activity?.Timed);
        Assert.Null(summary.FirstProjectWriteMs);
        Assert.Equal(6, Assert.Single(summary.Scripts!).OutputChars);
        var json = JsonSerializer.Serialize(sample);
        Assert.DoesNotContain("secret", json);
        Assert.DoesNotContain(_root, json);
        Assert.Equal(json, JsonSerializer.Serialize(Assert.Single(new HistoricalMetrics().Read(card, _root, TestContext.Current.CancellationToken))));
        Assert.Equal(before, JsonSerializer.Serialize(card, BoardJson.Options));
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "001", "logs")));
    }

    [Fact]
    public void TruncatedInputAndSharedPromptsStayUnknownAndDuplicatesAreSkipped()
    {
        var card = Fixture(Events + "\n{");
        var first = card.Steps[0];
        first.TokensReported = true;
        first.InputTokens = 55;
        card.Steps.Add(new() { Step = "map", WorkspaceRun = first.WorkspaceRun, Log = "logs/missing.log", Tool = "codex" });
        var reader = new HistoricalMetrics();
        var rows = reader.Read(card, _root, TestContext.Current.CancellationToken);
        Assert.Equal(2, rows.Length);
        Assert.Equal("partial", rows[0].Source);
        Assert.Equal(55, rows[0].Tokens);
        Assert.Null(rows[0].PromptChars);
        Assert.Equal("unavailable", rows[1].Source);
        Assert.Null(rows[1].Context);
        Assert.Empty(reader.Read(card, _root, TestContext.Current.CancellationToken));
        Assert.Equal(2, reader.Duplicates);
        first.Log = "logs/../logs/run.log";
        Assert.Null(new HistoricalMetrics().Read(card, _root, TestContext.Current.CancellationToken)[0].Context);
    }

    [Fact]
    public void LostReplyUsesTheSameAttemptIdentityAcrossStoresAndUnknownInputCannotProveZero()
    {
        var card = Fixture(Events);
        var run = card.Steps[0];
        var reader = new HistoricalMetrics();
        card.Steps[0] = new StepRun { AttemptId = Guid.NewGuid(), Step = run.Step, Tool = run.Tool, Log = run.Log,
            Status = StepStatus.Done, WorkspaceRun = run.WorkspaceRun };
        Assert.Single(reader.Read(card, _root, TestContext.Current.CancellationToken));
        card.Id = "another-name";
        Assert.Empty(reader.Read(card, _root, TestContext.Current.CancellationToken));
        var broken = Fixture("Reading additional input from stdin...\n{");
        var missing = Assert.Single(new HistoricalMetrics().Read(broken, _root, TestContext.Current.CancellationToken));
        Assert.Null(missing.Context);
        Assert.Null(missing.Tokens);
        Assert.Null(missing.CostUsd);
    }

    [Fact]
    public void LiveSummaryWinsAndUnsupportedAdaptersRemainUnknown()
    {
        var card = Fixture(Events, "own");
        var run = card.Steps[0];
        Assert.Null(Assert.Single(new HistoricalMetrics().Read(card, _root, TestContext.Current.CancellationToken)).Context);
        run.Context = new ContextTrace(_root, null).Save(Path.Combine(_root, "live"), run.Started);
        Assert.Equal("recorded", Assert.Single(new HistoricalMetrics().Read(card, _root, TestContext.Current.CancellationToken)).Source);
    }

    [Fact]
    public void RecordedAttemptsKeepDiagnosticsWithoutTheRawLog()
    {
        var card = Fixture("", "codex");
        var run = card.Steps[0];
        var stream = AgentStream.For("codex");
        stream.Trace = new ContextTrace(_root, null);
        stream.Accept("""{"type":"turn.failed","error":{"message":"The 'unknown' model is not supported when using Codex."}}""", run);
        run.Context = stream.Trace.Save(Path.Combine(_root, "live"), run.Started);
        var saved = JsonSerializer.Deserialize<Card>(JsonSerializer.Serialize(card, BoardJson.Options), BoardJson.Options)!;
        var sample = Assert.Single(new HistoricalMetrics().Read(saved, _root, TestContext.Current.CancellationToken));
        Assert.Equal("recorded", sample.Source);
        Assert.True(sample.ModelRejected);
        Assert.Null(sample.UnavailableTools);
    }

    [Fact]
    public void ToolRestrictionsAndModelRejectionComeFromEvents()
    {
        var claude = Fixture("""
            {"type":"assistant","message":{"content":[{"type":"tool_use","id":"a","name":"Bash","input":{"command":"secret"}}]}}
            {"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"a","is_error":true,"content":"<tool_use_error>Error: No such tool available: Bash. Bash is disabled for this session, secret"}]}}
            {"type":"result","total_cost_usd":0.5}
            """, "claude");
        var sample = Assert.Single(new HistoricalMetrics().Read(claude, _root, TestContext.Current.CancellationToken));
        Assert.Equal(1, sample.UnavailableTools);
        Assert.Equal(0.5m, sample.CostUsd);
        var codex = Fixture("""{"type":"turn.failed","error":{"message":"The 'unknown' model is not supported when using Codex."}}""");
        Assert.True(Assert.Single(new HistoricalMetrics().Read(codex, _root, TestContext.Current.CancellationToken)).ModelRejected);
    }
}
