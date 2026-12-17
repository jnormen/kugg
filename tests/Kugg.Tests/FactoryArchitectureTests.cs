using System.Text.RegularExpressions;
using Kugg.Boards;

namespace Kugg.Tests;

/// <summary>Architecture fitness tests: the example factory must not become an engine dependency.</summary>
public sealed class FactoryArchitectureTests
{
    private static string Root
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "Kugg.slnx"))) return dir.FullName;
            throw new DirectoryNotFoundException("Cannot locate Kugg.slnx.");
        }
    }

    [Theory]
    [InlineData("test-change-health.py")]
    [InlineData("test-repository-health.py")]
    [InlineData("test-skill-scripts.py")]
    public async Task PackagedHelpersPassTheirOfflineControls(string suite)
    {
        var runner = new Kugg.Processes.ProcessRunner();
        var python = runner.Locate("python3");
        var required = Environment.GetEnvironmentVariable("KUGG_REQUIRE_PYTHON_TESTS") == "1";
        if (required)
            Assert.True(python != null, $"Kugg release requires python3 to run {suite}.");
        else
            Assert.SkipUnless(python != null, "Offline helper tests require Python 3.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(1));
        var result = await runner.CaptureAsync(python, $"-I -B tools/{suite}", Root, limit.Token);
        Assert.True(result.Succeeded, result.Combined);
        // A successful process can still have discovered no tests or skipped a control.
        if (required)
            Assert.Matches(@"(?m)^Ran [1-9][0-9]* tests? in [^\n]+\n\s*OK\s*\z", result.Combined);
    }

    [Fact]
    public void PackagedSkillsMatchOnlyKuggsOwnSourceFiles()
    {
        var boards = Path.Combine(Root, "src", "Kugg.Core", "Boards");
        Check("Skills", KuggSkills.GlobalFiles(), "");
        Check("Guidelines", KuggSkills.WorkspaceFiles(), "guidelines/");
        Check("Chat", KuggSkills.FilesFor("factory"), "");
        Assert.Contains(KuggSkills.FilesFor("factory"), f => f.RelativePath == "factory/SKILL.md");

        void Check(string directory, IEnumerable<PackagedSkillFile> embedded, string prefix)
        {
            var folder = Path.Combine(boards, directory);
            var expected = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Where(path => !Path.GetFileName(path).StartsWith('.'))
                .ToDictionary(path => prefix + Path.GetRelativePath(folder, path).Replace('\\', '/'));
            var actual = embedded.ToDictionary(f => f.RelativePath);
            Assert.NotEmpty(expected);
            Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
            foreach (var (id, path) in expected)
                Assert.Equal(File.ReadAllBytes(path), actual[id].Content);
        }
    }

    [Fact]
    public void EveryInheritedSkillPackagesItsReaderGuide()
    {
        var files = KuggSkills.GlobalFiles().Concat(KuggSkills.WorkspaceFiles())
            .Select(file => file.RelativePath).ToHashSet(StringComparer.Ordinal);
        foreach (var instruction in files.Where(path => path.EndsWith("/SKILL.md", StringComparison.Ordinal)))
            Assert.Contains(instruction[..^"SKILL.md".Length] + "GUIDE.md", files);
    }

    [Fact]
    public void SolutionContainsOnlyProjectsWithinKugg()
    {
        var root = Root;
        var projects = System.Xml.Linq.XDocument.Load(Path.Combine(root, "Kugg.slnx")).Descendants("Project");
        Assert.NotEmpty(projects);
        foreach (var project in projects)
        {
            var file = Path.GetFullPath(project.Attribute("Path")!.Value, root);
            Assert.StartsWith(root + Path.DirectorySeparatorChar, file, StringComparison.Ordinal);
            Assert.True(File.Exists(file), file);
        }
    }

    [Fact]
    public void RuntimeAndLoaderDoNotKnowTemplateRolesOrPullRequestStrategy()
    {
        string[] paths = ["Kugg.Core/Engine/CardRunner.Run.cs", "Kugg.Core/Engine/CardRunner.Context.cs",
            "Kugg.Core/Engine/StepRunner.cs", "Kugg.Core/Engine/RemoteRunner.cs",
            "Kugg.Core/Engine/Workflow.cs", "Kugg.Core/Engine/CardWorktrees.cs", "Kugg.Core/Boards/BoardDefinitionLoader.cs",
            "Kugg.Core/Boards/BoardInstaller.cs"];
        var src = Path.Combine(Root, "src");
        var queue = Directory.GetFiles(Path.Combine(src, "Kugg.Dashboard"), "RunnerQueue*.cs");
        Assert.NotEmpty(queue);
        foreach (var path in paths.Select(relative => Path.Combine(src, relative)).Concat(queue))
        {
            var source = File.ReadAllText(path);
            Assert.DoesNotContain("PullRequest", source);
            Assert.DoesNotMatch(new Regex("(?:\\.Skill|\\.Id|\\.Stage)\\s*==\\s*\"(?:approver|approve|merge|checks|build|spec|review|docs|intake|gate|acceptance)\""), source);
        }
        Assert.DoesNotContain(typeof(StepDefinition).GetProperties(), property => property.Name is "PullRequest" or "Settings");
        Assert.DoesNotContain(typeof(StepMember).GetProperties(), property => property.Name is "Tool" or "Tools");
    }
}
