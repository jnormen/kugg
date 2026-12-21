using System.Text.Json;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Installation;
using Kugg.Features.CardExecution;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Kugg.Tests.Features.Boards;

/// <summary>The boards as an agent CLI reads them: <see cref="BoardIndex"/> directly, and the MCP
/// tools over HTTP on a running dashboard.</summary>
public sealed class BoardToolsTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("board-tools-");

    public void Dispose() => TestWorkspace.DeleteCheckout(_root);

    private string BoardId(string workspace) => TestWorkspace.BoardId(_root, workspace);

    private BoardIndex Index() => new(_root, () => []);

    /// <summary>Put a card on a board's store as the engine would, without running it.</summary>
    private void AddCard(string workspace, string id, string title, string stage, string? note = null, string? movedTo = null) =>
        CardStore.Runtime(_root, workspace).Board.Update(board => board.Jobs.Add(new Card
        {
            Id = id, Title = title, Branch = $"workspace/{workspace}/{id}", Base = "main", Type = "task", Stage = stage, Note = note,
            Workflow = new() { Workspace = workspace, CurrentWorkspace = movedTo },
        }));

    [Fact]
    public void Find_ReturnsTheWorkspace_When_ItsIdIsGiven()
    {
        // Arrange
        BoardInstaller.Create(_root, "sample");

        // Act
        var sut = Index().Find(BoardId("sample"));

        // Assert
        Assert.Equal(("sample", _root), (sut?.BoardKey, sut?.Repo.Path));
    }

    [Fact]
    public void CardsOn_ListsACardOnTheBoardItMovedTo_AndNotOnTheOneThatStoresIt()
    {
        // Arrange
        BoardInstaller.Create(_root, "first");
        BoardInstaller.Create(_root, "second");
        AddCard("first", "001-moved", "Moved card", "intake", movedTo: "second");
        var index = Index();

        // Act
        var onFirst = index.CardsOn(index.Find(BoardId("first"))!, out _);
        var onSecond = index.CardsOn(index.Find(BoardId("second"))!, out _);

        // Assert
        Assert.Empty(onFirst);
        Assert.Equal(["001-moved"], onSecond.Select(c => c.Job.Id));
    }

    [Fact]
    public void Definition_SaysWhy_When_TheBoardYamlDoesNotLoad()
    {
        // Arrange
        BoardInstaller.Create(_root, "sample");
        File.WriteAllText(Path.Combine(BoardFolders.DirectoryFor(_root, "sample"), "board.yaml"), "id: [not a board");
        var board = Index().Find(BoardId("sample"))!;

        // Act
        var sut = BoardIndex.Definition(board, out var error);

        // Assert
        Assert.Null(sut);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public async Task Mcp_ListsTheCards_With_TheQuestionACardWaitsOn()
    {
        // Arrange
        BoardInstaller.Create(_root, "sample");
        AddCard("sample", "001-waiting", "Waiting card", Stage.NeedsHuman, note: "Which database?");
        AddCard("sample", "002-intake", "New card", "intake", note: "Not a question");
        await using var dashboard = await McpDashboard.StartAsync(_root);

        // Act
        var result = await dashboard.Client.CallToolAsync("list_cards", new Dictionary<string, object?> { ["board"] = BoardId("sample") },
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        // A card that waits on nothing has no waitingOn: the tools leave empty fields out.
        var cards = Json(result).EnumerateArray().ToDictionary(c => c.GetProperty("id").GetString()!,
            c => c.TryGetProperty("waitingOn", out var question) ? question.GetString() : null);
        Assert.Equal("Which database?", cards["001-waiting"]);
        Assert.Null(cards["002-intake"]);
    }

    [Fact]
    public async Task Mcp_GetStep_DescribesTheAgentsAndRoutes_When_TheStepExists()
    {
        // Arrange
        BoardInstaller.Create(_root, "sample");
        await using var dashboard = await McpDashboard.StartAsync(_root);

        // Act
        var result = await dashboard.Client.CallToolAsync("get_step",
            new Dictionary<string, object?> { ["board"] = BoardId("sample"), ["step"] = "review" }, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var step = Json(result);
        Assert.Equal("review", step.GetProperty("id").GetString());
        Assert.False(step.GetProperty("disabled").GetBoolean());
        var mutation = Json(await dashboard.Client.CallToolAsync("get_step",
            new Dictionary<string, object?> { ["board"] = BoardId("sample"), ["step"] = "mutation" }, cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(mutation.GetProperty("disabled").GetBoolean());
        Assert.Contains(mutation.GetProperty("routes").EnumerateArray(), r => r.GetProperty("outcome").GetString() == "UNMEASURED");
        Assert.NotEmpty(step.GetProperty("agents").EnumerateArray());
        Assert.Contains(step.GetProperty("routes").EnumerateArray(), r => r.GetProperty("outcome").GetString() == "CHANGES");
    }

    [Fact]
    public async Task Mcp_TellsTheAgentWhereTheIdsAre_When_TheBoardIsUnknown()
    {
        // Arrange
        await using var dashboard = await McpDashboard.StartAsync(_root);

        // Act
        var result = await dashboard.Client.CallToolAsync("list_cards", new Dictionary<string, object?> { ["board"] = "no-such-board" },
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.True(result.IsError);
        Assert.Contains("list_boards", Text(result));
    }

    [Fact]
    public async Task Mcp_Answers403_When_APageFromAnotherSiteAsks()
    {
        // Arrange
        await using var dashboard = await McpDashboard.StartAsync(_root);
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, dashboard.Server.Url.TrimEnd('/') + DashboardServer.McpPath)
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Origin", "https://elsewhere.example");
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");

        // Act
        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    private static JsonElement Json(CallToolResult result)
    {
        Assert.NotEqual(true, result.IsError);
        return JsonDocument.Parse(Text(result)).RootElement;
    }
}
