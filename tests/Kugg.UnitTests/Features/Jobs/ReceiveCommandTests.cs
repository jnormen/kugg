using System.Net;
using System.Text.Json;
using Kugg.Cli.Features.Jobs;
using Kugg.Dashboard.Features.Connections;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Connections;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.UnitTests.Features.Jobs;

public sealed class ReceiveCommandTests : IDisposable
{
    private const string Key = "orchard";
    private readonly string _root = TestWorkspace.NewCheckout("kugg-receive-");
    private readonly WorkspaceInfo _workspace;
    private readonly BoardRuntime _store;
    private readonly IssueApi _issues = new();

    public ReceiveCommandTests()
    {
        _workspace = WorkspaceRepos.WorkspaceOf(_root)!;
        var folder = TestWorkspace.CreateEmptyBoard(_workspace.Folder, _workspace, Key);
        File.AppendAllText(Path.Combine(folder, "columns", "work.yaml"), "triggers: [dashboard]\n");
        _store = CardStore.Runtime(_workspace.Folder, Key);
    }

    public void Dispose()
    {
        TestWorkspace.DeleteDirectory(BoardFolders.StateFolder(_workspace.Folder, Key));
        TestWorkspace.DeleteCheckout(_root);
    }

    private async Task<JsonElement> ReceiveAsync(ReceiveSettings input)
    {
        using var client = new HttpClient(_issues, disposeHandler: false);
        return JsonElement.Parse(Assert.Single(await ReceiveCommand.ReadAsync(input, "fake-secret",
            new ConnectionPreview(client), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken)));
    }

    private ReceiveSettings Event(string request = "Count pears", string id = "evt-1") =>
        new() { Workspace = _workspace.Id, Board = Key, Event = id, Request = request, Accept = true };

    private async Task<string> ArchivedAsync(ReceiveSettings input)
    {
        var id = (await ReceiveAsync(input)).GetProperty("id").GetString()!;
        CardArchive.Add(_store, id, "Archived by the owner.", _ => { });
        return id;
    }

    [Fact]
    public async Task Accept_ReturnsTheArchivedJob_When_TheSameDeliveryArrivesAgain()
    {
        // Arrange
        var id = await ArchivedAsync(Event());

        // Act
        var sut = await ReceiveAsync(Event());

        // Assert
        Assert.Equal((id, Stage.Rejected), (sut.GetProperty("id").GetString(), sut.GetProperty("stage").GetString()));
        Assert.Empty(_store.Board.Read().Jobs);
    }

    [Fact]
    public async Task Accept_ReturnsTheArchivedJob_When_ItHadBeenHandedToAnotherBoard()
    {
        // Arrange
        var id = (await ReceiveAsync(Event())).GetProperty("id").GetString()!;
        _store.Board.UpdateJob(id, card => card.Progress.CurrentWorkspace = "garden");
        CardArchive.Add(_store, id, "Archived by the owner.", _ => { });

        // Act
        var sut = await ReceiveAsync(Event());

        // Assert
        Assert.Equal(id, sut.GetProperty("id").GetString());
        Assert.Empty(_store.Board.Read().Jobs);
    }

    [Fact]
    public async Task Accept_RefusesAChangedRequest_When_TheFirstJobIsArchived()
    {
        // Arrange
        await ArchivedAsync(Event());

        // Act
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => ReceiveAsync(Event("Count plums")));

        // Assert
        Assert.Contains("different request", error.Message);
        Assert.Empty(_store.Board.Read().Jobs);
    }

    [Fact]
    public async Task Create_ReturnsTheArchivedJob_When_ItWasArchivedAfterTheCallerLooked()
    {
        // Arrange
        var id = await ArchivedAsync(Event());
        var intake = CardArchive.Read(_store.StateDirectory).Single().Intake;

        // Act: the caller found nothing and goes on to create the card.
        var sut = await Kugg.Domain.Cards.Cards.CreateAsync(new(_workspace.Folder, Key, "Count pears")
        {
            Source = Kugg.Features.Boards.Definitions.ColumnTrigger.Dashboard, Reference = "evt-1", Intake = intake,
            AwaitingTakeover = true, RecheckIntake = () => { },
        }, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(id, sut);
        Assert.Empty(_store.Board.Read().Jobs);
    }

    [Fact]
    public async Task Accept_CreatesNothing_When_AnArchivedJobCannotBeRead()
    {
        // Arrange
        await ArchivedAsync(Event());
        var file = Assert.Single(Directory.GetFiles(_store.StateDirectory, CardArchive.Pattern));
        File.WriteAllText(file, "{");

        // Act
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => ReceiveAsync(Event()));

        // Assert
        Assert.Contains(Path.GetFileName(file), error.Message);
        Assert.Empty(_store.Board.Read().Jobs);
    }

    [Fact]
    public async Task Accept_FindsAKnownJob_When_AnotherArchivedJobCannotBeRead()
    {
        // Arrange
        var archived = await ArchivedAsync(Event());
        var live = (await ReceiveAsync(Event(id: "evt-2"))).GetProperty("id").GetString();
        File.WriteAllText(Path.Combine(_store.StateDirectory, ".deleted-card-0.json"), "{");

        // Act
        var first = await ReceiveAsync(Event());
        var second = await ReceiveAsync(Event(id: "evt-2"));

        // Assert
        Assert.Equal((archived, live), (first.GetProperty("id").GetString(), second.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task Accept_CreatesAJob_When_OnlyOtherDeliveriesAreArchived()
    {
        // Arrange
        var archived = await ArchivedAsync(Event());

        // Act
        var sut = await ReceiveAsync(Event(id: "evt-2"));

        // Assert
        Assert.NotEqual(archived, sut.GetProperty("id").GetString());
        Assert.Equal(sut.GetProperty("id").GetString(), Assert.Single(_store.Board.Read().Jobs).Id);
    }

    [Fact]
    public async Task Accept_PutsTheLabelsOfTheIssueOnTheJob()
    {
        // Arrange
        var input = new ReceiveSettings { Workspace = _workspace.Id, Board = Key, GitHub = "org/repo", Accept = true };

        // Act
        var receipt = await ReceiveAsync(input);

        // Assert
        var sut = Assert.Single(_store.Board.Read().Jobs);
        Assert.Equal(["Security", "good first issue"], sut.Tags);
        Assert.Equal(["Security", "good first issue"], receipt.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()));
        Assert.DoesNotContain("Security", sut.Title);
    }

    [Fact]
    public async Task Accept_LeavesTheJobWithoutTags_When_TheSourceHasNone()
    {
        // Act
        await ReceiveAsync(Event());

        // Assert
        Assert.Null(Assert.Single(_store.Board.Read().Jobs).Tags);
    }

    [Fact]
    public async Task Feedback_ReportsAnArchivedJobOnce()
    {
        // Arrange
        var input = new ReceiveSettings { Workspace = _workspace.Id, Board = Key, GitHub = "org/repo", Accept = true };
        input.Feedback = await ArchivedAsync(input);
        input.Accept = false;

        // Act
        var preview = await ReceiveAsync(input);
        input.Send = true;
        var sent = await ReceiveAsync(input);
        var repeated = await ReceiveAsync(input);

        // Assert
        Assert.Equal("Kugg job 001 is closed.", preview.GetProperty("message").GetString());
        Assert.Equal("751", sent.GetProperty("commentId").GetString());
        Assert.Equal(sent.GetRawText(), repeated.GetRawText());
        Assert.Equal(1, _issues.Comments);
    }

    private const string Cloud = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";

    private ReceiveSettings Trigger(ConnectionSpec spec, string method)
    {
        ConnectionStore.Read(_workspace).Save(new("Connection", "garden", spec), null);
        ConnectionStore.Read(_workspace).SaveTrigger(TriggerDefinition.Parse(
            "kind: Trigger\nid: harvest\nspec:\n  name: Harvest\n  type: polling\n  connection: garden\n  interval: 5m\n  filter:\n    label: ripe\n"), null);
        var column = Path.Combine(Workspaces.BoardFolder(_workspace, Key), "columns", "work.yaml");
        File.WriteAllText(column, File.ReadAllText(column).Replace("triggers: [dashboard]", "triggers: [dashboard, {trigger: harvest}]"));
        return new() { Workspace = _workspace.Id, Board = Key, Trigger = "harvest", Method = method, Accept = true };
    }

    /// <summary>Cards on existing boards carry these keys. A changed key would import every ticket again.</summary>
    [Theory]
    [InlineData("jira", "bearer", "[\"jira\",null,\"" + Cloud + "\",\"SD\"]", "SD-42")]
    [InlineData("azure-devops", "pat", "[\"azure-devops\",\"retail\",null,\"Store\"]", "#42")]
    public async Task Accept_KeepsTheKeyThatPreventsDuplicates(string provider, string method, string scope, string reference)
    {
        // Arrange
        var input = Trigger(provider == "jira" ? new("Garden", provider, "SD", Cloud) : new("Garden", provider, "Store", Organization: "retail"), method);

        // Act
        await ReceiveAsync(input);
        await ReceiveAsync(input);

        // Assert
        var sut = Assert.Single(_store.Board.Read().Jobs);
        Assert.Equal(JsonSerializer.Serialize(new[] { scope, reference }), sut.Intake!.Key);
        Assert.Equal(reference, sut.Reference);
        Assert.Equal(["Pears"], sut.Tags);
    }

    private sealed class IssueApi : HttpMessageHandler
    {
        public int Comments { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            static Task<HttpResponseMessage> Json(string text) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) });
            if (request.RequestUri!.Host == "api.atlassian.com") return Json("""{"issues":[{"key":"SD-42","fields":{"labels":["ripe","Pears"]}}]}""");
            if (request.RequestUri.Host == "dev.azure.com")
                return Json(request.Method == HttpMethod.Post ? """{"workItems":[{"id":42}]}""" : """{"value":[{"id":42,"fields":{"System.Tags":"ripe; Pears"}}]}""");
            var list = request.RequestUri.AbsolutePath.EndsWith("/issues", StringComparison.Ordinal);
            if (request.Method == HttpMethod.Post) Comments++;
            var body = request.Method == HttpMethod.Post
                ? """{"id":751,"issue_url":"https://api.github.com/repos/org/repo/issues/42"}"""
                : list ? """[{"number":42,"labels":[{"name":"Security"},{"name":"good first issue"}]}]""" : """{"id":42,"number":42,"html_url":"https://github.com/org/repo/issues/42"}""";
            return Json(body);
        }
    }
}
