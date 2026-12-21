using System.Diagnostics;
using System.Reflection;
using Kugg.Features.Agents;

[assembly: AssemblyFixture(typeof(Kugg.Browser.Tests.BrowserFixture))]
[assembly: Xunit.v3.Parallelization(MaxThreads = 4)]

namespace Kugg.Browser.Tests;

public sealed class BrowserFixture : IAsyncLifetime
{
    public static string RepoRoot { get; } = FindRepo();
    private static readonly string Configuration = typeof(BrowserFixture).Assembly
        .GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
    /// <summary>Server built from the same Kugg checkout as the tests.</summary>
    public static string ServerDll => Output("src/Kugg.Server", "Kugg.Server.dll");
    public static string AgentDll => Output("tests/Kugg.TestAgent", "Kugg.TestAgent.dll");

    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory("kugg-ui-");
    private Process? _server;
    private IPlaywright? _playwright;
    private readonly Lazy<Task<IBrowser>> _browser;
    public BrowserFixture() => _browser = new(LaunchBrowserAsync);
    public string Url { get; private set; } = "";

    internal static void UseTestTools(ProcessStartInfo start, string root)
    {
        var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        // Shadow every built-in adapter, including launchers found outside PATH.
        // The test agent rejects any tool for which it has no scripted response.
        foreach (var name in AgentCli.Supported.Concat(["trivy", "gitleaks"]))
        {
            var shim = Path.Combine(bin, name);
            if (OperatingSystem.IsWindows())
                File.WriteAllText(shim + ".cmd", $"@echo off\r\ndotnet \"%KUGG_TEST_AGENT_DLL%\" {name} %*\r\n");
            else
            {
                File.WriteAllText(shim, $"#!/bin/sh\nexec dotnet \"$KUGG_TEST_AGENT_DLL\" {name} \"$@\"\n");
                File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
        start.Environment["KUGG_TEST_AGENT_DLL"] = AgentDll;
        if (OperatingSystem.IsWindows()) start.Environment["PATHEXT"] = ".CMD;.EXE;.BAT;.COM";
        start.Environment["PATH"] = bin + Path.PathSeparator + start.Environment["PATH"];
    }

    public async ValueTask InitializeAsync()
    {
        try
        {
            var info = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _home.FullName,
                ArgumentList = { ServerDll, "--parent", Environment.ProcessId.ToString() },
                Environment = { ["KUGG_FACTORY_HOME"] = _home.FullName }
            };
            UseTestTools(info, _home.FullName);
            var (server, address) = await PackagedServer.StartAsync(info, TestContext.Current.CancellationToken, Console.WriteLine);
            _server = server;
            Url = address.GetLeftPart(UriPartial.Authority);
            AppDomain.CurrentDomain.ProcessExit += StopServer;
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    // Packaged server tests can run on a machine without a browser. Concurrent UI tests share one launch.
    private async Task<IBrowser> LaunchBrowserAsync()
    {
        Assertions.SetDefaultExpectTimeout(15_000);
        _playwright = await Playwright.CreateAsync();
        var executable = Environment.GetEnvironmentVariable("CHROME_BIN");
        var channel = Environment.GetEnvironmentVariable("PW_CHANNEL")
            ?? (executable == null && OperatingSystem.IsMacOS() ? "webkit" : "chrome");
        Console.WriteLine($"Kugg browser: {channel}");
        return channel == "webkit"
            ? await _playwright.Webkit.LaunchAsync(new() { Headless = true })
            : await _playwright.Chromium.LaunchAsync(new()
            {
                Channel = channel, ExecutablePath = executable, Headless = true
            });
    }

    public async Task<IBrowserContext> NewContextAsync(int width = 1440, bool dark = true, bool javaScript = true)
    {
        var browser = await _browser.Value;
        var context = await browser.NewContextAsync(new()
        {
            BaseURL = Url,
            ViewportSize = new() { Width = width, Height = width == 390 ? 800 : 900 },
            HasTouch = width == 390,
            // Vary the operating system preference to catch accidental colour changes.
            ColorScheme = dark ? ColorScheme.Dark : ColorScheme.Light,
            JavaScriptEnabled = javaScript
        });
        context.SetDefaultNavigationTimeout(60_000);
        return context;
    }

    internal static async Task DragBeforeAsync(ILocator source, ILocator target)
    {
        if (source.Page.Context.Browser?.BrowserType.Name != "webkit")
        {
            await source.DragToAsync(target, new() { TargetPosition = new() { X = 5, Y = 2 } });
            return;
        }

        // Headless WebKit sends dragend before the first dragover. Exercise the HTML drag
        // handlers with one transfer and require the target to accept the drop.
        await source.ScrollIntoViewIfNeededAsync();
        await target.ScrollIntoViewIfNeededAsync();
        await using var destination = await target.ElementHandleAsync();
        await source.EvaluateAsync("""
            (handle, target) => {
                const row = handle.closest('[draggable=true]')
                const dataTransfer = new DataTransfer()
                function send(element, type) {
                    const box = element.getBoundingClientRect()
                    return element.dispatchEvent(new DragEvent(type, { bubbles: true, cancelable: true,
                        dataTransfer, clientX: box.left + 5, clientY: box.top + 2 }))
                }
                if (!row || !send(row, 'dragstart')) throw Error('Cannot start drag')
                send(target, 'dragenter')
                if (send(target, 'dragover')) throw Error('Target rejected drag')
                send(target, 'drop')
                send(row, 'dragend')
            }
            """, destination);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_browser.IsValueCreated && _browser.Value.IsCompletedSuccessfully)
                await (await _browser.Value).CloseAsync();
        }
        finally
        {
            _playwright?.Dispose();
            AppDomain.CurrentDomain.ProcessExit -= StopServer;
            StopServer(null, EventArgs.Empty);
            _server?.Dispose();
            _server = null;
            if (_home.Exists) _home.Delete(true);
        }
    }

    private void StopServer(object? sender, EventArgs args)
    {
        if (_server is not { HasExited: false } server) return;
        try { server.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (server.HasExited) { }
        server.WaitForExit(5000);
    }

    private static string Output(string project, string dll) =>
        Path.Combine(RepoRoot, project, "bin", Configuration, "net11.0", dll);

    private static string FindRepo()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Kugg.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException("Cannot locate Kugg.slnx from the browser test assembly");
    }
}

