using Kugg.Features.Boards.Definitions;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.UnitTests.Features.WorkspaceFolders;

public sealed class WorkspaceDocumentTests
{
    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("\n\n")]
    [InlineData("    first line\nnext line")]
    [InlineData("\n    first line\n\n")]
    [InlineData("---\n# example\n")]
    public void FileDocumentsPreserveText(string text)
    {
        const string path = "agent notes/example #1.yaml";
        var source = WorkspaceResources.FromFile("custom", path, text);
        var parsed = WorkspaceResources.Parse(Assert.Single(WorkspaceResources.Split(source.Document)));

        Assert.Equal(path, parsed.Path);
        Assert.Equal(text, parsed.Text);
    }

    [Fact]
    public void FindsTheWorkspaceByKindWhenTheStandardFilenameContainsABoard()
    {
        var folder = Directory.CreateTempSubdirectory("workspace-manifest-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "workspace.yaml"), "kind: Board\nboard: catalog\nid: catalog\nspec: {}\n");
            var manifest = Path.Combine(folder.FullName, "definitions.YML");
            const string asset = "{kind: File, board: catalog, id: readme.md, spec: Notes}";
            File.WriteAllText(manifest, "# Preamble\n--- {'kind': 'Workspace', name: Before, boards: []}\n--- " + asset);
            var workspace = new WorkspaceInfo("custom", "Before", folder.FullName);
            Workspaces.Rename(workspace, "After");

            Assert.Equal(manifest, Workspaces.ManifestPath(folder.FullName));
            var docs = WorkspaceResources.Split(File.ReadAllText(manifest));
            Assert.Contains("name: After", docs.Single(WorkspaceResources.IsWorkspace));
            Assert.Equal(asset, docs.Single(d => WorkspaceResources.BoardIdOf(d) == "catalog").TrimEnd());
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void FailedExportRestoresRuntimeFilesAndPreviouslyWrittenDocuments()
    {
        var folder = Directory.CreateTempSubdirectory("workspace-publish-");
        try
        {
            var workspace = new WorkspaceInfo("custom", "Catalog", folder.FullName);
            var board = Workspaces.BoardFolder(workspace, "catalog");
            Directory.CreateDirectory(board);
            var notes = Path.Combine(board, "notes.md");
            File.WriteAllText(notes, "original\r\n");
            const string source = "kind: File\nboard: catalog\nid: notes.md\nspec: original\n";
            var existing = Path.Combine(folder.FullName, "resources.yml");
            File.WriteAllText(existing, source);
            // The new File document needs its own destination. A directory occupying it makes that last write fail.
            Directory.CreateDirectory(Path.Combine(folder.FullName, "board-catalog.yaml"));
            var changes = new Dictionary<string, string?> { ["./notes.md"] = "changed\n", ["./added.md"] = "new" };

            Assert.ThrowsAny<IOException>(() => WorkspaceDocuments.Export(workspace, "catalog", changes));
            Assert.Equal("original\r\n", File.ReadAllText(notes));
            Assert.False(File.Exists(Path.Combine(board, "added.md")));
            Assert.Equal(source, File.ReadAllText(existing));
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("boards")]
    [InlineData("templates")]
    public void NullWorkspaceListsAreReportedAsInvalidYaml(string field)
    {
        var folder = Directory.CreateTempSubdirectory("workspace-validation-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "workspace.yaml"), $"kind: Workspace\n{field}: null\n");
            Assert.Throws<YamlDotNet.Core.YamlException>(() => Workspaces.Settings(new("custom", "Custom", folder.FullName)));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void LocalReloadValidatesEveryBoardBeforePublishingAndRemovesDeletedAssets()
    {
        var folder = Directory.CreateTempSubdirectory("workspace-reload-");
        try
        {
            var workspace = new WorkspaceInfo("custom", "Custom", folder.FullName);
            var manifest = Path.Combine(folder.FullName, "workspace.yaml");
            var source = "kind: Workspace\nboards: [catalog, archive]\n---\n" + Board("catalog") + "---\n" + Board("archive");
            const string asset = "---\nkind: File\nboard: catalog\nid: help/notes.txt\nspec: Retire me\n";
            File.WriteAllText(manifest, source + asset);
            WorkspaceDocuments.LoadLocal(workspace);
            var catalog = Workspaces.BoardFolder(workspace, "catalog");
            var notes = Path.Combine(catalog, "help", "notes.txt");
            var memory = Directory.CreateDirectory(Path.Combine(catalog, "memory"));
            File.WriteAllText(Path.Combine(memory.FullName, "decision.md"), "Keep this");
            File.WriteAllBytes(Path.Combine(catalog, "sample.bin"), [0xff, 0x00]);
            File.WriteAllText(Path.Combine(catalog, "local-only.sh"), "owner's script");
            Assert.True(File.Exists(notes));

            var revised = source.Replace("name: catalog", "name: Revised");
            File.WriteAllText(manifest, revised.Replace("name: archive", "name: ''"));
            Assert.Throws<InvalidDataException>(() => WorkspaceDocuments.LoadLocal(workspace));
            Assert.Equal("catalog", BoardDefinition.Load(catalog).Board.Name);
            Assert.True(File.Exists(notes));

            File.WriteAllText(manifest, revised + "---\nkind: CardType\nboard: archive\nid: request\nspec: {id: wrong}\n");
            Assert.Throws<InvalidDataException>(() => WorkspaceDocuments.LoadLocal(workspace));
            Assert.Equal("catalog", BoardDefinition.Load(catalog).Board.Name);

            File.WriteAllText(manifest, revised);
            WorkspaceDocuments.LoadLocal(workspace);
            Assert.Equal("Revised", BoardDefinition.Load(catalog).Board.Name);
            Assert.False(File.Exists(notes));
            Assert.Equal("Keep this", File.ReadAllText(Path.Combine(memory.FullName, "decision.md")));
            Assert.Equal(new byte[] { 0xff, 0x00 }, File.ReadAllBytes(Path.Combine(catalog, "sample.bin")));
            Assert.Equal("owner's script", File.ReadAllText(Path.Combine(catalog, "local-only.sh")));

            WorkspaceDocuments.Export(workspace, "catalog");
            var resources = WorkspaceResources.Files(folder.FullName).Values.SelectMany(f => f)
                .Where(d => WorkspaceResources.BoardIdOf(d) == "catalog").Select(WorkspaceResources.Parse).ToList();
            Assert.Contains(resources, r => r.Path == "local-only.sh" && r.Text == "owner's script");
            Assert.DoesNotContain(resources, r => r.Path == "sample.bin" || r.Path.StartsWith("memory/"));
        }
        finally { folder.Delete(true); }
    }

    private static string Board(string key) => $$"""
        kind: Board
        board: {{key}}
        id: {{key}}
        spec:
          id: {{key}}
          name: {{key}}
          start: record
          columns:
            - name: Record
              steps: [./steps/record.yaml]
            - name: Complete
              states: [done]
        ---
        kind: Step
        board: {{key}}
        id: record
        spec:
          id: record
          name: Record
          agents: [{id: clerk, instructions: ./task.md}]
          routes: [{outcome: completed, to: done}]
        ---
        kind: File
        board: {{key}}
        id: task.md
        spec: Record the request.

        """;
}
