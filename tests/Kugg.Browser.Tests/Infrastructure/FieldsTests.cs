using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Infrastructure;

public sealed class FieldsTests(BrowserFixture browser)
{
    // One line fields that share a form have one height. Search bars and the composer have shapes of their own.
    private const string Heights = """
        root => [...document.querySelectorAll(root+' select,'+root+' input:not([type=checkbox],[type=radio],[type=color],[type=search],[type=file],[type=hidden])')]
          .filter(e => e.getClientRects().length).map(e => (e.name || e.id || e.ariaLabel) + ' ' + e.offsetHeight)
        """;

    [Theory]
    [InlineData(1440, 36)]
    [InlineData(390, 44)]
    public async Task Fields_ShareOneHeightAndTheOpenListMarksTheChoice(int width, int height)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/#view-workspaces");
        await page.GetByRole(AriaRole.Button, new() { Name = "New workspace" }).First.ClickAsync();
        var dialog = page.Locator("dialog[open]");
        var sut = dialog.Locator("select[name=from]");
        await Expect(sut).ToBeVisibleAsync();

        // Act
        var dialogFields = await page.EvaluateAsync<string[]>(Heights, "dialog[open]");
        await BrowserLayout.ShotAsync(page, $"fields-workspace-{width}");
        await sut.ClickAsync();
        await BrowserLayout.ShotAsync(page, $"fields-workspace-open-{width}");
        var drawn = await sut.EvaluateAsync<string>("e => getComputedStyle(e).appearance");
        await page.Keyboard.PressAsync("ArrowDown");
        await page.Keyboard.PressAsync("Enter");

        // Assert: the list is Kugg's own and still works from the keyboard.
        Assert.True(dialogFields.Length >= 3, string.Join(", ", dialogFields));
        Assert.All(dialogFields, field => Assert.EndsWith(" " + height, field));
        Assert.Equal("base-select", drawn);
        await Expect(sut).Not.ToHaveValueAsync("enterprise");
        await Expect(dialog).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page, "New workspace");
    }

    [Theory]
    [InlineData(1440, 36)]
    [InlineData(390, 44)]
    public async Task Fields_ShareOneHeightInTheBoardEditorAndAgents(int width, int height)
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-editor");
        await page.Locator("#be-canvas [data-sel^='step:']").First.ClickAsync();
        await Expect(page.Locator("select[data-choice]").First).ToBeVisibleAsync();

        // Act
        var step = await page.EvaluateAsync<string[]>(Heights, "#be-form");
        await BrowserLayout.CheckAsync(page, "Step fields");
        await BrowserLayout.ShotAsync(page, $"fields-step-{width}");
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-agents");
        await page.GetByRole(AriaRole.Button, new() { Name = "New agent" }).First.ClickAsync();
        await Expect(page.Locator("dialog[open] [name=cli]")).ToBeVisibleAsync();
        var agent = await page.EvaluateAsync<string[]>(Heights, "dialog[open]");
        await BrowserLayout.CheckAsync(page, "New agent");
        await BrowserLayout.ShotAsync(page, $"fields-agent-{width}");

        // Assert
        Assert.All(step.Concat(agent), field => Assert.EndsWith(" " + height, field));
    }

    [Fact]
    public async Task Icons_AreLargeEnoughToRead()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var small = new List<string>();

        // Act: the tick inside a checkbox and the logo on a badge are marks, not icons.
        foreach (var view in new[] { "boards", "jobs", "insights", "skills", "runners", "harnesses", "health", "editor", "cards" })
        {
            await page.GotoAsync("about:blank");
            await page.GotoAsync("/?workspace=demo-workspace#view-" + view);
            await Expect(page.Locator("#monitor-body, #board").Locator("visible=true").First).ToBeVisibleAsync();
            // The event stream keeps the network busy, so wait until no more icons arrive.
            await page.WaitForFunctionAsync("""
                () => {
                  const count = document.querySelectorAll('svg.i').length
                  if (window.iconCount !== count) { window.iconCount = count; window.iconsSince = performance.now() }
                  return count > 0 && performance.now() - window.iconsSince > 300
                }
                """);
            small.AddRange((await page.EvaluateAsync<string[]>("""
                () => [...document.querySelectorAll('svg.i')].filter(s => s.getClientRects().length && !s.closest('.mark,.box') && parseFloat(getComputedStyle(s).width) < 16)
                  .map(s => s.parentElement.className + ' ' + getComputedStyle(s).width)
                """)).Select(found => view + ": " + found));
            if (view is "boards" or "editor") await BrowserLayout.ShotAsync(page, "icons-" + view);
        }

        // Assert
        Assert.Empty(small);
    }
}
