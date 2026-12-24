using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Infrastructure.Hosting;

public sealed class DashboardConfigurations : TheoryData<int, bool>
{
    public DashboardConfigurations()
    {
        // Kugg is always dark. JobsTests checks every width against both system preferences,
        // so the other tests cover each width and each preference once.
        Add(1440, true);
        Add(390, false);
    }
}

public sealed class StartupTests(BrowserFixture browser)
{
    [Theory, ClassData<DashboardConfigurations>]
    [Trait("Category", "Smoke")]
    public async Task SupportedBrowserOpensDashboard(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs", new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        await Expect(page.Locator(".job-row").First).ToBeVisibleAsync();
        await Expect(page.Locator("#browser-status")).ToHaveCountAsync(0);

        var version = page.Locator("#server-version");
        await Expect(version).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^v\d+\.\d+\.\d+"));
        await version.ClickAsync();
        var about = page.Locator("#about-kugg");
        await Expect(about).ToBeVisibleAsync();
        await Expect(about.Locator("#about-address")).ToHaveTextAsync(browser.Url);
        await Expect(about.Locator("#about-version")).ToContainTextAsync((await version.InnerTextAsync())[1..]);
        await Expect(about.Locator("#about-runner")).ToHaveTextAsync("Built-in runner enabled");
        await BrowserLayout.CheckAsync(page, "About Kugg");
        if (dark) await page.Keyboard.PressAsync("Escape");
        else await about.Locator("button").ClickAsync();
        await Expect(about).ToBeHiddenAsync();
        await Expect(version).ToBeFocusedAsync();
    }

    [Theory, ClassData<DashboardConfigurations>]
    public async Task NavigationKeepsNamedLinksAndIconsInTheColourOfTheirLabelWhenCollapsed(int width, bool dark)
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
                  const shapes = [...svg.querySelectorAll('path,rect,circle')].filter(shape => !shape.closest('mask'))
                  const paints = new Set(shapes.flatMap(shape => {
                    const {fill, stroke} = getComputedStyle(shape)
                    return [fill, stroke].filter(paint => paint !== 'none')
                  }))
                  if (link.classList.contains('rail-new')) return paints.size > 1
                  return svg.getBBox().width > 0 && paints.size === 1 && paints.has(getComputedStyle(link).color)
                })
                """));
            Assert.True(await current.EvaluateAsync<bool>("""
                link => getComputedStyle(link).backgroundColor !== getComputedStyle(link.parentElement).backgroundColor
                  && getComputedStyle(link, '::before').content === 'none'
                """));
        }
    }

    [Theory]
    [InlineData(1440, 700)]
    [InlineData(390, 844)]
    public async Task MenuStartsWithNewJobAndShowsEveryDestinationWithoutScrolling(int width, int height)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(width, height);

        // Act
        await page.GotoAsync("/demo#view-overview");

        // Assert
        var sut = page.Locator("#factory-rail");
        await Expect(sut.Locator("a").First).ToHaveAccessibleNameAsync("New job");
        await Expect(sut.Locator(".rail-new + .rail-divider")).ToHaveCountAsync(1);
        await Expect(sut.Locator("#rail-slide")).ToBeInViewportAsync(new() { Ratio = 1 });
        Assert.True(await sut.EvaluateAsync<bool>("el => el.scrollHeight <= el.clientHeight"));
        await Expect(page.Locator(".composer-greeting img")).ToBeVisibleAsync();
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
