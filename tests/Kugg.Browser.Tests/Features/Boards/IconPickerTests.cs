using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Boards;

public sealed class IconPickerTests(BrowserFixture browser)
{
    [Fact]
    public async Task PickPreviewAndClearIconsAcrossTheBoardEditor()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-editor?board=dark-factory");
        await page.Locator("#be-canvas [data-sel='column:1']").First.ClickAsync();
        await Expect(page.Locator("#be-form [data-new-trigger]")).ToBeEnabledAsync();
        var fields = page.Locator("#be-form .be-icon-choice");
        await Expect(fields).ToBeHiddenAsync();
        var appearance = page.Locator("#be-form").GetByText("Appearance", new() { Exact = true });
        await appearance.ClickAsync();
        var picker = page.Locator("dialog.be-icons[open]");
        var search = picker.GetByRole(AriaRole.Searchbox);
        var reset = picker.Locator("[data-icon-value='']");
        await fields.ClickAsync();
        await Expect(picker.Locator("[aria-pressed=true]")).ToHaveCountAsync(1);
        await Expect(picker.Locator("[data-icon-value]:not([data-icon-value='']):not(:has(svg))")).ToHaveCountAsync(0);
        await Expect(picker.Locator("[aria-pressed=true]")).ToBeFocusedAsync();
        await BrowserLayout.CheckAsync(page, "Column icon picker", allSizes: true);
        await page.SetViewportSizeAsync(390, 800);
        await picker.Locator("[data-icon-value=bug] svg").ClickAsync();
        await Expect(fields).ToBeFocusedAsync();
        await Expect(fields).ToContainTextAsync("bug");
        await Expect(fields.Locator("span svg")).ToBeVisibleAsync();
        await fields.ClickAsync();
        await Expect(picker.Locator("[data-icon-value=bug]")).ToHaveAttributeAsync("aria-pressed", "true");
        await page.Keyboard.PressAsync("Escape");
        await Expect(picker).ToHaveCountAsync(0);
        await Expect(fields).ToContainTextAsync("bug");
        await Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
        await page.SetViewportSizeAsync(1440, 900);
        await page.ReloadAsync();
        await page.Locator("#be-canvas [data-sel='column:1']").First.ClickAsync();
        await Expect(fields).ToBeHiddenAsync();
        await appearance.ClickAsync();
        await Expect(fields).ToContainTextAsync("bug");
        await fields.ClickAsync();
        await reset.ClickAsync();
        await Expect(fields).ToContainTextAsync("None");

        await page.Locator("#be-canvas [data-sel='step:spec']").First.ClickAsync();
        var marker = page.Locator("#be-form > .be-field .be-icon-choice");
        var agent = page.Locator("#be-form [data-do=icons]");
        await marker.ClickAsync();
        await reset.ClickAsync();
        await Expect(marker).ToContainTextAsync("spec (from agents)");
        await Expect(agent).ToBeHiddenAsync();
        await page.Locator(".agentrow").First.ClickAsync();
        await Expect(agent).ToHaveAttributeAsync("data-icon", "spec");
        await agent.ClickAsync();
        await page.Locator(".iconlist [data-icon-value=human_review]").PressAsync("Enter");
        await Expect(agent).ToHaveAttributeAsync("data-icon", "human_review");
        await page.Locator("#be-form [data-do=save]").ClickAsync();
        await Expect(marker).ToContainTextAsync("human_review (from agents)");
        await page.Locator(".agentrow").First.ClickAsync();
        await agent.ClickAsync();
        await page.Locator(".iconlist [data-icon-value='']").ClickAsync();
        await page.Locator("#be-form [data-do=save]").ClickAsync();
        await Expect(marker).ToContainTextAsync("spec (from agents)");

        await page.Locator("[data-monitor=cards]").ClickAsync();
        await page.Locator("#be-cards [data-card-type=bug]").ClickAsync();
        await page.Locator("[data-card-field=reproduction]").ClickAsync();
        await fields.ClickAsync();
        await picker.Locator("[data-icon-value=build]").ClickAsync();
        await Expect(fields).ToContainTextAsync("build");
        await Expect(fields.Locator("span svg")).ToBeVisibleAsync();
    }
}
