using System.Text.Json;
using Kugg.Dashboard.Features.Boards;
using Kugg.Dashboard.Features.WorkspaceFolders;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;
using Microsoft.AspNetCore.Http;

namespace Kugg.Tests.Features.Boards;

public sealed class BoardEditorCreationTests : IDisposable
{
    private readonly WorkspaceInfo _workspace = WorkspaceSetup.Create("Editor create " + Guid.NewGuid().ToString("N"), empty: true);
    private const string Key = "shift-triage";

    public void Dispose()
    {
        TestWorkspace.DeleteDirectory(Workspaces.StateFolderOf(Workspaces.BoardFolder(_workspace, Key)));
        TestWorkspace.DeleteDirectory(_workspace.Folder);
    }

    private async Task<int> CreateAsync(bool template, string? newWorkspace = null, string? instructions = null)
    {
        var index = new BoardIndex(_workspace.Folder, () => [], () => [_workspace]);
        var api = new BoardEditorApi(new DashboardContext("http://localhost/", _workspace.Folder, index));
        var request = new DefaultHttpContext().Request;
        request.Method = "POST";
        request.Headers.Origin = "http://localhost";
        request.Headers[DashboardServer.StopHeader] = "workspace";
        var body = JsonSerializer.SerializeToUtf8Bytes(new { repository = "@workspace/" + _workspace.Id,
            id = Key, name = "Shift triage", template, newWorkspace, instructions });
        using var stream = new MemoryStream(body);
        request.Body = stream;
        request.ContentLength = stream.Length;
        var (status, _, _) = await api.CreateAsync(request, TestContext.Current.CancellationToken);
        return status;
    }

    [Fact]
    public async Task RejectedExportLeavesManifestAndHistoricCardFilesIntactAndCanBeRetried()
    {
        var folder = Workspaces.BoardFolder(_workspace, Key);
        var history = Directory.CreateDirectory(Workspaces.StateFolderOf(folder));
        var log = Path.Combine(history.FullName, "sentinel.log");
        File.WriteAllText(log, "previous run");
        var manifest = Workspaces.ManifestPath(_workspace.Folder);
        var original = File.ReadAllBytes(manifest);
        var collision = Directory.CreateDirectory(Path.Combine(_workspace.Folder, $"board-{Key}.yaml"));

        Assert.Equal(422, await CreateAsync(template: false));

        Assert.False(Directory.Exists(folder));
        Assert.Equal(original, File.ReadAllBytes(manifest));
        Assert.Equal("previous run", File.ReadAllText(log));
        collision.Delete();
        Assert.Equal(200, await CreateAsync(template: false));
        Assert.Equal([Key], Workspaces.Boards(_workspace));
        var index = new BoardIndex(_workspace.Folder, () => [], () => [_workspace]);
        var context = new DashboardContext("http://localhost/", _workspace.Folder, index);
        var (_, _, bytes) = await new WorkspacesApi(context).ListAsync(TestContext.Current.CancellationToken);
        var activity = JsonElement.Parse(bytes)[0].GetProperty("activity");
        var entry = Assert.Single(activity.EnumerateArray());
        Assert.Equal("Board created", entry.GetProperty("action").GetString());
        Assert.Equal(Key, entry.GetProperty("target").GetString());
    }

    [Fact]
    public async Task ATemplateCopyKeepsTheDraftOfAPreviousBoardWithTheSameId()
    {
        var state = Directory.CreateDirectory(Workspaces.StateFolderOf(Workspaces.BoardFolder(_workspace, Key)));
        var draft = Path.Combine(state.FullName, "board-draft.json");
        File.WriteAllText(draft, "historical draft");

        Assert.Equal(200, await CreateAsync(template: true));

        Assert.Equal("historical draft", File.ReadAllText(draft));
        Assert.Equal("Shift triage", BoardDefinition.Load(Workspaces.BoardFolder(_workspace, Key)).Board.Name);
    }

    [Fact]
    public async Task RejectedBoardInANewWorkspaceRemovesTheAllocatedWorkspace()
    {
        var name = "Rejected " + Guid.NewGuid().ToString("N");
        Assert.Equal(422, await CreateAsync(template: true, newWorkspace: name, instructions: new string('x', 200_001)));
        Assert.Null(Workspaces.Find(Workspaces.Slug(name, "workspace")));
    }
}
