using Kugg.Cli.Features.Init;
using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Features.Mcp;

namespace Kugg.UnitTests.Features.Mcp;

public sealed class ClientSelectionTests : CliTestHome
{
    private static ClientState[] States(bool claude = false, bool codex = false, bool copilotFound = true) =>
    [
        new(AgentClient.Claude, Found: true, Connected: claude),
        new(AgentClient.Codex, Found: true, Connected: codex),
        new(AgentClient.Copilot, Found: copilotFound, Connected: false),
    ];

    [Theory]
    [InlineData("claude", "claude")]
    [InlineData("Codex, claude", "claude,codex")]
    [InlineData("all", "claude,codex")]
    [InlineData("all,copilot", "claude,codex,copilot")]
    public void ForConnect_ReturnsNamedClients_When_AllMeansInstalled(string value, string expected)
    {
        // Arrange
        var sut = States(copilotFound: false);

        // Act
        var clients = ClientSelection.ForConnect([value], sut);

        // Assert
        Assert.Equal(expected, string.Join(",", clients.Select(client => client.Id)));
    }

    [Fact]
    public void ShouldAsk_IsTrue_When_OnlyClaudeIsMissing()
    {
        // Arrange
        ClientState[] sut = [new(AgentClient.Claude, true, false), new(AgentClient.Codex, true, true), new(AgentClient.Copilot, true, true)];

        // Act
        var ask = ClientSelection.ShouldAsk(null, sut);

        // Assert
        Assert.True(ask);
    }

    [Fact]
    public void SavedChoice_IsNeitherAskedAboutNorWidened_When_OtherClientsAreInstalled()
    {
        // Arrange
        var sut = States(claude: true);
        string[] saved = ["claude"];

        // Act
        var ask = ClientSelection.ShouldAsk(saved, sut);
        var repair = ClientSelection.NeedsRepair(saved, sut, _ => true);

        // Assert
        Assert.False(ask);
        Assert.Empty(repair);
    }

    [Fact]
    public void NeedsRepair_ReturnsChosenClient_When_ItsRegistrationOrLauncherIsGone()
    {
        // Arrange
        string[] saved = ["claude", "codex"];
        var sut = States(codex: true);

        // Act
        var lostEntry = ClientSelection.NeedsRepair(saved, sut, _ => true);
        var lostLauncher = ClientSelection.NeedsRepair(null, sut, _ => false);

        // Assert
        Assert.Equal([AgentClient.Claude], lostEntry);
        Assert.Equal([AgentClient.Codex], lostLauncher);
    }

    [Fact]
    public void ChangingTheChoice_KeepsAlreadyConnectedClients_When_NothingWasSaved()
    {
        // Arrange
        var sut = States(codex: true);

        // Act
        var added = ClientSelection.Add(null, sut, [AgentClient.Claude]);
        var removed = ClientSelection.Remove(added, sut, [AgentClient.Codex]);

        // Assert
        Assert.Equal(["codex", "claude"], added);
        Assert.Equal(["claude"], removed);
    }

    [Fact]
    public void McpClients_SurviveReload_When_Saved()
    {
        // Arrange
        var sut = new KuggConfig(Port: 6100) { McpClients = ["claude"] };

        // Act
        KuggConfig.Save(sut, Home);
        var loaded = KuggConfig.Load(Home);

        // Assert
        Assert.Equal(["claude"], loaded.McpClients);
        Assert.Equal(6100, loaded.Port);
        Assert.Null(new KuggConfig().McpClients);
    }

    [Theory]
    [InlineData("claude", null, true)]
    [InlineData("claude,all", null, true)]
    [InlineData("cursor", null, false)]
    [InlineData(null, "cursor", false)]
    [InlineData("claude", "codex", false)]
    public void Validate_RejectsUnknownOrConflictingNames_When_ParsingInit(string? cli, string? remove, bool valid)
    {
        // Arrange
        var sut = new InitSettings { Cli = cli == null ? [] : [cli], Remove = remove == null ? [] : [remove] };

        // Act
        var result = sut.Validate();

        // Assert
        Assert.Equal(valid, result.Successful);
    }
}
