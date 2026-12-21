using System.Text.RegularExpressions;
using Kugg.Cli.Features.Lint;
using Kugg.Dashboard.Features.Guide;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.UnitTests.Features.Lint;

public sealed class YamlLintTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("yaml-handbook-");
    private string Manifest => Path.Combine(_folder.FullName, "workspace.yaml");
    private WorkspaceInfo Workspace => new("support", "Support", _folder.FullName);
    public void Dispose() => _folder.Delete(true);

    private static string[] Examples() => [.. Regex.Matches(Handbook.Render("yaml")!,
        """<code class="language-yaml">([\s\S]*?)</code>""").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value))];

    private string Check(bool valid, string? file = null)
    {
        using var errors = new StringWriter();
        var result = LintCommand.Check(file ?? _folder.FullName, TextWriter.Null, errors);
        Assert.True(result == (valid ? 0 : 1), errors.ToString());
        return errors.ToString();
    }

    [Fact]
    public void RepositoryLintFindsAllWorkspacesWithoutPublishingOrReadingUnrelatedRootYaml()
    {
        var root = _folder.CreateSubdirectory(".kugg/workspaces");
        var first = root.CreateSubdirectory("customer support");
        var second = root.CreateSubdirectory("shipping");
        File.WriteAllText(Path.Combine(_folder.FullName, "pipeline.yaml"), "not: a workspace");
        var firstManifest = Path.Combine(first.FullName, "workspace.yaml");
        var secondManifest = Path.Combine(second.FullName, "settings.yml");
        File.WriteAllText(firstManifest, Examples()[0]);
        File.WriteAllText(secondManifest, "kind: Workspace\nboards: [broken");
        Assert.Contains("settings.yml", Check(false));
        File.WriteAllText(secondManifest, Examples()[0]);
        Check(true);
        Check(true, firstManifest);
        Assert.Empty(first.GetDirectories());
        Assert.Empty(second.GetDirectories());
    }

    [Fact]
    public void EmptyFolderExplainsWhatToLintWithoutCreatingAWorkspace()
    {
        var error = Check(false);
        Assert.Contains("kugg lint", error);
        Assert.Empty(_folder.GetFileSystemInfos());
    }

    [Fact]
    public void HandbookExamplesPassWithoutPublishingAndLoadOnRefresh()
    {
        var examples = Examples();
        Assert.Equal(3, examples.Length);
        File.WriteAllText(Manifest, examples[0].Replace("[dashboard, mcp]", "[dashboard, mcp, {trigger: open-bugs}]"));
        File.WriteAllText(Path.Combine(_folder.FullName, "issues.yml"), examples[1]);
        Check(true);
        Assert.Empty(_folder.GetDirectories());
        FirstStart.Refresh(Workspace);
        var board = BoardDefinition.Load(Workspaces.BoardFolder(Workspace, "requests"));
        Assert.Equal("none", board.Steps["classify"].Repository);
        Assert.True(CardTypeDefinition.LoadAll(board).ContainsKey("request"));
        var agent = _folder.CreateSubdirectory("standalone");
        var path = Path.Combine(agent.FullName, "agent.yaml");
        File.WriteAllText(path, examples[2]);
        Assert.Contains("AGENT.md", Check(false, path));
        File.WriteAllText(Path.Combine(agent.FullName, "AGENT.md"), "Summarize yesterday's support requests.");
        Check(true, path);
        Check(true, agent.FullName);
    }

    [Theory]
    [InlineData("repository: none", "repository: unsure", "Invalid repository mode")]
    [InlineData("  start: classify", "  repository: none\n  start: classify", "repository")]
    [InlineData("  start: classify", "  start: unknown", "Unknown start")]
    [InlineData("      to: done", "      to: nowhere", "Unknown destination")]
    [InlineData("kind: CardType", "kind: Typo", "Unknown resource kind")]
    public void SemanticErrorsIdentifyTheSourceAndPreserveLastPublishedBoard(string old, string replacement, string expected)
    {
        var yaml = Examples()[0];
        File.WriteAllText(Manifest, yaml);
        FirstStart.Refresh(Workspace);
        var before = BoardDefinition.Load(Workspaces.BoardFolder(Workspace, "requests"));
        File.WriteAllText(Manifest, yaml.Replace(old, replacement));
        var problem = Check(false);
        Assert.Contains("workspace.yaml", problem);
        Assert.Contains(expected, problem);
        Assert.DoesNotContain(".staging-", problem);
        Assert.DoesNotContain("kugg-lint-", problem);
        Assert.Throws<InvalidDataException>(() => FirstStart.Refresh(Workspace));
        Assert.Equal(before.Board.Start, BoardDefinition.Load(before.Folder).Board.Start);
        File.WriteAllText(Manifest, yaml);
        Check(true);
        FirstStart.Refresh(Workspace);
    }

    [Fact]
    public void ParseErrorUsesOriginalLineEvenInASecondDocument()
    {
        File.WriteAllText(Manifest, "kind: Workspace\r\nboards: []\r\n---\r\nkind: Step\r\nspec: [broken\r\n");
        Assert.Contains("workspace.yaml, line 6, column 1", Check(false));
    }

    [Fact]
    public void BrokenRepoManifestDoesNotBreakBoardListing()
    {
        var repo = Workspace with { RepositoryRoot = _folder.FullName };
        File.WriteAllText(Manifest, "kind: Workspace\nboards: [broken\n");
        Assert.Empty(Workspaces.Boards(repo));
        Assert.Contains("workspace.yaml", Check(false));
    }

    [Fact]
    public void HandbookLinksResolveToLocalTopics()
    {
        var page = Handbook.Pages.Single(p => p.Id == "yaml");
        var links = Regex.Matches(page.Body, "href=\"/guide/wiki/([^\"]+)\"");
        Assert.NotEmpty(links);
        foreach (Match link in links) Assert.NotNull(Handbook.Render(link.Groups[1].Value));
    }
}
