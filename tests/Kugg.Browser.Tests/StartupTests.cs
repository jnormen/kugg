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
