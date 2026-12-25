using Kugg.Features.Agents;
using Kugg.Features.CardExecution;

namespace Kugg.UnitTests.Features.Agents;

public sealed class CodexSessionTests
{
    [Theory]
    [InlineData("job", "job", "exec", true)]
    [InlineData("other", "job", "exec", false)]
    [InlineData("job", "other", "exec", false)]
    [InlineData("job", "job", "cli", false)]
    public void RequiresMatchingSessionAndCheckout(string folder, string context, string source, bool valid)
    {
        // Arrange
        var cwd = Path.GetFullPath("job");
        var run = new StepRun { Step = "inspect", SessionId = Guid.NewGuid().ToString(), RequestedEffort = "high" };
        var metadata = System.Text.Json.JsonSerializer.Serialize(new
        {
            type = "session_meta", payload = new { id = run.SessionId, source, cwd = Path.GetFullPath(folder) }
        });
        var turn = System.Text.Json.JsonSerializer.Serialize(new
        {
            type = "turn_context", payload = new { cwd = Path.GetFullPath(context), model = "test-model", effort = "medium" }
        });
        // Codex can emit instructions and environment events before turn_context.
        var preamble = string.Join("\n", Enumerable.Repeat("""{"type":"response_item"}""", 10));
        var sut = new StringReader(metadata + "\n" + preamble + "\n" + turn);

        // Act
        CodexSession.Read(sut, cwd, run);

        // Assert
        Assert.Equal(valid ? "medium" : null, run.ReportedEffort);
        Assert.Equal("high", run.RequestedEffort);
        if (valid) Assert.Equal(["test-model"], run.Models);
        else Assert.Empty(run.Models);
    }

    [Fact]
    public void RejectsMismatchedSessionBeforeTrustingAnyReportedModel()
    {
        var run = new StepRun { Step = "inspect", SessionId = Guid.NewGuid().ToString() };
        var sut = new StringReader("""
            {"type":"session_meta","payload":{"id":"other","source":"exec","cwd":"job"}}
            {"type":"turn_context","payload":{"cwd":"job","model":"test-model","effort":"high"}}
            """);

        CodexSession.Read(sut, "job", run);

        Assert.Empty(run.Models);
        Assert.Null(run.ReportedEffort);
    }
}
