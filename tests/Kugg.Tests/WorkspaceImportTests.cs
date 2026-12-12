using Kugg.Boards;
using Kugg.Engine;

namespace Kugg.Tests;

public sealed class WorkspaceImportTests : IDisposable
{
    private readonly WorkspaceInfo _workspace = WorkspaceSetup.Create("Workspace import " + Guid.NewGuid().ToString("N"), empty: true);
    private const string Template = FirstStart.DefaultBoard;

    public void Dispose() => TestWorkspace.DeleteDirectory(_workspace.Folder);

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
    public void ImportIntoAnEmptyLocalWorkspaceInstallsEditableDefinitionsAndSkills()
    {
        WorkspaceSetup.Edit(_workspace, "Triage", "local", [], Template);

        var packaged = KuggSkills.GlobalFiles().First(f => f.RelativePath.EndsWith("/SKILL.md"));
        var skill = Path.Combine(Workspaces.SkillsFolder(_workspace), packaged.RelativePath);
        Assert.Equal(packaged.Content, File.ReadAllBytes(skill));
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
    public void FollowingReplacesDefinitionsAndSkillsButPreservesOwnerDecisions()
    {
        WorkspaceSetup.Edit(_workspace, _workspace.Name, "local", [], Template);
        var memory = Directory.CreateDirectory(Path.Combine(Workspaces.BoardFolder(_workspace, Template), "memory"));
        var note = Path.Combine(memory.FullName, "triage.md");
        File.WriteAllText(note, "Escalate to the shift lead.");
        var file = KuggSkills.GlobalFiles().First(f => f.RelativePath.EndsWith("/SKILL.md"));
        var skill = Path.Combine(Workspaces.SkillsFolder(_workspace), file.RelativePath);
        File.AppendAllText(skill, "\nLocal edit.\n");
        WorkspaceSetup.Edit(_workspace, _workspace.Name, "follow-template", [Template], null);
        FirstStart.Refresh(_workspace, [Template]);
        Assert.Equal(file.Content, File.ReadAllBytes(skill));
        Assert.Equal("Escalate to the shift lead.", File.ReadAllText(note));
    }

    [Fact]
    public void ImportRejectsFollowedWorkspacesUntilSwitchedToLocal()
    {
        WorkspaceSetup.Edit(_workspace, _workspace.Name, "follow-template", [Template], null);
        Assert.Throws<InvalidDataException>(() => WorkspaceSetup.Edit(_workspace, _workspace.Name, null, null, Template));
        Assert.Empty(Workspaces.Boards(_workspace));
        WorkspaceSetup.Edit(_workspace, _workspace.Name, "local", [], Template);
        Assert.Equal("local", Workspaces.Settings(_workspace).Mode);
        Assert.Equal([Template], Workspaces.Boards(_workspace));
    }
}
