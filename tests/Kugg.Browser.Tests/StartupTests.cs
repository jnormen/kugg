using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class DashboardConfigurations : TheoryData<int, bool>
{
    public DashboardConfigurations()
    {
        foreach (var width in new[] { 1440, 390 })
            foreach (var dark in new[] { true, false })
                Add(width, dark);
    }
}

public sealed class StartupTests(BrowserFixture browser)
{
    [Theory, ClassData<DashboardConfigurations>]
    public async Task SupportedBrowserOpensDashboard(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs", new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        await Expect(page.Locator(".job-row").First).ToBeVisibleAsync();
        await Expect(page.Locator("#browser-status")).ToHaveCountAsync(0);
    }

    [Theory, ClassData<DashboardConfigurations>]
    public async Task NavigationKeepsColouredIconsAndNamedLinksWhenCollapsed(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        var rail = page.Locator("#factory-rail");
        var current = rail.Locator("a[aria-current=page]");
        await Expect(current).ToHaveAccessibleNameAsync("Jobs");
        var toggle = rail.Locator("#rail-slide");
        foreach (var expanded in new[] { false, true })
        {
            if (await toggle.GetAttributeAsync("aria-expanded") != (expanded ? "true" : "false"))
                await toggle.ClickAsync();
            Assert.True(await rail.EvaluateAsync<bool>("""
                rail => [...rail.querySelectorAll('a')].every(link => {
                  const svg = link.querySelector('svg[aria-hidden=true]')
                  if (!svg || link.getAttribute('aria-label') !== link.querySelector('.rail-name').textContent) return false
                  const paints = new Set([...svg.querySelectorAll('path,rect,circle')].flatMap(shape => {
                    const {fill, stroke} = getComputedStyle(shape)
                    return [fill, stroke].filter(paint => paint !== 'none')
                  }))
                  return svg.getBBox().width > 0 && paints.size >= 2
                })
                """));
            Assert.True(await current.EvaluateAsync<bool>("link => getComputedStyle(link, '::before').content !== 'none'"));
        }
    }

    [Theory, ClassData<DashboardConfigurations>]
    public async Task MissingRequiredFeatureOffersBrowserUpdate(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.AddInitScriptAsync("window.fetch = undefined");
        await page.GotoAsync("/", new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        await Expect(page.GetByText("Update your browser to use Kugg.")).ToBeVisibleAsync();
        await Expect(page.Locator("#repo")).ToHaveCountAsync(0);
        await BrowserLayout.CheckAsync(page, "browser update message");
    }

    [Theory, ClassData<DashboardConfigurations>]
    public async Task DisabledJavaScriptExplainsHowToOpenDashboard(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark, javaScript: false);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/", new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        var message = page.Locator("#browser-status p");
        await Expect(message).ToBeVisibleAsync();
        await Expect(message).ToHaveTextAsync("Enable JavaScript to use Kugg.");
        await Expect(page.Locator("#repo")).ToHaveCountAsync(0);
    }
}
