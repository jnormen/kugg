using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class BoardActionsTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(390, false)]
    [InlineData(1550, true)]
    public async Task SearchAndActionsStayOnTheSelectedCard(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards");
        var search = page.Locator("#board-search");
        var card = page.Locator("#board article[data-job='001-dashboard-status']");
        await Expect(card).ToBeVisibleAsync();
        await search.FillAsync("no match for this title");
        await Expect(page.Locator("#board-total")).ToHaveTextAsync("No matching cards");
        await Expect(page.Locator("#board-actions")).ToBeHiddenAsync();
        await search.FillAsync("#001");
        await Expect(page.Locator("#board article")).ToHaveCountAsync(1);
        await card.Locator(".c-actions").ClickAsync();
        var menu = page.Locator("#card-actions");
        await Expect(menu.Locator("#actions-title")).ToContainTextAsync("#001");
        await menu.Locator("input").FillAsync("timeline");
        await Expect(menu.Locator("#actions-list button:visible")).ToHaveCountAsync(1);
        await BrowserLayout.CheckAsync(page, "card actions");
        await page.Keyboard.PressAsync("Escape");
        await Expect(menu).ToBeHiddenAsync();
        await Expect(card.Locator(".c-actions")).ToBeFocusedAsync();
        await page.Locator("#board-actions").ClickAsync();
        await menu.GetByText("Read question and respond").ClickAsync();
        await Expect(page.Locator("#d-title")).ToHaveTextAsync("Present factory progress clearly");
        await Expect(page.Locator("[data-tab=conversation]")).ToHaveAttributeAsync("aria-selected", "true");
        await page.Locator("#drawer [data-close]").ClickAsync();
        await search.FillAsync("");
        await card.Locator(".c-actions").ClickAsync();
        await menu.GetByText("Focus on this card").ClickAsync();
        await Expect(card).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("lit"));
        await Expect(page.Locator(".card.dim").First).ToBeVisibleAsync();
        await page.Locator("#clear-focus").ClickAsync();
        await Expect(page.Locator(".card.dim")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task CopiedLinkOpensTheCardInItsWorkspace()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        var job = await ws.RunAsync(ws.Source.Id, "Reject duplicate");
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-boards");
        await page.EvaluateAsync("""
            () => Object.defineProperty(navigator, 'clipboard', {
                value: { writeText: async url => { window.copied = url } }
            })
            """);
        await page.Locator("#board-actions").ClickAsync();
        await page.Locator("#card-actions").GetByText("Copy card link").ClickAsync();
        await Expect(page.Locator("#card-actions")).ToContainTextAsync("Copied");
        var link = await page.EvaluateAsync<string>("window.copied");
        Assert.Equal("?workspace=demo-workspace", new Uri(link).Query);
        var recipient = await context.NewPageAsync();
        await recipient.GotoAsync(link);
        await Expect(recipient.Locator("#d-title")).ToHaveTextAsync(job.Title);
    }

    [Fact]
    public async Task LiveChangesDismissObsoleteActions()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards?repo=demo&job=001-dashboard-status");
        await Expect(page.Locator("#d-title")).ToHaveTextAsync("Present factory progress clearly");
        await page.Locator("#drawer [data-close]").ClickAsync();
        await page.Locator("#board article[data-job='001-dashboard-status'] .c-actions").ClickAsync();
        await Expect(page.Locator("#card-actions")).ToBeVisibleAsync();
        await page.EvaluateAsync("""
            () => {
                const entry = data.repos[0].jobs.find(e => e.job.id === '001-dashboard-status')
                entry.job.actions = []
                render()
            }
            """);
        await Expect(page.Locator("#card-actions")).ToBeHiddenAsync();
    }
}
