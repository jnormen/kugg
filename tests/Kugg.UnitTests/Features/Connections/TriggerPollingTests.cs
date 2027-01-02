using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Kugg.Dashboard.Features.Connections;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Connections;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.UnitTests.Features.Connections;

/// <summary>A labelled ticket becomes a card by itself.</summary>
public sealed class TriggerPollingTests : IDisposable
{
    private const string Key = "orchard";
    private static readonly SignIn Given = new("api-token", "pear@example.com", "pear-secret");
    private readonly string _root = TestWorkspace.NewCheckout("kugg-polling-");
    private readonly string _secrets = Path.Combine(Path.GetTempPath(), "kugg-credentials-" + Guid.NewGuid().ToString("N"));
    private readonly WorkspaceInfo _workspace;
    private readonly BoardRuntime _store;
    private readonly JiraSite _jira = new();
    private readonly Clock _clock = new();
    private readonly CredentialStore _credentials;
    private readonly TriggerPolling _sut;

    public TriggerPollingTests()
    {
        _workspace = WorkspaceRepos.WorkspaceOf(_root)!;
        TestWorkspace.CreateEmptyBoard(_workspace.Folder, _workspace, Key);
        _store = CardStore.Runtime(_workspace.Folder, Key);
        ConnectionStore.Read(_workspace).Save(new("Connection", "garden", new("Garden", "jira", "SD", "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")), null);
        ConnectionStore.Read(_workspace).SaveTrigger(TriggerDefinition.Parse(
            "kind: Trigger\nid: harvest\nspec:\n  name: Harvest\n  event: issue-matched\n  connection: garden\n  interval: 5m\n  filter:\n    label: ripe\n"), null);
        _credentials = new(_secrets);
        _sut = new(new ConnectionPreview(new HttpClient(_jira)), _credentials, () => [_workspace], _clock);
    }

    public void Dispose()
    {
        _sut.Dispose();
        TestWorkspace.DeleteDirectory(BoardFolders.StateFolder(_workspace.Folder, Key));
        TestWorkspace.DeleteCheckout(_root);
        if (Directory.Exists(_secrets)) Directory.Delete(_secrets, true);
    }

    private void Publish() => File.AppendAllText(Path.Combine(Workspaces.BoardFolder(_workspace, Key), "columns", "work.yaml"),
        "triggers: [dashboard, {trigger: harvest}]\n");

    private void SignIn() => _credentials.Save(_workspace.Id, ConnectionStore.Read(_workspace).Items.Single().Definition, Given);

    private Task CheckAsync(int minutes = 0)
    {
        _clock.Now += TimeSpan.FromMinutes(minutes);
        return _sut.CheckAsync(TestContext.Current.CancellationToken);
    }

    private string?[] Cards => [.. _store.Board.Read().Jobs.Select(job => job.Reference)];

    [Fact]
    public async Task ALabelledTicketBecomesOneWaitingCard_AtEachInterval()
    {
        // Arrange
        Publish();
        SignIn();
        _jira.Tickets["SD-1"] = ["ripe", "Pears"];
        _jira.Tickets["SD-2"] = ["green"];

        // Act
        await CheckAsync();
        var first = Cards;
        _jira.Tickets["SD-2"] = ["ripe"];
        await CheckAsync(minutes: 4);
        var early = Cards;
        await CheckAsync(minutes: 1);

        // Assert
        Assert.Equal(["SD-1"], first);
        Assert.Equal(["SD-1"], early);
        Assert.Equal(["SD-1", "SD-2"], Cards.Order());
        Assert.Equal(2, _jira.Requests);
        Assert.Equal(new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("pear@example.com:pear-secret"))), _jira.Authorization);
        var card = _store.Board.Read().Jobs.Single(job => job.Reference == "SD-1");
        Assert.True(card.AwaitingTakeover);
        Assert.Equal(["Pears"], card.Tags);
        Assert.Equal((2, null), (_sut.Last(_workspace.Id, "harvest")!.Matches, _sut.Last(_workspace.Id, "harvest")!.Error));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task NothingIsAsked_When_TheTriggerIsNotPublishedOrNobodySignedIn(bool published, bool signedIn)
    {
        // Arrange
        if (published) Publish();
        if (signedIn) SignIn();

        // Act
        await CheckAsync();

        // Assert
        Assert.Equal(0, _jira.Requests);
        Assert.Null(_sut.Last(_workspace.Id, "harvest"));
    }

    [Fact]
    public async Task EveryPageIsRead()
    {
        // Arrange
        Publish();
        SignIn();
        for (var i = 1; i <= 60; i++) _jira.Tickets["SD-" + i] = ["ripe"];

        // Act
        await CheckAsync();

        // Assert
        Assert.Equal(60, Cards.Distinct().Count());
        Assert.Equal(2, _jira.Requests);
    }

    [Fact]
    public async Task AFailureIsShownAndTriedAgainLessOften_UntilTheOwnerSignsInAgain()
    {
        // Arrange
        Publish();
        SignIn();
        _jira.Tickets["SD-1"] = ["ripe"];
        _jira.Status = HttpStatusCode.Unauthorized;

        // Act
        await CheckAsync();
        await CheckAsync(minutes: 5);
        await CheckAsync(minutes: 5);
        var asked = _jira.Requests;
        var error = _sut.Last(_workspace.Id, "harvest")!.Error;
        _jira.Status = HttpStatusCode.OK;
        File.SetLastWriteTimeUtc(Path.Combine(_secrets, _workspace.Id, "garden.json"), DateTime.UtcNow.AddMinutes(1));
        await CheckAsync();

        // Assert
        Assert.Equal(2, asked);
        Assert.Contains("401", error);
        Assert.Equal(["SD-1"], Cards);
        Assert.Null(_sut.Last(_workspace.Id, "harvest")!.Error);
    }

    [Fact]
    public async Task TheProvidersOwnWaitIsRespected()
    {
        // Arrange
        Publish();
        SignIn();
        _jira.Status = HttpStatusCode.TooManyRequests;

        // Act
        await CheckAsync();
        await CheckAsync(minutes: 29);
        var early = _jira.Requests;
        await CheckAsync(minutes: 1);

        // Assert
        Assert.Equal((1, 2), (early, _jira.Requests));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Answers every ticket, so that only the exact label decides.</summary>
    private sealed class JiraSite : HttpMessageHandler
    {
        public Dictionary<string, string[]> Tickets { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public int Requests { get; private set; }
        public AuthenticationHeaderValue? Authorization { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            Authorization = request.Headers.Authorization;
            if (Status != HttpStatusCode.OK)
            {
                var refused = new HttpResponseMessage(Status);
                if (Status == HttpStatusCode.TooManyRequests) refused.Headers.RetryAfter = new(TimeSpan.FromMinutes(30));
                return refused;
            }
            var body = JsonElement.Parse(await request.Content!.ReadAsStringAsync(token));
            var start = body.TryGetProperty("nextPageToken", out var page) ? int.Parse(page.GetString()!) : 0;
            var size = body.GetProperty("maxResults").GetInt32();
            var next = start + size < Tickets.Count ? (start + size).ToString() : null;
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
            {
                issues = Tickets.Skip(start).Take(size).Select(t => new { key = t.Key, fields = new { labels = t.Value } }), nextPageToken = next
            })) };
        }
    }
}
