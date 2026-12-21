using Kugg.Evaluation.Structure;

namespace Kugg.UnitTests.Evaluation.Structure;

public sealed class SessionMetricsTests
{
    private static TimedLine Command(long ms, string command) => new(ms,
        $$$"""{"type":"item.completed","item":{"id":"c{{{ms}}}","type":"command_execution","command":{{{System.Text.Json.JsonSerializer.Serialize(command)}}},"aggregated_output":"","exit_code":0,"status":"completed"}}""");

    [Fact]
    public void Read_CountsCommandsSearchesReadsAndTokens_When_AnAgentWorks()
    {
        // Arrange
        TimedLine[] lines =
        [
            new(0, """{"type":"thread.started","thread_id":"t"}"""),
            Command(100, "rg -n Card src"),
            Command(200, "sed -n '1,80p' src/a.cs"),
            Command(300, "cat src/a.cs && cat src/b.cs"),
            new(450, """{"type":"item.completed","item":{"id":"f","type":"file_change","changes":[{"path":"src/a.cs","kind":"update"}],"status":"completed"}}"""),
            new(500, """{"type":"turn.completed","usage":{"input_tokens":1000,"cached_input_tokens":600,"output_tokens":50}}"""),
        ];

        // Act
        var sut = SessionMetrics.Read(lines);

        // Assert
        Assert.Equal(3, sut.Commands);
        Assert.Equal(1, sut.Searches);
        Assert.Equal(["src/a.cs", "src/b.cs"], sut.FilesRead);
        Assert.Equal(450, sut.FirstEditMs);
        Assert.True(sut.TokensReported);
        Assert.Equal(400, sut.InputTokens);
        Assert.Equal(600, sut.CachedInputTokens);
        Assert.Equal(50, sut.OutputTokens);
    }

    [Fact]
    public void Read_HasNoFirstEdit_When_TheAgentChangedNothing()
    {
        // Arrange
        TimedLine[] lines = [Command(10, "git status"), new(20, "Reading additional input from stdin..."), new(30, "{not json")];

        // Act
        var sut = SessionMetrics.Read(lines);

        // Assert
        Assert.Null(sut.FirstEditMs);
        Assert.False(sut.TokensReported);
        Assert.Equal(1, sut.Commands);
    }

    [Fact]
    public void Read_CountsToolCallsReadsTokensAndCost_When_ClaudeCodeWorks()
    {
        // Arrange
        const string root = "C:/Temp/kugg-structure-0123456789abcdef";
        TimedLine[] lines =
        [
            new(0, """{"type":"system","subtype":"init","session_id":"s","model":"claude-sonnet-5-5"}"""),
            new(100, """{"type":"assistant","message":{"id":"m1","model":"claude-sonnet-5-5","content":[{"type":"tool_use","id":"t1","name":"Grep","input":{"pattern":"Card"}},{"type":"tool_use","id":"t2","name":"Read","input":{"file_path":"ROOT/src/a.cs"}}],"usage":{"input_tokens":10,"output_tokens":5,"cache_read_input_tokens":100,"cache_creation_input_tokens":20}}}""".Replace("ROOT", root, StringComparison.Ordinal)),
            new(200, """{"type":"assistant","message":{"id":"m2","model":"claude-sonnet-5-5","content":[{"type":"tool_use","id":"t3","name":"Bash","input":{"command":"cat src/b.cs"}}],"usage":{"input_tokens":10,"output_tokens":5,"cache_read_input_tokens":100,"cache_creation_input_tokens":20}}}"""),
            new(300, """{"type":"assistant","message":{"id":"m3","model":"claude-sonnet-5-5","content":[{"type":"tool_use","id":"t4","name":"Edit","input":{"file_path":"src/a.cs"}}],"usage":{"input_tokens":10,"output_tokens":5,"cache_read_input_tokens":100,"cache_creation_input_tokens":20}}}"""),
            new(400, """{"type":"result","subtype":"success","result":"DONE","total_cost_usd":0.25,"num_turns":3,"duration_ms":400}"""),
        ];

        // Act
        var sut = SessionMetrics.Read(lines);

        // Assert
        Assert.Equal((4, 1, 300L), (sut.Commands, sut.Searches, sut.FirstEditMs ?? -1));
        Assert.Equal(["src/a.cs", "src/b.cs"], sut.FilesRead);
        Assert.Equal((90L, 300L, 15L), (sut.InputTokens, sut.CachedInputTokens, sut.OutputTokens));
        Assert.Equal(0.25m, sut.CostUsd);
    }

    [Theory]
    [InlineData("C:\\Users\\a\\Temp\\kugg-structure-0123\\src\\a.cs", "src/a.cs")]
    [InlineData("/tmp/kugg-structure-0123/tests/b.cs", "tests/b.cs")]
    [InlineData("src/c.cs", "src/c.cs")]
    public void Relative_KeepsThePathBelowTheCheckout_When_ClaudeReadsAnAbsolutePath(string path, string expected)
    {
        // Arrange
        var input = path;

        // Act
        var sut = SessionMetrics.Relative(input);

        // Assert
        Assert.Equal(expected, sut);
    }
}
