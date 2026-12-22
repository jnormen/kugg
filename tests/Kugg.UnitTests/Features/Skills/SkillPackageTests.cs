using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.UnitTests.Features.Skills;

public sealed class SkillPackageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("kugg-package-").FullName;
    public void Dispose() => TestWorkspace.DeleteDirectory(_root);

    [Fact]
    public void FreshCatalogOffersOneDocumentationGuideAndOnlyActiveRoles()
    {
        var sut = KuggSkills.Defaults().Select(f => f.RelativePath).ToHashSet();
        Assert.Contains("docs/documentation-workflow/SKILL.md", sut);
        foreach (var id in new[] { "docs/suggest-doc-modules", "workflow/triage", "workflow/text-edit" })
            Assert.DoesNotContain(id + "/SKILL.md", sut);
        Assert.Contains("workflow/pr-feedback/review_snapshot.py", sut);
        Assert.Contains("workflow/pr-approve/review_snapshot.py", sut);
    }

    [Theory]
    [InlineData("enterprise", "build")]
    [InlineData("github-factory", "build")]
    [InlineData("dark-factory", "docs")]
    [InlineData("bug-factory", "docs")]
    public void InstalledAuthorsUseOneDocumentationReference(string template, string step)
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create("Guides " + Guid.NewGuid().ToString("N"), template: template, inherit: true);
        try
        {
            var folder = Workspaces.BoardFolder(ws, template == "enterprise" ? "dark-factory" : template);
            var sut = Kugg.Features.Boards.Definitions.BoardDefinition.Load(folder);
            var author = Assert.Single(sut.Steps[step].Agents);
            Assert.Contains("docs/documentation-workflow", author.SupportingSkills());
            Assert.DoesNotContain("docs/suggest-doc-modules", author.SupportingSkills());
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Fact]
    public void UpgradeKeepsWholeRetiredSkillsWithOwnerChanges()
    {
        var old = new SkillPackage(KuggSkills.CompatibilityFiles());
        old.Sync(_root);
        var modified = Path.Combine(_root, "workflow/triage");
        var extended = Path.Combine(_root, "workflow/text-edit");
        File.AppendAllText(Path.Combine(modified, "GUIDE.md"), "Owner notes");
        File.WriteAllText(Path.Combine(extended, "notes.txt"), "Keep");

        SkillPackage.Global.Sync(_root);
        SkillPackage.Global.Sync(_root);

        Assert.False(Directory.Exists(Path.Combine(_root, "docs/suggest-doc-modules")));
        Assert.True(File.Exists(Path.Combine(modified, "SKILL.md")));
        Assert.EndsWith("Owner notes", File.ReadAllText(Path.Combine(modified, "GUIDE.md")));
        Assert.True(File.Exists(Path.Combine(extended, "SKILL.md")));
        Assert.Equal("Keep", File.ReadAllText(Path.Combine(extended, "notes.txt")));
    }

    [Fact]
    public void UpgradeOnlyReplacesAndRetiresUnmodifiedFiles()
    {
        var old = new SkillPackage([
            new("test/SKILL.md", "old"u8.ToArray()), new("test/guide.md", "guide"u8.ToArray()),
            new("test/obsolete.md", "obsolete"u8.ToArray()), new("test/helper.py", "helper"u8.ToArray())]);
        var next = new SkillPackage([
            new("test/SKILL.md", "new"u8.ToArray()), new("test/guide.md", "new guide"u8.ToArray()),
            new("test/added.md", "added"u8.ToArray()), new("test/local.md", "conflict"u8.ToArray())]);
        string FileAt(string file) => Path.Combine(_root, "test", file);
        old.Sync(_root);
        foreach (var file in new[] { "local.md", "guide.md", "helper.py", "mine.txt" })
            File.WriteAllText(FileAt(file), "mine");
        Assert.True(next.NeedsUpdate(_root));
        next.Sync(_root);
        Assert.False(next.NeedsUpdate(_root));
        Assert.Equal("new", File.ReadAllText(FileAt("SKILL.md")));
        Assert.Equal("added", File.ReadAllText(FileAt("added.md")));
        Assert.False(File.Exists(FileAt("obsolete.md")));
        new SkillPackage([]).Sync(_root);
        Assert.Equal(["guide.md", "helper.py", "local.md", "mine.txt"],
            Directory.EnumerateFiles(Path.Combine(_root, "test")).Select(Path.GetFileName).Order());
        Assert.All(Directory.EnumerateFiles(Path.Combine(_root, "test")), file => Assert.Equal("mine", File.ReadAllText(file)));
    }

    [Fact]
    public void FirstReceiptRecognizesLineEndingsButNeverAdoptsAnOwnersVersion()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "notes")).FullName;
        var skill = Path.Combine(folder, "SKILL.md");
        var guide = Path.Combine(folder, "GUIDE.md");
        File.WriteAllText(skill, "default\r\n");
        File.WriteAllText(guide, "local");
        new SkillPackage([new("notes/SKILL.md", "default\n"u8.ToArray()), new("notes/GUIDE.md", "guide"u8.ToArray())]).Sync(_root);
        new SkillPackage([new("notes/SKILL.md", "revision"u8.ToArray())]).Sync(_root);
        Assert.Equal("revision", File.ReadAllText(skill));
        Assert.Equal("local", File.ReadAllText(guide));
    }

    [Fact]
    public void ReceiptCannotRetireFilesOutsideTheSkillLibrary()
    {
        var root = Directory.CreateDirectory(Path.Combine(_root, "skills")).FullName;
        var owner = Path.Combine(_root, "owner.txt");
        File.WriteAllText(owner, "keep");
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(owner)));
        File.WriteAllText(Path.Combine(root, ".kugg-package.json"), "{\"../owner.txt\":\"" + hash + "\"}");
        Assert.Throws<InvalidDataException>(() => new SkillPackage([]).Sync(root));
        Assert.Equal("keep", File.ReadAllText(owner));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NewBoardsUseSharedSkillsAndGuidelinesWithoutLocalCopies(bool inherit)
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create("Shared " + Guid.NewGuid().ToString("N"), template: "enterprise", inherit: inherit);
        try
        {
            FirstStart.Refresh(ws);
            var board = Workspaces.BoardFolder(ws, "dark-factory");
            Assert.Equal(SkillCatalog.GlobalScope, SkillCatalog.Resolve("workflow/build", board)?.Scope);
            Assert.Equal(SkillCatalog.GlobalScope, SkillCatalog.Resolve("guidelines/project-stack", board)?.Scope);
            Assert.False(Directory.Exists(Workspaces.SkillsFolder(ws)));
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Fact]
    public void MigrationRequiresAnIntactSkillAndAnActiveUnmodifiedGlobalOriginal()
    {
        var shared = Path.Combine(_root, "shared");
        var local = Path.Combine(_root, "local");
        var sut = new SkillPackage([
            new("shared/SKILL.md", "shared"u8.ToArray()), new("different/SKILL.md", "default"u8.ToArray()),
            new("missing/SKILL.md", "keep"u8.ToArray()), new("missing/script.py", "helper"u8.ToArray()),
            new("hidden/example/SKILL.md", "keep"u8.ToArray())]);
        sut.Sync(shared);
        sut.Sync(local);
        File.WriteAllText(Path.Combine(shared, "different", "SKILL.md"), "Custom global");
        File.WriteAllText(Path.Combine(shared, "hidden", "SKILL.md"), "Flat skill");
        File.Delete(Path.Combine(local, "missing", "script.py"));

        sut.RemoveWorkspacePackage(local, shared);

        Assert.False(Directory.Exists(Path.Combine(local, "shared")));
        Assert.Equal("default", File.ReadAllText(Path.Combine(local, "different", "SKILL.md")));
        Assert.Equal("Custom global", File.ReadAllText(Path.Combine(shared, "different", "SKILL.md")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(local, "missing", "SKILL.md")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(local, "hidden", "example", "SKILL.md")));
        Assert.False(sut.HasWorkspacePackage(local));
    }

    [Fact]
    public void ExistingWorkspaceKeepsEachEditedFolderAndDropsOnlyWholeDefaults()
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create("Existing " + Guid.NewGuid().ToString("N"), template: "enterprise", inherit: true);
        try
        {
            var root = Workspaces.SkillsFolder(ws);
            new SkillPackage(KuggSkills.GlobalFiles().Concat(KuggSkills.WorkspaceFiles())).Sync(root);
            var guide = Path.Combine(root, "workflow", "build", "GUIDE.md");
            var extra = Path.Combine(root, "workflow", "repair", "private.txt");
            File.AppendAllText(guide, "Owner note");
            File.WriteAllText(extra, "Keep");
            FirstStart.Refresh(ws);
            FirstStart.Refresh(ws);
            Assert.EndsWith("Owner note", File.ReadAllText(guide));
            Assert.Equal("Keep", File.ReadAllText(extra));
            var board = Workspaces.BoardFolder(ws, "dark-factory");
            Assert.Equal(SkillCatalog.WorkspaceScope, SkillCatalog.Resolve("workflow/build", board)?.Scope);
            Assert.Equal(SkillCatalog.WorkspaceScope, SkillCatalog.Resolve("workflow/repair", board)?.Scope);
            Assert.Equal(SkillCatalog.GlobalScope, SkillCatalog.Resolve("workflow/intake", board)?.Scope);
            Assert.False(Directory.Exists(Path.Combine(root, "guidelines")));
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Fact]
    public void OptingOutPreservesUsedSharedSkillsOnlyOnTheDetachedBoard()
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create("Detach " + Guid.NewGuid().ToString("N"), template: "enterprise", inherit: true);
        try
        {
            var detached = Workspaces.BoardFolder(ws, "dark-factory");
            var linked = Workspaces.BoardFolder(ws, "bug-factory");
            var before = SkillCatalog.Resolve("workflow/build", detached)!;
            WorkspaceSetup.Edit(ws, ws.Name, Workspaces.FollowTemplateMode, ["enterprise"], null,
                ["orchestrator", "bug-factory", "ux-factory"]);
            FirstStart.Refresh(ws);
            var pinned = SkillCatalog.Resolve(before.Id, detached)!;
            Assert.Equal(SkillCatalog.BoardScope, pinned.Scope);
            Assert.Equal(File.ReadAllBytes(before.SkillFile), File.ReadAllBytes(pinned.SkillFile));
            Assert.Equal(SkillCatalog.GlobalScope, SkillCatalog.Resolve(before.Id, linked)?.Scope);
            Assert.Equal(SkillCatalog.GlobalScope, SkillCatalog.Resolve("workflow/repair", detached)?.Scope);
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Fact]
    public void MixedAndIndependentWorkspacesKeepExistingVersions()
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create("Mixed " + Guid.NewGuid().ToString("N"), template: "enterprise", inherit: true);
        try
        {
            WorkspaceSetup.Edit(ws, ws.Name, Workspaces.FollowTemplateMode, ["enterprise"], null, ["orchestrator"]);
            var root = Workspaces.SkillsFolder(ws);
            new SkillPackage(KuggSkills.Defaults()).Sync(root);
            var guide = KuggSkills.WorkspaceFiles().First(f => f.RelativePath.EndsWith("/GUIDE.md", StringComparison.Ordinal));
            var path = Path.Combine(root, guide.RelativePath);
            FirstStart.Refresh(ws);
            Assert.Equal(guide.Content, File.ReadAllBytes(path));
            WorkspaceSetup.Edit(ws, ws.Name, Workspaces.LocalMode, [], null);
            FirstStart.Refresh(ws);
            Assert.Equal(guide.Content, File.ReadAllBytes(path));
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Fact]
    public void SkillOnlyReleaseRefreshesAnInheritedWorkspaceWithoutResettingBoardEdits()
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create("Skill update " + Guid.NewGuid().ToString("N"), template: "dark-factory", inherit: true);
        try
        {
            var root = Workspaces.SkillsFolder(ws);
            var yaml = Path.Combine(ws.Folder, "board-dark-factory.yaml");
            File.AppendAllText(yaml, "\n# owner note\n");
            var before = File.ReadAllText(yaml);
            var guideline = KuggSkills.WorkspaceFiles().First(f => f.RelativePath.EndsWith("/SKILL.md", StringComparison.Ordinal));
            var edited = Path.Combine(root, "workflow", "build", "SKILL.md");
            new SkillPackage(KuggSkills.Defaults().Select(f => f.RelativePath == guideline.RelativePath
                ? f with { Content = "old"u8.ToArray() } : f)).Sync(root);
            File.AppendAllText(edited, "\nMy instructions.\n");
            var broken = Path.Combine(ws.Folder, "broken.yaml");
            File.WriteAllText(broken, "kind: Board\nboard: bad\nid: bad\nspec: {id: bad, start: missing}\n");
            Assert.Throws<InvalidDataException>(() => FirstStart.Refresh(ws));
            Assert.Equal("old", File.ReadAllText(Path.Combine(root, guideline.RelativePath)));
            File.Delete(broken);
            FirstStart.Refresh(ws);
            FirstStart.Refresh(ws);
            Assert.False(File.Exists(Path.Combine(root, guideline.RelativePath)));
            var id = guideline.RelativePath[..^"/SKILL.md".Length];
            var resolved = SkillCatalog.Resolve(id, Workspaces.BoardFolder(ws, "dark-factory"));
            Assert.Equal(guideline.Content, File.ReadAllBytes(resolved!.SkillFile));
            Assert.Contains("My instructions.", File.ReadAllText(edited));
            Assert.Equal(before, File.ReadAllText(yaml));
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }
}
