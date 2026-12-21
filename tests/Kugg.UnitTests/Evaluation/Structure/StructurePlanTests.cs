using Kugg.Evaluation.Structure;

namespace Kugg.UnitTests.Evaluation.Structure;

public sealed class StructurePlanTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("kugg-structure-plan-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private string Plan(string json)
    {
        File.WriteAllText(Path.Combine(_folder, "hidden.cs"), "// test");
        var path = Path.Combine(_folder, "plan.json");
        File.WriteAllText(path, json);
        return path;
    }

    private const string Valid = """
        {
          "revisions": [{ "name": "before", "commit": "216679b" }, { "name": "after", "commit": "WORKTREE" }],
          "instructions": "216679b", "repeat": 2, "timeoutSeconds": 600,
          "tasks": [{
            "id": "limit", "prompt": "Do it.", "filter": "*LimitTests*",
            "scope": { "before": ["src/Kugg.Core/Engine/**"], "after": ["src/Kugg.Core/Features/Runners/*.cs"] },
            "tests": {
              "before": { "source": "hidden.cs", "destination": "tests/Kugg.UnitTests/LimitTests.cs" },
              "after": { "source": "hidden.cs", "destination": "tests/Kugg.UnitTests/Features/Runners/LimitTests.cs" }
            }
          }]
        }
        """;

    [Fact]
    public void Load_ListsEveryRunWithRevisionsInterleaved_When_ThePlanIsValid()
    {
        // Arrange
        var path = Plan(Valid);

        // Act
        var sut = StructurePlan.Load(path);

        // Assert
        Assert.Equal(["1/limit/before", "1/limit/after", "2/limit/before", "2/limit/after"],
            sut.Runs().Select(run => $"{run.Attempt}/{run.Task.Id}/{run.Revision.Name}"));
        Assert.Equal(Path.Combine(_folder, "hidden.cs"), sut.Source(sut.Tasks[0].Tests["before"]));
    }

    [Theory]
    [InlineData("\"after\": [\"src/Kugg.Core/Features/Runners/*.cs\"]", "\"later\": [\"src/x.cs\"]")]
    [InlineData("\"repeat\": 2", "\"repeat\": 0")]
    [InlineData("tests/Kugg.UnitTests/LimitTests.cs", "../outside/LimitTests.cs")]
    [InlineData("\"filter\": \"*LimitTests*\"", "\"filter\": \"x; rm -rf /\"")]
    [InlineData("\"source\": \"hidden.cs\", \"destination\": \"tests/Kugg.UnitTests/LimitTests.cs\"", "\"source\": \"missing.cs\", \"destination\": \"tests/Kugg.UnitTests/LimitTests.cs\"")]
    public void Load_Rejects_When_ThePlanIsIncompleteOrUnsafe(string valid, string broken)
    {
        // Arrange
        var path = Plan(Valid.Replace(valid, broken));

        // Act
        var act = () => StructurePlan.Load(path);

        // Assert
        Assert.Throws<ArgumentException>(act);
    }

    [Theory]
    [InlineData("src/Kugg.Core/Features/Runners/RunnerLimits.cs", true)]
    [InlineData("src/Kugg.Core/Features/Runners/Deep/RunnerLimits.cs", false)]
    [InlineData("src/Kugg.Core/Engine/Runners/RunnerLimits.cs", true)]
    [InlineData("src/Kugg.Dashboard/RunnerApi.cs", false)]
    public void InScope_MatchesGlobs_When_PathsAreRelative(string path, bool expected)
    {
        // Arrange
        string[] globs = ["src/Kugg.Core/Features/Runners/*.cs", "src/Kugg.Core/Engine/**"];

        // Act
        var sut = StructurePlan.InScope(path, globs);

        // Assert
        Assert.Equal(expected, sut);
    }
}
