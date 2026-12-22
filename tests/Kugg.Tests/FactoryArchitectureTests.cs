using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.Actions;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Processes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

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
    [InlineData("test-challenges.py")]
    [InlineData("test-review-reuse.py")]
    [InlineData("test-repository-health.py")]
    [InlineData("test-skill-scripts.py")]
    [InlineData("test-skill-scan.py")]
    public async Task PackagedHelpersPassTheirOfflineControls(string suite)
    {
        var runner = new Kugg.Infrastructure.Processes.ProcessRunner();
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
    [Trait("Category", "Smoke")]
    public void PackagedSkillsMatchOnlyKuggsOwnSourceFiles()
    {
        var boards = Path.Combine(Root, "src", "Kugg.Core", "Boards");
        Check("Skills", KuggSkills.GlobalFiles(), "");
        Check("Compatibility", KuggSkills.CompatibilityFiles(), "");
        Check("Guidelines", KuggSkills.WorkspaceFiles(), "guidelines/");
        Check("Chat", KuggSkills.FilesFor("factory"), "");
        Assert.Contains(KuggSkills.FilesFor("factory"), f => f.RelativePath == "factory/SKILL.md");

        void Check(string directory, IEnumerable<PackagedSkillFile> embedded, string prefix)
        {
            var folder = Path.Combine(boards, directory);
            var expected = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Where(path => !Path.GetFileName(path).StartsWith('.'))
                .ToDictionary(path => prefix + Path.GetRelativePath(folder, path).Replace('\\', '/'));
            if (directory == "Skills")
                expected.Add("workflow/pr-feedback/review_snapshot.py", expected["workflow/pr-approve/review_snapshot.py"]);
            var actual = embedded.ToDictionary(f => f.RelativePath);
            Assert.NotEmpty(expected);
            Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
            foreach (var (id, path) in expected)
            {
                if (!id.EndsWith("/SKILL.md", StringComparison.Ordinal))
                {
                    Assert.Equal(File.ReadAllBytes(path), actual[id].Content);
                    continue;
                }
                var text = File.ReadAllText(path);
                foreach (var part in Directory.EnumerateFiles(Path.Combine(boards, "SkillParts"), "*.md"))
                    text = text.Replace("{{part:" + Path.GetFileNameWithoutExtension(part) + "}}", File.ReadAllText(part).TrimEnd());
                Assert.DoesNotContain("{{part:", text);
                Assert.Equal(System.Text.Encoding.UTF8.GetBytes(text), actual[id].Content);
            }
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
        var src = Path.Combine(Root, "src");
        // Step actions, process control and telemetry carry no routing decisions and are checked by their own tests.
        string[] outside = ["Kugg.Core/Features/Actions", "Kugg.Core/Infrastructure/Processes", "Kugg.Core/Infrastructure/Observability"];
        foreach (var folder in new[] { "Kugg.Core", "Kugg.Dashboard" })
        {
            var files = Directory.EnumerateFiles(Path.Combine(src, folder), "*.cs", SearchOption.AllDirectories)
                .Where(path => !Path.GetRelativePath(src, path).Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj"))
                .Where(path => !outside.Any(o => Path.GetRelativePath(src, path).Replace('\\', '/').StartsWith(o + "/", StringComparison.Ordinal)));
            Assert.NotEmpty(files);
            foreach (var path in files)
            {
                var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path, cancellationToken: TestContext.Current.CancellationToken);
                var root = tree.GetCompilationUnitRoot(TestContext.Current.CancellationToken);
                // Handbook groups are presentation. Existing card records and views can
                // still render historical PR data. Acquisition and routing cannot use it.
                foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
                {
                    if (type.Identifier.ValueText == "SkillHandbook") continue;
                    var decision = RoleDecision(type);
                    if (decision != null) Assert.Fail($"Template-specific decision at {decision.GetLocation().GetLineSpan()}");
                    if (folder == "Kugg.Dashboard" && !type.Identifier.ValueText.StartsWith("RunnerQueue", StringComparison.Ordinal)) continue;
                    if (type.Identifier.ValueText is "Card" or "CardChanges" or "CardSummary" or "PullRequestReference") continue;
                    var policy = type.DescendantTokens().FirstOrDefault(t => t.ValueText.Contains("PullRequest", StringComparison.Ordinal));
                    if (policy.RawKind != 0) Assert.Fail($"Pull request policy at {policy.GetLocation().GetLineSpan()}");
                }
            }
        }
        Assert.DoesNotContain(typeof(StepDefinition).GetProperties(), property => property.Name is "PullRequest" or "Settings");
        Assert.DoesNotContain(typeof(StepMember).GetProperties(), property => property.Name is "Tool" or "Tools");
    }

    [Theory]
    [InlineData("step.Id == \"pr\"", true)]
    [InlineData("step.Id.Equals(\"pr\")", true)]
    [InlineData("directory.Name is \"docs\"", false)]
    [InlineData("directory.Name switch { \"docs\" => true, _ => false }", false)]
    [InlineData("step.Skill == \"workflow/pr-create\"", true)]
    [InlineData("directory.Name == \"docs\"", false)]
    [InlineData("step.Id is \"merge\"", true)]
    [InlineData("step.Skill is \"workflow/approve\" or \"other\"", true)]
    [InlineData("step.Stage switch { \"checks\" => true, _ => false }", true)]
    [InlineData("string.Equals(id, \"Review\", StringComparison.OrdinalIgnoreCase)", true)]
    [InlineData("\"build\" != step.Id", true)]
    [InlineData("step.Id == destination // review", false)]
    [InlineData("step.Id == \"weave\"", false)]
    public void GuardRecognizesDecisionsInAnUnlistedClass(string expression, bool forbidden)
    {
        var type = Assert.Single(CSharpSyntaxTree.ParseText($"class NewExecutor {{ bool Decide() => {expression}\n; }}", cancellationToken: TestContext.Current.CancellationToken)
            .GetCompilationUnitRoot(TestContext.Current.CancellationToken).Members.OfType<ClassDeclarationSyntax>());
        Assert.Equal(forbidden, RoleDecision(type) != null);
    }

    private static readonly HashSet<string> TemplateRoles = ReadTemplateRoles();

    private static HashSet<string> ReadTemplateRoles()
    {
        // Keep historical roles covered when a template is renamed or retired.
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "approver", "approve", "merge", "checks", "build", "spec", "review", "docs", "intake", "gate", "acceptance"
        };
        var boards = BoardTemplate.Ids.Append(BoardTemplate.Enterprise)
            .SelectMany(id => BoardTemplate.Materialize(id, demo: false));
        foreach (var (board, files) in boards)
        foreach (var (path, text) in files.Where(f => f.Key.StartsWith("steps/", StringComparison.Ordinal)))
        {
            var step = BoardDefinition.Parse<StepDefinition>(board, path, text);
            roles.Add(step.Id);
            foreach (var member in step.Agents)
            {
                if (member.Id.Length > 0) roles.Add(member.Id);
                if (member.Skill is not { } skill) continue;
                roles.Add(SkillCatalog.SplitId(skill).Name);
            }
        }
        return roles;
    }

    private static LiteralExpressionSyntax? RoleDecision(TypeDeclarationSyntax type) =>
        type.DescendantNodes().OfType<LiteralExpressionSyntax>().FirstOrDefault(literal =>
            literal.IsKind(SyntaxKind.StringLiteralExpression) && TemplateRoles.Contains(literal.Token.ValueText.Split('/')[^1])
            && ComparedExpressions(literal).Any(IsRoleReference));

    private static IEnumerable<ExpressionSyntax> ComparedExpressions(LiteralExpressionSyntax literal)
    {
        if (literal.Parent is BinaryExpressionSyntax binary &&
            binary.Kind() is SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression)
            return [binary.Left == literal ? binary.Right : binary.Left];
        if (literal.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
            && call.Expression.GetLastToken().ValueText is "Equals" or "Contains")
            return call.ArgumentList.Arguments.Select(a => a.Expression).Append(call.Expression);
        if (literal.Parent is ConstantPatternSyntax or CaseSwitchLabelSyntax)
            return literal.Ancestors().FirstOrDefault(n => n is IsPatternExpressionSyntax or SwitchExpressionSyntax or SwitchStatementSyntax) switch
            {
                IsPatternExpressionSyntax test => [test.Expression],
                SwitchExpressionSyntax expression => [expression.GoverningExpression],
                SwitchStatementSyntax statement => [statement.Expression],
                _ => []
            };
        return [];
    }

    private static bool IsRoleReference(ExpressionSyntax expression) =>
        expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(id =>
            id.Identifier.ValueText is "Id" or "id" or "Step" or "StepId" or "stepId" or "step" or "Stage" or "stage"
                or "Skill" or "skill" or "SkillId" or "skillId" or "Member" or "member" or "memberId" or "MemberId");
}
