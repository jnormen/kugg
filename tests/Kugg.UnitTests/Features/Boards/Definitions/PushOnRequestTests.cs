using Kugg.Features.Boards.Definitions;

namespace Kugg.UnitTests.Features.Boards.Definitions;

public sealed class PushOnRequestTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("kugg-push-").FullName;
    public void Dispose() => TestWorkspace.DeleteDirectory(_root);

    private BoardDefinition Load(string shareHeader, string member, string step = "")
    {
        void Write(string path, string text)
        {
            var file = Path.Combine(_root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }
        Write("board.yaml", "id: any\nname: Any\nstart: one\ncolumns:\n  - name: Work\n    steps: [./steps/one.yaml, ./steps/two.yaml]\n    triggers: [dashboard]\n  - name: Done\n    states: [done]\n");
        Write("steps/one.yaml", "id: one\nname: One\nagents:\n  - id: maker\n    instructions: ./make.md\nroutes:\n  - outcome: completed\n    to: two\n");
        Write("steps/two.yaml", $"id: two\nname: Two\n{step}agents:\n  - id: sharer\n    {member}\nroutes:\n  - outcome: completed\n    to: done\n");
        Write("make.md", "Make it.");
        Write("skills/share/SKILL.md", $"---\nname: Share\n{shareHeader}\n---\n\nShare it.");
        return BoardDefinition.Load(_root);
    }

    [Fact]
    public void AMemberAsksForThePush_When_ItsSkillSaysSo()
    {
        // Act
        var sut = Load("pushes: true", "skill: share");

        // Assert
        Assert.True(sut.PushesOnRequest);
        Assert.False(sut.Steps["one"].Agents[0].Pushes);
        Assert.True(sut.Steps["two"].Agents[0].Pushes);
    }

    [Fact]
    public void AMemberAsksForThePush_When_ASupportingSkillSaysSo()
    {
        // Act
        var sut = Load("pushes: true", "instructions: ./make.md\n    skills: [share]");

        // Assert
        Assert.True(sut.Steps["two"].Agents[0].Pushes);
    }

    [Theory]
    [InlineData("access: write", "")]
    [InlineData("access: write", "publication: origin\n")]
    [InlineData("pushes: true", "disabled: true\n")]
    public void TheBoardKeepsPushingAfterEachStep_When_NoActiveStepAsks(string header, string step)
    {
        // Act
        var sut = Load(header, "skill: share", step);

        // Assert
        Assert.False(sut.PushesOnRequest);
    }
}
