using System.Text.Json;
using Kugg.Dashboard.Features.Boards;
using Kugg.Dashboard.Features.Insights;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;
using ModelContextProtocol;

namespace Kugg.Tests.Infrastructure.Storage;

[Collection(typeof(StorageRegressionCollection))]
public sealed class CardReadTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("card-reads-");
    private readonly BoardIndex _index;
    private readonly BoardSource _origin;
    private readonly BoardSource _destination;

    public CardReadTests()
    {
        var workspace = WorkspaceRepos.WorkspaceOf(_root)!;
        TestWorkspace.CreateEmptyBoard(_root, workspace, "orchard");
        TestWorkspace.CreateEmptyBoard(_root, workspace, "garden");
        _index = new(_root, () => []);
        var boards = _index.All();
        _origin = boards.First();
        _destination = boards.Last();
    }

    public void Dispose()
    {
        foreach (var board in _index.All()) TestWorkspace.DeleteDirectory(board.Open().StateDirectory);
        TestWorkspace.DeleteCheckout(_root);
    }

    private static void Add(BoardSource home, BoardSource current) =>
        home.Open().Board.Update(state => state.Jobs.Add(new Card
        {
            Id = "001", Title = home.BoardKey, Base = "main", Branch = "fruit", Stage = "sort",
            Workflow = new() { Workspace = home.BoardKey, CurrentWorkspace = current == home ? null : current.BoardKey },
            Steps = [new StepRun { Step = "count", Agent = "counter", Status = StepStatus.Done, Tool = "claude", CostUsd = 0.25m }]
        }));

    [Fact]
    public void InsightsKeepsMixedModelSpendSeparateAndRequiresCacheCoverage()
    {
        Add(_origin, _origin);
        var store = _origin.Open().Board;
        store.UpdateJob("001", card =>
        {
            card.Steps[0].Models = ["tiny"];
            card.Steps.Add(new StepRun
            {
                Step = "count", Tool = "claude", Models = ["tiny", "large"], CostUsd = 1m,
                TokensReported = true, InputTokens = 10, CacheReadTokens = 15
            });
        });
        var insights = new InsightsTools(_index);
        var report = insights.GetInsights();
        Assert.Equal(0.25m, Assert.Single(report.ByModel, row => row.Model == "tiny").CostUsd);
        Assert.Equal(1m, Assert.Single(report.ByModel, row => row.Model == "Multiple models").CostUsd);
        Assert.Equal(1.25m, report.Cost.TotalUsd);
        Assert.Null(report.Tokens.CacheHitRatePercent);
        store.UpdateJob("001", card => card.Steps.Last().TokenDetails = new(true, true, false));
        Assert.Equal(60d, insights.GetInsights().Tokens.CacheHitRatePercent);
    }

    [Fact]
    public void FinishedAverageRequiresAPriceForEveryAgentAttempt()
    {
        Add(_origin, _origin);
        var store = _origin.Open().Board;
        store.UpdateJob("001", card =>
        {
            card.Ended = DateTimeOffset.UtcNow;
            card.Stage = "done";
            card.Steps.Add(new StepRun { Step = "verify", Agent = "checker", Tool = "codex", Status = StepStatus.Done });
        });
        var insights = new InsightsTools(_index);
        Assert.Null(insights.GetInsights().Cost.CostPerFinishedCardUsd);
        store.UpdateJob("001", card => card.Steps.Last().CostUsd = 0);
        Assert.Equal(0.25m, insights.GetInsights().Cost.CostPerFinishedCardUsd);
    }

    [Fact]
    public void TransferredCardReportsUnreadableOriginAndStillDistinguishesTheLocalCard()
    {
        Add(_origin, _destination);
        Add(_destination, _destination);
        var context = new DashboardContext("http://localhost/", _root, _index);
        var files = new CardFilesApi(context);
        var tools = new BoardTools(_index, files);
        var board = _destination.Id;
        var moved = $"001~{_origin.BoardKey}";
        Assert.Equal(_origin.BoardKey, tools.GetCard(board, moved).Title);
        Assert.Equal(200, files.Learning(board, moved).Item1);
        Assert.Equal(2, tools.ListCards(board).Count);
        var path = Path.Combine(_origin.Open().StateDirectory, "board.json");
        var saved = File.ReadAllBytes(path);
        File.WriteAllText(path, "{");

        Assert.Equal(_destination.BoardKey, tools.GetCard(board, "001").Title);
        Assert.Contains("No card", Assert.Throws<McpException>(() => tools.GetCard(board, "002")).Message);
        Assert.Contains(_origin.Id, Assert.Throws<McpException>(() => tools.GetCard(board, moved)).Message);
        Assert.Contains(_origin.Id, Assert.Throws<McpException>(() => tools.ListCards(board)).Message);
        Assert.Equal(500, files.Learning(board, moved).Item1);
        Assert.Equal(500, files.ReadPreview(board, moved, "fruit.png").Item1);

        File.WriteAllBytes(path, saved);
        Assert.Equal(_origin.BoardKey, tools.GetCard(board, moved).Title);
        Assert.Contains("No card", Assert.Throws<McpException>(() => tools.GetCard(_origin.Id, "001")).Message);
        Assert.Equal(404, files.ReadPreview(board, moved, "fruit.png").Item1);
    }

    [Fact]
    public async Task TransferredCardFilesDistinguishBrokenStorageFromMissingFiles()
    {
        Add(_origin, _destination);
        var files = new CardFilesApi(new("http://localhost/", _root, _index));
        var tools = new BoardTools(_index, files);
        var token = TestContext.Current.CancellationToken;
        var store = _origin.Open();
        var folder = Directory.CreateDirectory(store.JobDirectory("001")).FullName;
        File.WriteAllText(Path.Combine(folder, CardChanges.FileName),
            JsonSerializer.Serialize(new CardChanges("main...fruit", "+pear", false, null), BoardJson.Options));
        File.WriteAllText(Path.Combine(folder, "crop.md"), "Pears");
        var moved = $"001~{_origin.BoardKey}";
        var board = _destination.Id;
        Assert.Equal(200, (await files.ReadJobDiffAsync(board, moved, token)).Item1);
        Assert.Equal(200, files.ReadJobFile(board, $"{moved}/crop.md").Item1);
        Assert.Equal(404, files.ReadJobFile(board, $"{moved}/missing.md").Item1);

        File.WriteAllText(Path.Combine(store.StateDirectory, "board.json"), "{");
        Assert.Equal(500, (await files.ReadJobDiffAsync(board, moved, token)).Item1);
        Assert.Equal(500, files.ReadJobFile(board, $"{moved}/crop.md").Item1);
        Assert.Contains(_origin.Id, Assert.Throws<McpException>(() => tools.ReadCardFile(board, moved, "crop.md")).Message);
        var error = await Assert.ThrowsAsync<McpException>(() => tools.GetCardDiff(board, moved, token));
        Assert.Contains(_origin.Id, error.Message);
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public void InsightsRefusesPartialTotalsButIgnoresUnrelatedWorkspaces()
    {
        var other = TestWorkspace.NewCheckout("other-team-");
        try
        {
            var team = WorkspaceRepos.WorkspaceOf(other)!;
            TestWorkspace.CreateEmptyBoard(other, team, _origin.BoardKey);
            var index = new BoardIndex(_root, () => [], () => [team]);
            var insights = new InsightsTools(index);
            var otherId = $"{team.Id}/{_origin.BoardKey}";
            Assert.Equal(0, insights.GetInsights(_destination.Id).Scope.CardCount);
            Add(_origin, _destination);
            Add(_destination, _destination);
            Assert.Equal(0.50m, insights.GetInsights(_destination.Id).Cost.TotalUsd);
            File.WriteAllText(Path.Combine(_origin.Open().StateDirectory, "board.json"), "{");

            Assert.Equal(0, insights.GetInsights(otherId).Scope.CardCount);
            Assert.Contains(_origin.Id, Assert.Throws<McpException>(() => insights.GetInsights()).Message);
            Assert.Contains(_origin.Id, Assert.Throws<McpException>(() => insights.GetInsights(_destination.Id)).Message);
            Assert.Contains(_origin.Id, Assert.Throws<McpException>(() => insights.GetInsights(_origin.Id)).Message);
            var scoped = new BoardIndex(_root, () => [], () => [team]) { Visibility = () => new HashSet<string> { team.Id } };
            Assert.Equal(0, new InsightsTools(scoped).GetInsights().Scope.CardCount);
        }
        finally { TestWorkspace.DeleteCheckout(other); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InsightsCountsOneRunEvenIfTheCardMovesBetweenBoardReads(bool returning)
    {
        Add(_origin, returning ? _destination : _origin);
        var store = _origin.Open().Board;
        var storage = new MovingCardStorage(_index.All().ToDictionary(b => b.BoardKey, b => b.Open().StateDirectory),
            () => store.UpdateJob("001", card => card.Progress.CurrentWorkspace = returning ? null : _destination.BoardKey));
        var previous = BoardStorage.Shared;
        try
        {
            BoardStorage.Shared = storage;
            var report = new InsightsTools(_index).GetInsights();
            Assert.Equal(1, report.Scope.CardCount);
            Assert.Equal(0.25m, report.Cost.TotalUsd);
            Assert.True(storage.Opens >= 2, "Both stores were read.");
            Assert.Equal(returning ? null : _destination.BoardKey, store.Find("001")!.Progress.CurrentWorkspace);
        }
        finally { BoardStorage.Shared = previous; }
    }

    [Fact]
    public void GetInsights_StillCountsAJob_When_ItWasArchived()
    {
        // Arrange
        Add(_origin, _origin);
        var sut = new InsightsTools(_index);
        CardArchive.Add(_origin.Open(), "001", "Archived.", _ => { });

        // Act
        var report = sut.GetInsights();

        // Assert
        Assert.Empty(_origin.Open().Board.Read().Jobs);
        Assert.Equal(1, report.Scope.CardCount);
        Assert.Equal(0.25m, report.Cost.TotalUsd);
    }

    [Fact]
    public void GetInsights_KeepsTheOtherArchivedJobs_When_OneArchiveFileIsDamaged()
    {
        // Arrange
        Add(_origin, _origin);
        var sut = new InsightsTools(_index);
        CardArchive.Add(_origin.Open(), "001", "Archived.", _ => { });
        File.WriteAllText(Path.Combine(_origin.Open().StateDirectory, ".deleted-card-0.json"), "");

        // Act
        var report = sut.GetInsights();

        // Assert
        Assert.Equal(1, report.Scope.CardCount);
        Assert.Equal(0.25m, report.Cost.TotalUsd);
        Assert.Equal(1, report.Scope.UnreadableArchivedCards);
        Assert.Equal(1, sut.GetInsights(_destination.Id).Scope.UnreadableArchivedCards);
    }

    [Fact]
    public async Task Snapshots_KeepTheOtherArchivedJobsAndWarnOnce_When_OneArchiveFileIsDamaged()
    {
        // Arrange
        Add(_origin, _destination);
        CardArchive.Add(_origin.Open(), "001", "Archived.", _ => { });
        File.WriteAllText(Path.Combine(_origin.Open().StateDirectory, ".deleted-card-0.json"), "");
        var log = new RecordingLogger();
        using var sut = new BoardsApi(new DashboardContext("http://localhost/", _root, _index)) { Logger = log };
        using var changes = new BoardChanges(null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<BoardChanges>.Instance);
        var token = TestContext.Current.CancellationToken;
        JsonElement Board(byte[] body) => JsonSerializer.Deserialize<JsonElement>(body).GetProperty("repos").EnumerateArray()
            .Single(board => board.GetProperty("id").GetString() == _destination.Id);

        // Act
        var full = Board(sut.BoardsJson().Item3);
        var light = Board((await sut.SnapshotAsync(changes.Revision, changes, token, countArchived: true)).Item3);
        var archive = Board((await sut.ArchivedAsync(changes, token)).Item3);

        // Assert
        Assert.Equal(1, full.GetProperty("archived").GetArrayLength());
        Assert.Equal(1, light.GetProperty("archivedCount").GetInt32());
        Assert.Equal("001~" + _origin.BoardKey, Assert.Single(archive.GetProperty("archived").EnumerateArray()).GetProperty("job").GetProperty("id").GetString());
        Assert.False(full.TryGetProperty("configurationError", out _));
        Assert.Contains(".deleted-card-0.json", Assert.Single(log.Entries).Message);
    }

    // Move the persisted card after its origin has been read, just before the second store opens.
    private sealed class MovingCardStorage(Dictionary<string, string> paths, Action move) : ISharedStorage
    {
        public int Opens { get; private set; }

        public IBoardStorage Open(string workspace, string board)
        {
            if (++Opens == 2) move();
            return new FileBoardStorage(paths[board]);
        }

        public Task<Guid[]> PendingChangesAsync(CancellationToken token) => throw new NotSupportedException();
        public Task AcknowledgeAsync(Guid[] changes, CancellationToken token) => throw new NotSupportedException();
    }
}
