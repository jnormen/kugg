using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;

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
    private IBrowser? _browser;
    public string Url { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            Url = $"http://localhost:{port}";
            var info = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _home.FullName,
                ArgumentList = { ServerDll, "--port", port.ToString(),
                    "--parent", Environment.ProcessId.ToString() },
                Environment = { ["KUGG_FACTORY_HOME"] = _home.FullName }
            };
            _server = Process.Start(info)!;
            AppDomain.CurrentDomain.ProcessExit += StopServer;
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var deadline = Stopwatch.StartNew();
            while (true)
            {
                if (_server.HasExited) throw new InvalidOperationException($"Kugg.Server exited with {_server.ExitCode}");
                try
                {
                    using var response = await client.GetAsync(Url + "/demo");
                    response.EnsureSuccessStatusCode();
                    break;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && deadline.Elapsed.TotalSeconds < 30)
                {
                    await Task.Delay(100);
                }
            }

            Assertions.SetDefaultExpectTimeout(15_000);
            _playwright = await Playwright.CreateAsync();
            var executable = Environment.GetEnvironmentVariable("CHROME_BIN");
            var channel = Environment.GetEnvironmentVariable("PW_CHANNEL")
                ?? (executable != null ? "chrome" : OperatingSystem.IsMacOS() ? "webkit"
                    : OperatingSystem.IsWindows() ? "msedge" : "chrome");
            Console.WriteLine($"Kugg browser: {channel}");
            _browser = channel == "webkit"
                ? await _playwright.Webkit.LaunchAsync(new() { Headless = true })
                : await _playwright.Chromium.LaunchAsync(new()
                {
                    Channel = channel, ExecutablePath = executable, Headless = true
                });
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public async Task<IBrowserContext> NewContextAsync(int width = 1440, bool dark = true, bool javaScript = true)
    {
        var context = await _browser!.NewContextAsync(new()
        {
            BaseURL = Url,
            ViewportSize = new() { Width = width, Height = width == 390 ? 800 : 900 },
            HasTouch = width == 390,
            ColorScheme = dark ? ColorScheme.Dark : ColorScheme.Light,
            JavaScriptEnabled = javaScript
        });
        context.SetDefaultNavigationTimeout(60_000);
        if (javaScript)
            await context.AddInitScriptAsync($"localStorage.setItem('factory.theme', '{(dark ? "dark" : "light")}')");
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
            if (_browser != null) await _browser.CloseAsync();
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

