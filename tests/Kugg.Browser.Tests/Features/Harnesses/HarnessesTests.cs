using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Harnesses;

public sealed class HarnessesTests(BrowserFixture browser)
{
    [Fact]
    public async Task Harnesses_CancelRemoveAndRestore_When_TheOwnerSetsUpTheClis()
    {
        // Arrange
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-harnesses");
        var sut = page.Locator("#monitor-body");
        var claude = sut.Locator(".hn-card[data-harness=claude]");
        await Expect(sut.Locator(".hn-card")).ToHaveCountAsync(3);
        await Expect(claude.Locator(".hn-model").First).ToHaveTextAsync("Automatic");
        await Expect(claude.Locator(".hn-model", new() { HasTextString = "opus" })).ToBeVisibleAsync();
        await Expect(sut.Locator("input, form")).ToHaveCountAsync(0);
        await BrowserLayout.CheckAsync(page, "harnesses", allSizes: true);

        // Act
        await sut.Locator(".hn-card[data-harness=codex] [data-hn-remove]").ClickAsync();
        await page.Locator("dialog.hn-dialog").GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        var afterCancel = await sut.Locator(".hn-card").CountAsync();
        await sut.Locator(".hn-card[data-harness=codex] [data-hn-remove]").ClickAsync();
        await page.Locator("dialog.hn-dialog").GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Remove" }).ClickAsync();
        await Expect(sut.Locator(".hn-card")).ToHaveCountAsync(2);
        await page.ReloadAsync();
        var available = sut.Locator(".hn-available li[data-harness=codex]");
        await Expect(available).ToContainTextAsync("Codex");
        await available.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Add" }).ClickAsync();

        // Assert
        Assert.Equal(3, afterCancel);
        await Expect(sut.Locator(".hn-card")).ToHaveCountAsync(3);
    }
}
