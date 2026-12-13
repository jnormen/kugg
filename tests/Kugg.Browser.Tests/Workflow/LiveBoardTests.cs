using System.Net;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class LiveBoardTests(BrowserFixture browser)
{
    [Fact]
    public async Task TwoDashboardsStayIdleAndCatchUpAfterADisconnect()
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync(runners: true);
        await using var first = await browser.NewContextAsync();
        await using var second = await browser.NewContextAsync();
        var url = workspace.Url + "/?board=" + Uri.EscapeDataString(workspace.Source.Id) + "#view-boards";
        var a = await first.NewPageAsync();
        var b = await second.NewPageAsync();
        await b.AddInitScriptAsync("""
            window.WebSocket = class extends WebSocket {
              constructor(...args) {
                super(...args);
                if (this.url.includes('/live/boards')) window.boardSocket = this;
              }
            }
            """);
        var reads = 0;
        void Count(object? sender, IRequest request)
        {
            if (new Uri(request.Url).AbsolutePath == "/api/boards") Interlocked.Increment(ref reads);
        }
        a.Request += Count;
        b.Request += Count;
        await Task.WhenAll(a.GotoAsync(url), b.GotoAsync(url));
        foreach (var page in new[] { a, b })
            await page.WaitForFunctionAsync("() => typeof loaded !== 'undefined' && loaded");
        await b.WaitForFunctionAsync("() => window.boardSocket?.readyState === WebSocket.OPEN");

        // Act and assert: both tabs observe an external write, then the store goes quiet.
        async Task StartAsync(string title) =>
            Assert.Equal(HttpStatusCode.Accepted, (await workspace.StartAsync(workspace.Source.Id, title)).Status);
        ILocator Card(IPage page, string title) => page.Locator(".c-title").GetByText(title, new() { Exact = true });
        await StartAsync("Shared live card");
        await Task.WhenAll(Expect(Card(a, "Shared live card")).ToBeVisibleAsync(),
            Expect(Card(b, "Shared live card")).ToBeVisibleAsync());
        // Allow the write burst to settle, then observe more than the old two-second poll interval.
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        var idle = Volatile.Read(ref reads);
        await Task.Delay(2500, TestContext.Current.CancellationToken);
        Assert.Equal(idle, Volatile.Read(ref reads));

        // Act and assert: one tab misses a change and reads current state after reconnecting.
        await b.RouteAsync("**/live/boards/negotiate*", route => route.AbortAsync());
        await b.EvaluateAsync("boardSocket.close()");
        await Expect(b.Locator("#sync-status")).ToContainTextAsync("Reconnecting");
        await Expect(b.Locator("#sync-status")).ToContainTextAsync("Last updated");
        await StartAsync("Created during disconnect");
        await Expect(Card(a, "Created during disconnect")).ToBeVisibleAsync();
        await Expect(Card(b, "Created during disconnect")).ToHaveCountAsync(0);
        await b.UnrouteAsync("**/live/boards/negotiate*");
        await Expect(Card(b, "Created during disconnect")).ToBeVisibleAsync(new() { Timeout = 20000 });
        await Expect(b.Locator("#sync-status")).ToBeEmptyAsync();
    }
}
