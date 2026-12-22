using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Harnesses;

public sealed class HarnessesTests(BrowserFixture browser)
{
    [Fact]
    [Trait("Category", "Smoke")]
    public async Task Harnesses_CancelRemoveAndRestore_When_TheOwnerSetsUpTheClis()
    {
        // Arrange
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-harnesses");
        var sut = page.Locator("#monitor-body");
        await Expect(sut.Locator(".hn-card")).ToHaveCountAsync(3);
        await Expect(sut.Locator(".hn-models, .hn-model, [aria-label^='Models for']")).ToHaveCountAsync(0);
        await Expect(sut).Not.ToContainTextAsync("Automatic");
        await Expect(sut.Locator(".hn-card [data-hn-remove]")).ToHaveCountAsync(3);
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

    [Fact]
    public async Task Harnesses_ListPinnedStepsAndTheEditorFlagsTheRemovedPin_When_TheOwnerRemovesAPinnedHarness()
    {
        // Arrange
        await using var ws = await WorkflowWorkspace.CreateAsync();
        var key = "pinned-" + Guid.NewGuid().ToString("N")[..8];
        var folder = await ws.TransferBoardAsync(key, "done", "Accept the work?");
        var step = Path.Combine(folder, "steps", "act.yaml");
        File.WriteAllText(step, File.ReadAllText(step).Replace("    skill: code", "    skill: code\n    harness: codex"));
        var board = (await ws.BoardAsync(key)).Id;
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var editor = ws.Url + "/?board=" + Uri.EscapeDataString(board) + "#view-editor";
        async Task<ILocator> MemberHarnessAsync()
        {
            await page.Locator("[data-sel='step:act']").ClickAsync();
            await page.Locator("#be-form .agentrow").First.ClickAsync();
            return page.Locator("#be-form .be-agents").GetByLabel("Harness", new() { Exact = true });
        }
        await page.GotoAsync(editor);
        var pinned = await MemberHarnessAsync();
        await Expect(pinned).ToHaveValueAsync("codex");
        await Expect(pinned.Locator("option")).ToHaveTextAsync(["Inherit", "Claude Code", "Codex", "GitHub Copilot"]);

        // Act
        await page.GotoAsync(ws.Url + "/?board=" + Uri.EscapeDataString(board) + "#view-harnesses");
        await page.Locator(".hn-card[data-harness=codex] [data-hn-remove]").ClickAsync();
        var dialog = page.Locator("dialog.hn-dialog");
        await Expect(dialog.Locator("[data-hn-pins] li")).ToHaveCountAsync(1);
        var listed = await dialog.Locator("[data-hn-pins]").TextContentAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Remove" }).ClickAsync();
        await Expect(page.Locator(".hn-card")).ToHaveCountAsync(2);
        await page.GotoAsync(editor);
        var sut = await MemberHarnessAsync();

        // Assert
        Assert.Contains(key, listed);
        await Expect(sut).ToHaveValueAsync("codex");
        await Expect(sut.Locator("option:checked")).ToHaveTextAsync("codex (not set up in Harnesses)");
        await Expect(sut.Locator("option")).ToHaveCountAsync(4);
    }
}
