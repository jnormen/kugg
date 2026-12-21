using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.UnitTests.Features.Skills;

public sealed class SkillPackageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("kugg-package-").FullName;
    public void Dispose() => TestWorkspace.DeleteDirectory(_root);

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

    [Fact]
    public void MixedWorkspaceOnlyAddsMissingDefaultsAndAnIndependentCopyStaysUntouched()
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceSetup.Create("Mixed " + Guid.NewGuid().ToString("N"), template: "enterprise", inherit: true);
        try
        {
            WorkspaceSetup.Edit(ws, ws.Name, Workspaces.FollowTemplateMode, ["enterprise"], null, ["orchestrator"]);
            var root = Workspaces.SkillsFolder(ws);
            var guide = KuggSkills.WorkspaceFiles().First(f => f.RelativePath.EndsWith("/GUIDE.md", StringComparison.Ordinal));
            var path = Path.Combine(root, guide.RelativePath);
            File.Delete(path);
            var old = new SkillPackage([new("extra/helper.txt", "old"u8.ToArray())]);
            old.Sync(root);
            FirstStart.Refresh(ws);
            Assert.Equal(guide.Content, File.ReadAllBytes(path));
            Assert.True(File.Exists(Path.Combine(root, "extra", "helper.txt")));

            WorkspaceSetup.Edit(ws, ws.Name, Workspaces.LocalMode, [], null);
            File.Delete(path);
            FirstStart.Refresh(ws);
            Assert.False(File.Exists(path));
            Assert.True(File.Exists(Path.Combine(root, "extra", "helper.txt")));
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
            File.AppendAllText(edited, "\nMy instructions.\n");
            var old = new SkillPackage([new(guideline.RelativePath, "old"u8.ToArray()), new("retired/helper.txt", "old"u8.ToArray())]);
            File.Delete(Path.Combine(root, guideline.RelativePath));
            old.Sync(root);
            var retired = Path.Combine(root, "retired", "helper.txt");
            Assert.True(File.Exists(retired));
            var broken = Path.Combine(ws.Folder, "broken.yaml");
            File.WriteAllText(broken, "kind: Board\nboard: bad\nid: bad\nspec: {id: bad, start: missing}\n");
            Assert.Throws<InvalidDataException>(() => FirstStart.Refresh(ws));
            Assert.True(File.Exists(retired));
            Assert.Equal("old", File.ReadAllText(Path.Combine(root, guideline.RelativePath)));
            File.Delete(broken);
            FirstStart.Refresh(ws);
            FirstStart.Refresh(ws);
            Assert.False(File.Exists(retired));
            Assert.Equal(guideline.Content, File.ReadAllBytes(Path.Combine(root, guideline.RelativePath)));
            Assert.Contains("My instructions.", File.ReadAllText(edited));
            Assert.Equal(before, File.ReadAllText(yaml));
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }
}
