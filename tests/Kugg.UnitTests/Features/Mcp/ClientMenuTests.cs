using Kugg.Cli.Features.Mcp;
using Spectre.Console;

namespace Kugg.UnitTests.Features.Mcp;

public sealed class ClientMenuTests
{
    private static readonly ClientState[] States =
    [
        new(AgentClient.Claude, Found: true, Connected: false),
        new(AgentClient.Codex, Found: true, Connected: true),
        new(AgentClient.Copilot, Found: false, Connected: false),
    ];

    private static void Press(ClientMenu menu, params ConsoleKey[] keys)
    {
        foreach (var key in keys) menu.Handle(new ConsoleKeyInfo('\0', key, false, false, false));
    }

    [Fact]
    public void Render_ShowsDetectedStateAndPreselectsMissingConnections_When_Opened()
    {
        // Arrange
        var output = new StringWriter();
        var console = AnsiConsole.Create(new()
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output),
            // Spectre otherwise turns ANSI codes back on inside GitHub Actions.
            Enrichment = new() { UseDefaultEnrichers = false }
        });
        var sut = new ClientMenu(States);

        // Act
        console.Write(sut.Render(console));

        // Assert
        var text = output.ToString();
        Assert.Contains("[x] Claude Code   found · not connected", text);
        Assert.Contains("[ ] Codex         found · connected", text);
        Assert.Contains("[ ] Copilot CLI   not found", text);
    }

    [Fact]
    public void Show_DrawsTheChoicesBeforeItWaitsForAKey()
    {
        // Arrange
        var output = new StringWriter();
        var console = AnsiConsole.Create(new()
        {
            Ansi = AnsiSupport.Yes, Interactive = InteractionSupport.Yes, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output),
            Enrichment = new() { UseDefaultEnrichers = false }
        });
        var sut = new ClientMenu(States);
        string? seen = null;

        // Act
        sut.Show(console, () =>
        {
            seen ??= output.ToString();
            return new ConsoleKeyInfo('\0', ConsoleKey.Enter, false, false, false);
        });

        // Assert
        Assert.Contains("Claude Code", seen);
        Assert.Contains("Enter: connect", seen);
    }

    [Fact]
    public void Selected_ContainsOnlyTheConnectedClient_When_ReconnectingIt()
    {
        // Arrange
        var sut = new ClientMenu(States);

        // Act
        Press(sut, ConsoleKey.Spacebar, ConsoleKey.DownArrow, ConsoleKey.Spacebar, ConsoleKey.Enter);

        // Assert
        Assert.True(sut.Done);
        Assert.False(sut.Cancelled);
        Assert.Equal([AgentClient.Codex], sut.Selected);
    }

    [Fact]
    public void All_TogglesInstalledClients_When_PressedTwice()
    {
        // Arrange
        var sut = new ClientMenu(States);

        // Act
        Press(sut, ConsoleKey.A);
        var all = sut.Selected;
        Press(sut, ConsoleKey.A);

        // Assert
        Assert.Equal([AgentClient.Claude, AgentClient.Codex], all);
        Assert.Empty(sut.Selected);
    }

    [Fact]
    public void Cancelled_IsTrue_When_EscapeIsPressed()
    {
        // Arrange
        var sut = new ClientMenu(States);

        // Act
        Press(sut, ConsoleKey.Escape);

        // Assert
        Assert.True(sut.Done && sut.Cancelled);
    }
}
