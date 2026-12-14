using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class HandbookHelpTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task HandbookFindsDecisionsAndReopensALinkedGuide(int width)
    {
        await using var context = await browser.NewContextAsync(width, width > 400);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/guide#handbook");
        await Expect(page.Locator(".quick-start a[href='#skill-guides']")).ToBeInViewportAsync();
        Assert.True(await page.EvaluateAsync<bool>("""
            () => document.querySelector('#handbook-home h1').getBoundingClientRect().top >=
              document.querySelector(matchMedia('(min-width:1051px)').matches ? '.guide-header' : '#menu').getBoundingClientRect().bottom
            """));
        if (width == 390) await page.Locator("#menu > summary").ClickAsync();
        await page.Locator("#menu a[href='#skill-guides']").ClickAsync();
        var search = page.GetByLabel("Search skill guides");
        await Expect(search).ToBeInViewportAsync();
        await search.FillAsync("no-such-decision-in-this-build");
        await Expect(page.Locator("#skill-catalog [role=status]")).ToContainTextAsync("No matching");
        await search.FillAsync("VAT");
        var approval = page.Locator("[id='skill/workflow/pr-approve']");
        await approval.Locator("h3 a").ClickAsync();
        await Expect(approval.Locator("table")).ToBeVisibleAsync();
        await page.ReloadAsync();
        await Expect(approval.Locator("h3")).ToBeInViewportAsync();
        await Expect(approval.Locator("table")).ToBeVisibleAsync();
        await Expect(page.Locator("#menu [aria-current=location]")).ToHaveAttributeAsync("href", "#skill-guides");
        await BrowserLayout.CheckAsync(page, "linked skill guide");
        await approval.GetByRole(AriaRole.Link, new() { Name = "Back to skill guides" }).ClickAsync();
        await search.FillAsync("review/code-health");
        await Expect(page.Locator(".skill-entry:visible")).ToHaveCountAsync(1);
        await page.Locator(".skill-entry:visible h3 a").ClickAsync();
        await Expect(page.Locator("[id='skill/review/code-health'] h4").First).ToBeVisibleAsync();
    }

    [Fact]
    public async Task HandbookCatalogIncludesEachShippedGuideAndResolvesReferencesLocally()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/guide#skill-guides");
        var source = Path.Combine(BrowserFixture.RepoRoot, "src", "Kugg.Core", "Boards");
        var expected = new[] { "Skills", "Guidelines" }.SelectMany(kind =>
            Directory.EnumerateFiles(Path.Combine(source, kind), "GUIDE.md", SearchOption.AllDirectories)
                .Select(file => "skill/" + (kind == "Guidelines" ? "guidelines/" : "") +
                    Path.GetRelativePath(Path.Combine(source, kind), Path.GetDirectoryName(file)!).Replace('\\', '/'))).Order().ToArray();
        var entries = page.Locator(".skill-entry");
        await Expect(entries).ToHaveCountAsync(expected.Length);
        Assert.Equal(expected, (await entries.EvaluateAllAsync<string[]>("items => items.map(item => item.id)")).Order());
        var broken = await page.EvaluateAsync<string[]>("""
            async () => {
              const urls = new Set([...document.querySelectorAll('#handbook a, #menu a')].map(a => a.getAttribute('href')))
              const missing = []
              for (const url of urls) {
                if (url.startsWith('#')) {
                  if (!document.getElementById(url.slice(1))) missing.push(url)
                } else if (url.startsWith('/guide/source/') && !(await fetch(url)).ok) missing.push(url)
                else if (url.startsWith('../')) missing.push(url)
              }
              return missing
            }
            """);
        Assert.Empty(broken);
    }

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
