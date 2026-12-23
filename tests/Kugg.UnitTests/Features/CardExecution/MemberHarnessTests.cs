using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;

namespace Kugg.UnitTests.Features.CardExecution;

public sealed class MemberHarnessTests
{
    private static (StepDefinition Step, StepMember Member) Step(string? stepHarness = null, string? memberHarness = null)
    {
        var member = new StepMember { Id = "reviewer", Harness = memberHarness };
        return (new StepDefinition { Id = "review", Harness = stepHarness, Agents = [member] }, member);
    }

    [Fact]
    public void Resolve_UsesTheJobsHarness_When_StepAndMemberInherit()
    {
        // Arrange
        var (step, member) = Step();

        // Act
        var sut = MemberHarness.Resolve(step, member, "claude", _ => true);

        // Assert
        Assert.Equal(new MemberHarness("claude", null), sut);
    }

    [Fact]
    public void Resolve_PrefersTheMembersPin_When_StepAndMemberBothPin()
    {
        // Arrange
        var (step, member) = Step("copilot", "codex");

        // Act
        var sut = MemberHarness.Resolve(step, member, "claude", _ => true);

        // Assert
        Assert.Equal(new MemberHarness("codex", null), sut);
    }

    [Fact]
    public void Resolve_FallsBackToTheJobsHarnessWithAReason_When_ThePinIsNotSetUp()
    {
        // Arrange
        var (step, member) = Step("codex");

        // Act
        var sut = MemberHarness.Resolve(step, member, "claude", id => id != "codex");

        // Assert
        Assert.Equal("claude", sut.Cli);
        Assert.Contains("codex", sut.Fallback);
    }

    [Theory]
    [InlineData("claude", "opus", "claude", "opus", "card")]
    [InlineData("codex", "opus", "claude", "automatic", "automatic")]
    public void Plan_InheritsTheJobsModelOnlyOnTheJobsHarness(string harness, string jobModel, string jobHarness, string expected, string source)
    {
        // Arrange
        var (step, member) = Step();

        // Act
        var sut = MemberHarness.Plan(step, member, harness, jobHarness, jobModel, null, null, null);

        // Assert
        Assert.Equal([expected], sut.Models);
        Assert.StartsWith(source, sut.Source);
    }

    [Fact]
    public void Plan_KeepsAnInheritedModelOfferedByAnotherHarness()
    {
        // Arrange
        var (step, member) = Step("copilot");

        // Act
        var sut = MemberHarness.Plan(step, member, "copilot", "codex", "shared", null, ["shared"], null);

        // Assert
        Assert.Equal(["shared"], sut.Models);
    }

    [Fact]
    public void Plan_KeepsThePinnedModels_When_TheHarnessOffersThem()
    {
        // Arrange
        var (step, member) = Step();
        member.Models = ["gpt-6.2-sol", "gpt-6.3-astra"];

        // Act
        var sut = MemberHarness.Plan(step, member, "codex", "claude", "opus", null, ["gpt-6.3-astra", "gpt-6.2-sol"], null);

        // Assert
        Assert.Equal(["gpt-6.2-sol", "gpt-6.3-astra"], sut.Models);
        Assert.Equal("member", sut.Source);
    }

    [Fact]
    public void Plan_FallsBackToAutomaticWithAReason_When_TheHarnessDoesNotOfferThePinnedModel()
    {
        // Arrange
        var (step, member) = Step();
        step.Models = ["gpt-6.2-sol"];

        // Act
        var sut = MemberHarness.Plan(step, member, "claude", "claude", "opus", null, ["fable", "opus"], null);

        // Assert
        Assert.Equal(["automatic"], sut.Models);
        Assert.Contains("gpt-6.2-sol", sut.Source);
    }

    [Fact]
    public void Plan_TriesThePinnedModel_When_TheRunnerReportsNoModels()
    {
        // Arrange
        var (step, member) = Step();
        step.Models = ["gpt-6.2-sol"];

        // Act
        var sut = MemberHarness.Plan(step, member, "copilot", "claude", null, null, null, null);

        // Assert
        Assert.Equal(["gpt-6.2-sol"], sut.Models);
    }

    [Fact]
    public void Plan_RunsAutomatic_When_TheHarnessFellBack()
    {
        // Arrange
        var (step, member) = Step("codex");
        step.Models = ["gpt-6.2-sol"];

        // Act
        var sut = MemberHarness.Plan(step, member, "claude", "claude", "opus", null, null, "codex is not set up in Harnesses");

        // Assert
        Assert.Equal(["automatic"], sut.Models);
        Assert.Contains("codex is not set up", sut.Source);
    }

    [Theory]
    [InlineData("claude-opus-5-5", new[] { "opus", "claude-opus-5-5" })]
    [InlineData("opus", new[] { "opus" })]
    [InlineData("automatic", new[] { "opus", "automatic" })]
    public void Plan_KeepsTheOwnersAnswerInReserve_When_TheAgentHasAModel(string answer, string[] expected)
    {
        // Arrange
        var (step, member) = Step();

        // Act: the harness does not have to list what the owner named.
        var sut = MemberHarness.Plan(step, member, "claude", "claude", "opus", answer, ["opus"], null);

        // Assert
        Assert.Equal(expected, sut.Models);
    }

    [Fact]
    public void Plan_TriesTheOwnersAnswerLast_When_ItIsAlsoAnEarlierPin()
    {
        // Arrange: both pins were turned down today, and only the last model in a list is tried regardless.
        var (step, member) = Step();
        member.Models.AddRange(["opus", "sonnet"]);

        // Act
        var sut = MemberHarness.Plan(step, member, "claude", "claude", null, "opus", null, null);

        // Assert: the pins keep their order.
        Assert.Equal(["opus", "sonnet", "opus"], sut.Models);
    }

    [Fact]
    public void ReserveModel_BelongsToTheCliThatAsked()
    {
        // Arrange
        var progress = new WorkflowProgress { ChosenModel = "gpt-5.5", ChosenModels = new() { ["codex"] = "gpt-5.5" } };
        var older = new WorkflowProgress { ChosenModel = "gpt-5.5" };

        // Act and assert: a card answered before the CLI was recorded keeps its answer everywhere.
        Assert.Equal("gpt-5.5", progress.ReserveModel("codex"));
        Assert.Null(progress.ReserveModel("claude"));
        Assert.Equal("gpt-5.5", older.ReserveModel("claude"));
    }
}
