using System.Text.Json;
using Kugg.Cli.Features.Mcp;
using Kugg.Features.Actions;

namespace Kugg.UnitTests.Features.Mcp;

public sealed class CliSetupTests : CliTestHome
{
    [Fact]
    public async Task RepeatedFirstRunReportsInvalidTomlWithoutRetargetingOtherClients()
    {
        var json = Path.Combine(Directory.CreateDirectory(Path.Combine(Home, ".copilot")).FullName, "mcp-config.json");
        var toml = Path.Combine(Directory.CreateDirectory(Path.Combine(Home, ".codex")).FullName, "config.toml");
        const string existing = """{"mcpServers":{"kugg":{"type":"http","url":"https://a.example/mcp"}}}""";
        const string broken = "[mcp_servers.kugg]\nurl = 'https://a.example/mcp'\n[other]\nkey = [";
        File.WriteAllText(json, existing);
        File.WriteAllText(toml, broken);
        FactoryLauncher.Apply(Home, LauncherMode.Install);
        var calls = new List<string>();
        Task<(int, string)> Claude(string[] args, CancellationToken token)
        {
            calls.Add(string.Join(" ", args));
            return Task.FromResult((0, ""));
        }
        for (var attempt = 0; attempt < 2; attempt++)
        {
            Assert.True(KuggMcpSetup.IsSetupNeeded(Home));
            var report = await KuggMcpSetup.RegisterClientsAsync(Home, null, TestContext.Current.CancellationToken,
                preserveEdits: true, claude: Claude);
            Assert.Contains("config.toml", Assert.Single(report, result => !result.Ok).Detail);
            Assert.Equal(existing, File.ReadAllText(json));
            Assert.Equal(broken, File.ReadAllText(toml));
        }
        Assert.Equal(["mcp get kugg", "mcp get kugg"], calls);
        File.Delete(json);
        File.WriteAllText(toml, "[mcp_servers.kugg]\nurl = 'https://a.example/mcp'\n");
        await KuggMcpSetup.RegisterClientsAsync(Home, null, TestContext.Current.CancellationToken,
            preserveEdits: true, claude: Claude);
        Assert.Contains("https://a.example/mcp", File.ReadAllText(toml));
        Assert.Contains("command", File.ReadAllText(json));
    }

    [Theory]
    [InlineData(true, "[mcp_servers.kugg]\nurl = \"https://a.example/mcp\"\nbearer_token_env_var = \"DUMMY_A\"\n")]
    [InlineData(true, "[mcp_servers.kugg]\nurl = 'https://a.example/mcp'\n[other]\nkey = 1\n[mcp_servers.'kugg'.env_http_headers]\nAuthorization = 'DUMMY_A'\n")]
    [InlineData(true, "[mcp_servers.kugg]\nurl = 'https://a.example/mcp'\ncustom_oauth_client_secret = 'DUMMY_A'\n")]
    [InlineData(false, """{"mcpServers":{"kugg":{"type":"http","url":"https://a.example/mcp","headers":{"Authorization":"DUMMY_A"}}}}""")]
    [InlineData(false, """{"mcpServers":{"kugg":{"type":"http","url":"https://a.example/mcp","customApiKey":"DUMMY_A"}}}""")]
    public void RegistrationDoesNotMoveCredentialsToAnotherEndpointOrThroughStdio(bool codex, string existing)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Home, codex ? ".codex" : ".copilot"));
        var path = Path.Combine(folder.FullName, codex ? "config.toml" : "mcp-config.json");
        File.WriteAllText(path, existing);
        SetupEntryResult Register(string? url) => codex
            ? KuggMcpSetup.RegisterCodex(Home, url)
            : KuggMcpSetup.RegisterCopilot(Home, url);

        Assert.True(Register("https://a.example/").Ok);
        var settings = File.ReadAllText(path);
        Assert.Contains("DUMMY_A", settings);
        Assert.Contains("https://a.example/mcp", settings);
        foreach (var target in new string?[] { "https://b.example", null, "https://a.example/other" })
        {
            var result = Register(target);
            Assert.False(result.Ok);
            Assert.Contains("kugg", result.Detail);
            Assert.DoesNotContain("DUMMY_A", result.Detail);
            Assert.Equal(settings, File.ReadAllText(path));
        }
    }

    [Fact]
    public void SwitchingEndpointsKeepsClientPreferencesOfDifferentTypes()
    {
        var toml = Path.Combine(Directory.CreateDirectory(Path.Combine(Home, ".codex")).FullName, "config.toml");
        File.WriteAllText(toml, "[mcp_servers.kugg]\nurl = 'https://a.example/mcp'\nlabel = 'local'\nenabled = false\n[mcp_servers.kugg.display]\ncolor = 'blue'\n");
        var json = Path.Combine(Directory.CreateDirectory(Path.Combine(Home, ".copilot")).FullName, "mcp-config.json");
        File.WriteAllText(json, """{"mcpServers":{"kugg":{"type":"http","url":"https://a.example/mcp","label":"local","enabled":false,"display":{"color":"blue"}}}}""");
        Assert.True(KuggMcpSetup.RegisterCodex(Home, "https://b.example").Ok);
        Assert.True(KuggMcpSetup.RegisterCopilot(Home, "https://b.example").Ok);
        var text = File.ReadAllText(toml);
        Assert.Contains("https://b.example/mcp", text);
        Assert.Contains("label = 'local'\nenabled = false\n[mcp_servers.kugg.display]\ncolor = 'blue'", text);
        using var config = JsonDocument.Parse(File.ReadAllText(json));
        var server = config.RootElement.GetProperty("mcpServers").GetProperty("kugg");
        Assert.Equal("https://b.example/mcp", server.GetProperty("url").GetString());
        Assert.Equal("local", server.GetProperty("label").GetString());
        Assert.False(server.GetProperty("enabled").GetBoolean());
        Assert.Equal("blue", server.GetProperty("display").GetProperty("color").GetString());
    }

    [Fact]
    public void StdioCannotActivateCredentialsInASeparateCodexTableByAddingAUrl()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Home, ".codex"));
        var path = Path.Combine(folder.FullName, "config.toml");
        const string existing = "[mcp_servers.kugg]\ncommand = \"kugg\"\nargs = [\"mcp\"]\n[mcp_servers.kugg.http_headers]\nAuthorization = 'DUMMY_A'\n";
        File.WriteAllText(path, existing);
        Assert.False(KuggMcpSetup.RegisterCodex(Home, "https://b.example").Ok);
        Assert.Equal(existing, File.ReadAllText(path));
    }

    [Fact]
    public async Task RegistrationTimeoutIsDistinctFromCancellingTheEntireSetup()
    {
        string[] args = ["-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 30"];
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<TimeoutException>(() =>
            KuggMcpSetup.RunCliAsync("pwsh", args, ct, TimeSpan.FromMilliseconds(100)));
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            KuggMcpSetup.RunCliAsync("pwsh", args, cancelled.Token));
    }

    [Fact]
    public void TransportKeysInMultilineNotesAreData()
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(Home, ".codex")).FullName, "config.toml");
        const string notes = "notes = \"\"\"\ncommand = 'documented example'\nurl = 'example'\n\"\"\"\n";
        File.WriteAllText(path, "[mcp_servers.kugg]\ncommand = 'kugg'\nargs = ['mcp']\n" + notes);
        Assert.True(KuggMcpSetup.RegisterCodex(Home, "https://example.test").Ok);
        var result = File.ReadAllText(path);
        Assert.Contains(notes, result);
        Assert.Contains("https://example.test/mcp", result);
        Assert.DoesNotContain("command = 'kugg'", result);
    }

    [Fact]
    public void UnsupportedMultilineTransportLeavesOriginalCodexConfigurationUntouched()
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(Home, ".codex")).FullName, "config.toml");
        const string existing = "[mcp_servers.kugg]\ncommand = \"kugg\"\nargs = [\n  \"mcp\"\n]\nenabled = false\n";
        File.WriteAllText(path, existing);
        Assert.False(KuggMcpSetup.RegisterCodex(Home, "https://example.test").Ok);
        Assert.Equal(existing, File.ReadAllText(path));
    }

    [Fact]
    public void RegistrationPreservesCustomKeysAndNarrowToolAccessWithinKugg()
    {
        var toml = Path.Combine(Directory.CreateDirectory(Path.Combine(Home, ".codex")).FullName, "config.toml");
        File.WriteAllText(toml, "[mcp_servers.kugg]\ncommand = \"kugg\"\nargs = [\"mcp\"]\nenabled = false\n# custom\nstartup_timeout_sec = 41\n");
        var json = Path.Combine(Directory.CreateDirectory(Path.Combine(Home, ".copilot")).FullName, "mcp-config.json");
        File.WriteAllText(json, """{"mcpServers":{"kugg":{"type":"local","command":"kugg","tools":["list_boards"],"custom":47}}}""");
        Assert.True(KuggMcpSetup.RegisterCodex(Home, "https://example.test").Ok);
        Assert.True(KuggMcpSetup.RegisterCopilot(Home, "https://example.test").Ok);
        var settings = File.ReadAllText(toml);
        Assert.Contains("enabled = false", settings);
        Assert.Contains("startup_timeout_sec = 41", settings);
        Assert.DoesNotContain("command =", settings);
        using var config = JsonDocument.Parse(File.ReadAllText(json));
        var entry = config.RootElement.GetProperty("mcpServers").GetProperty("kugg");
        Assert.Equal(47, entry.GetProperty("custom").GetInt32());
        Assert.Equal("list_boards", Assert.Single(entry.GetProperty("tools").EnumerateArray()).GetString());
        Assert.False(entry.TryGetProperty("command", out _));
    }

    [Fact]
    public void FirstRunInstallsMissingLaunchersWithoutReplacingUnrecognizedInstructions()
    {
        var existing = Directory.CreateDirectory(Path.Combine(Home, ".agents", "skills", "factory"));
        var skill = Path.Combine(existing.FullName, "SKILL.md");
        File.WriteAllText(skill, "personal instructions");

        var results = FactoryLauncher.Apply(Home, LauncherMode.FirstRun);

        Assert.Single(results, result => !result.Ok);
        Assert.Equal("personal instructions", File.ReadAllText(skill));
        Assert.True(File.Exists(Path.Combine(Home, ".codex", "skills", "factory", "SKILL.md")));
        Assert.Empty(existing.GetFiles("*.bak"));
    }

    [Fact]
    public void AutomaticRefreshBacksUpALegacyLauncherOnlyWithAnIntactGuideReceipt()
    {
        FactoryLauncher.Apply(Home, LauncherMode.Install);
        var folder = Path.Combine(Home, ".agents", "skills", "factory");
        var launcher = Path.Combine(folder, "SKILL.md");
        var guide = Path.Combine(folder, "GUIDE.md");
        var current = File.ReadAllText(launcher);
        var originalGuide = File.ReadAllText(guide);
        File.Delete(launcher + ".kugg-sha256");
        File.WriteAllText(launcher, "older launcher with possible edits");
        File.AppendAllText(guide, "my edits");
        Assert.Single(FactoryLauncher.Apply(Home, LauncherMode.Refresh), result => !result.Ok);
        Assert.EndsWith("my edits", File.ReadAllText(guide));
        File.WriteAllText(guide, originalGuide);
        FactoryLauncher.Apply(Home, LauncherMode.Check);
        Assert.Empty(Directory.GetFiles(folder, "*.bak"));
        Assert.Equal("older launcher with possible edits", File.ReadAllText(launcher));

        for (var restart = 0; restart < 2; restart++)
            Assert.All(FactoryLauncher.Apply(Home, LauncherMode.Refresh), result => Assert.True(result.Ok, result.Detail));
        Assert.Equal(current, File.ReadAllText(launcher));
        Assert.Equal("older launcher with possible edits", File.ReadAllText(Assert.Single(Directory.GetFiles(folder, "*.bak"))));
        Assert.True(File.Exists(launcher + ".kugg-sha256"));
    }

    [Fact]
    public void ExplicitSetupBacksUpUnknownLaunchersAndRefreshLeavesThemAlone()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Home, ".agents", "skills", "factory"));
        var launcher = Path.Combine(dir.FullName, "SKILL.md");
        File.WriteAllText(launcher, "local instructions");
        Assert.False(Assert.Single(FactoryLauncher.Apply(Home, LauncherMode.Refresh)).Ok);
        Assert.Equal("local instructions", File.ReadAllText(launcher));
        Assert.False(File.Exists(Path.Combine(dir.FullName, "GUIDE.md")));
        Assert.Empty(dir.GetFiles("*.bak"));
        Assert.All(FactoryLauncher.Apply(Home, LauncherMode.Install), item => Assert.True(item.Ok, item.Detail));
        var backup = Assert.Single(dir.GetFiles("*.bak"));
        Assert.Equal("local instructions", File.ReadAllText(backup.FullName));
        Assert.NotEqual("local instructions", File.ReadAllText(launcher));
        Assert.All(FactoryLauncher.Apply(Home, LauncherMode.Refresh), item => Assert.True(item.Ok, item.Detail));
        Assert.Single(dir.GetFiles("*.bak"));
    }

    [Fact]
    public void RefreshUpdatesManagedLaunchersAndPreservesCustomInstructionsAndMcpSettings()
    {
        FactoryLauncher.Apply(Home, LauncherMode.Install);
        var launcher = Path.Combine(Home, ".agents", "skills", "factory", "SKILL.md");
        var custom = Path.Combine(Home, ".codex", "skills", "factory", "SKILL.md");
        var mcp = Path.Combine(Home, ".codex", "config.toml");
        File.WriteAllText(mcp, "custom settings");
        var expected = File.ReadAllText(launcher);
        File.WriteAllText(custom, "my launcher");
        File.WriteAllText(launcher, "old launcher");
        File.WriteAllText(launcher + ".kugg-sha256", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(launcher))));
        var check = FactoryLauncher.Apply(Home, LauncherMode.Check);
        Assert.Equal(2, check.Count(s => !s.Ok));
        Assert.Equal("old launcher", File.ReadAllText(launcher));
        var applied = FactoryLauncher.Apply(Home, LauncherMode.Refresh);
        Assert.Single(applied, s => !s.Ok);
        Assert.Equal(expected, File.ReadAllText(launcher));
        Assert.Equal("my launcher", File.ReadAllText(custom));
        Assert.Equal("custom settings", File.ReadAllText(mcp));
    }

    [Fact]
    public void SetupInstallsLauncherForEveryClient()
    {
        var skillResults = FactoryLauncher.Apply(Home, LauncherMode.Install);
        Assert.NotEmpty(skillResults);
        Assert.All(skillResults, r => Assert.True(r.Ok, r.Detail));
        Assert.True(File.Exists(Path.Combine(Home, ".claude", "skills", "factory", "SKILL.md")));
        Assert.True(File.Exists(Path.Combine(Home, ".copilot", "skills", "factory", "SKILL.md")));
        Assert.True(File.Exists(Path.Combine(Home, ".codex", "skills", "factory", "SKILL.md")));
        Assert.True(File.Exists(Path.Combine(Home, ".agents", "skills", "factory", "SKILL.md")));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"mcpServers\":[\"custom\"]}")]
    public void SetupKeepsUnrecognizedMcpConfiguration(string original)
    {
        var config = Path.Combine(Directory.CreateDirectory(Path.Combine(Home, ".copilot")).FullName, "mcp-config.json");
        File.WriteAllText(config, original);
        Assert.False(KuggMcpSetup.RegisterCopilot(Home, null).Ok);
        Assert.Equal(original, File.ReadAllText(config));
    }

    [Fact]
    public void CopilotRegistrationPreservesOtherServers()
    {
        // Pre-populate unrelated servers to prove we merge without clobbering.
        Directory.CreateDirectory(Path.Combine(Home, ".copilot"));
        File.WriteAllText(
            Path.Combine(Home, ".copilot", "mcp-config.json"),
            """{"mcpServers":{"other":{"type":"local","command":"other-mcp","args":[]}}}""");

        var copilot = KuggMcpSetup.RegisterCopilot(Home, explicitHttpUrl: null);
        Assert.True(copilot.Ok, copilot.Detail);
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(Home, ".copilot", "mcp-config.json")));
        var servers = config.RootElement.GetProperty("mcpServers");
        Assert.Equal("other-mcp", servers.GetProperty("other").GetProperty("command").GetString());
        var kugg = servers.GetProperty("kugg");
        Assert.Equal("kugg", kugg.GetProperty("command").GetString());
        Assert.Equal("mcp", kugg.GetProperty("args")[0].GetString());
    }

    [Fact]
    public void CodexRegistrationIsIdempotentAndSupportsSwitchingTransport()
    {
        Directory.CreateDirectory(Path.Combine(Home, ".codex"));
        File.WriteAllText(
            Path.Combine(Home, ".codex", "config.toml"),
            "[mcp_servers.other]\ncommand = \"other-mcp\"\n");

        Assert.True(KuggMcpSetup.RegisterCodex(Home, explicitHttpUrl: null).Ok);
        Assert.True(KuggMcpSetup.RegisterCodex(Home, explicitHttpUrl: null).Ok);
        var tomlStdio = File.ReadAllText(Path.Combine(Home, ".codex", "config.toml"));
        Assert.Contains("[mcp_servers.other]", tomlStdio);
        Assert.Equal(1, CountOccurrences(tomlStdio, "[mcp_servers.kugg]"));
        Assert.Equal(1, CountOccurrences(tomlStdio, "args = [\"mcp\"]"));

        Assert.True(KuggMcpSetup.RegisterCodex(Home, explicitHttpUrl: "https://kugg.example.com/").Ok);
        var tomlHttp = File.ReadAllText(Path.Combine(Home, ".codex", "config.toml"));
        Assert.Contains("[mcp_servers.other]", tomlHttp);
        Assert.Contains("url = \"https://kugg.example.com/mcp\"", tomlHttp);
        Assert.DoesNotContain("args = [\"mcp\"]", tomlHttp);
    }

    [Fact]
    public void RegisterCodex_replaces_the_table_Codex_has_indented()
    {
        // Codex rewrites config.toml with nested tables indented. A second table with the same name stops Codex from starting.
        var codex = Directory.CreateDirectory(Path.Combine(Home, ".codex"));
        var path = Path.Combine(codex.FullName, "config.toml");
        File.WriteAllText(path,
            "[tui]\n  theme = \"dark\"\n\n  [mcp_servers.kugg]\n    command = \"kugg\"\n    args = [\"mcp\"]\n\n"
            + "  [mcp_servers.rider]\n    url = \"http://127.0.0.1:1/stream\"\n\n[desktop]\n  mode = \"x\"\n");

        Assert.True(KuggMcpSetup.CheckStatus(Home).Single(r => r.Target == "Codex CLI MCP").Ok);
        Assert.True(KuggMcpSetup.RegisterCodex(Home, "https://kugg.example.com/").Ok);

        var toml = File.ReadAllText(path);
        Assert.Equal(1, CountOccurrences(toml, "[mcp_servers.kugg]"));
        Assert.Contains("url = \"https://kugg.example.com/mcp\"", toml);
        Assert.DoesNotContain("args = [\"mcp\"]", toml);
        Assert.Contains("[mcp_servers.rider]\n    url = \"http://127.0.0.1:1/stream\"", toml);
        Assert.Contains("[desktop]\n  mode = \"x\"", toml);
    }

    [Fact]
    public void CodexUrlKeepsDollarSigns()
    {
        Assert.True(KuggMcpSetup.RegisterCodex(Home, "https://kugg.example.com/$team").Ok);
        var toml = File.ReadAllText(Path.Combine(Home, ".codex", "config.toml"));
        Assert.Contains("url = \"https://kugg.example.com/$team/mcp\"", toml);
    }

    [Fact]
    public void KuggMcpSetup_IsSetupNeeded_becomes_false_after_install()
    {
        Assert.True(KuggMcpSetup.IsSetupNeeded(Home));
        FactoryLauncher.Apply(Home, LauncherMode.Install);
        KuggMcpSetup.RegisterCopilot(Home, explicitHttpUrl: null);
        KuggMcpSetup.RegisterCodex(Home, explicitHttpUrl: null);
        Assert.False(KuggMcpSetup.IsSetupNeeded(Home));
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var idx = 0;
        while ((idx = text.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += needle.Length;
        }
        return count;
    }
}
