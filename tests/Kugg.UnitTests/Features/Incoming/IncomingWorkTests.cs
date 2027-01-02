using System.Net.Http.Headers;
using Kugg.Dashboard.Features.Connections;
using Kugg.Features.Connections;
using Kugg.Features.Incoming;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;

namespace Kugg.UnitTests.Features.Incoming;

/// <summary>A made-up system shows that the contract is not shaped after Jira, and that asking and being told end in the same card.</summary>
public sealed class IncomingWorkTests : IDisposable
{
    private const string Key = "orchard";
    private readonly string _root = TestWorkspace.NewCheckout("kugg-incoming-");
    private readonly WorkspaceInfo _workspace;
    private readonly ConnectionSpec _spec = new("Garden chat", "garden-chat", "greenhouse");
    private readonly ConnectionPreview _reader = new(new HttpClient());

    public IncomingWorkTests()
    {
        _workspace = WorkspaceRepos.WorkspaceOf(_root)!;
        var folder = TestWorkspace.CreateEmptyBoard(_workspace.Folder, _workspace, Key);
        File.AppendAllText(Path.Combine(folder, "columns", "work.yaml"), "triggers: [dashboard]\n");
    }

    public void Dispose()
    {
        TestWorkspace.DeleteDirectory(BoardFolders.StateFolder(_workspace.Folder, Key));
        TestWorkspace.DeleteCheckout(_root);
    }

    private async Task<string[]> ArriveAsync(IConnectionProvider provider, string? reference)
    {
        var token = TestContext.Current.CancellationToken;
        var work = IncomingWork.Open(_workspace.Id, Key, null);
        var ids = new List<string>();
        foreach (var found in await _reader.FindAsync(provider, _spec, new("chat", Label: "ripe"), new("key", null, "fake"), reference, token))
            ids.Add((await work.AcceptAsync(provider.Scope(_spec), found.Reference, found.Tags, "Pick the pears", token)).Id);
        return [.. ids];
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATicketBecomesOneCard_When_ItIsBothPolledAndPushed(bool pushedFirst)
    {
        // Arrange
        var chat = new GardenChat { Messages = { ["message/7"] = ["ripe", "Pears"] } };

        // Act
        var first = await ArriveAsync(chat, pushedFirst ? "message/7" : null);
        var second = await ArriveAsync(chat, pushedFirst ? null : "message/7");

        // Assert
        var sut = Assert.Single(IncomingWork.Open(_workspace.Id, Key, null).Runtime.Board.Read().Jobs);
        Assert.Equal([sut.Id], first);
        Assert.Equal([sut.Id], second);
        Assert.Equal(["Pears"], sut.Tags);
        Assert.True(sut.AwaitingTakeover);
    }

    [Fact]
    public async Task APushCreatesNothing_When_TheTicketNoLongerMatches()
    {
        // Arrange
        var chat = new GardenChat { Messages = { ["message/7"] = ["Pears"] } };

        // Act
        var sut = await ArriveAsync(chat, "message/7");

        // Assert
        Assert.Empty(sut);
        Assert.Empty(IncomingWork.Open(_workspace.Id, Key, null).Runtime.Board.Read().Jobs);
    }

    private sealed class GardenChat : IConnectionProvider
    {
        public Dictionary<string, string[]> Messages { get; } = [];
        public string Id => "garden-chat";
        public IReadOnlyList<SignInMethod> SignInMethods => [];
        public void CheckFields(ConnectionSpec spec) { }
        public void Validate(ConnectionSpec spec) { }

        public Task<AuthenticationHeaderValue?> SignInAsync(ProviderHttp http, SignIn signIn, CancellationToken token) =>
            Task.FromResult<AuthenticationHeaderValue?>(null);

        public Task<Ticket[]> FindAsync(ProviderHttp http, ConnectionSpec spec, ConnectionRule rule, string? reference, int limit,
            AuthenticationHeaderValue? authorization, CancellationToken token) =>
            Task.FromResult(Messages.Where(m => (reference ?? m.Key) == m.Key && m.Value.Contains(rule.Label))
                .Select(m => new Ticket(m.Key, m.Value)).ToArray());

        public TicketComment? Comment(ConnectionSpec spec, string reference, string message) => null;
    }
}
