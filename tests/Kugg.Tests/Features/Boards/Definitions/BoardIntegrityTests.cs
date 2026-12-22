using System.Text.Json;
using Kugg.Cli.Features.Lint;
using Kugg.Cli.Features.LocalServer;
using Kugg.Dashboard.Features.Boards;
using Kugg.Dashboard.Features.WorkspaceFolders;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.Actions;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Http;

namespace Kugg.Tests.Features.Boards.Definitions;

public sealed class BoardIntegrityTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("board-integrity-");
    private WorkspaceInfo Workspace => WorkspaceRepos.WorkspaceOf(_root)!;

    public void Dispose()
    {
        foreach (var key in new[] { "orchard", "garden" })
            TestWorkspace.DeleteDirectory(BoardFolders.StateFolder(_root, key));
        TestWorkspace.DeleteCheckout(_root);
    }

    [Theory]
    [Trait("Category", "Smoke")]
    [InlineData("skill: harvest")]
    [InlineData("instructions: ./skills/harvest/SKILL.md")]
    public void SkillCapabilitiesApplyToBothFormsOfAssignment(string assignment)
    {
        var folder = TestWorkspace.CreateEmptyBoard(_root, Workspace, "orchard");
        var skill = Directory.CreateDirectory(Path.Combine(folder, "skills", "harvest"));
        var header = Path.Combine(skill.FullName, "SKILL.md");
        var step = Path.Combine(folder, "steps", "work.yaml");
        var yaml = $"id: work\nname: Harvest\nagents:\n  - id: worker\n    {assignment}\nroutes:\n  - outcome: completed\n    to: done\n";
        File.WriteAllText(step, yaml);
        File.WriteAllText(header, "---\naccess: read-only\nmodel: pear\ntools: Read, apply_patch\n---\nCount pears.");
        var board = BoardDefinition.Load(folder);
        var worker = Assert.Single(board.Steps["work"].Agents);
        Assert.Equal("read-only", worker.Access);
        Assert.Empty(worker.Models);
        Assert.Equal(["Read", "apply_patch"], worker.AllowedTools);
        var prompt = StepPrompts.AgentInstructions(board, worker);
        Assert.Contains("Count pears.", prompt);
        Assert.DoesNotContain("tools: Read, apply_patch", prompt);
        Assert.DoesNotContain("model: pear", prompt);
        Assert.DoesNotContain("access: read-only", prompt);
        Assert.Contains("declared capabilities (Read, apply_patch)", prompt);
        var saved = BoardVersions.Save(_root, "orchard");

        File.WriteAllText(header, "---\ntools: Read, apply_patch\n---\nPick pears.");
        var error = Assert.Throws<InvalidDataException>(() => BoardDefinition.Load(folder));
        Assert.Contains("access", error.Message);
        Assert.Contains("harvest", error.Message);
        File.WriteAllText(step, yaml.Replace("id: worker", "id: worker\n    access: write"));
        Assert.Equal("write", Assert.Single(BoardDefinition.Load(folder).Steps["work"].Agents).Access);
        var original = BoardDefinition.Load(BoardVersions.Checked(_root, "orchard", saved));
        Assert.Equal("read-only", Assert.Single(original.Steps["work"].Agents).Access);
    }

    [Fact]
    public async Task CancellingBeforeTheWorkspaceLockLeavesTheRunnerRepositoryAttached()
    {
        var ws = Workspace;
        var remote = WorkspaceRepos.AttachRunner(ws, "example.org/team/project");
        using var cancel = new CancellationTokenSource();
        var index = new BoardIndex(_root, () => [], () =>
        {
            cancel.Cancel();
            return [ws];
        });
        var api = new WorkspacesApi(new DashboardContext("http://localhost/", _root, index));
        var request = new DefaultHttpContext().Request;
        request.Method = "POST";
        request.Headers.Origin = "http://localhost";
        request.Headers[DashboardServer.StopHeader] = "workspace";
        using var body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(
            new { workspace = ws.Id, runnerRepository = remote.Identity, remove = true }));
        request.Body = body;
        request.ContentLength = body.Length;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => api.RepositoryAsync(request, cancel.Token));
        Assert.Contains(WorkspaceRepos.Of(ws), r => r.Identity == remote.Identity);
    }

    [Fact]
    public async Task InvalidAgentToolsAreReportedOnlyOnTheAffectedBoard()
    {
        var ws = Workspace;
        TestWorkspace.CreateEmptyBoard(_root, ws, "orchard");
        TestWorkspace.CreateEmptyBoard(_root, ws, "garden");
        File.WriteAllText(CardStore.Runtime(_root, "orchard").ConfigPath, "## Settings\n- agentTools: invalid\n");
        var index = new BoardIndex(_root, () => [], () => [ws]);
        using var api = new BoardsApi(new DashboardContext("http://localhost/", _root, index));
        using var changes = new BoardChanges(null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<BoardChanges>.Instance);
        var (status, _, body) = await api.SnapshotAsync(changes.Revision, changes, TestContext.Current.CancellationToken);
        Assert.Equal(200, status);
        using var json = JsonDocument.Parse(body);
        var boards = json.RootElement.GetProperty("repos").EnumerateArray().ToDictionary(r => r.GetProperty("workspaceId").GetString()!);
        Assert.Contains("agentTools", boards["orchard"].GetProperty("configurationError").GetString());
        Assert.False(boards["garden"].TryGetProperty("configurationError", out var error) && error.ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public void DraftCannotPublishAnIdThatWouldPreventReopeningTheWorkspace()
    {
        using var hold = Workspaces.Exclusive();
        var ws = Workspace;
        var folder = TestWorkspace.CreateEmptyBoard(_root, ws, "orchard");
        WorkspaceDocuments.Export(ws, "orchard");
        var draft = new BoardDraft(_root, "orchard");
        var view = draft.Open();
        var saved = draft.Save(view.Base, view.Model with { Id = "garden" });
        Assert.NotNull(saved.Problem);
        Assert.Throws<InvalidDataException>(() => draft.Publish(saved.Base));
        WorkspaceDocuments.LoadLocal(ws);
        Assert.Equal("orchard", BoardDefinition.Load(folder).Board.Id);
    }

    [Theory]
    [InlineData("fillAt: missing, writer: worker", typeof(InvalidDataException))]
    [InlineData("instructions: ./instructions/missing.md", typeof(FileNotFoundException))]
    [InlineData("instructions: ./board.yaml", typeof(InvalidDataException))]
    public void CardTypeReferencesAreCheckedWhenLoadingAndLinting(string reference, Type error)
    {
        using var hold = Workspaces.Exclusive();
        var ws = Workspace;
        var folder = TestWorkspace.CreateEmptyBoard(_root, ws, "orchard");
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "card-types")).FullName, "fruit.yaml");
        void Write(string field) => File.WriteAllText(path,
            $"id: fruit\nname: Fruit\nfields:\n  - {{ id: count, label: Count, description: Count pears, type: text, {field} }}\n");
        Write("fillAt: work, writer: worker, instructions: ./instructions/work.md");
        Assert.Contains("fruit", BoardDefinition.Load(folder).CardTypes.Keys);
        using var errors = new StringWriter();
        int Lint() => LintCommand.Check(ws.Folder, TextWriter.Null, errors);
        Assert.Equal(0, Lint());
        Write(reference);
        Assert.Throws(error, () => BoardDefinition.Load(folder));
        Assert.Equal(1, Lint());
        Assert.Contains("fruit.yaml", errors.ToString());
        errors.GetStringBuilder().Clear();
        WorkspaceDocuments.Export(ws, "orchard");
        Assert.Equal(1, Lint());
        Assert.Contains("board-orchard.yaml", errors.ToString());
        Assert.Contains("fruit.yaml", errors.ToString());
    }

    [Fact]
    public void MalformedRegistrationCannotHideOtherWorkspacesOrOpenAsALocalWorkspace()
    {
        using var hold = Workspaces.Exclusive();
        var ws = Workspace;
        var id = $"orphan-{Guid.NewGuid():N}";
        var registration = Directory.CreateDirectory(Path.Combine(Workspaces.Root, id));
        try
        {
            foreach (var malformed in new[] { "relative", _root + "\0broken" })
            {
                File.WriteAllText(Path.Combine(registration.FullName, RepositoryWorkspace.Link), malformed);
                Assert.Contains(Workspaces.All(), w => w.Id == ws.Id);
                Assert.Null(Workspaces.Find(id));
                Assert.Throws<InvalidOperationException>(() => Workspaces.Ensure(id, "Orphan"));
            }
        }
        finally { registration.Delete(true); }
    }
}
