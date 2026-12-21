using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Harnesses;

public sealed class HarnessesTests(BrowserFixture browser)
{
    [Fact]
    public async Task Harnesses_AddRejectRemoveAndRestore_When_TheOwnerManagesModelsAndClis()
    {
        // Arrange
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-harnesses");
        var codex = page.Locator(".hn-card[data-harness=codex]");
        var claude = page.Locator(".hn-card[data-harness=claude]");
        await Expect(page.Locator(".hn-card")).ToHaveCountAsync(3);

        // Act
        await codex.Locator("input[name=model]").FillAsync("gpt-6.2-sol");
        await codex.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Add" }).ClickAsync();
        await claude.Locator("input[name=model]").FillAsync("opus");
        await claude.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Add" }).ClickAsync();

        // Assert
        await Expect(codex.Locator(".hn-model.own")).ToHaveTextAsync("gpt-6.2-sol");
        await Expect(codex.Locator(".hn-model").First).ToHaveTextAsync("Automatic");
        await Expect(claude.Locator(".hn-error")).ToContainTextAsync("already offers opus");
        await BrowserLayout.CheckAsync(page, "harnesses", allSizes: true);

        // Act
        await codex.Locator("[data-hn-drop='gpt-6.2-sol']").ClickAsync();
        await Expect(codex.Locator(".hn-model.own")).ToHaveCountAsync(0);
        await page.Locator(".hn-card[data-harness=codex] [data-hn-remove]").ClickAsync();
        await page.Locator("dialog.hn-dialog").GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(page.Locator(".hn-card")).ToHaveCountAsync(3);
        await page.Locator(".hn-card[data-harness=codex] [data-hn-remove]").ClickAsync();
        await page.Locator("dialog.hn-dialog").GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Remove" }).ClickAsync();

        // Assert
        await Expect(page.Locator(".hn-card")).ToHaveCountAsync(2);
        await page.ReloadAsync();
        var available = page.Locator(".hn-available li[data-harness=codex]");
        await Expect(available).ToContainTextAsync("Codex");
        await available.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Add" }).ClickAsync();
        await Expect(page.Locator(".hn-card")).ToHaveCountAsync(3);
    }
}
