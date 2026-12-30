
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Guide;

public sealed class HandbookHelpTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task AboutOpensDatedReleaseNotesWithoutLeavingTheDashboard(int width)
    {
        await using var context = await browser.NewContextAsync(width, width > 400);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await page.Locator("#server-version").ClickAsync();
        var about = page.Locator("#about-kugg");
        var notes = await context.RunAndWaitForPageAsync(() =>
            about.GetByRole(AriaRole.Link, new() { Name = "Release notes" }).ClickAsync());
        await Expect(notes.Locator("h1")).ToHaveTextAsync("Release notes");
        await Expect(notes.Locator("#sections [aria-current]")).ToHaveTextAsync("Release notes");
        var days = notes.Locator("article details:has(time)");
        await Expect(days.First.Locator("h2").First).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^v\d+\.\d+\.\d+"));
        await Expect(days.First.Locator("li").First).ToBeVisibleAsync();
        var fixes = days.Filter(new() { HasText = "Bug fixes" }).First;
        if (!await fixes.Locator("h3").First.IsVisibleAsync())
            await fixes.Locator("summary").ClickAsync();
        await Expect(fixes.Locator("h3 [data-icon=bug] svg").First).ToBeVisibleAsync();
        await days.Last.Locator("summary").ClickAsync();
        await Expect(days.Last.Locator("li").First).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(notes, "Release notes");
        await notes.CloseAsync();
        await Expect(about).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task BrokenWorkspaceLinksToYamlHelpAndLeavesOtherBoardsAccessible(int width)
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync(prepareHome: home =>
        {
            var folder = Directory.CreateDirectory(Path.Combine(home, "workspaces", "broken"));
            File.WriteAllText(Path.Combine(folder.FullName, "team.yml"),
                "kind: Workspace\nname: Team\nboards: []\n---\nkind: Step\nspec: [broken\n");
        });
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/");
        var alert = page.Locator("[data-workspace=broken] [role=alert]");
        await Expect(alert).ToContainTextAsync("team.yml, line 7");
        await Expect(alert).ToContainTextAsync("kugg lint .");
        await Expect(page.Locator("[data-workspace=demo-workspace] .ws-open")).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page, "broken workspace");
        await alert.GetByRole(AriaRole.Link).ClickAsync();
        await Expect(page.Locator("h1#yaml")).ToBeVisibleAsync();
        await Expect(page.Locator("article pre code.language-yaml")).ToHaveCountAsync(3);
        await BrowserLayout.CheckAsync(page, "YAML handbook");
    }

    [Fact]
    public async Task MotionControlKeepsItsAccessibleActionWhenTheIconChanges()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        await page.GotoAsync("/guide");
        await Expect(page.Locator("#flow-readme")).ToBeEnabledAsync();
        var play = page.GetByRole(AriaRole.Button, new() { Name = "Play route animation" });
        var pause = page.GetByRole(AriaRole.Button, new() { Name = "Pause route animation" });
        await play.Locator("svg[aria-hidden=true]").ClickAsync();
        await pause.Locator("svg[aria-hidden=true]").ClickAsync();
        await Expect(play).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task HandbookFindsDecisionsAndReopensALinkedGuide(int width)
    {
        await using var context = await browser.NewContextAsync(width, width > 400);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/guide#handbook");
        await Expect(page.Locator("h1#intro")).ToBeInViewportAsync();
        await Expect(page.Locator(".journey [data-icon=git] svg")).ToBeVisibleAsync();
        Assert.True(await page.EvaluateAsync<bool>("""
            () => document.querySelector('h1').getBoundingClientRect().top >=
              document.querySelector(matchMedia('(min-width:941px)').matches ? '.guide-header' : '#menu').getBoundingClientRect().bottom
            """));
        if (width == 390) await page.Locator("#menu > summary").ClickAsync();
        await page.Locator("#menu a[href='/guide/wiki/skill-guides']").ClickAsync();
        var search = page.GetByLabel("Search skill guides");
        await Expect(search).ToBeInViewportAsync();
        await search.FillAsync("no-such-decision-in-this-build");
        await Expect(page.Locator("#skill-count")).ToContainTextAsync("No matching");
        await search.FillAsync("VAT");
        await page.Locator(".skill-entry[data-id='skill/workflow/pr-approve']").ClickAsync();
        await Expect(page.Locator("h1[id='skill/workflow/pr-approve']")).ToBeInViewportAsync();
        await Expect(page.Locator(".skill-entry, #skill-search")).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await Expect(page.Locator(".decisions ul")).Not.ToHaveCountAsync(0);
        await page.Locator("summary").Filter(new() { HasText = "Examples" }).ClickAsync();
        await Expect(page.Locator("article table")).ToBeVisibleAsync();
        await Expect(page.Locator("#menu [aria-current=location]")).ToHaveAttributeAsync("href", "/guide/wiki/skill-guides");
        await BrowserLayout.CheckAsync(page, "linked skill guide");
        await page.GetByRole(AriaRole.Link, new() { Name = "Back to skill guides" }).ClickAsync();
        await search.FillAsync("review/code-health");
        await Expect(page.Locator(".skill-entry:visible")).ToHaveCountAsync(1);
        await page.Locator(".skill-entry:visible").ClickAsync();
        await Expect(page.Locator("h1[id='skill/review/code-health']")).ToBeVisibleAsync();
    }

    private static async Task CheckTopicSizeAsync(IPage page, string id)
    {
        var size = await page.EvaluateAsync<int[]>("[document.body.scrollWidth, document.body.scrollHeight, innerWidth, innerHeight]");
        Assert.True(size[0] <= size[2] && size[1] < 2 * size[3],
            $"Handbook '{id}' is {size[0]}×{size[1]} in a {size[2]}×{size[3]} viewport.");
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task ImprovementGuidesExplainResultsAndLinkBackToEachOther(int width)
    {
        await using var context = await browser.NewContextAsync(width, width > 400);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/guide/wiki/intro?scope=demo-workspace");
        await page.Locator(".choices a[href*='/improvements']").ClickAsync();
        foreach (var id in new[] { "improvements", "optimize-flows", "evaluate-jobs" })
        {
            await Expect(page.Locator("h1#" + id)).ToBeVisibleAsync();
            await Expect(page.Locator("#menu a[aria-current=location]")).ToHaveAttributeAsync("href", "/guide/wiki/" + id + "?scope=demo-workspace");
            await CheckTopicSizeAsync(page, id);
            await page.Locator("article details").EvaluateAllAsync("items => items.forEach(item => item.open = true)");
            await BrowserLayout.CheckAsync(page, id);
            if (id == "improvements") await page.Locator("footer a[href*='/optimize-flows']").ClickAsync();
            if (id == "optimize-flows")
            {
                await Expect(page.Locator("article")).ToContainTextAsync("Apply to this workspace");
                await page.Locator("article a[href*='/evaluate-jobs']").First.ClickAsync();
            }
        }
        await Expect(page.Locator("article")).ToContainTextAsync("100% Report match");
        await page.Locator("article details a[href*='/optimize-flows']").ClickAsync();
        await Expect(page.Locator("h1#optimize-flows")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task MetricsGuideConnectsInsightsToTheCardAndPreservesScope()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/guide/wiki/intro?scope=demo-workspace");
        await page.Locator(".choices a[href*='/read-metrics']").ClickAsync();
        await Expect(page.Locator("#read-metrics")).ToBeVisibleAsync();
        await CheckTopicSizeAsync(page, "read-metrics");
        await page.Locator("article details").EvaluateAllAsync("items => items.forEach(item => item.open = true)");
        await BrowserLayout.CheckAsync(page, "read metrics", allSizes: true);
        await page.Locator("article a[href*='/inspect-files-on-a-card']").ClickAsync();
        await Expect(page.Locator("#inspect-files-on-a-card")).ToBeVisibleAsync();
        Assert.EndsWith("/guide/wiki/inspect-files-on-a-card?scope=demo-workspace", page.Url);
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
        Assert.Equal(expected, (await entries.EvaluateAllAsync<string[]>("items => items.map(item => item.dataset.id)")).Order());
        await Expect(page.Locator("article pre, article table")).ToHaveCountAsync(0);
        var broken = await page.EvaluateAsync<string[]>("""
            async () => {
              const urls = new Set(['/guide/wiki/intro'])
              const missing = []
              for (const url of urls) {
                const response = await fetch(url)
                if (!response.ok) { missing.push(url); continue }
                if (!url.startsWith('/guide/wiki/')) continue
                const doc = new DOMParser().parseFromString(await response.text(), 'text/html')
                if (doc.querySelectorAll('article').length !== 1 || doc.querySelector('h1')?.id !== url.slice(12)) missing.push(url)
                for (const a of doc.querySelectorAll('#handbook a, #menu a')) {
                  const link = a.getAttribute('href')
                  if (link.startsWith('/guide/')) urls.add(link)
                  else if (link.startsWith('../') || link.startsWith('#')) missing.push(url + ' -> ' + link)
                }
              }
              return missing
            }
            """);
        Assert.Empty(broken);
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task EachTaskHasAnAddressAndOnlyItsOwnContent(int width)
    {
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/guide/wiki/intro?scope=demo-workspace");
        await page.Locator(".choices a").First.ClickAsync();
        foreach (var id in new[] { "setup", "columns", "steps", "routes", "triggers", "connections", "templates", "enterprise", "dark-factory" })
        {
            await Expect(page.Locator("h1#" + id)).ToBeInViewportAsync();
            Assert.EndsWith("/guide/wiki/" + id + "?scope=demo-workspace", page.Url);
            await Expect(page.Locator("article")).ToHaveCountAsync(1);
            await Expect(page.Locator("article table, article pre, .skill-entry")).ToHaveCountAsync(0);
            await CheckTopicSizeAsync(page, id);
            if (id != "dark-factory") await page.Locator("footer a").Last.ClickAsync();
        }
        await page.GoBackAsync();
        await Expect(page.Locator("article .fork")).ToBeVisibleAsync();
        var enterprise = await page.Locator("article").TextContentAsync();
        Assert.Contains("Build & test", enterprise);
        Assert.DoesNotContain("Text edit", enterprise);
        Assert.DoesNotContain("Prepare →", enterprise);
        if (width == 390) await page.Locator("#menu > summary").ClickAsync();
        await page.GetByLabel("Search handbook").FillAsync("PR approver");
        await page.Locator("#matches a[href*='workflow/pr-approve']").ClickAsync();
        await Expect(page.Locator(".decisions")).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task HandbookScreenshotsOpenLocallyAndFitThePage(int width)
    {
        await using var context = await browser.NewContextAsync(width, width > 400);
        var page = await context.NewPageAsync();
        var seen = new HashSet<string>();
        foreach (var topic in new[] { "intro", "setup", "columns", "steps", "routes", "triggers", "connections",
            "templates", "enterprise", "dark-factory", "improvements", "optimize-flows", "evaluate-jobs", "read-metrics", "yaml",
            "explore-your-own-flow", "start-a-job", "enterprise-demo",
            "edit-a-board-in-the-dashboard", "manage-workspace-triggers", "set-up-jira-cloud",
            "assign-skills-and-edit-their-source", "ask-an-agent-before-you-answer", "how-the-dark-factory-board-is-configured" })
        {
            await page.GotoAsync("/guide/wiki/" + topic);
            var images = page.Locator("#handbook img");
            await Expect(images.First).ToBeVisibleAsync();
            await page.Locator("article details:has(img)").EvaluateAllAsync("items => items.forEach(item => item.open = true)");
            foreach (var image in await images.AllAsync())
            {
                await Expect(image).ToBeVisibleAsync();
                await image.ScrollIntoViewIfNeededAsync();
                await image.EvaluateAsync("img => img.decode()");
                var src = (await image.GetAttributeAsync("src"))!;
                Assert.True(await image.EvaluateAsync<bool>("""
                    img => img.alt.trim().length > 0 && img.naturalWidth > 0 &&
                           img.src.startsWith(location.origin + '/guide/screenshots/') &&
                           img.closest('a')?.href === img.src &&
                           img.getBoundingClientRect().left >= 0 && img.getBoundingClientRect().right <= innerWidth
                    """), $"{topic}: {src} at {width}px");
                seen.Add(Path.GetFileName(src));
            }
        }
        await page.GotoAsync("/guide/wiki/columns");
        foreach (var file in new[] { "board.png", "respond.png" })
        {
            var image = page.Locator($"#handbook details img[src='/guide/screenshots/{file}']");
            await image.Locator("xpath=ancestor::details/summary").ClickAsync();
            await Expect(image).ToBeVisibleAsync();
            await image.EvaluateAsync("img => img.decode()");
            Assert.True(await image.EvaluateAsync<bool>("img => img.closest('a')?.href === img.src && img.getBoundingClientRect().right <= innerWidth"));
        }
        Assert.Equal(Directory.GetFiles(Path.Combine(BrowserFixture.RepoRoot, "docs", "screenshots"), "*.png")
            .Select(Path.GetFileName).Order(), seen.Order());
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
        {
            await using var response = await context.APIRequest.GetAsync(ws.Url + "/guide/wiki/" + anchor);
            Assert.True(response.Ok, anchor);
            Assert.Contains($"<h1 id=\"{anchor}\">", await response.TextAsync());
        }
        await guide.Locator("#handbook a[href*='/test-access-to-a-project']").First.ClickAsync();
        await Expect(guide.Locator("#test-access-to-a-project")).ToBeInViewportAsync();
        await Expect(guide.Locator(".crumbs a").Last).ToHaveTextAsync("Connections and external trigger previews");
        await guide.Locator(".crumbs a").Last.ClickAsync();
        await guide.Locator("#handbook a[href*='/connection-faq']").First.ClickAsync();
        await Expect(guide.Locator("#connection-faq")).ToBeInViewportAsync();
        await guide.CloseAsync();
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(name).ToHaveValueAsync("Unsaved connection");
        await Expect(dialog.Locator("[role=alert]")).ToBeEmptyAsync();
    }
}
