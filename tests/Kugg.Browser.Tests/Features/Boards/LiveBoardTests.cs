using System.Net;
using Kugg.Domain.Cards;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Boards;

public sealed class LiveBoardTests(BrowserFixture browser)
{
    [Fact]
    public async Task ResizingDuringABoardTransitionKeepsTheUpdateWithoutPageErrors()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var errors = new List<string>();
        page.PageError += (_, error) => errors.Add(error);
        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.NoPreference });
        await page.RouteAsync("**/resize-test", route => route.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = """<iframe width="1200" height="800" src="/demo#view-boards"></iframe>"""
        }));
        await page.GotoAsync("/resize-test");
        var frame = page.Frames.Single(f => f != page.MainFrame);
        await frame.EvaluateAsync("firstPoll");
        var cards = frame.Locator("#board article.card");
        Assert.True(await cards.CountAsync() > 0);

        // Resize between the browser's two captures, after the new DOM is in place.
        await frame.EvaluateAsync("""
            () => {
              const start = document.startViewTransition.bind(document)
              document.startViewTransition = update => window.transition = start(() => {
                update()
                frameElement.width = 390
                frameElement.getBoundingClientRect()
              })
              data.repos.forEach(repo => repo.jobs = [])
              render()
              return window.transition.finished
            }
            """);
        await Expect(cards).ToHaveCountAsync(0);
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task ExpiredSessionOffersSignInAndReloadsTheSameWorkspace()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(390, dark: true);
        var page = await context.NewPageAsync();
        await page.AddInitScriptAsync("""
            window.WebSocket = class extends WebSocket {
              constructor(...args) {
                super(...args)
                if (this.url.includes('/live/boards')) window.boardSocket = this
              }
            }
            """);
        await page.GotoAsync(workspace.Url + "/?board=" + Uri.EscapeDataString(workspace.Source.Id) + "#view-boards");
        await page.WaitForFunctionAsync("() => window.boardSocket?.readyState === WebSocket.OPEN && loaded");
        var before = page.Url;
        await page.RouteAsync("**/api/**", route => route.FulfillAsync(new() { Status = 401 }));
        await page.RouteAsync("**/live/boards/negotiate*", route => route.FulfillAsync(new() { Status = 401 }));
        await page.EvaluateAsync("boardSocket.close()");
        await Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "Session expired" })).ToBeVisibleAsync();
        await Expect(page.Locator("#sync-status")).ToContainTextAsync("Session expired");
        await page.UnrouteAsync("**/api/**");
        await page.UnrouteAsync("**/live/boards/negotiate*");
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in again" }).ClickAsync();
        await Expect(page.Locator("#session-ended")).ToBeHiddenAsync();
        await page.WaitForFunctionAsync("() => window.boardSocket?.readyState === WebSocket.OPEN && loaded");
        await Expect(page).ToHaveURLAsync(before);
        await Expect(page.Locator("#sync-status")).ToBeEmptyAsync();
    }

    [Fact]
    public async Task RevokedAccessDoesNotStartASignInLoop()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/boards*", route => route.FulfillAsync(new() { Status = 403 }));
        await page.GotoAsync("/");
        await Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "Access denied" })).ToBeVisibleAsync();
        await Expect(page.Locator("#session-ended button")).ToHaveTextAsync("Reload");
    }

    [Fact]
    [Trait("Category", "Smoke")]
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
        long lastRead = 0;
        void Count(object? sender, IRequest request)
        {
            if (new Uri(request.Url).AbsolutePath == "/api/boards") Interlocked.Exchange(ref lastRead, Environment.TickCount64);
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
        // Late change notifications restart the observation. A two-second polling loop can
        // never supply a contiguous 2.5 seconds of quiet before the deadline.
        Interlocked.Exchange(ref lastRead, Environment.TickCount64);
        await WorkflowWorkspace.WaitForAsync(() => Task.FromResult(
            Environment.TickCount64 - Volatile.Read(ref lastRead) >= 2500 ? "quiet" : null),
            "both dashboards to stop reading the unchanged board", seconds: 12);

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
