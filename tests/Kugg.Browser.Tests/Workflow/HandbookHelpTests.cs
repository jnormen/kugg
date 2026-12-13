using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class HandbookHelpTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task HandbookScreenshotsOpenLocallyAndFitThePage(int width)
    {
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/guide#explore-your-own-flow");
        var images = page.Locator("#handbook img");
        await Expect(images).ToHaveCountAsync(Directory.GetFiles(
            Path.Combine(BrowserFixture.RepoRoot, "docs", "screenshots"), "*.png").Length);
        await Expect(images.First).ToBeVisibleAsync();
        foreach (var image in await images.AllAsync())
        {
            await image.ScrollIntoViewIfNeededAsync();
            await image.EvaluateAsync("img => img.decode()");
            Assert.True(await image.EvaluateAsync<bool>("""
                img => img.alt.trim().length > 0 && img.naturalWidth > 0 &&
                       img.src.startsWith(location.origin + '/guide/screenshots/') &&
                       img.closest('a')?.href === img.src &&
                       img.getBoundingClientRect().right <= innerWidth
                """));
        }
    }

    [Theory]
    [InlineData(1440, "jira")]
    [InlineData(390, "azure-devops")]
    public async Task HelpOpensTheLocalChapterAndKeepsTheDraft(int width, string provider)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width, width > 400);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-connections");
        await page.Locator("[data-cx-add]").ClickAsync();
        await page.Locator(".cx-dialog [data-provider]").SelectOptionAsync(provider);
        var dialog = page.Locator(".cx-dialog[open]");
        var name = dialog.Locator("[data-name]");
        await name.FillAsync("Unsaved connection");
        var help = dialog.GetByRole(AriaRole.Link, new() { Name = "Set up a connection", Exact = false });
        const string chapter = "#connections-and-external-trigger-previews";
        await Expect(help).ToHaveAttributeAsync("href", "/guide?scope=demo-workspace" + chapter);
        await Expect(help).ToHaveAttributeAsync("target", "_blank");
        await Expect(help).ToHaveAttributeAsync("rel", "noopener noreferrer");
        var guide = await context.RunAndWaitForPageAsync(() => help.ClickAsync());
        await Expect(guide.Locator("html")).ToHaveAttributeAsync("data-guide", "docs");
        await Expect(guide.Locator(chapter)).ToBeInViewportAsync();
        await Expect(guide.Locator(".dashboard-link")).ToHaveAttributeAsync("href", "/?workspace=demo-workspace#view-boards");
        var anchors = await page.EvaluateAsync<string[]>("Object.values(handbookTopics).map(([anchor]) => anchor)");
        foreach (var anchor in anchors)
            await Expect(guide.Locator("#handbook #" + anchor)).ToHaveCountAsync(1);
        await Expect(guide.Locator("#sections a[href='#how-to-guides-and-faq']")).ToHaveCountAsync(1);
        await guide.Locator("#handbook a[href='#test-access-to-a-project']").Last.ClickAsync();
        await Expect(guide.Locator("#test-access-to-a-project")).ToBeInViewportAsync();
        await Expect(guide.Locator("#sections [aria-current=location]")).ToHaveAttributeAsync("href", chapter);
        await guide.Locator("#handbook a[href='#connection-faq']").Last.ClickAsync();
        await Expect(guide.Locator("#connection-faq")).ToBeInViewportAsync();
        await guide.CloseAsync();
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(name).ToHaveValueAsync("Unsaved connection");
        await Expect(dialog.Locator("[role=alert]")).ToBeEmptyAsync();
    }
}
