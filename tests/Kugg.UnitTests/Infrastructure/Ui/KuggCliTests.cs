using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Infrastructure.Shell;
using Kugg.Cli.Infrastructure.Ui;
using Spectre.Console;

namespace Kugg.UnitTests.Infrastructure.Ui;

public sealed class KuggCliTests : CliTestHome
{
    [Theory]
    [InlineData("init")]
    [InlineData("lint")]
    [InlineData("skillopt")]
    [InlineData("skillspector")]
    public void PaletteExecutesTheSelectedCommandByName(string name)
    {
        var entries = KuggCommandsIndex.Commands;
        var index = entries.ToList().FindIndex(entry => entry.Name == name);
        Assert.Equal(name, KuggPalette.ResolveEnterCommand("/", index, entries));
        var matches = KuggPalette.Match(entries, name);
        Assert.Equal(name, KuggPalette.ResolveEnterCommand("/" + name, 0, matches));
    }

    [Fact]
    public void ShellAcceptsTerminalExamplesAndKeepsQuotedPaths()
    {
        Assert.Equal(["init", "--no-start"], KuggInteractiveShell.Tokenize("kugg init --no-start"));
        Assert.Equal(["init"], KuggInteractiveShell.Tokenize("init"));
        Assert.Equal(["lint", "my board/agent.yaml"], KuggInteractiveShell.Tokenize("kugg lint \"my board/agent.yaml\""));
        Assert.Equal(["run", "kugg init"], KuggInteractiveShell.Tokenize("run \"kugg init\""));
    }

    [Fact]
    public void SelfInvocation_handles_global_tool_and_dotnet_dll_modes()
    {
        var toolExe = Path.Combine(Home, "tools", OperatingSystem.IsWindows() ? "kugg.exe" : "kugg");
        var toolDll = Path.Combine(Home, "tools", "kugg.dll");
        var (exe1, args1) = KuggLocalHost.SelfInvocation(toolExe, toolDll);
        Assert.Equal(toolExe, exe1);
        Assert.Empty(args1);

        var dotnetExe = Path.Combine(Home, "dotnet", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        var appDll = Path.Combine(Home, "bin", "kugg.dll");
        var (exe2, args2) = KuggLocalHost.SelfInvocation(dotnetExe, appDll);
        Assert.Equal(dotnetExe, exe2);
        Assert.Equal([appDll], args2);
    }

    [Fact]
    public void Shell_tokenizer_palette_matching_and_brand_art_frames_work()
    {
        var tokens = KuggInteractiveShell.Tokenize("""run "Fix Orders pagination" --board dark-factory""");
        Assert.Equal(["run", "Fix Orders pagination", "--board", "dark-factory"], tokens);

        var matches = KuggPalette.Match(KuggCommandsIndex.Commands, "wat");
        Assert.NotEmpty(matches);
        Assert.Equal("watch", matches[0].Name);

        // Verify every animation frame (growing factory, smoke wisp, star bloom, twinkle) produces valid Spectre markup.
        for (var starFrame = 0; starFrame <= KuggMarkArt.TwinkleStarFrame; starFrame++)
        {
            var rows = KuggMarkArt.Render(visibleFactoryPixels: 16, starFrame: starFrame);
            Assert.Equal(KuggMarkArt.Rows, rows.Length);
            var banner = KuggBanner.RenderFrame(new KuggBanner.BannerFrame(10, 40, WithMark: true, FactoryPixels: 16, StarFrame: starFrame));
            Assert.NotNull(banner);
        }
    }

    [Fact]
    public void PaletteEnterPreservesCommandArguments()
    {
        var runSuggestions = KuggPalette.Match(KuggCommandsIndex.Commands, "run");
        Assert.Equal("run \"Fix Orders\"", KuggPalette.ResolveEnterCommand("/run \"Fix Orders\"", selected: 0, runSuggestions));
        Assert.Equal("watch 001", KuggPalette.ResolveEnterCommand("/watch 001", selected: 0, KuggPalette.Match(KuggCommandsIndex.Commands, "watch")));
        Assert.Equal("watch", KuggPalette.ResolveEnterCommand("/wat", selected: 0, KuggPalette.Match(KuggCommandsIndex.Commands, "wat")));
    }
}
