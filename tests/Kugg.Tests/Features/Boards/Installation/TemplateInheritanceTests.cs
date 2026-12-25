using System.Text.Json;
using Kugg.Dashboard.Features.WorkspaceFolders;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.Boards.Installation;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;

namespace Kugg.Tests.Features.Boards.Installation;

public sealed class TemplateInheritanceTests
{
    private static string Name() => "Template " + Guid.NewGuid().ToString("N");

    [Theory]
    [InlineData("enterprise", "dark-factory", "specialists", "review")]
    [InlineData("github-factory", "github-factory", "specialists", "review")]
    [InlineData("dark-factory", "dark-factory", "review", "review-decision")]
    [InlineData("bug-factory", "bug-factory", "review", "review-decision")]
    public void UpgradeReviewDefaultsPreservesEditedSteps(string template, string board, string panel, string decision)
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create(Name(), template: template, inherit: true);
        try
        {
            // Arrange. Reproduce the package before review model and effort were specified.
            var old = BoardTemplate.Materialize(template, false).Single(b => b.Board == board).Files;
            foreach (var key in old.Keys.Where(k => k.StartsWith("steps/")).ToArray())
                old[key] = old[key].Replace("\nmodels: [automatic]\n", "\n")
                    .Replace("\n    models: [automatic]\n", "\n").Replace("\n    effort: high\n", "\n");
            var links = Workspaces.Inheritance(ws);
            links[board] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(old.OrderBy(f => f.Key, StringComparer.Ordinal))));
            Workspaces.RecordRevisions(ws, links);
            var path = Path.Combine(ws.Folder, $"board-{board}.yaml");
            var previous = File.ReadAllText(path).ReplaceLineEndings("\n")
                .Replace("\n  models: [automatic]\n", "\n").Replace("\n      models: [automatic]\n", "\n")
                .Replace("\n      effort: high\n", "\n")
                .Replace("\n  name: Review decision\n", "\n  name: Our decision # owner\n  models: [owner-choice]\n  effort: medium\n");
            File.WriteAllText(path, previous);

            // Act
            FirstStart.Refresh(ws);
            FirstStart.Refresh(ws);

            // Assert
            var sut = BoardDefinition.Load(Workspaces.BoardFolder(ws, board));
            Assert.Equal(["owner-choice"], sut.Steps[decision].Models);
            Assert.Equal("medium", sut.Steps[decision].Effort);
            Assert.Contains("Our decision # owner", File.ReadAllText(path));
            Assert.Empty(sut.Steps[decision].Agents.Single().Models);
            Assert.Equal(["automatic"], sut.Steps[panel].Models);
            Assert.All(sut.Steps[panel].Agents, a => Assert.Equal(["automatic"], a.Models));
            Assert.Equal("high", sut.Steps[panel].Agents.Single(a => a.Id == "security").Effort);
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Theory]
    [InlineData("enterprise", "dark-factory", true, false)]
    [InlineData("enterprise", "dark-factory", false, true)]
    [InlineData("github-factory", "github-factory", false, false)]
    public void UpgradeKeepsOwnerSettingsAndOnlyTrimsOriginalReviewAssignments(
        string template, string board, bool twoGuides, bool custom)
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create(Name(), template: template, inherit: true);
        try
        {
            const string shared = "skills: [workflow/acceptance]";
            const string current = "skills: [workflow/acceptance, workflow/pr-approve]";
            const string former = "skills: [workflow/acceptance, workflow/pr-approve, review/repository-health, review/design-review, review/security-review, review/test-mindset, review/observability-review, review/ui-review, review/ux-review]";
            const string guide = "docs/documentation-workflow";
            var old = BoardTemplate.Materialize(template, false).Single(b => b.Board == board).Files;
            old["steps/specialists.yaml"] = old["steps/specialists.yaml"].Replace("agents:", shared + "\nagents:");
            old["steps/review.yaml"] = old["steps/review.yaml"].Replace(current, former);
            if (twoGuides) old["steps/build.yaml"] = old["steps/build.yaml"].Replace(guide, guide + ", docs/suggest-doc-modules");
            var links = Workspaces.Inheritance(ws);
            links[board] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(old.OrderBy(f => f.Key, StringComparer.Ordinal))));
            Workspaces.RecordRevisions(ws, links);
            var path = Path.Combine(ws.Folder, $"board-{board}.yaml");
            var expected = File.ReadAllText(path).ReplaceLineEndings("\n")
                .Replace("name: Review decision", "name: Our decision # owner");
            var start = expected.IndexOf("name: Code reviewer", StringComparison.Ordinal);
            var position = expected.IndexOf("models: [automatic]", start, StringComparison.Ordinal);
            expected = expected.Remove(position, "models: [automatic]".Length)
                .Insert(position, "harness: codex\n      models: [owner-choice]");
            var source = expected.Replace("  agents:\n    - id: code\n", $"  {shared}\n  agents:\n    - id: code\n")
                .Replace(current, former);
            if (twoGuides) source = source.Replace(guide, guide + ", docs/suggest-doc-modules");
            if (custom)
            {
                AddGuidance(Path.Combine(Workspaces.SkillsFolder(ws), "workflow/acceptance/SKILL.md"));
                expected = source = source.Replace(former, "skills: [workflow/acceptance, workflow/pr-approve, review/security-review] # owner");
            }
            File.WriteAllText(path, source);

            FirstStart.Refresh(ws);
            FirstStart.Refresh(ws);

            Assert.Equal(expected, File.ReadAllText(path));
            var sut = BoardDefinition.Load(Workspaces.BoardFolder(ws, board));
            var panel = sut.Steps["specialists"];
            Assert.Equal(5, panel.Agents.Count);
            Assert.All(panel.Agents, agent => Assert.Equal(custom, agent.AssignedSkills().Contains("workflow/acceptance")));
            Assert.Equal(["owner-choice"], panel.Agents.Single(a => a.Id == "code").Models);
            Assert.Equal("Our decision", sut.Steps["review"].Name);
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DocumentationUpgradePreservesAuthoredYamlAndCustomAssignments(bool localGuide)
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create(Name(), template: "enterprise", inherit: true);
        try
        {
            const string board = "dark-factory";
            const string guide = "docs/documentation-workflow";
            const string pair = guide + ", docs/suggest-doc-modules";
            var old = BoardTemplate.Materialize("enterprise", false).Single(b => b.Board == board).Files;
            old["steps/build.yaml"] = old["steps/build.yaml"].Replace(guide, pair);
            var links = Workspaces.Inheritance(ws);
            links[board] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(old.OrderBy(f => f.Key, StringComparer.Ordinal))));
            Workspaces.RecordRevisions(ws, links);
            var path = Path.Combine(ws.Folder, "board-dark-factory.yaml");
            var original = File.ReadAllText(path).Replace("name: Dark Factory", "name: Our workflow # keep")
                .Replace("name: Build & test", "name: Our implementation # keep this step");
            File.WriteAllText(path, original.Replace(guide, pair));
            var custom = Path.Combine(Workspaces.SkillsFolder(ws), "docs/suggest-doc-modules/SKILL.md");
            if (localGuide) AddGuidance(custom);
            FirstStart.Refresh(ws);
            FirstStart.Refresh(ws);
            Assert.Equal(localGuide ? original.Replace(guide, pair) : original, File.ReadAllText(path));
            var sut = BoardDefinition.Load(Workspaces.BoardFolder(ws, board));
            Assert.Equal("Our workflow", sut.Board.Name);
            Assert.Equal(localGuide, sut.Steps["build"].Agents.Single().Skills.Contains("docs/suggest-doc-modules"));
            if (localGuide) Assert.Contains("Owner guidance.", File.ReadAllText(custom));
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Theory]
    [InlineData("original")]
    [InlineData("legacy")]
    [InlineData("legacy-edited")]
    [InlineData("edited")]
    [InlineData("skill")]
    [InlineData("draft")]
    [InlineData("explicit")]
    [InlineData("independent")]
    public void UpgradeOnlyReplacesTheUntouchedOldDemo(string scenario)
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create(Name(), empty: true) with { Id = Workspaces.DemoId, Name = "Demo Workspace" };
        var state = Workspaces.StateFolderOf(Workspaces.BoardFolder(ws, "dark-factory"));
        try
        {
            WorkspaceSetup.Edit(ws, ws.Name, Workspaces.FollowTemplateMode, ["dark-factory"], null);
            var manifest = Workspaces.ManifestPath(ws.Folder);
            if (scenario != "explicit")
                File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("templateSelected: true", ""));
            if (scenario.StartsWith("legacy", StringComparison.Ordinal))
                File.WriteAllText(manifest, "kind: Workspace\nname: Demo Workspace\nmode: follow-template\ntemplates: [dark-factory]\nboards: [dark-factory]\n");
            var path = Path.Combine(ws.Folder, "board-dark-factory.yaml");
            if (scenario is "edited" or "legacy-edited")
                File.WriteAllText(path, File.ReadAllText(path).Replace("demo-dark-factory", "My delivery"));
            var skill = Path.Combine(Workspaces.SkillsFolder(ws), "workflow", "intake", "SKILL.md");
            if (scenario == "skill") AddGuidance(skill);
            if (scenario == "draft")
                File.WriteAllText(Path.Combine(Directory.CreateDirectory(state).FullName, "board-draft.json"), "{}");
            if (scenario == "independent")
                WorkspaceSetup.Edit(ws, ws.Name, Workspaces.LocalMode, [], null);
            var before = File.ReadAllText(path);
            FirstStart.Refresh(ws);
            FirstStart.Refresh(ws);
            if (scenario is "original" or "legacy")
            {
                Assert.Equal(["enterprise"], Workspaces.Settings(ws).Templates);
                Assert.Equal(["orchestrator", "ux-factory", "bug-factory", "dark-factory"], Workspaces.Boards(ws));
                Assert.Equal(4, Workspaces.Inheritance(ws).Count);
            }
            else
            {
                Assert.Equal(["dark-factory"], Workspaces.Boards(ws));
                Assert.Equal(before, File.ReadAllText(path));
                if (scenario == "skill") Assert.Contains("Owner guidance.", File.ReadAllText(skill));
                if (scenario == "draft")
                    Assert.Throws<InvalidOperationException>(() => WorkspaceSetup.Edit(ws, ws.Name, Workspaces.FollowTemplateMode, ["enterprise"], null));
            }
        }
        finally
        {
            TestWorkspace.DeleteDirectory(state);
            TestWorkspace.DeleteWorkspace(ws);
        }
    }

    [Fact]
    public void FailedTemplateSwitchRetainsThePreviousNameBoardsAndInheritance()
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create(Name(), template: "dark-factory", inherit: true);
        try
        {
            var manifest = Workspaces.ManifestPath(ws.Folder);
            var before = File.ReadAllText(manifest);
            var yaml = Path.Combine(ws.Folder, "board-dark-factory.yaml");
            var definition = File.ReadAllText(yaml);
            var bad = Path.Combine(ws.Folder, "invalid.yaml");
            File.WriteAllText(bad, "kind: Board\nboard: bad\nid: bad\nspec: {id: bad, name: Broken, start: missing}\n");
            WorkspaceLoadErrors.Record(ws, "Previous load failed");
            Assert.Throws<InvalidDataException>(() => WorkspaceSetup.Edit(ws, "New name", Workspaces.FollowTemplateMode, ["enterprise"], null));
            Assert.NotNull(WorkspaceLoadErrors.Get(ws));
            Assert.Equal(before, File.ReadAllText(manifest));
            Assert.Equal(definition, File.ReadAllText(yaml));
            Assert.Equal(["dark-factory"], Workspaces.Boards(ws));
            Assert.False(File.Exists(Path.Combine(ws.Folder, "board-orchestrator.yaml")));
            File.Delete(bad);
            WorkspaceSetup.Edit(ws, "New name", Workspaces.FollowTemplateMode, ["enterprise"], null);
            Assert.Null(WorkspaceLoadErrors.Get(ws));
            Assert.Equal(["orchestrator", "ux-factory", "bug-factory", "dark-factory"], Workspaces.Boards(ws));
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Fact]
    public async Task DashboardCannotListAnInheritedWorkspaceBeforeItsBoardsAreInstalled()
    {
        var ws = WorkspaceSetup.Create(Name(), empty: true);
        try
        {
            var index = new BoardIndex(ws.Folder, () => [], () => [ws]);
            var api = new WorkspacesApi(new DashboardContext("http://localhost/", ws.Folder, index));
            using var started = new ManualResetEventSlim();
            Task<(int, string, byte[])> read;
            using (Workspaces.Exclusive())
            {
                Workspaces.SetMode(ws, Workspaces.FollowTemplateMode, ["enterprise"]);
                read = Task.Run(() =>
                {
                    started.Set();
                    return api.ListAsync(TestContext.Current.CancellationToken);
                }, TestContext.Current.CancellationToken);
                Assert.True(started.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                FirstStart.Refresh(ws);
            }
            var (status, _, body) = await read;
            Assert.Equal(200, status);
            using var response = JsonDocument.Parse(body);
            var row = Assert.Single(response.RootElement.EnumerateArray());
            Assert.Equal(4, row.GetProperty("boards").GetArrayLength());
            Assert.Equal(4, row.GetProperty("inheritedBoards").GetArrayLength());
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Fact]
    public void OnlyChangedLinkedBoardsRefreshAndCustomDocumentsSurvive()
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create(Name(), template: "enterprise", inherit: true);
        try
        {
            var template = Workspaces.Inheritance(ws);
            Assert.Equal(4, template.Count);
            Assert.All(template.Values, version => Assert.Equal(64, version.Length));
            BoardDraft.CreateEmpty(ws.Folder, "custom", "Orchard");
            Workspaces.AddBoard(ws, "custom");
            WorkspaceDocuments.Export(ws, "custom");
            string Yaml(string key) => Path.Combine(ws.Folder, $"board-{key}.yaml");
            void Edit(string key, string original, string replacement) =>
                File.WriteAllText(Yaml(key), File.ReadAllText(Yaml(key)).Replace("name: " + original, "name: " + replacement));
            string BoardName(string key) => BoardDefinition.Load(Workspaces.BoardFolder(ws, key)).Board.Name;
            Edit("orchestrator", "Orchestrator", "Intake team");
            Edit("bug-factory", "Bug Factory", "Repairs");
            Edit("dark-factory", "Dark Factory", "Delivery");
            // A file can contain both inherited resources and independently authored ones.
            File.AppendAllText(Yaml("orchestrator"), "---\n" + File.ReadAllText(Yaml("custom")));
            File.Delete(Yaml("custom"));
            var skill = Path.Combine(Workspaces.SkillsFolder(ws), "workflow", "intake", "SKILL.md");
            AddGuidance(skill);

            FirstStart.Refresh(ws);
            Assert.Equal("Intake team", BoardName("orchestrator"));
            Assert.Equal("Repairs", BoardName("bug-factory"));
            WorkspaceSetup.Edit(ws, ws.Name, Workspaces.FollowTemplateMode, ["enterprise"], null, ["orchestrator", "dark-factory"]);
            WorkspaceSetup.Edit(ws, ws.Name, Workspaces.FollowTemplateMode, ["enterprise"], null);
            var links = Workspaces.Inheritance(ws);
            Assert.Equal(template["dark-factory"], links["dark-factory"]);
            links["orchestrator"] = "earlier-release";
            Workspaces.RecordRevisions(ws, links);
            FirstStart.Refresh(ws);

            Assert.Equal("Orchestrator", BoardName("orchestrator"));
            Assert.Equal("Repairs", BoardName("bug-factory"));
            Assert.Equal("Delivery", BoardName("dark-factory"));
            Assert.Equal("Orchard", BoardName("custom"));
            Assert.Contains("Owner guidance.", File.ReadAllText(skill));
            Assert.Contains("custom", Workspaces.Boards(ws));
            Assert.Equal(template["orchestrator"], Workspaces.Inheritance(ws)["orchestrator"]);
            Assert.DoesNotContain("bug-factory", Workspaces.Inheritance(ws).Keys);
            WorkspaceSetup.Edit(ws, ws.Name, Workspaces.LocalMode, [], null);
            Assert.Empty(Workspaces.Inheritance(ws));
            Assert.Throws<InvalidOperationException>(() => WorkspaceTemplates.InstallCopy(ws, "enterprise"));
            FirstStart.Refresh(ws);
            Assert.Equal("Repairs", BoardName("bug-factory"));
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Fact]
    public void PreviousLinkedEnterpriseReceivesTheNewDestinationWithItsDispatcher()
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create(Name(), empty: true);
        try
        {
            Workspaces.SetMode(ws, Workspaces.FollowTemplateMode, ["enterprise"]);
            Workspaces.RecordRevisions(ws, new()
            {
                ["orchestrator"] = "previous", ["bug-factory"] = "previous", ["dark-factory"] = "previous"
            });
            FirstStart.Refresh(ws);
            Assert.Equal(["orchestrator", "ux-factory", "bug-factory", "dark-factory"], Workspaces.Boards(ws));
            Assert.Equal(64, Workspaces.Inheritance(ws)["ux-factory"].Length);
            var file = Path.Combine(ws.Folder, "board-ux-factory.yaml");
            WorkspaceSetup.Edit(ws, ws.Name, Workspaces.FollowTemplateMode, ["enterprise"], null,
                ["orchestrator", "bug-factory", "dark-factory"]);
            File.WriteAllText(file, File.ReadAllText(file).Replace("name: UX Factory", "name: Our studio"));
            FirstStart.Refresh(ws);
            Assert.DoesNotContain("ux-factory", Workspaces.Inheritance(ws).Keys);
            Assert.Equal("Our studio", BoardDefinition.Load(Workspaces.BoardFolder(ws, "ux-factory")).Board.Name);
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Fact]
    public void InvalidLocalYamlCannotPartiallyApplyAnUpdate()
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create(Name(), template: "enterprise", inherit: true);
        try
        {
            var versions = Workspaces.Inheritance(ws);
            versions["dark-factory"] = "earlier-release";
            Workspaces.RecordRevisions(ws, versions);
            var file = Path.Combine(ws.Folder, "board-dark-factory.yaml");
            var authored = File.ReadAllText(file).Replace("name: Dark Factory", "name: Our delivery");
            File.WriteAllText(file, authored);
            var broken = Path.Combine(ws.Folder, "custom.yaml");
            File.WriteAllText(broken, "kind: Board\nboard: custom\nid: custom\nspec: {id: custom, name: Custom, start: missing}\n");
            Assert.Throws<InvalidDataException>(() => FirstStart.Refresh(ws));
            Assert.Equal(authored, File.ReadAllText(file));
            Assert.Equal("earlier-release", Workspaces.Inheritance(ws)["dark-factory"]);
            Assert.True(File.Exists(broken));
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Fact]
    public void ARepositoryCanExplicitlyInheritAndThenKeepAnIndependentCopy()
    {
        using var hold = Workspaces.Exclusive();
        var root = Directory.CreateTempSubdirectory("kugg-inheritance-").FullName;
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        var ws = WorkspaceSetup.Create(Name(), repositoryRoot: root, template: "dark-factory");
        try
        {
            WorkspaceSetup.Edit(ws, ws.Name, Workspaces.FollowTemplateMode, ["enterprise"], null,
                ["orchestrator", "ux-factory", "bug-factory", "dark-factory"]);
            Assert.Equal(["orchestrator", "ux-factory", "bug-factory", "dark-factory"], Workspaces.Boards(ws));
            WorkspaceSetup.Edit(ws, ws.Name, Workspaces.FollowTemplateMode, ["enterprise"], null, ["orchestrator", "dark-factory"]);
            var links = Workspaces.Inheritance(ws);
            links["orchestrator"] = "old";
            // A fresh checkout contains the authored YAML and skills, without generated board folders.
            var skill = Path.Combine(Workspaces.SkillsFolder(ws), "workflow", "intake", "SKILL.md");
            AddGuidance(skill);
            TestWorkspace.DeleteDirectory(Path.Combine(ws.Folder, Workspaces.BoardsFolderName));
            Workspaces.RecordRevisions(ws, links);
            FirstStart.Refresh(ws);
            Assert.Contains("Owner guidance.", File.ReadAllText(skill));
            Assert.NotEqual("old", Workspaces.Inheritance(ws)["orchestrator"]);
            Assert.Equal(4, Workspaces.Boards(ws).Count);
            WorkspaceSetup.Edit(ws, ws.Name, Workspaces.LocalMode, [], null);
            Assert.Empty(Workspaces.Inheritance(ws));
            Assert.Equal(4, Workspaces.Boards(ws).Count);
            Assert.Equal(root, Workspaces.Find(ws.Id)?.RepositoryRoot);
        }
        finally
        {
            TestWorkspace.DeleteDirectory(Path.Combine(Workspaces.Root, ws.Id));
            TestWorkspace.DeleteDirectory(root);
        }
    }

    private static void AddGuidance(string skill)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(skill)!);
        File.Copy(Path.Combine(Kugg.Infrastructure.Home.HomeLayout.Skills, "workflow", "intake", "SKILL.md"), skill);
        File.AppendAllText(skill, "\nOwner guidance.\n");
    }
}
