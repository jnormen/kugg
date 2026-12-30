using System.Text.Json;
using Kugg.Dashboard.Features.Improvements;

namespace Kugg.UnitTests.Features.Improvements;

public sealed class ImprovementTests
{
    private const string Body = "# Spec\n\nList the criteria.\nRun the tests for {{repo}}.\n";

    private static ExaminedJob Job(string number, bool trouble = true) =>
        new(new("board-id", number + "-secret-title", number), "story", trouble, ["workflow/spec"]);

    private static readonly ImprovementEvidence Evidence = new(
        new Dictionary<string, ExaminedJob> { ["b/001"] = Job("001"), ["b/002"] = Job("002"), ["b/003"] = Job("003", trouble: false) },
        new Dictionary<string, string> { ["workflow/spec"] = Body }, "{}");

    private static string Answer(string find = "List the criteria.", string replace = "List the criteria. Ask how to test.",
        string cause = "instruction", string skill = "workflow/spec", params string[] jobs) => JsonSerializer.Serialize(new
        {
            report = "Two jobs came back.",
            suggestions = new[] { new { title = "Ask how to test", why = "Nobody asked.", cause, skill, jobs, edits = new[] { new { find, replace } }, advice = "Tell the maintainer." } }
        });

    [Fact, Trait("Category", "Unit")]
    public void Read_KeepsASuggestion_When_TwoJobsWithTroubleSupportIt()
    {
        // Act
        var (_, found) = Improvement.Read("```json\n" + Answer(jobs: ["b/001", "b/002", "b/003", "b/999"]) + "\n```", Evidence, DateTimeOffset.UnixEpoch);

        // Assert
        var sut = Assert.Single(found);
        Assert.Equal(["001", "002"], sut.Seen.Select(s => s.Number));
        Assert.Equal(3, sut.Of);
        Assert.False(sut.Weakens);
    }

    [Theory, Trait("Category", "Unit")]
    [InlineData("List the criteria.", "Ask first.", "workflow/spec", "b/001", "b/003")]
    [InlineData("List the criteria.", "Ask first.", "workflow/other", "b/001", "b/002")]
    [InlineData("Not in the text.", "Ask first.", "workflow/spec", "b/001", "b/002")]
    [InlineData("the ", "a ", "workflow/spec", "b/001", "b/002")]
    [InlineData("List the criteria.", " ", "workflow/spec", "b/001", "b/002")]
    [InlineData("Run the tests for {{repo}}.", "Run the tests.", "workflow/spec", "b/001", "b/002")]
    public void Read_LeavesOutASuggestion_When_EvidenceOrEditDoesNotHold(string find, string replace, string skill, string first, string second)
    {
        // Act
        var (sut, found) = Improvement.Read(Answer(find, replace, skill: skill, jobs: [first, second]), Evidence, DateTimeOffset.UnixEpoch);

        // Assert
        Assert.Empty(found);
        Assert.Contains("left out 1", sut);
    }

    [Fact, Trait("Category", "Unit")]
    public void Read_NeverOffersAnEdit_When_TheCauseIsNotAnInstruction()
    {
        // Act
        var (_, found) = Improvement.Read(Answer(cause: "kugg", jobs: ["b/001"]), Evidence, DateTimeOffset.UnixEpoch);

        // Assert
        var sut = Assert.Single(found);
        Assert.Empty(sut.Edits);
        Assert.Null(sut.Skill);
        Assert.Equal("Tell the maintainer.", sut.Advice);
    }

    [Fact, Trait("Category", "Unit")]
    public void Weakens_IsTrue_When_AnEditTakesAwayTests()
    {
        // Act
        var (_, found) = Improvement.Read(Answer("Run the tests for {{repo}}.", "Continue with {{repo}}.", jobs: ["b/001", "b/002"]), Evidence, DateTimeOffset.UnixEpoch);

        // Assert
        Assert.True(Assert.Single(found).Weakens);
    }

    [Fact, Trait("Category", "Unit")]
    public void Restore_KeepsLaterEdits_When_OneChangeIsTakenOut()
    {
        // Arrange
        ImprovementEdit[] first = [new("List the criteria.", "List the criteria. Ask how to test.")];
        var body = Improvement.Change(Body, first)! + "The owner's own rule.\n";

        // Act
        var sut = Improvement.Restore(body, first);

        // Assert
        Assert.Equal(Body + "The owner's own rule.\n", sut);
    }

    [Theory, Trait("Category", "Unit")]
    [InlineData(4, 4, 0, 30, "early")]
    [InlineData(6, 8, 2, 9, "better")]
    [InlineData(1, 12, 8, 12, "worse")]
    [InlineData(3, 5, 2, 5, "same")]
    [InlineData(0, 8, 0, 9, "same")]
    [InlineData(5, 5, 5, 5, "same")]
    public void Compare_ClaimsAnEffect_Only_When_ChanceIsUnlikely(int troubleBefore, int before, int troubleAfter, int after, string expected)
    {
        // Act
        var sut = ImprovementEffect.Compare(troubleBefore, before, troubleAfter, after);

        // Assert
        Assert.Equal(expected, sut.Verdict);
    }
}
