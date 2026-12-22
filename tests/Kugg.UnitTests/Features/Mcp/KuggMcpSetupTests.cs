using System.Text.Json;
using Kugg.Cli.Features.Mcp;

namespace Kugg.UnitTests.Features.Mcp;

public sealed class KuggMcpSetupTests : CliTestHome
{
    private readonly List<string> _claudeCalls = [];

    private string CodexPath => Path.Combine(Directory.CreateDirectory(Path.Combine(Home, ".codex")).FullName, "config.toml");
    private string CopilotPath => Path.Combine(Directory.CreateDirectory(Path.Combine(Home, ".copilot")).FullName, "mcp-config.json");
    private string ClaudePath => Path.Combine(Home, ".claude.json");

    private Task<(int ExitCode, string Stderr)> ClaudeAsync(string[] args, CancellationToken token)
    {
        _claudeCalls.Add(string.Join(" ", args));
        return Task.FromResult((0, ""));
    }

    [Fact]
    public async Task RegisterClientsAsync_LeavesOtherClientsUntouched_When_OnlyClaudeIsChosen()
    {
        // Arrange
        IReadOnlyList<AgentClient> sut = [AgentClient.Claude];

        // Act
        FactoryLauncher.Apply(Home, LauncherMode.Install, sut);
        var results = await KuggMcpSetup.RegisterClientsAsync(Home, sut, null, TestContext.Current.CancellationToken, claude: ClaudeAsync);

        // Assert
        Assert.True(Assert.Single(results).Ok);
        Assert.Contains("mcp add --transport stdio --scope user kugg -- kugg mcp", _claudeCalls);
        Assert.True(FactoryLauncher.IsInstalled(Home, AgentClient.Claude));
        Assert.False(Directory.Exists(Path.Combine(Home, ".codex")));
        Assert.False(Directory.Exists(Path.Combine(Home, ".copilot")));
        Assert.False(Directory.Exists(Path.Combine(Home, ".agents")));
    }

    [Fact]
    public async Task RegisterClientsAsync_ReplacesClaudeRegistration_When_ConnectingAgain()
    {
        // Arrange
        IReadOnlyList<AgentClient> sut = [AgentClient.Claude];

        // Act
        await KuggMcpSetup.RegisterClientsAsync(Home, sut, null, TestContext.Current.CancellationToken, claude: ClaudeAsync);

        // Assert
        Assert.Equal(["mcp remove --scope user kugg", "mcp add --transport stdio --scope user kugg -- kugg mcp"], _claudeCalls);
    }

    [Fact]
    public void Inspect_ReportsPathAndRegistrationSeparately_When_ClientsDiffer()
    {
        // Arrange
        File.WriteAllText(ClaudePath, """{"mcpServers":{"kugg":{"type":"stdio","command":"kugg"}},"projects":{}}""");
        File.WriteAllText(CopilotPath, """{"mcpServers":{"other":{}}}""");

        // Act
        var sut = KuggMcpSetup.Inspect(Home, name => name == "codex");

        // Assert
        Assert.Equal(["not found · connected", "found · not connected", "not found"], sut.Select(state => state.Summary));
    }

    [Fact]
    public async Task DisconnectAsync_RemovesOnlyKugg_When_OtherServersExist()
    {
        // Arrange
        const string before = "model = \"x\"\n\n[mcp_servers.other]\ncommand = \"other\"\n\n";
        const string after = "\n# Keep this note\n[tui]\ntheme = \"dark\"\n";
        File.WriteAllText(CodexPath, before
            + "[mcp_servers.kugg]\ncommand = \"kugg\"\nargs = [\n  \"mcp\"\n]\n[mcp_servers.kugg.env]\nA = \"1\"\n" + after);
        File.WriteAllText(CopilotPath, """{"mcpServers":{"other":{"command":"o"},"kugg":{"command":"kugg"}}}""");
        File.WriteAllText(ClaudePath, """{"mcpServers":{"kugg":{"command":"kugg"}}}""");
        FactoryLauncher.Apply(Home, LauncherMode.Install);

        // Act
        var sut = await KuggMcpSetup.DisconnectAsync(Home, AgentClient.All, TestContext.Current.CancellationToken, ClaudeAsync);

        // Assert
        Assert.All(sut, result => Assert.True(result.Ok, result.Detail));
        Assert.Equal(before + after, File.ReadAllText(CodexPath));
        using var json = JsonDocument.Parse(File.ReadAllText(CopilotPath));
        Assert.Equal("other", Assert.Single(json.RootElement.GetProperty("mcpServers").EnumerateObject()).Name);
        Assert.Equal(["mcp remove --scope user kugg"], _claudeCalls);
        Assert.False(Directory.Exists(Path.Combine(Home, ".agents", "skills", "factory")));
        Assert.All(AgentClient.All, client => Assert.False(FactoryLauncher.IsInstalled(Home, client)));
    }

    [Fact]
    public async Task DisconnectAsync_KeepsOtherClientsAndEditedLauncher_When_OneClientIsNamed()
    {
        // Arrange
        FactoryLauncher.Apply(Home, LauncherMode.Install);
        KuggMcpSetup.RegisterCodex(Home, null);
        KuggMcpSetup.RegisterCopilot(Home, null);
        var codex = File.ReadAllText(CodexPath);
        var launcher = Path.Combine(Home, ".copilot", "skills", "factory", "SKILL.md");
        File.WriteAllText(launcher, "my launcher");

        // Act
        var sut = await KuggMcpSetup.DisconnectAsync(Home, [AgentClient.Copilot], TestContext.Current.CancellationToken, ClaudeAsync);

        // Assert
        Assert.Contains("Kept locally edited", Assert.Single(sut, result => !result.Ok).Detail);
        Assert.Equal("my launcher", File.ReadAllText(launcher));
        Assert.Equal(codex, File.ReadAllText(CodexPath));
        Assert.Empty(_claudeCalls);
        Assert.True(FactoryLauncher.IsInstalled(Home, AgentClient.Codex));
    }

    [Theory]
    [InlineData("[mcp_servers]\nkugg = { command = \"kugg\" }\n")]
    [InlineData("[mcp_servers.kugg]\nurl = 'x'\n[other]\nkey = [")]
    public void DisconnectCodex_LeavesFileUnchanged_When_ItCannotEditSafely(string existing)
    {
        // Arrange
        File.WriteAllText(CodexPath, existing);

        // Act
        var sut = KuggMcpSetup.DisconnectCodex(Home);

        // Assert
        Assert.False(sut.Ok);
        Assert.Equal(existing, File.ReadAllText(CodexPath));
    }
}
