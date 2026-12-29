using Kugg.Features.Agents;
using Kugg.Features.CardExecution;

namespace Kugg.UnitTests.Features.Agents;

public sealed class FinalReportTests
{
    [Theory]
    [InlineData("copilot", """{"type":"assistant.message","data":{"content":"OK\nfirst\nsecond"}}""", """{"type":"result","exitCode":0}""")]
    [InlineData("codex", """{"type":"item.completed","item":{"type":"agent_message","text":"OK\nfirst\nsecond"}}""", """{"type":"turn.completed"}""")]
    [InlineData("claude", """{"type":"assistant","message":{"content":[]}}""", """{"type":"result","result":"OK\nfirst\nsecond"}""")]
    public void OnlyCompletedRepliesDeliver(string cli, string message, string end)
    {
        var sut = AgentStream.ForReplay(cli)!;
        var run = new StepRun { Step = "any" };

        sut.Accept(message, run);
        Assert.Null(sut.FinalText);
        sut.Accept(end, run);

        var result = FinalReport.Parse(sut.FinalText, ["OK"], scored: false);
        Assert.Equal(("OK", "first\nsecond"), result);
    }

    [Theory]
    [InlineData("PASS\nHandwritten grade", true)]
    [InlineData("OK\n", false)]
    [InlineData("Result\nOK\ntext", false)]
    [InlineData("../outcome\ntext", false)]
    [InlineData(null, false)]
    public void RefuseInvalidDelivery(string? text, bool scored)
    {
        Assert.Throws<InvalidDataException>(() => FinalReport.Parse(text, ["PASS", "OK"], scored));
    }

    [Fact]
    public void AToolCallInvalidatesAnEarlierAnswer()
    {
        var sut = AgentStream.ForReplay("copilot")!;
        var run = new StepRun { Step = "any" };

        sut.Accept("""{"type":"assistant.message","data":{"content":"OK\nold"}}""", run);
        sut.Accept("""{"type":"tool.execution_start","data":{"toolName":"read"}}""", run);
        sut.Accept("""{"type":"result","exitCode":0}""", run);

        Assert.Null(sut.FinalText);
    }

    [Fact]
    public void ScorerRoutesBelongToTheAssignment()
    {
        const string rule = "assignment --perfect KEEP --below FIX --since-base";
        var sut = ReportProcessor.Resolve("repository-score", rule);
        Assert.Equal(new ReportProcessor("KEEP", "FIX", true), sut);
        Assert.Throws<InvalidDataException>(() => ReportProcessor.Resolve("../other.py", rule));
        Assert.Throws<InvalidDataException>(() => ReportProcessor.Resolve("repository-score", rule + " --report alternate"));
        Assert.Throws<InvalidDataException>(() => ReportProcessor.Resolve("repository-score", rule + "\n" + rule));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LegacyAskRouteAndOwnerQuestionAreDistinct(bool scored)
    {
        // Arrange
        string[] outcomes = ["ASK", "OK"];

        // Act
        var sut = FinalReport.Parse("@ask\nWhich region?", outcomes, scored);

        // Assert
        Assert.Equal(("@ask", "Which region?"), sut);
        Assert.Throws<InvalidDataException>(() => FinalReport.Parse("@ask\nWhich region?", ["OK"], scored));
    }

    [Theory]
    [InlineData("Fits.\nTags: Security, UX", "Fits.", "Security, UX")]
    [InlineData("Fits.\nNo subject", "Fits.\nNo subject", null)]
    [InlineData("Tags: Security", "Tags: Security", null)]
    public void SplitTags_TakesTheLastLineOnly_When_AReportIsLeft(string body, string report, string? tags)
    {
        // Act
        var sut = FinalReport.SplitTags(body);

        // Assert
        Assert.Equal((report, tags), sut);
    }

    [Fact]
    public void Instruction_MentionsTagsOnly_When_TheStepWantsThem()
    {
        Assert.Contains("Tags:", FinalReport.Instruction(scored: false, ["OK"], tags: true));
        Assert.DoesNotContain("Tags:", FinalReport.Instruction(scored: false, ["OK"]));
    }

    [Fact]
    public void ScoringAcceptsQuestionsButNeverAnAgentVerdict()
    {
        var sut = FinalReport.Parse("ASK\r\nMissing baseline", ["OK"], true);
        Assert.Equal(("ASK", "Missing baseline"), sut);
    }

    [Fact]
    public void FailedCopilotResultDoesNotDeliverAPreviousReply()
    {
        var sut = AgentStream.ForReplay("copilot")!;
        var run = new StepRun { Step = "any" };

        sut.Accept("""{"type":"assistant.message","data":{"content":"OK\nold"}}""", run);
        sut.Accept("""{"type":"result","exitCode":1}""", run);

        Assert.Null(sut.FinalText);
    }

    [Fact]
    public void RestrictedReadersReceiveTheRunnerSnapshotOnlyForAssignedCleanTrees()
    {
        var heads = new Dictionary<string, string> { ["work-one"] = new('a', 40), ["work-two"] = new('b', 40) };
        var sut = StepPromptBuilder.RevisionNote(["Read", "Grep"], heads);
        Assert.Contains("work-one", sut);
        Assert.Contains(heads["work-two"], sut);
        Assert.Empty(StepPromptBuilder.RevisionNote(["Read", "Bash"], heads));
        Assert.Empty(StepPromptBuilder.RevisionNote(["Read"], new Dictionary<string, string>()));
    }

    [Theory]
    [InlineData("""{"type":"item.completed","item":{"id":"plan","type":"todo_list","items":[{"text":"Review","completed":true}]}}""")]
    [InlineData("""{"type":"item.completed","item":{"id":"thought","type":"reasoning","text":"Done."}}""")]
    [InlineData("""{"type":"item.completed","item":{"id":"notice","type":"error","message":"Optional server is unavailable."}}""")]
    public void CodexNoticesAfterTheAnswerDoNotDiscardIt(string notice)
    {
        // Arrange
        var sut = AgentStream.For("codex");
        var run = new StepRun { Step = "custom" };

        // Act
        sut.Accept("""{"type":"item.completed","item":{"type":"agent_message","text":"EVIDENCE\n[]"}}""", run);
        sut.Accept(notice, run);
        sut.Accept("""{"type":"turn.completed"}""", run);

        // Assert
        Assert.Equal("EVIDENCE\n[]", sut.FinalText);
    }

    [Theory]
    [InlineData("item.started", "command_execution")]
    [InlineData("item.completed", "command_execution")]
    [InlineData("item.completed", "file_change")]
    [InlineData("item.started", "mcp_tool_call")]
    [InlineData("item.started", "web_search")]
    [InlineData("item.started", "collab_tool_call")]
    [InlineData("item.started", "a_later_kind_of_work")]
    public void CodexWorkAfterAMessageStillDiscardsIt(string state, string kind)
    {
        // Arrange
        var sut = AgentStream.For("codex");
        var run = new StepRun { Step = "custom" };

        // Act
        sut.Accept("""{"type":"item.completed","item":{"type":"agent_message","text":"EVIDENCE\n[]"}}""", run);
        sut.Accept($$$"""{"type":"{{{state}}}","item":{"id":"next","type":"{{{kind}}}"}}""", run);
        sut.Accept("""{"type":"turn.completed"}""", run);

        // Assert
        Assert.Null(sut.FinalText);
    }

    [Theory]
    [InlineData("todo_list")]
    [InlineData("error")]
    public void ANoticeBeforeAFailedCodexTurnDoesNotReleaseTheAnswer(string kind)
    {
        // Arrange
        var sut = AgentStream.For("codex");
        var run = new StepRun { Step = "custom" };

        // Act
        sut.Accept("""{"type":"item.completed","item":{"type":"agent_message","text":"EVIDENCE\n[]"}}""", run);
        sut.Accept($$$"""{"type":"item.completed","item":{"id":"next","type":"{{{kind}}}"}}""", run);
        sut.Accept("""{"type":"turn.failed","error":{"message":"tool failed"}}""", run);

        // Assert
        Assert.Null(sut.FinalText);
    }

    [Fact]
    public void FailedCodexTurnCannotPublishEarlierEvidence()
    {
        var sut = AgentStream.For("codex");
        var run = new StepRun { Step = "custom" };

        sut.Accept("""{"type":"item.completed","item":{"type":"agent_message","text":"EVIDENCE\n[]"}}""", run);
        sut.Accept("""{"type":"turn.failed","error":{"message":"tool failed"}}""", run);

        Assert.Null(sut.FinalText);
    }
}
