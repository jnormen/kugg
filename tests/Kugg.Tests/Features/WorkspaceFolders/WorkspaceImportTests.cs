using Kugg.Dashboard.Features.Skills;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.Repositories;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Tests.Features.WorkspaceFolders;

public sealed class WorkspaceImportTests : IDisposable
{
    private readonly WorkspaceInfo _workspace = WorkspaceSetup.Create("Workspace import " + Guid.NewGuid().ToString("N"), empty: true);
    private const string Template = FirstStart.DefaultBoard;

    public void Dispose() => TestWorkspace.DeleteDirectory(_workspace.Folder);

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task RepositoryWorkspace_IsExplicitPersistentAndConfinedToTheCheckout()
    {
        var repo = Directory.CreateTempSubdirectory("kugg-owned-").FullName;
        var git = new GitCli(new ProcessRunner());
        var token = TestContext.Current.CancellationToken;
        var name = "Orchard " + Guid.NewGuid().ToString("N")[..8];
        Assert.True((await git.RunAsync(repo, "init -q -b main", token)).Succeeded);
        var ws = WorkspaceSetup.Create(name, repositoryRoot: repo);
        try
        {
            Assert.Equal(Path.Combine(repo, ".kugg", "workspaces", ws.Id), ws.Folder);
            Assert.Equal(ws, Workspaces.Find(ws.Id));
            Assert.Equal(ws, WorkspaceRepos.Join(repo));
            Assert.Equal(ws, WorkspaceRepos.Join(ws.Folder));
            Assert.Equal(repo, Assert.Single(WorkspaceRepos.Of(ws)).Path);
            Assert.Empty(WorkspaceRepos.Of(_workspace));
            Assert.Throws<InvalidOperationException>(() => WorkspaceRepos.Add(ws, _workspace.Folder));
            Assert.Throws<InvalidOperationException>(() => WorkspaceRepos.Assign(_workspace, repo));
            Assert.Throws<InvalidOperationException>(() => WorkspaceRepos.Remove(ws, repo));
            Assert.Throws<InvalidDataException>(() => WorkspaceSetup.Edit(ws, name, Workspaces.FollowTemplateMode, [Template], null));
            Assert.Throws<InvalidOperationException>(() => WorkspaceSetup.Create(name, repositoryRoot: repo));
            var board = Path.Combine(ws.Folder, $"board-{Template}.yaml");
            var manifest = File.ReadAllText(board);
            Assert.DoesNotContain(repo, manifest);
            Assert.DoesNotContain(".boards/", (await git.RunAsync(repo, "status --porcelain --untracked-files=all", token)).Output);
            Assert.False(File.Exists(Path.Combine(ws.Folder, "repos.json")));
            Assert.False(Path.GetRelativePath(repo, BoardFolders.StateFolder(repo, Template)).StartsWith(".kugg", StringComparison.Ordinal));
            WorkspaceSetup.Edit(ws, "Fruit", Workspaces.LocalMode, [], null);
            Assert.Equal("Fruit", WorkspaceRepos.WorkspaceOf(repo)?.Name);
            var moved = ws.Folder + "-moved";
            BoardFolders.MoveDirectory(ws.Folder, moved);
            try
            {
                var missing = Assert.IsType<WorkspaceInfo>(Workspaces.Find(ws.Id));
                Assert.Empty(Workspaces.Boards(missing));
                Assert.Throws<InvalidDataException>(() => WorkspaceSetup.Edit(missing, "Lost", null, null, null));
                Assert.False(Directory.Exists(ws.Folder));
                if (!OperatingSystem.IsWindows())
                {
                    Directory.CreateSymbolicLink(ws.Folder, moved);
                    try
                    {
                        var linked = Assert.Single(Workspaces.All(), item => item.Id == ws.Id);
                        Assert.Empty(Workspaces.Boards(linked));
                        var skills = new Kugg.Dashboard.Features.Skills.SkillsApi(new("http://localhost/", repo, new BoardIndex(repo, () => [])));
                        Assert.Equal(409, skills.List(ws.Id, null).Item1);
                        Assert.Equal(404, skills.ReadFile("workspace", ws.Id, null, "workflow/build", null).Item1);
                        Assert.Throws<InvalidDataException>(() => BoardFolders.DirectoryFor(repo, Template));
                        Assert.Throws<InvalidOperationException>(() => WorkspaceRepos.Assign(_workspace, repo));
                        Workspaces.Delete(linked);
                    }
                    finally { Directory.Delete(ws.Folder); }
                }
                else
                {
                    // A concurrent workspace listing can still be reading the local registration.
                    var link = Path.Combine(Workspaces.Root, ws.Id, RepositoryWorkspace.Link);
                    using var reader = File.OpenRead(link);
                    var released = Task.Delay(400, token).ContinueWith(_ => reader.Dispose(), TaskScheduler.Default);
                    Workspaces.Delete(missing);
                    await released;
                }
            }
            finally { BoardFolders.MoveDirectory(moved, ws.Folder); }
            Assert.Equal(manifest, File.ReadAllText(board));
            Assert.Null(WorkspaceRepos.WorkspaceOf(repo));
            Assert.Null(Workspaces.Find(ws.Id));
            TestWorkspace.DeleteDirectory(Path.Combine(ws.Folder, ".boards"));
            var opened = RepositoryWorkspace.Open(repo, ws.Folder);
            Assert.Equal("Fruit", opened.Name);
            Assert.Equal(Template, BoardDefinition.Load(BoardFolders.DirectoryFor(repo, Template)).Board.Id);
            Assert.Equal(opened, WorkspaceRepos.WorkspaceOf(repo));
            Assert.False(Directory.Exists(Path.Combine(repo, ".kugg", "workspaces", "unknown")));
        }
        finally
        {
            if (Workspaces.Find(ws.Id) != null) Workspaces.Delete(ws);
            TestWorkspace.DeleteDirectory(repo);
        }
    }

    [Fact]
    public void CopyIncludesTheLocalYamlAndItsAuthoredAssets()
    {
        BoardDraft.CreateEmpty(_workspace.Folder, "intake", "Inbox");
        Workspaces.AddBoard(_workspace, "intake");
        WorkspaceDocuments.Export(_workspace, "intake");
        var source = Path.Combine(_workspace.Folder, "board-intake.yaml");
        var authored = File.ReadAllText(source).Replace("name: Inbox", "name: Triage")
            + "---\nkind: File\nboard: intake\nid: notes/example.txt\nspec: Keep a copy\n";
        File.WriteAllText(source, authored);

        var copy = WorkspaceSetup.Create("Copied " + Guid.NewGuid().ToString("N"), _workspace);
        try
        {
            var board = Workspaces.BoardFolder(copy, "intake");
            Assert.Equal("Triage", BoardDefinition.Load(board).Board.Name);
            Assert.Equal("Keep a copy", File.ReadAllText(Path.Combine(board, "notes", "example.txt")));
            Assert.Equal(authored, File.ReadAllText(Path.Combine(copy.Folder, "board-intake.yaml")));
        }
        finally { TestWorkspace.DeleteDirectory(copy.Folder); }
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public void ImportIntoAnEmptyLocalWorkspaceInstallsDefinitionsWithSharedSkills()
    {
        WorkspaceSetup.Edit(_workspace, "Triage", "local", [], Template);

        var packaged = KuggSkills.GlobalFiles().First(f => f.RelativePath.EndsWith("/SKILL.md"));
        var skill = Path.Combine(Workspaces.SkillsFolder(_workspace), packaged.RelativePath);
        Assert.False(File.Exists(skill));
        Assert.Equal(packaged.Content, File.ReadAllBytes(Path.Combine(HomeLayout.Skills, packaged.RelativePath)));
        Directory.CreateDirectory(Path.GetDirectoryName(skill)!);
        File.WriteAllBytes(skill, packaged.Content);
        var portable = Path.Combine(_workspace.Folder, $"board-{Template}.yaml");
        var edited = File.ReadAllText(portable).Replace("name: Dark Factory", "name: Triage");
        File.WriteAllText(portable, edited);
        File.AppendAllText(skill, "\nTeam guidance.\n");

        WorkspaceDocuments.LoadLocal(_workspace);

        Assert.Equal([Template], Workspaces.Boards(_workspace));
        Assert.Equal("Triage", BoardDefinition.Load(Workspaces.BoardFolder(_workspace, Template)).Board.Name);
        Assert.Equal(edited, File.ReadAllText(portable));
        Assert.Contains("Team guidance.", File.ReadAllText(skill));
    }

    [Fact]
    public void InvalidLocalDocumentsLeaveTheImportAndWorkspaceEditUnapplied()
    {
        var manifest = Workspaces.ManifestPath(_workspace.Folder);
        var original = File.ReadAllText(manifest);
        File.WriteAllText(Path.Combine(_workspace.Folder, "custom.yaml"), "kind: Step\nboard: triage\nid: [invalid\n");
        Assert.ThrowsAny<YamlDotNet.Core.YamlException>(() => WorkspaceSetup.Edit(_workspace, "Other", "local", [], Template));
        Assert.Equal(original, File.ReadAllText(manifest));
        Assert.Empty(Workspaces.Boards(_workspace));
        Assert.False(Directory.Exists(Workspaces.SkillsFolder(_workspace)));
        Assert.False(Directory.Exists(Workspaces.BoardFolder(_workspace, Template)));
    }

    [Fact]
    public void EnablingInheritanceSharesDefaultsAndKeepsLocalSkillsAndDecisions()
    {
        WorkspaceSetup.Edit(_workspace, _workspace.Name, "local", [], Template);
        var memory = Directory.CreateDirectory(Path.Combine(Workspaces.BoardFolder(_workspace, Template), "memory"));
        var note = Path.Combine(memory.FullName, "triage.md");
        File.WriteAllText(note, "Escalate to the shift lead.");
        var file = KuggSkills.GlobalFiles().First(f => f.RelativePath.EndsWith("/SKILL.md"));
        var skill = Path.Combine(Workspaces.SkillsFolder(_workspace), file.RelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(skill)!);
        File.WriteAllBytes(skill, file.Content);
        File.AppendAllText(skill, "\nLocal edit.\n");
        var local = File.ReadAllBytes(skill);
        var guide = KuggSkills.GlobalFiles().First(f => f.RelativePath.EndsWith("/GUIDE.md", StringComparison.Ordinal));
        var missing = Path.Combine(Workspaces.SkillsFolder(_workspace), guide.RelativePath);
        Assert.False(File.Exists(missing));
        WorkspaceSetup.Edit(_workspace, _workspace.Name, "follow-template", [Template], null);
        FirstStart.Refresh(_workspace);
        Assert.Equal(local, File.ReadAllBytes(skill));
        Assert.False(File.Exists(missing));
        Assert.Equal(guide.Content, File.ReadAllBytes(Path.Combine(HomeLayout.Skills, guide.RelativePath)));
        Assert.Equal("Escalate to the shift lead.", File.ReadAllText(note));
    }

    [Fact]
    public void SavingInstallsTheBoardAndPreventsADuplicateImport()
    {
        WorkspaceSetup.Edit(_workspace, _workspace.Name, "follow-template", [Template], null);
        Assert.Throws<InvalidDataException>(() => WorkspaceSetup.Edit(_workspace, _workspace.Name, null, null, Template));
        Assert.Equal([Template], Workspaces.Boards(_workspace));
        WorkspaceSetup.Edit(_workspace, _workspace.Name, "local", [], null);
        Assert.Throws<InvalidDataException>(() => WorkspaceSetup.Edit(_workspace, _workspace.Name, "local", [], Template));
        Assert.Equal("local", Workspaces.Settings(_workspace).Mode);
        Assert.Equal([Template], Workspaces.Boards(_workspace));
    }
}
