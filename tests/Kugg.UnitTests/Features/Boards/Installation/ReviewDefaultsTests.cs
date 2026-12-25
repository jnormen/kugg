using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.CardExecution;

namespace Kugg.UnitTests.Features.Boards.Installation;

public sealed class ReviewDefaultsTests
{
    [Theory]
    [InlineData("dark-factory", "dark-factory", "review review-decision review-change review-change-decision review-systems review-systems-decision review-text review-refresh")]
    [InlineData("bug-factory", "bug-factory", "review review-decision review-change review-change-decision review-systems review-systems-decision review-text review-refresh")]
    [InlineData("github-factory", "github-factory", "specialists review")]
    [InlineData("enterprise", "dark-factory", "specialists review")]
    public void ReviewInheritsHarnessAndRequestsAutomatic(string template, string board, string steps)
    {
        // Arrange
        var files = BoardTemplate.Materialize(template, false).Single(b => b.Board == board).Files;
        foreach (var id in steps.Split(' '))
        {
            // Act
            var path = $"steps/{id}.yaml";
            var sut = BoardDefinition.Parse<StepDefinition>(board, path, files[path]);

            // Assert
            Assert.Null(sut.Harness);
            Assert.Equal(["automatic"], sut.Models);
            Assert.Null(sut.Effort);
            Assert.All(sut.Agents, member =>
            {
                Assert.Null(member.Harness);
                Assert.Equal(["automatic"], member.Models);
                var plan = MemberHarness.Plan(sut, member, "codex", "codex", "job-model", null, null, null);
                Assert.Equal("member", plan.Source);
                Assert.Equal(["automatic"], plan.Models);
                Assert.Equal(member.Skill == "review/security-review" ? "high" : null, member.Effort);
            });
        }
    }
}
