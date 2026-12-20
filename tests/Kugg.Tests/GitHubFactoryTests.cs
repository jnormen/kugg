using Kugg.Boards;
using Kugg.Engine;

namespace Kugg.Tests;

public sealed class GitHubFactoryTests : IDisposable
{
    private readonly string _repo = TestWorkspace.NewCheckout("github-board-");
    public void Dispose() => TestWorkspace.DeleteCheckout(_repo);

    private BoardDefinition Install(string id, string template)
    {
        BoardInstaller.Create(_repo, id, template);
        return BoardDefinition.Load(BoardFolders.DirectoryFor(_repo, id));
    }

    private static string Next(StepDefinition step, string outcome) =>
        Assert.Single(step.Routes, r => r.Outcome == outcome).To;

    [Fact]
    public void PublishedChangeReturnsThroughChecksAndIndependentReviewOnTheSameBoard()
    {
        var board = Install("orchard", "github-factory");
        var steps = board.Steps;
        Assert.Equal("build", Next(steps["intake"], "DIRECT_BUILD"));
        Assert.Equal("spec", Next(steps["intake"], "ACCEPT"));
        Assert.Equal("always", steps["spec"].Routes.Single(r => r.Outcome == "OWNER_APPROVAL_REQUIRED").Approval!.Mode);
        Assert.Equal("build", Next(steps["gate"], "FAIL"));
        Assert.Equal("build", Next(steps["mutation"], "FAIL"));
        Assert.Equal("build", Next(steps["acceptance"], "CHANGES"));
        Assert.Equal("review", Next(steps["review-change"], "BROADEN"));
        Assert.Equal("review", Next(steps["review-systems"], "BROADEN"));

        var card = new Card { Id = "001", Title = "Summary", Base = "main", Branch = "topic",
            Workflow = new() { Workspace = board.Board.Id }, Stage = board.EntryStep("mcp") };
        var calls = 0;
        var publications = 0;
        void Follow(string id, string outcome, string? dissent = null)
        {
            Assert.Equal(id, card.Stage);
            var step = steps[id];
            Assert.False(step.Disabled);
            foreach (var member in step.Agents)
                if (member.Action == null) calls++;
                else publications++;
            var reports = step.Agents.Select(a => new MemberReport(a.Id,
                dissent == null || a.Id == dissent ? outcome : "PASS", a.Id)).ToList();
            var decision = Workflow.Decide(step, reports);
            Assert.Equal(outcome, decision.Outcome);
            Workflow.FollowRoute(card, new(board, board.Board.Id, new HashSet<string>()), step, decision);
        }

        // Hold the four reviews from PR #7 fixed. Move the follow-up into the third review.
        Follow("intake", "ACCEPT");
        Follow("spec", "READY_TO_BUILD");
        Follow("prepare", "PASS");
        void Verify(string scope)
        {
            Follow("build", "completed");
            Follow("gate", "PASS");
            Follow("pr", "completed");
            Follow("acceptance", scope);
        }
        Verify("PASS");
        Follow("review", "CHANGES", "test");
        Verify("ROUTINE");
        Follow("review-change", "CHANGES", "health");
        Follow("build", "ASK");
        Assert.Equal(Stage.NeedsHuman, card.Stage);
        Assert.Equal("build", card.Progress.Destination);
        Workflow.Enter(card, board, board.Board.Id, card.Progress.Destination!);
        Verify("ROUTINE");
        Follow("review-change", "CHANGES", "general");
        Verify("PASS");
        Follow("review", "PASS");
        Follow("approve", "APPROVED");
        Follow("merge", "MERGED");
        Assert.Equal("merged", card.Stage);
        Assert.Equal(32, calls);
        Assert.Equal(4, publications);
        Assert.DoesNotContain("docs", steps.Keys);
        Assert.Equal("origin", steps["pr"].Publication);
        var action = Assert.Single(steps["pr"].Agents);
        Assert.Equal("github-open-change", action.Action);
        Assert.Equal("Pull request", action.Output);
        Assert.Equal("workflow/acceptance", Assert.Single(steps["acceptance"].Agents).Skill);
        Assert.True(steps["approve"].ExclusiveTarget && steps["merge"].ExclusiveTarget);
        Assert.Equal("approve", Next(steps["merge"], "REVIEW_REQUIRED"));
        Assert.Equal("approve", Next(steps["approve"], "WAITING"));
    }

    [Fact]
    public void TextShortcutCannotBypassReverificationAfterConflictOrMutation()
    {
        var steps = Install("shipping", "github-factory").Steps;
        Assert.Equal("text-pr", Next(steps["gate"], "DOCS_ONLY"));
        Assert.Equal("github-open-change", Assert.Single(steps["text-pr"].Agents).Action);
        Assert.Equal("review-text", Next(steps["text-pr"], "completed"));
        Assert.Equal("resolve", Next(steps["merge"], "CONFLICT"));
        Assert.Equal("rebuild", Next(steps["resolve"], "RESOLVED"));
        Assert.Equal("recheck", Next(steps["rebuild"], "completed"));
        Assert.Equal("recheck", Next(steps["refresh"], "RECHECK"));
        Assert.DoesNotContain(steps["recheck"].Routes, r => r.Outcome == "DOCS_ONLY");
        Assert.Equal("pr", Next(steps["recheck"], "PASS"));
        foreach (var check in new[] { "gate", "recheck" })
            Assert.Equal("mutation", Next(steps[check], "HIGH_RISK"));
        foreach (var outcome in new[] { "PASS", "UNMEASURED" })
            Assert.Equal("pr", Next(steps["mutation"], outcome));
    }

    [Fact]
    public void ReassignsDocumentationButPreservesTheIndependentReviewersAndTheirProof()
    {
        File.WriteAllText(Path.Combine(_repo, "package.json"), """{ "dependencies": { "react": "19.0.0" } }""");
        var original = Install("original", "dark-factory");
        var board = Install("shipping", "github-factory");
        Assert.Equal("docs", Next(original.Steps["review"], "PASS"));
        Assert.Equal("workflow/pr-create", Assert.Single(original.Steps["pr"].Agents).Skill);
        Assert.Contains(board.Steps["review"].Agents, a => a.Skill == "review/ui-review");
        Assert.Contains(board.Steps["review"].Agents, a => a.Skill == "review/ux-review");
        var approval = StepPrompts.AgentInstructions(board, Assert.Single(board.Steps["approve"].Agents));
        Assert.Contains("10/10", approval);
        Assert.Contains("CHANGES for missing or misleading documentation", approval);
        var builder = Assert.Single(board.Steps["build"].Agents);
        Assert.Contains("docs/documentation-workflow", builder.Skills);
        Assert.Contains("Update the affected documentation", StepPrompts.AgentInstructions(board, builder));
        foreach (var id in new[] { "review", "review-change", "review-systems", "review-text" })
        {
            var step = board.Steps[id];
            Assert.Equal("approve", Next(step, "PASS"));
            Assert.Equal("build", Next(step, "CHANGES"));
            var source = id == "review-text" ? "text-pr" : "pr";
            Assert.Contains("result:" + Assert.Single(board.Steps[source].Agents).Output, step.Inputs);
            Assert.Equal(original.Steps[id].Agents.Select(a => a.Skill), step.Agents.Select(a => a.Skill));
            Assert.All(step.Agents, member => Assert.Equal("read-only", member.Access));
            var health = Assert.Single(step.Agents, a => a.Skill == "review/repository-health");
            var instructions = StepPrompts.AgentInstructions(board, health);
            Assert.Contains("10/10", instructions);
            Assert.Contains("Missing or misleading documentation needs CHANGES", instructions);
            Assert.Contains("GitHub", instructions);
        }
    }
}
