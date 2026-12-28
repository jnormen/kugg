using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.CardExecution;
using Kugg.Infrastructure.Home;

namespace Kugg.UnitTests.Features.Actions;

public sealed class GitHubFactoryTests : IDisposable
{
    private readonly string _repo = TestWorkspace.NewCheckout("github-board-");
    public void Dispose() => TestWorkspace.DeleteCheckout(_repo);

    [Fact]
    public void OnlyOneAutomaticRepairBeforeAnOwnerDecision()
    {
        BoardInstaller.Create(_repo, "orchard", "github-factory");
        var board = BoardDefinition.Load(BoardFolders.DirectoryFor(_repo, "orchard"));
        Check(true, "FAILED", 1, "build");
        Check(true, "FAILED", 2, Stage.NeedsHuman);
        Check(false, "FAILED", 1, Stage.NeedsHuman);
        Check(true, "UNKNOWN", 1, Stage.NeedsHuman);
        Check(true, "PENDING", 2, "pr");

        void Check(bool auto, string outcome, int builds, string expected)
        {
            var card = new Card { Id = "001", Title = "Summary", Base = "main", Branch = "topic",
                Workflow = new() { Workspace = board.Board.Id }, AutoBuild = auto, QualityEvents = [] };
            var scope = new RouteScope(board, board.Board.Id, new HashSet<string>());
            for (int i = 0; i < builds; i++)
            {
                if (i > 0) Workflow.FollowRoute(card, scope, board.Steps["pr"], new("FAILED", "first failure"));
                Assert.NotEqual(Stage.NeedsHuman, card.Stage);
                Workflow.FollowRoute(card, scope, board.Steps["build"], new("PASS", "checked"));
            }
            Workflow.FollowRoute(card, scope, board.Steps["pr"], new(outcome, "check evidence"));
            Assert.Equal(expected, card.Stage);
            if (expected == Stage.NeedsHuman)
            {
                Assert.Equal(outcome == "FAILED" ? "build" : "pr", card.Progress.Destination);
                Assert.Contains("check evidence", card.Note);
            }
        }
    }

    [Fact]
    public void AMovedTargetGoesBackToBuildOnceBeforeAnOwnerDecision()
    {
        // Arrange
        BoardInstaller.Create(_repo, "orchard", "github-factory");
        var sut = BoardDefinition.Load(BoardFolders.DirectoryFor(_repo, "orchard"));
        var card = new Card { Id = "001", Title = "Summary", Base = "main", Branch = "topic",
            Workflow = new() { Workspace = sut.Board.Id }, Stage = "spec", AutoBuild = true, QualityEvents = [] };
        var scope = new RouteScope(sut, sut.Board.Id, new HashSet<string>());
        void Follow(string outcome) => Workflow.FollowRoute(card, scope, sut.Steps[card.Stage], new(outcome, "Evidence"));
        void Stale()
        {
            foreach (var outcome in new[] { "PASS", "PASSED", "PASS", "PASS", "STALE" }) Follow(outcome);
        }
        Follow("READY_TO_BUILD");

        // Act
        Stale();
        var first = card.Stage;
        Stale();

        // Assert
        Assert.Equal("build", first);
        Assert.Equal(Stage.NeedsHuman, card.Stage);
        Assert.Equal("build", card.Progress.Destination);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("    - outcome: STALE\n      when: Moved.\n      to: build\n", null)]
    [InlineData("    - outcome: STALE\n      to: build\n", "Invalid outcome description")]
    [InlineData("    - outcome: OTHER\n      when: Moved.\n      to: build\n", "needs these routes")]
    public void AMergeStepNeedsOnlyItsCompletedRoute(string more, string? refused)
    {
        // Arrange: the merge step as boards had it, and with one more route.
        BoardInstaller.Create(_repo, "orchard", "github-factory");
        var folder = BoardFolders.DirectoryFor(_repo, "orchard");
        var file = Directory.EnumerateFiles(folder, "*.yaml", SearchOption.AllDirectories).Single(f => File.ReadAllText(f).Contains("action: github-merge-change"));
        var yaml = File.ReadAllText(file).ReplaceLineEndings("\n");
        var indent = System.Text.RegularExpressions.Regex.Match(yaml, "\n( *)- outcome: completed").Groups[1].Value;
        var from = yaml.IndexOf(indent + "- outcome: completed", StringComparison.Ordinal);
        var step = yaml.IndexOf("\n---", from, StringComparison.Ordinal) is var end and > 0 ? yaml[end..] : "\n";
        File.WriteAllText(file, yaml[..from] + $"{indent}- outcome: completed\n{indent}  to: watch\n" + more.Replace("    ", indent) .TrimEnd('\n') + step);

        // Act
        var sut = Record.Exception(() => BoardDefinition.Load(folder));

        // Assert
        if (refused == null) Assert.Null(sut);
        else Assert.Contains(refused, Assert.IsType<InvalidDataException>(sut).Message);
    }

    [Fact]
    public void ParallelReportsFeedOneIndependentDecisionPerRevisionEvenWithFrontendAndRework()
    {
        File.WriteAllText(Path.Combine(_repo, "package.json"), """{ "dependencies": { "react": "19.0.0" } }""");
        BoardInstaller.Create(_repo, "orchard", "github-factory");
        var board = BoardDefinition.Load(BoardFolders.DirectoryFor(_repo, "orchard"));
        TestBoards.AssertDeliveryFlow(board, watch: true);
        var steps = board.Steps;
        Assert.Contains("UNCLEAR", steps["specialists"].Routes.Select(r => r.Outcome));
        Assert.Equal("origin", steps["build"].Publication);
        Assert.Equal("github-open-checked-change", steps["pr"].Agents.Single().Action);
        var unknown = steps["pr"].Routes.Single(r => r.Outcome == "UNKNOWN");
        Assert.Equal("always", unknown.Approval?.Mode);
        Assert.Equal("pr", unknown.To);
        Assert.Equal("pr", steps["review"].Routes.Single(r => r.Outcome == "CI_PENDING").To);
        Assert.DoesNotContain(steps["review"].Routes, r => r.Outcome == "WAITING");
        Assert.Equal(1, steps["build"].MaxReworkAttempts);
        Assert.Equal("github-merge-change", steps["merge"].Agents.Single().Action);
        Assert.Equal(["result:Pull request", "result:Decision", "result:Build evidence"], steps["merge"].Inputs);
        var card = new Card { Id = "001", Title = "Summary", Base = "main", Branch = "topic",
            Workflow = new() { Workspace = board.Board.Id }, Stage = board.EntryStep("mcp"), AutoBuild = true, QualityEvents = [] };
        var calls = 0;
        void Follow(string id, string outcome)
        {
            Assert.Equal(id, card.Stage);
            var step = steps[id];
            Assert.False(step.Disabled);
            calls += step.Agents.Count(member => member.Action == null);
            var decision = Workflow.Decide(step, step.Agents.Select(member =>
                new MemberReport(member.Id, outcome, "Evidence")).ToList());
            Workflow.FollowRoute(card, new(board, board.Board.Id, new HashSet<string>()), step, decision);
        }
        Follow("spec", "READY_TO_BUILD");
        Follow("build", "PASS");
        Follow("pr", "FAILED");
        Follow("build", "FAIL");
        void ResumeBuild()
        {
            Assert.Equal(Stage.NeedsHuman, card.Stage);
            Assert.Equal("build", card.Progress.Destination);
            Workflow.Enter(card, board, board.Board.Id, card.Progress.Destination!);
        }
        ResumeBuild();
        Follow("build", "ASK");
        ResumeBuild();
        foreach (var verdict in new[] { "CHANGES", "PASS" })
        {
            Follow("build", "PASS");
            Follow("pr", "PENDING");
            Assert.True(card.Progress.NotBefore > DateTimeOffset.UtcNow);
            Follow("pr", "PASSED");
            Assert.Null(card.Progress.NotBefore);
            Follow("specialists", verdict);
            if (verdict == "PASS")
            {
                Follow("review", "CI_PENDING");
                Assert.True(card.Progress.NotBefore > DateTimeOffset.UtcNow);
                Follow("pr", "PENDING");
                Follow("pr", "PASSED");
                Follow("specialists", "PASS");
            }
            Follow("review", verdict);
            if (verdict == "CHANGES") ResumeBuild();
        }
        Follow("merge", "completed");
        Assert.Equal("github-checks", steps["watch"].Agents.Single().Action);
        Assert.Equal(["result:Verified merge"], steps["watch"].Inputs);
        Follow("watch", "PENDING");
        Assert.True(card.Progress.NotBefore > DateTimeOffset.UtcNow);
        foreach (var outcome in new[] { "FAILED", "UNKNOWN" })
        {
            Follow("watch", outcome);
            Assert.Equal(Stage.NeedsHuman, card.Stage);
            Assert.Contains("Evidence", card.Note);
            Assert.Equal("watch", card.Progress.Destination);
            Workflow.Enter(card, board, board.Board.Id, card.Progress.Destination!);
        }
        Follow("watch", "PASSED");
        Assert.Equal("merged", card.Stage);
        Assert.Equal(24, calls);
    }
}
