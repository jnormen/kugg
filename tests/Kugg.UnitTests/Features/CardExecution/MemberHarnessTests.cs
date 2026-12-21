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

    [Fact]
    public void Plan_PutsTheOwnersAnswerFirst_When_TheHarnessDoesNotListIt()
    {
        // Arrange
        var (step, member) = Step();

        // Act
        var sut = MemberHarness.Plan(step, member, "claude", "claude", "opus", "claude-opus-5-5", ["opus"], null);

        // Assert
        Assert.Equal(["claude-opus-5-5", "opus"], sut.Models);
    }
}
