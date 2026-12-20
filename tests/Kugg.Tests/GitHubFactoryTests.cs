using Kugg.Boards;
using Kugg.Engine;

namespace Kugg.Tests;

public sealed class GitHubFactoryTests : IDisposable
{
    private readonly string _repo = TestWorkspace.NewCheckout("github-board-");
    public void Dispose() => TestWorkspace.DeleteCheckout(_repo);

    internal static void Delivery(BoardDefinition board)
    {
        var steps = board.Steps;
        Assert.Equal(["spec", "build", "pr", "review", "merge"], steps.Keys);
        Assert.Equal(4, board.Board.Columns.Count(c => c.Steps.Count > 0));
        Assert.All(steps.Values, step => Assert.Single(step.Agents));
        Assert.Equal("always", steps["spec"].Routes.Single(r => r.Outcome == "OWNER_APPROVAL_REQUIRED").Approval!.Mode);
        Assert.Equal("pr", steps["build"].Routes.Single(r => r.Outcome == "PASS").To);
        Assert.Equal("build", steps["build"].Routes.Single(r => r.Outcome == "FAIL").To);
        Assert.Equal("always", steps["review"].Routes.Single(r => r.Outcome == "OWNER_APPROVAL_REQUIRED").Approval!.Mode);
        Assert.Equal("review", Assert.Single(steps["pr"].Routes).To);
        var review = steps["review"];
        Assert.Equal("build", review.Routes.Single(r => r.Outcome == "CHANGES").To);
        Assert.Equal("merge", review.Routes.Single(r => r.Outcome == "PASS").To);
        Assert.Equal("read-only", review.Agents.Single().Access);
        Assert.Contains("result:Pull request", review.Inputs);
        Assert.Contains("10/10", StepPrompts.AgentInstructions(board, review.Agents.Single()));
        var builder = steps["build"].Agents.Single();
        Assert.Contains("docs/documentation-workflow", builder.Skills);
        Assert.Contains("workflow/test-checks", builder.Skills);
        Assert.True(steps["merge"].ExclusiveTarget);
    }

    [Fact]
    public void OneBuilderAndOneIndependentReviewPerRevisionEvenWithFrontendAndRework()
    {
        File.WriteAllText(Path.Combine(_repo, "package.json"), """{ "dependencies": { "react": "19.0.0" } }""");
        BoardInstaller.Create(_repo, "orchard", "github-factory");
        var board = BoardDefinition.Load(BoardFolders.DirectoryFor(_repo, "orchard"));
        Delivery(board);
        var steps = board.Steps;
        Assert.Equal("origin", steps["build"].Publication);
        Assert.Equal("github-open-change", steps["pr"].Agents.Single().Action);
        Assert.Equal("github-merge-change", steps["merge"].Agents.Single().Action);
        Assert.Equal(["result:Pull request", "result:Decision"], steps["merge"].Inputs);
        var card = new Card { Id = "001", Title = "Summary", Base = "main", Branch = "topic",
            Workflow = new() { Workspace = board.Board.Id }, Stage = board.EntryStep("mcp"), AutoBuild = true };
        var calls = 0;
        void Follow(string id, string outcome)
        {
            Assert.Equal(id, card.Stage);
            var step = steps[id];
            Assert.False(step.Disabled);
            var member = step.Agents.Single();
            if (member.Action == null) calls++;
            var decision = Workflow.Decide(step, [new MemberReport(member.Id, outcome, "Evidence")]);
            Workflow.FollowRoute(card, new(board, board.Board.Id, new HashSet<string>()), step, decision);
        }
        Follow("spec", "READY_TO_BUILD");
        Follow("build", "FAIL");
        Follow("build", "ASK");
        Assert.Equal(Stage.NeedsHuman, card.Stage);
        Assert.Equal("build", card.Progress.Destination);
        Workflow.Enter(card, board, board.Board.Id, card.Progress.Destination!);
        foreach (var verdict in new[] { "CHANGES", "PASS" })
        {
            Follow("build", "PASS");
            Follow("pr", "completed");
            Follow("review", verdict);
        }
        Follow("merge", "completed");
        Assert.Equal("merged", card.Stage);
        Assert.Equal(7, calls);
    }
}
