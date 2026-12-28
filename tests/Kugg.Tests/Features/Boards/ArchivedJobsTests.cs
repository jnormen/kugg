using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;

namespace Kugg.Tests.Features.Boards;

public sealed class ArchivedJobsTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("archived-jobs-");
    private readonly BoardRuntime _store;

    public ArchivedJobsTests()
    {
        TestWorkspace.CreateEmptyBoard(_root, WorkspaceRepos.WorkspaceOf(_root)!, "orchard");
        _store = CardStore.Runtime(_root, "orchard");
    }

    public void Dispose()
    {
        TestWorkspace.DeleteDirectory(_store.StateDirectory);
        TestWorkspace.DeleteCheckout(_root);
    }

    private void Archive(string id)
    {
        _store.Board.Update(state => state.Jobs.Add(new Card { Id = id, Title = "Harvest " + id, Base = "", Branch = "", Stage = "work" }));
        CardArchive.Add(_store, id, "Archived.", _ => { });
    }

    [Fact]
    public async Task Boards_SendOnlyTheCount_When_ThePageAsksForIt()
    {
        // Arrange
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var (sut, serving, _) = await DashboardTestHost.StartAsync(port => new(port, _root), stop.Token);
        using var http = new HttpClient { BaseAddress = new Uri(sut.Url) };
        async Task<JsonElement> Get(string path) => JsonSerializer.Deserialize<JsonElement>(await http.GetStringAsync(path, stop.Token));
        static JsonElement Board(JsonElement snapshot) => Assert.Single(snapshot.GetProperty("repos").EnumerateArray());
        static string[] Titles(JsonElement snapshot) => [.. Board(snapshot).GetProperty("archived").EnumerateArray()
            .Select(entry => entry.GetProperty("job").GetProperty("title").GetString()!)];
        try
        {
            Archive("001");

            // Act
            var light = await Get("api/boards?archived=count");
            var full = await Get("api/boards");
            var archive = await Get("api/archived-jobs");
            Archive("002");
            var later = await Get("api/boards?archived=count");

            // Assert
            Assert.DoesNotContain("Harvest", light.GetRawText());
            Assert.Equal(1, Board(light).GetProperty("archivedCount").GetInt32());
            Assert.Equal(["Harvest 001"], Titles(full));
            Assert.Equal(["Harvest 001"], Titles(archive));
            Assert.Equal(light.GetProperty("archiveVersion").GetString(), archive.GetProperty("archiveVersion").GetString());
            Assert.Equal(2, Board(later).GetProperty("archivedCount").GetInt32());
            Assert.NotEqual(light.GetProperty("archiveVersion").GetString(), later.GetProperty("archiveVersion").GetString());
            Assert.Equal(2, Titles(await Get("api/archived-jobs")).Length);
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }
    }
}
