using Kugg.Dashboard.Features.Jobs;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Tests.Features.CardExecution;

public sealed class BoardEngineTests : IDisposable
{
    private readonly string _folder = TestWorkspace.NewCheckout("workspace-engine-tests-");

    public void Dispose() => TestWorkspace.DeleteCheckout(_folder);

    private static StepDefinition Step(params string[] outcomes) => new()
    {
        Id = "review",
        Name = "Review",
        Routes = [.. outcomes.Select(outcome => new RouteDefinition { Outcome = outcome, When = "When it applies.", To = "done" })],
    };

    private static MemberReport Report(string id, string outcome) => new(id, outcome, $"{id} says {outcome}");

    [Fact]
    public void BranchProtectionSurvivesLegacyStorageAndInterruptedMembersWithoutReports()
    {
        const string legacy = """{"id":"001","title":"Crop","branch":"workspace/crop","base":"main"}""";
        var old = System.Text.Json.JsonSerializer.Deserialize<Card>(legacy, BoardJson.Options)!;
        Assert.True(old.KeepPublishedBranch);
        var oldDefault = legacy.Replace("}", ",\"retainBranch\":false}");
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<Card>(oldDefault, BoardJson.Options)!.KeepPublishedBranch);
        var unshared = new Card { Id = "002", Title = "Pack", Base = "main", Branch = "workspace/pack", AllowBranchDeletion = true };
        var stored = System.Text.Json.JsonSerializer.Serialize(unshared, BoardJson.Options);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<Card>(stored, BoardJson.Options)!.KeepPublishedBranch);
        unshared.Steps.Add(new StepRun { Step = "ship", Status = StepStatus.Stopped });
        Assert.True(unshared.KeepPublishedBranch);
    }

    [Fact]
    public void BrokenCleanupIsPreservedWithoutHidingOtherRequests()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "cleanups")).FullName;
        var good = new BranchCleanup("orchard", "workspace/fruit", "main", "fruit", null);
        new Kugg.Dashboard.Features.Jobs.BranchCleanupStore(folder, TimeProvider.System).Add(good);
        var bad = Path.Combine(folder, "broken.json");
        File.WriteAllText(bad, "{");
        var queue = new Kugg.Dashboard.Features.Jobs.BranchCleanupStore(folder, TimeProvider.System);
        Assert.Equal(good, Assert.Single(queue.TakeFor(new RunnerCall(Repositories: ["orchard"]))));
        Assert.Equal("{", File.ReadAllText(bad));
    }

    [Fact]
    public void RestartKeepsBranchesFromLegacyCleanupRequestsButStillReleasesWorktrees()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "cleanups")).FullName;
        var pending = new BranchCleanup("orchard", "workspace/fruit", "main", "fruit", new string('a', 40));
        File.WriteAllText(Path.Combine(folder, $"{pending.Id:N}.json"), System.Text.Json.JsonSerializer.Serialize(pending, BoardJson.Options));
        var queue = new Kugg.Dashboard.Features.Jobs.BranchCleanupStore(folder, TimeProvider.System);
        var restored = Assert.Single(queue.TakeFor(new RunnerCall(Repositories: ["orchard"])));
        Assert.Equal(pending with { ExpectedHead = null }, restored);
        queue.Complete(restored.Id, null);
        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public void ReadingLegacyHistoryDoesNotRewriteItOrMergeNewAttemptsAtTheSameTime()
    {
        var path = Path.Combine(_folder, "board.json");
        const string original = """
            {"jobs":[{"id":"one","title":"Map","branch":"","base":"","steps":[
              {"step":"plot","started":"2026-01-01T00:00:00Z","status":"done","costUsd":0.25}
            ]}]}
            """;
        File.WriteAllText(path, original);
        var card = Assert.Single(new BoardStore(_folder).Read().Jobs);
        var old = Assert.Single(card.Steps);
        Assert.Null(old.AttemptId);
        StepDelivery.RecordStep(card, old.Snapshot());
        var next = new StepRun { Step = old.Step, Started = old.Started, AttemptId = Guid.NewGuid() };
        StepDelivery.RecordStep(card, next);
        var final = next.Snapshot();
        final.Started = next.Started.AddTicks(1);
        final.Status = StepStatus.Done;
        final.CostUsd = 0.10m;
        StepDelivery.RecordStep(card, final);
        StepDelivery.RecordStep(card, next);
        Assert.Equal([0.25m, 0.10m], card.Steps.Select(run => run.CostUsd));
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public void Decide_TakesTheFirstRouteAnyMemberChose_When_MembersDisagree()
    {
        // Arrange
        var step = Step("CHANGES", "PASS");

        // Act
        var sut = Workflow.Decide(step, [Report("security", "PASS"), Report("code", "CHANGES"), Report("test", "PASS")]);

        // Assert
        Assert.Equal(new StepOutcome("CHANGES", "code says CHANGES"), sut);
    }

    [Fact]
    public void Decide_AsksTheOwnerFirst_When_AMemberAsks_AndTheStepHasNoRouteForIt()
    {
        // Arrange
        var step = Step("CHANGES", "PASS");

        // Act
        var sut = Workflow.Decide(step, [Report("security", "CHANGES"), Report("code", BoardDefinition.Ask)]);

        // Assert
        Assert.Equal(new StepOutcome(BoardDefinition.Ask, "code says ASK"), sut);
        Assert.DoesNotContain(step.Routes, route => route.Outcome == sut.Outcome);
    }

    [Fact]
    public void Decide_JoinsTheReports_When_SeveralMembersChoseTheOutcome()
    {
        // Arrange
        var step = Step("CHANGES", "PASS");

        // Act
        var sut = Workflow.Decide(step, [Report("security", "CHANGES"), Report("code", "CHANGES")]);

        // Assert
        Assert.Equal("security says CHANGES\n\ncode says CHANGES", sut.Message);
    }

    [Fact]
    public void Decide_Throws_When_NoMemberChoseADeclaredOutcome()
    {
        // Arrange
        var step = Step("CHANGES", "PASS");

        // Act
        var error = Record.Exception(() => Workflow.Decide(step, [Report("tool", "GREEN")]));

        // Assert
        Assert.IsType<InvalidDataException>(error);
    }

    [Theory]
    [InlineData("Which colour?\n\nRed or green.", "Which colour?")]
    [InlineData("\r\n  \r\n  Which colour?  \r\nRed or green.", "Which colour?")]
    public void Headline_IsTheFirstLineWithText_When_TheTextHasSeveralLines(string text, string expected)
    {
        // Arrange

        // Act
        var sut = Workflow.Headline(text);

        // Assert
        Assert.Equal(expected, sut);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n ")]
    public void Headline_IsEmpty_When_NoLineHasText(string text)
    {
        // Arrange

        // Act
        var sut = Workflow.Headline(text);

        // Assert
        Assert.Empty(sut);
    }

    [Fact]
    public void Headline_CutsTheLine_When_ItIsLongerThanAnEventKeeps()
    {
        // Arrange
        var text = new string('a', 201) + "\nsecond line";

        // Act
        var sut = Workflow.Headline(text);

        // Assert
        Assert.Equal(new string('a', 200) + "…", sut);
    }

    [Theory]
    [InlineData("🚀")]
    [InlineData("e\u0301")]
    [InlineData("कि")]
    [InlineData("👩🏽‍💻")]
    public void Headline_KeepsWholeCharacters_WhenATextElementCrossesTheLimit(string character)
    {
        var prefix = new string('a', 199);
        Assert.Equal(prefix + "…", Workflow.Headline(prefix + character + " end"));
    }

    [Theory]
    [InlineData(false, "", null, "it wrote no report")]
    [InlineData(false, "PASS", "PASS", "it wrote no report")]
    [InlineData(true, "", null, "it wrote a report but no outcome")]
    [InlineData(true, "LGTM", null, "it wrote 'LGTM', expected one of CHANGES, PASS")]
    [InlineData(true, "pass", "PASS", "its CLI ended with an error after the report was written")]
    public void Undelivered_SaysWhatIsMissing_When_ARunDidNotDeliver(bool hasReport, string written, string? chosen, string expected)
    {
        // Arrange
        var step = Step("CHANGES", "PASS");

        // Act
        var sut = StepDiagnostics.Undelivered(step, hasReport, written, chosen);

        // Assert
        Assert.Equal(expected, sut);
    }

    [Fact]
    public void ReadReceipt_ReturnsTheReport_When_TheReceiptIsComplete()
    {
        // Arrange
        var receipt = Path.Combine(_folder, "code.receipt.json");
        File.WriteAllText(receipt, """{"Id":"code","Outcome":"PASS","Text":"Looks right."}""");

        // Act
        var sut = StepRunner.ReadReceipt(receipt);

        // Assert
        Assert.Equal(new MemberReport("code", "PASS", "Looks right."), sut);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"Id":"code","Text":"Looks right."}""")]
    [InlineData("""{"Id":"","Outcome":"PASS","Text":"Looks right."}""")]
    [InlineData("null")]
    [InlineData("not json")]
    public void ReadReceipt_ReturnsNull_When_TheReceiptLacksTheMemberOrItsOutcome(string content)
    {
        // Arrange
        var receipt = Path.Combine(_folder, "code.receipt.json");
        File.WriteAllText(receipt, content);

        // Act
        var sut = StepRunner.ReadReceipt(receipt);

        // Assert
        Assert.Null(sut);
    }

    [Fact]
    public void ReadReceipt_ReturnsNull_When_ThereIsNoReceipt()
    {
        // Arrange
        var receipt = Path.Combine(_folder, "absent.receipt.json");

        // Act
        var sut = StepRunner.ReadReceipt(receipt);

        // Assert
        Assert.Null(sut);
    }

    [Fact]
    public void RunnerLease_SaysAnotherRunnerHasTheCard_When_TheLeaseIsHeld()
    {
        // Arrange
        using var held = CardStore.RunnerLease(_folder);

        // Act
        var error = Record.Exception(() => CardStore.RunnerLease(_folder));

        // Assert
        Assert.Equal("Another runner is working on this card. Stop it first.", Assert.IsType<InvalidOperationException>(error).Message);
    }

    [Fact]
    public void RunnerLease_CanBeTakenAgain_When_TheFirstRunnerReleasedIt()
    {
        // Arrange
        CardStore.RunnerLease(_folder).Dispose();

        // Act
        using var sut = CardStore.RunnerLease(_folder);

        // Assert
        Assert.True(sut.CanWrite);
    }

    [Theory]
    [InlineData("ABC-123")]
    [InlineData("  owner/repo#42  ")]
    [InlineData("https://dev.azure.com/org/project/_workitems/edit/9912")]
    [InlineData("https://example.atlassian.net/browse/ABC-123?focus=1")]
    public void Reference_KeepsTheTrimmedText_When_ItIsAKeyOrUrl(string value)
    {
        // Arrange
        var expected = value.Trim();

        // Act
        var sut = Kugg.Domain.Cards.Cards.Reference(value);

        // Assert
        Assert.Equal(expected, sut);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Reference_IsNull_When_NoneIsGiven(string? value)
    {
        // Arrange

        // Act
        var sut = Kugg.Domain.Cards.Cards.Reference(value);

        // Assert
        Assert.Null(sut);
    }

    [Theory]
    [InlineData("ABC-1 & del /q *")]
    [InlineData("ABC-1|more")]
    [InlineData("%PATH%")]
    [InlineData("$(whoami)")]
    [InlineData("`id`")]
    [InlineData("ABC-1\nABC-2")]
    [InlineData("\"quoted\"")]
    [InlineData("two words")]
    public void Reference_Throws_When_AShellCouldReadItAsACommand(string value)
    {
        // Arrange

        // Act
        var error = Record.Exception(() => Kugg.Domain.Cards.Cards.Reference(value));

        // Assert
        Assert.IsType<InvalidDataException>(error);
    }

    [Fact]
    public void Reference_Throws_When_ItIsLongerThanTheLimit()
    {
        // Arrange
        var value = new string('a', 201);

        // Act
        var error = Record.Exception(() => Kugg.Domain.Cards.Cards.Reference(value));

        // Assert
        Assert.IsType<InvalidDataException>(error);
    }

    private static readonly DateTimeOffset Seen = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);

    private BoardDefinition Definition(string? resume = null, string? questionColumn = null) => new()
    {
        Board = new("sample", "Sample", "review", [], BoardDefinition.DefaultMaxVisits, null, ResumeAfterQuestion: resume, QuestionColumn: questionColumn),
        Steps = [],
        Folder = _folder,
        ReadSource = path => BoardDefinition.ReadText(BoardDefinition.Resolve(_folder, path)),
    };

    private static StepDefinition ApprovalStep(string? question) => new()
    {
        Id = "spec",
        Name = "Specification",
        Routes = [new() { Outcome = "OWNER_APPROVAL_REQUIRED", To = "build", Approval = new() { Mode = "always", Question = question, OnRework = "spec" } }],
    };

    [Fact]
    public void FollowRoute_PutsTheApprovalQuestionFirst_AndTheChosenReportsBelow_When_TheApprovalHasAFixedQuestion()
    {
        // Arrange
        var job = Card("spec", 2, Seen);
        var step = ApprovalStep("May the builder implement this specification?");
        var (outcome, message) = Workflow.Decide(step,
            [new("spec-writer", "OWNER_APPROVAL_REQUIRED", "Check AC-3 before you approve."), new("helper", "OWNER_APPROVAL_REQUIRED", "The scope is small.")]);

        // Act
        Workflow.FollowRoute(job, new(Definition(), "sample", new HashSet<string>()), step, new(outcome, message));

        // Assert
        Assert.Equal(Stage.NeedsHuman, job.Stage);
        Assert.StartsWith("May the builder implement this specification?\n", job.Note);
        Assert.Contains("Check AC-3 before you approve.", job.Note);
        Assert.Contains("The scope is small.", job.Note);
    }

    [Fact]
    public void FollowRoute_KeepsTheApprovalQuestionAlone_When_NoReportHasText()
    {
        // Arrange
        var job = Card("spec", 2, Seen);
        var step = ApprovalStep("May the builder implement this specification?");

        // Act
        Workflow.FollowRoute(job, new(Definition(), "sample", new HashSet<string>()), step, new("OWNER_APPROVAL_REQUIRED", "  "));

        // Assert
        Assert.Equal("May the builder implement this specification?", job.Note);
    }

    [Fact]
    public void WaitingStateOwnsQuestionsWithoutChangingWhereAnswersGo()
    {
        var board = new BoardLayout("orchard", "Orchard", "sort",
            [new() { Name = "Fruit", Steps = ["sort"] }, new() { Name = "Decisions", States = ["needs-human"] }],
            BoardDefinition.DefaultMaxVisits, null, QuestionColumn: "Fruit");
        var step = new StepDefinition { Id = "sort", Name = "Sort", QuestionColumn = "Fruit", ResumeAfterQuestion = "pack" };
        Assert.Equal("Decisions", step.WaitingColumn(board));
        Assert.Equal("pack", step.ResumeTarget(board));
        Assert.Equal("Fruit", step.WaitingColumn(board with { Columns = [board.Columns[0]] }));
    }

    [Theory]
    [InlineData(null, null, "review")]
    [InlineData("intake", null, "intake")]
    [InlineData("intake", "@current", "review")]
    [InlineData("intake", "build", "build")]
    public void QuestionWaitsForAHumanAndRecordsWhereTheAnswerBelongs(string? boardResume, string? stepResume, string expected)
    {
        var job = Card("review", 5, Seen);
        var step = Step("PASS");
        step.ResumeAfterQuestion = stepResume;
        step.QuestionColumn = stepResume == null ? null : "Review queue";
        Workflow.FollowRoute(job, new(Definition(boardResume, "Team questions"), "sample", new HashSet<string>()), step, new(BoardDefinition.Ask, "Which scope?"));
        Assert.Equal(stepResume == null ? "Team questions" : "Review queue", job.Progress.QuestionColumn);
        Assert.Equal((Stage.NeedsHuman, "review", expected, "Which scope?"),
            (job.Stage, job.Progress.PausedAt, job.Progress.Destination, job.Note));
    }

    [Fact]
    public void FollowRoute_NamesTheStep_When_AnAgentAsksWithABlankReport()
    {
        // Arrange
        var job = Card("review", 5, Seen);
        var step = Step("PASS");
        var (outcome, message) = Workflow.Decide(step, [new("acceptance", BoardDefinition.Ask, " \n\t ")]);

        // Act
        Workflow.FollowRoute(job, new(Definition(), "sample", new HashSet<string>()), step, new(outcome, message));

        // Assert
        Assert.Equal(Stage.NeedsHuman, job.Stage);
        Assert.False(string.IsNullOrWhiteSpace(job.Note));
        Assert.Contains("Review", job.Note);
    }

    [Fact]
    public void Available_KeepsTheWaitingActions_AndAddsStop_When_OnlyAConsultationRunsOnAWaitingCard()
    {
        // Arrange
        var job = Card(Stage.NeedsHuman, 3, Seen);
        job.Workflow!.Destination = "build";
        job.Workflow.Rework = "spec";
        job.Running["consult-architect"] = Seen;

        // Act
        var waiting = CardAction.Available(job, live: false);
        var consulting = CardAction.Available(job, live: true);

        // Assert
        Assert.Equal(["answer", "rework", "consult", "cancel"], waiting.Select(a => a.Id));
        Assert.Equal([.. waiting.Select(a => a.Id), "stop"], consulting.Select(a => a.Id));
    }

    [Fact]
    public void Available_IsOnlyStop_When_AStepRunsOnTheCard()
    {
        // Arrange
        var job = Card("build", 4, Seen);
        job.Running["builder"] = Seen;

        // Act
        var sut = CardAction.Available(job, live: true);

        // Assert
        Assert.Equal(["stop"], sut.Select(a => a.Id));
    }

    private static Card Card(string stage, int visit, DateTimeOffset updated) => new()
    {
        Id = "001-card",
        Title = "Card",
        Branch = "workspace/sample/001-card",
        Base = "main",
        Stage = stage,
        Updated = updated,
        Workflow = new() { Workspace = "sample", Visit = visit },
    };

    [Theory]
    [InlineData("needs-human", 3, true)]
    [InlineData("needs-human", 4, false)]
    [InlineData("build", 3, false)]
    public void Matches_ComparesTheVisit_AndThatTheCardStillWaits_When_TheCallerSawItWaiting(string stage, int visit, bool expected)
    {
        // Arrange
        var job = Card(stage, visit, Seen);
        var sut = new CardGuard(3, InterruptedAt: null);

        // Act
        var matches = sut.Matches(job);

        // Assert
        Assert.Equal(expected, matches);
    }

    [Theory]
    [InlineData("build", 3, 0, true)]
    [InlineData("failed", 3, 0, true)]
    [InlineData("build", 4, 0, false)]
    [InlineData("build", 3, 1, false)]
    [InlineData("needs-human", 3, 0, false)]
    public void Matches_ComparesTheVisit_AndTheLastChange_When_TheCallerSawItInterrupted(string stage, int visit, int secondsLater, bool expected)
    {
        // Arrange
        var job = Card(stage, visit, Seen.AddSeconds(secondsLater));
        var sut = new CardGuard(3, Seen);

        // Act
        var matches = sut.Matches(job);

        // Assert
        Assert.Equal(expected, matches);
    }

    [Fact]
    public void Matches_IsFalse_When_TheCardHasNoWorkflow()
    {
        // Arrange
        var job = Card("needs-human", 3, Seen);
        job.Workflow = null;
        var sut = new CardGuard(3, InterruptedAt: null);

        // Act
        var matches = sut.Matches(job);

        // Assert
        Assert.False(matches);
    }

    [Theory]
    [InlineData(null, false, null, "resume")]
    [InlineData("Yes.", false, null, "answer")]
    [InlineData("Shorter.", true, null, "rework")]
    [InlineData(null, false, "Skip the slow test.", "instructions")]
    public void CardAction_IsWhatTheRequestCarries_When_AnAnswerOrInstructionsAreGiven(string? answer, bool rework, string? instructions, string expected)
    {
        // Arrange
        var sut = new WorkflowRequest("sample", "sample", "001-card") { Answer = answer, Rework = rework, Instructions = instructions };

        // Act
        var action = sut.CardAction;

        // Assert
        Assert.Equal(expected, action.Id);
    }

    [Theory]
    [InlineData("merged", 0)]
    [InlineData("done", 0)]
    [InlineData("needs-human", 2)]
    [InlineData("failed", 1)]
    [InlineData("rejected", 1)]
    [InlineData("build", 1)]
    public void ExitCode_SaysHowTheCardWasLeft_When_TheRunnerReturns(string stage, int expected)
    {
        // Arrange

        // Act
        var sut = Kugg.Domain.Cards.Cards.ExitCode(stage);

        // Assert
        Assert.Equal(expected, sut);
    }

    private static AgentAttempt Attempt(int exit, string status, bool hasReport, string? outcome) =>
        new(new StepRun { Step = "code", Status = status }, exit, "logs/1-code", hasReport, outcome ?? "", outcome);

    [Theory]
    [InlineData(0, true, "PASS", "PASS")]
    [InlineData(0, false, "PASS", null)]
    [InlineData(0, true, null, null)]
    [InlineData(1, true, "PASS", null)]
    public void Delivered_IsTheOutcome_When_TheCliEndedWell_WithAReportAndAnOutcome(int exit, bool hasReport, string? outcome, string? expected)
    {
        // Arrange
        var sut = Attempt(exit, exit == 0 ? "done" : "error", hasReport, outcome);

        // Act
        var delivered = sut.Delivered;

        // Assert
        Assert.Equal(expected, delivered);
    }

    [Theory]
    [InlineData(0, "done", true)]
    [InlineData(-1, "stalled", true)]
    [InlineData(-1, "looping", true)]
    [InlineData(-1, "timeout", false)]
    [InlineData(1, "error", false)]
    public void CanStillDeliver_IsTrue_When_TheRunFinishedWithoutDelivering_OrTheRunnerStoppedIt(int exit, string status, bool expected)
    {
        // Arrange
        var sut = Attempt(exit, status, hasReport: false, outcome: null);

        // Act
        var retryable = sut.CanStillDeliver;

        // Assert
        Assert.Equal(expected, retryable);
    }

    [Theory]
    [InlineData("PASS", "PASS")]
    [InlineData("pass", "PASS")]
    [InlineData("ask", "ASK")]
    [InlineData("LGTM", null)]
    [InlineData("", null)]
    public void Chosen_IsTheDeclaredOutcome_When_TheStepOffersAChoice(string written, string? expected)
    {
        // Arrange
        var step = Step("CHANGES", "PASS");

        // Act
        var sut = StepRunner.Chosen(step, written);

        // Assert
        Assert.Equal(expected, sut);
    }

    [Theory]
    [InlineData("", "completed")]
    [InlineData("LGTM", null)]
    [InlineData("FAIL", null)]
    [InlineData("COMPLETED", "completed")]
    [InlineData("ask", "ASK")]
    public void Chosen_NeedsNoChoice_When_TheStepHasOneAutomaticExit(string written, string? expected)
    {
        // Arrange
        var step = Step(BoardDefinition.Completed);

        // Act
        var sut = StepRunner.Chosen(step, written);

        // Assert
        Assert.Equal(expected, sut);
    }

    [Fact]
    public void Chosen_IsTheStepsOwnRoute_When_TheStepDeclaresAsk()
    {
        // Arrange
        var step = Step("PASS", "Ask");

        // Act
        var sut = StepRunner.Chosen(step, "ASK");

        // Assert
        Assert.Equal("Ask", sut);
    }

    [Fact]
    public void MissingModels_SkipsAModelTheCliTurnedDown_When_WithinADay()
    {
        // Arrange
        var models = new List<string?> { "opus-test", "claude-opus-test", "automatic" };
        var now = DateTimeOffset.UtcNow;
        var folder = Directory.CreateTempSubdirectory("models-").FullName;
        var sut = new MissingModels(Path.Combine(folder, "missing-models.json"));
        try
        {
            sut.Remember("copilot-test", "opus-test", now);
            sut.Remember("copilot-test", "claude-opus-test", now);
            sut.Remember("copilot-test", "automatic", now);

            // Act
            var later = sut.FirstToTry("copilot-test", models, now.AddHours(10));
            var otherCli = sut.FirstToTry("claude-test", models, now.AddHours(10));
            var expired = sut.FirstToTry("copilot-test", models, now.AddDays(2));

            // Assert
            Assert.Equal(2, later);
            Assert.Equal(0, otherCli);
            Assert.Equal(0, expired);
            Assert.Contains("copilot-test|opus-test", File.ReadAllText(sut.Store));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"type":"error","error":{"code":"model_not_found"}}""", true)]
    [InlineData("Unknown model: opus-9", true)]
    [InlineData("The model opus-9 does not exist or you do not have access to it.", true)]
    [InlineData("error: model 'opus-9' is not available", true)]
    [InlineData("rate limit reached", false)]
    [InlineData("", false)]
    [InlineData("{\"type\":\"turn.failed\",\"error\":{\"message\":\"The 'opus' model is not supported when using Codex with a ChatGPT account.\"}}", true)]
    [InlineData("Model metadata for `opus` not found. Defaulting to fallback metadata", true)]
    public void NamesMissingModel_ReadsTheCliOutput_When_ARunDidNotStart(string diagnostics, bool expected)
    {
        // Arrange

        // Act
        var sut = StepDiagnostics.NamesMissingModel(diagnostics);

        // Assert
        Assert.Equal(expected, sut);
    }

    [Theory]
    [InlineData(null, "sample")]
    [InlineData("neighbor", "neighbor")]
    public void Board_IsWhereTheCardIsNow_When_ItStayedOrMoved(string? current, string expected)
    {
        // Arrange
        var sut = new WorkflowProgress { Workspace = "sample", CurrentWorkspace = current };

        // Act
        var board = sut.Board;

        // Assert
        Assert.Equal(expected, board);
    }

    [Fact]
    public void ConfigFile_FallsBackToTheSnapshot_When_TheWorkspaceHasNone()
    {
        // Arrange
        var snapshot = Path.Combine(_folder, "snapshot");

        // Act
        var sut = CardRepository.SettingsFile(CardStore.Runtime(_folder, "sample"), "sample", snapshot);

        // Assert
        Assert.Equal(Path.Combine(snapshot, "config.md"), sut);
    }

    [Fact]
    public void Progress_Throws_When_TheCardHasNoWorkflow()
    {
        // Arrange
        var sut = Card("build", 1, Seen);
        sut.Workflow = null;

        // Act
        var error = Record.Exception(() => sut.Progress);

        // Assert
        Assert.Equal("Missing workflow state.", Assert.IsType<InvalidOperationException>(error).Message);
    }

    [Fact]
    public void Serialize_LeavesOutTheComputedAccessors_When_ACardIsWrittenToTheBoard()
    {
        // Arrange
        var sut = Card("build", 1, Seen);

        // Act
        var json = System.Text.Json.JsonSerializer.Serialize(sut, BoardJson.Options);

        // Assert
        Assert.DoesNotContain("\"progress\"", json);
        Assert.DoesNotContain("\"board\"", json);
        Assert.Contains("\"workspace\": \"sample\"", json);
    }

    [Fact]
    public async Task MissingDiffBasePreservesTheDeliveredOutcome()
    {
        var (runner, store) = await InterruptedShipmentAsync();
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var card = store.Board.Find(CardId)!;
        await new CardWorktrees(store, git).AttachAsync(card, token);
        var visit = Directory.CreateDirectory(Path.Combine(store.JobDirectory(CardId), "visit-1")).FullName;
        File.WriteAllText(Path.Combine(visit, "courier.receipt.json"), """{"Id":"courier","Outcome":"SENT","Text":"Confirmed."}""");
        Assert.True((await git.RunAsync(store.Root, "branch -m main renamed", token)).Succeeded);
        var left = await Run(runner);
        Assert.Equal("done", left.Stage);
        Assert.True(left.DiffUnavailable);
        Assert.Contains(left.Events, e => e.Text.Contains("Diff unavailable"));
    }
    [Fact]
    public async Task RestartFinishesPendingCleanupWithoutRepeatingDelivery()
    {
        var (runner, store) = await InterruptedShipmentAsync();
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var card = store.Board.Find(CardId)!;
        var work = new CardWorktrees(store, git);
        var tree = await work.AttachAsync(card, token);
        store.Board.UpdateJob(CardId, c => { c.Stage = "done"; c.Ended = DateTimeOffset.UtcNow; c.CleanupPending = true; });
        var result = await Run(runner);
        Assert.Equal("done", result.Stage);
        Assert.False(result.CleanupPending);
        Assert.False((await Run(runner)).CleanupPending);
        Assert.False(Directory.Exists(tree));
    }

    [Fact]
    public async Task CustomSuccessStateCanFinishAndSkipCheckoutSync()
    {
        var (runner, store) = await InterruptedShipmentAsync("published", custom: true);
        var visit = Directory.CreateDirectory(Path.Combine(store.JobDirectory(CardId), "visit-1")).FullName;
        File.WriteAllText(Path.Combine(visit, "courier.receipt.json"), """{"Id":"courier","Outcome":"SENT","Text":"Confirmed."}""");
        var result = await Run(runner);
        Assert.Equal("published", result.Stage);
        Assert.NotNull(result.Ended);
        Assert.True(result.Successful);
        Assert.Equal("none", result.SyncCheckoutOn);
        Assert.DoesNotContain(result.Events, e => e.Text.StartsWith("Checkout sync"));
    }

    private const string CardId = "001-card";

    /// <summary>A snapshot with one member whose receipt survived a restart.</summary>
    private async Task<(CardRunner Runner, BoardRuntime Store)> InterruptedShipmentAsync(string terminal = "done", string? syncOn = null, bool custom = false)
    {
        var repo = Directory.CreateDirectory(Path.Combine(_folder, "repo")).FullName;
        var git = new GitCli(new ProcessRunner());
        foreach (var arguments in new[] { "init -q -b main", "config user.email factory@example.com", "config user.name factory", "commit -q --allow-empty -m init" })
            Assert.True((await git.RunAsync(repo, arguments, TestContext.Current.CancellationToken)).Succeeded, arguments);
        var workspace = TestWorkspace.Join(repo);
        var folder = TestWorkspace.CreateEmptyBoard(repo, workspace, "sample");
        if (syncOn != null)
            File.WriteAllText(Path.Combine(folder, "config.md"), $"## Settings\n- syncCheckoutOn: {syncOn}\n");
        File.WriteAllText(Path.Combine(folder, "board.yaml"), $$"""
            id: sample
            name: Parcels
            start: shipment
            columns:
              - name: Parcels
                steps: [./steps/shipment.yaml]
              - name: Waiting
                states: [needs-human, failed, stopped]
              - name: Delivered
                states: [{{terminal}}]
            """);
        File.WriteAllText(Path.Combine(folder, "steps", "shipment.yaml"), $$"""
            id: shipment
            name: Dispatch
            agents:
              - id: courier
                instructions: ./instructions/work.md
            routes:
              - outcome: SENT
                when: The parcel arrived.
                measurement: { result: neutral, delivery: delivered }
                to: {{terminal}}
              - outcome: HOLD
                when: Address unknown.
                to: shipment
                approval: { mode: always }
            """);
        if (custom) File.AppendAllText(Path.Combine(folder, "board.yaml"), "\nsuccessfulStates: [published]\nsyncCheckoutOn: none\n");
        var store = new BoardRuntime(repo, Path.Combine(_folder, "state"), Path.Combine(_folder, "config.md"));
        var version = BoardVersions.Save(repo, "sample");
        Directory.CreateDirectory(store.JobDirectory(CardId));
        var job = new Card
        {
            BoardVersions = { ["sample"] = version },
            Repo = repo,
            Id = CardId,
            Title = "Card",
            Branch = "workspace/sample/001-card",
            Base = "main",
            Worktree = Path.Combine(_folder, "wt"),
            Stage = "shipment",
            Workflow = new() { Workspace = "sample", Visit = 1, VisitLimit = 50, Activities = new() { ["courier"] = Verdict.Pending } },
        };
        store.Board.Update(board => board.Jobs.Add(job));
        return (new CardRunner(store, new NoAgent(), new ProcessRunner(), _ => { }, TimeSpan.FromMinutes(1)), store);
    }

    private static Task<Card> Run(CardRunner runner, string? answer = null) =>
        runner.RunWorkflowAsync(new WorkflowRequest("sample", "sample", CardId) { Answer = answer }, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData("done", true)]
    [InlineData("merged", false)]
    public async Task OnlyAnActualLocalMergeOfTheCardTipIsRecorded(string terminal, bool mergedCard)
    {
        var token = TestContext.Current.CancellationToken;
        using var sample = await SampleRepository.CreateAsync(("gather", "done"));
        var id = await Cards.CreateAsync(new(sample.Repo, "sample", "Gather leaves") { Tool = "claude", Source = ColumnTrigger.Mcp }, token);
        var git = new GitCli(new ProcessRunner());
        var worktrees = new CardWorktrees(sample.Store, git);
        var card = sample.Card(id);
        var tree = await worktrees.AttachAsync(card, token);
        Assert.True((await git.RunAsync(tree, "commit --allow-empty -m leaves", token)).Succeeded);
        var topic = mergedCard ? card.Branch : "unrelated";
        if (!mergedCard)
            foreach (var command in new[] { "switch -c unrelated", "commit --allow-empty -m rain", "switch main" })
                Assert.True((await git.RunAsync(sample.Repo, command, token)).Succeeded, command);
        Assert.True((await git.RunAsync(sample.Repo, $"merge --no-ff {topic} -m delivery", token)).Succeeded);
        var head = (await git.RunAsync(sample.Repo, "rev-parse HEAD", token)).Output.Trim();
        card = sample.Store.Board.UpdateJob(id, job =>
        {
            job.Stage = terminal;
            job.Ended = DateTimeOffset.UtcNow;
        });

        var released = await worktrees.ReleaseAsync(card, remote: false);

        Assert.Equal(mergedCard ? head : null, released.MergeCommit);
        Assert.False(Directory.Exists(tree));
    }

    [Theory]
    [InlineData("merged", null, true)]
    [InlineData("done", null, false)]
    [InlineData("done", "done", true)]
    public async Task RecoveredDeliveryReceiptSyncsPersonalTargetOnlyAtConfiguredTerminalState(
        string terminal, string? syncOn, bool sync)
    {
        var (runner, store) = await InterruptedShipmentAsync(terminal, syncOn);
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        foreach (var command in new[] { "clone --bare . .git/origin.git", "remote add origin .git/origin.git",
            "fetch origin", "branch --set-upstream-to origin/main", "switch -c incoming", "commit --allow-empty -m delivered",
            "push origin HEAD:main", "switch main" })
            Assert.True((await git.RunAsync(store.Root, command, token)).Succeeded, command);
        store.Board.UpdateJob(CardId, card =>
        {
            card.StartedBy = "factory";
            card.Repo = RepoAddress.Of(store.Root);
        });
        var visit = Directory.CreateDirectory(Path.Combine(store.JobDirectory(CardId), "visit-1")).FullName;
        File.WriteAllText(Path.Combine(visit, "courier.receipt.json"), """{"Id":"courier","Outcome":"SENT","Text":"Confirmed."}""");
        var target = (await git.RunAsync(store.Root, "rev-parse incoming", token)).Output;
        var original = (await git.RunAsync(store.Root, "rev-parse HEAD", token)).Output;
        Assert.NotEqual(target, original);

        var finished = await Run(runner);

        Assert.Equal(terminal, finished.Stage);
        Assert.Null(finished.MergeCommit);
        Assert.Equal(sync, finished.Events.Any(entry => entry.Text.Contains("Personal checkout updated")));
        Assert.Equal(sync ? target : original, (await git.RunAsync(store.Root, "rev-parse HEAD", token)).Output);
    }

    [Fact]
    public async Task FailureIsSavedBeforeTheDiagnosticSinkCanThrow()
    {
        var (_, store) = await InterruptedShipmentAsync();
        var runner = new CardRunner(store, new NoAgent(), new ProcessRunner(),
            _ => throw new IOException("Log unavailable"), TimeSpan.FromMinutes(1));
        var exception = await Assert.ThrowsAsync<IOException>(() => Run(runner));
        Assert.Equal("Log unavailable", exception.Message);
        var saved = store.Board.Find(CardId)!;
        Assert.Equal(Stage.Failed, saved.Stage);
        Assert.Equal("shipment", saved.FailedAt);
        Assert.NotEmpty(saved.Note!);
        Assert.DoesNotContain("Log unavailable", saved.Note);
        Assert.Null(saved.Owner);
    }

    [Fact]
    public async Task FollowRoute_KeepsTheAgentsQuestion_When_AStepWithAnAgentWaits()
    {
        // Arrange
        var (runner, store) = await InterruptedShipmentAsync();
        var visit = Directory.CreateDirectory(Path.Combine(store.JobDirectory(CardId), "visit-1")).FullName;
        File.WriteAllText(Path.Combine(visit, "courier.receipt.json"), """{"Id":"courier","Outcome":"HOLD","Text":"Where should I send it?"}""");

        // Act
        var sut = await Run(runner);

        // Assert
        Assert.True(sut.Stage == Stage.NeedsHuman, sut.Note);
        Assert.Equal("Where should I send it?", sut.Note);
    }

    private StepDefinition ReviewWithModels(string? stepModels = null, string? securityModels = null)
    {
        BoardInstaller.Create(_folder, "models");
        var folder = BoardFolders.DirectoryFor(_folder, "models");
        // The template names models per member; start from none so each level below is the only one set.
        TestBoards.ClearModelsAndSkills(folder, "review");
        var review = Path.Combine(folder, "steps", "review.yaml");
        var text = File.ReadAllText(review).ReplaceLineEndings("\n");
        if (stepModels != null) text = text.Replace("execution: parallel\n", $"execution: parallel\nmodels: {stepModels}\n");
        const string security = "    skill: review/security-review\n";
        text = text.Replace(security, security + $"    models: {securityModels ?? "[model-a]"}\n");
        const string code = "    skill: review/design-review\n";
        text = text.Replace(code, code + "    models: [model-b]\n");
        File.WriteAllText(review, text);
        return BoardDefinition.Load(folder).Steps["review"];
    }

    private static string? ModelOf(StepDefinition step, string member) =>
        MemberHarness.Plan(step, step.Agents.Single(a => a.Id == member), "claude", "claude", "model-start", null, null, null).Models[0];

    [Fact]
    public void ModelsFor_StartsEachReviewerOnItsOwnModel_When_TheMembersNameDifferentModels()
    {
        // Arrange
        var step = ReviewWithModels();

        // Act
        var sut = (Security: ModelOf(step, "security"), Code: ModelOf(step, "code"));

        // Assert
        Assert.Equal(("model-a", "model-b"), sut);
    }

    [Fact]
    public void ModelsFor_PrefersTheMember_ThenTheStep_ThenTheStartingModel()
    {
        // Arrange
        var withStep = ReviewWithModels(stepModels: "[model-s]", securityModels: "[model-m, model-n]");

        // Act
        var security = MemberHarness.Plan(withStep, withStep.Agents.Single(a => a.Id == "security"), "claude", "claude", "model-start", null, null, null).Models;
        var code = ModelOf(withStep, "code");
        var test = ModelOf(withStep, "test");
        var folder = BoardFolders.DirectoryFor(_folder, "models");
        var review = Path.Combine(folder, "steps", "review.yaml");
        File.WriteAllText(review, File.ReadAllText(review).Replace("models: [model-s]\n", ""));
        var bare = ModelOf(BoardDefinition.Load(folder).Steps["review"], "test");

        // Assert
        Assert.Equal(["model-m", "model-n"], security);
        Assert.Equal("model-b", code);
        Assert.Equal("model-s", test);
        Assert.Equal("model-start", bare);
    }
}
