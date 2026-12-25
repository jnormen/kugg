using Kugg.Features.Boards.Definitions;

namespace Kugg.Tests.Shared;

/// <summary>Board fixtures shared by the unit and regression projects.</summary>
internal static class TestBoards
{
    /// <summary>Clear step models and member models and skills, so a test can set its own.</summary>
    public static void ClearModelsAndSkills(string folder, string id)
    {
        var path = Path.Combine(folder, "steps", id + ".yaml");
        var text = File.ReadAllText(path).ReplaceLineEndings("\n");
        text = System.Text.RegularExpressions.Regex.Replace(text, "(?m)^(models|    models|    skills): .*\\n", "");
        File.WriteAllText(path, text);
    }

    public static void AssertDeliveryFlow(BoardDefinition board, bool watch = false)
    {
        var steps = board.Steps;
        string[] flow = ["spec", "build", "pr", "specialists", "review", "merge"];
        Assert.Equal(watch ? [.. flow, "watch"] : flow, steps.Keys);
        Assert.Equal(4, board.Board.Columns.Count(c => c.Steps.Count > 0));
        Assert.All(steps.Values.Where(s => s.Id != "specialists"), step => Assert.Single(step.Agents));
        var panel = steps["specialists"];
        Assert.Equal(["review/design-review", "review/observability-review", "review/repository-health",
            "review/security-review", "review/test-mindset"], panel.Agents.Select(a => a.Skill).Order(StringComparer.Ordinal));
        Assert.Equal("parallel", panel.Execution);
        Assert.All(panel.Agents, agent =>
        {
            Assert.Equal("read-only", agent.Access);
            Assert.DoesNotContain("workflow/acceptance", agent.AssignedSkills());
        });
        var code = panel.Agents.Single(a => a.Skill == "review/design-review");
        Assert.Contains("review/ui-review", code.SupportingSkills());
        Assert.Contains("review/ux-review", code.SupportingSkills());
        Assert.Contains("review/performance-review", code.SupportingSkills());
        var health = panel.Agents.Single(a => a.Skill == "review/repository-health");
        Assert.Contains("--since-base", StepPrompts.AgentInstructions(board, health));
        Assert.All(panel.Routes, route => Assert.Equal("review", route.To));
        Assert.Contains("specialists", steps["review"].Inputs);
        Assert.Equal("always", steps["spec"].Routes.Single(r => r.Outcome == "OWNER_APPROVAL_REQUIRED").Approval!.Mode);
        Assert.Equal("pr", steps["build"].Routes.Single(r => r.Outcome == "PASS").To);
        Assert.Equal("build", steps["build"].Routes.Single(r => r.Outcome == "FAIL").To);
        Assert.Equal("always", steps["review"].Routes.Single(r => r.Outcome == "OWNER_APPROVAL_REQUIRED").Approval!.Mode);
        Assert.Equal("specialists", steps["pr"].Routes.Single(r => r.Outcome == (steps["pr"].Agents.Single().Action == null ? "completed" : "PASSED")).To);
        var review = steps["review"];
        Assert.Equal("build", review.Routes.Single(r => r.Outcome == "CHANGES").To);
        Assert.Equal("merge", review.Routes.Single(r => r.Outcome == "PASS").To);
        Assert.Equal("read-only", review.Agents.Single().Access);
        Assert.Equal(["review/delivery", "workflow/acceptance", "workflow/pr-approve"],
            review.Agents.Single().AssignedSkills().Order(StringComparer.Ordinal));
        Assert.Contains("result:Pull request", review.Inputs);
        var prompt = StepPrompts.AgentInstructions(board, review.Agents.Single());
        Assert.DoesNotContain("builder.md", prompt);
        Assert.Contains("Build evidence", prompt);
        Assert.Equal("Build evidence", steps["build"].Agents.Single().Output);
        Assert.Equal(steps["pr"].Agents.Single().Action != null, review.Inputs.Contains("result:Build evidence"));
        Assert.Contains("workflow/git-commit", board.ReadSource(steps["build"].Instructions!));
        Assert.Contains("Older problems", StepPrompts.AgentInstructions(board, review.Agents.Single()));
        var builder = steps["build"].Agents.Single();
        Assert.Contains("docs/documentation-workflow", builder.Skills);
        Assert.Contains("workflow/test-checks", builder.Skills);
        Assert.True(steps["merge"].ExclusiveTarget);
    }
}
