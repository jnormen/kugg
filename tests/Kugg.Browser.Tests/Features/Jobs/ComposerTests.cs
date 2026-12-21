using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Jobs;

public sealed class ComposerTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(1440, "#view-overview")]
    [InlineData(1440, "#view-jobs")]
    [InlineData(390, "#view-overview")]
    public async Task Composer_ShowsABoundedWritingSurfaceWithBoardAndPrimaryAction(int width, string view)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/?workspace=demo-workspace" + view);
        if (view == "#view-jobs" && await page.Locator("#toggle-composer").IsVisibleAsync())
            await page.Locator("#toggle-composer").ClickAsync();
        var form = page.Locator("#composer");
        var box = form.Locator(".composer-box");
        await Expect(box).ToBeVisibleAsync();

        // Act
        var surface = await box.EvaluateAsync<double[]>("""
            el => { const s = getComputedStyle(el), t = el.querySelector('textarea')
              return [parseFloat(s.borderTopWidth), t.getBoundingClientRect().height, s.backgroundColor === getComputedStyle(el.closest('.composer')).backgroundColor ? 0 : 1] }
            """);
        await page.Locator("#monitor-title").FocusAsync();
        await box.ClickAsync(new() { Position = new() { X = 6, Y = 6 } });

        // Assert
        Assert.True(surface[0] >= 1, "the writing surface has a visible edge");
        Assert.True(surface[1] >= (width == 390 ? 88 : 112), $"generous writing area, was {surface[1]}px");
        Assert.Equal(1, surface[2]);
        await Expect(form.Locator("#job-request")).ToBeFocusedAsync();
        await Expect(form.Locator("#job-request")).ToHaveAttributeAsync("placeholder", new System.Text.RegularExpressions.Regex("Example:"));
        await Expect(box.Locator("select[name=board]")).ToBeVisibleAsync();
        await Expect(box.GetByText("Board", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(box.Locator("button[type=submit].primary")).ToBeVisibleAsync();
        await Expect(form.Locator(".composer-hint")).ToContainTextAsync("Enter");
        await Expect(form.Locator("#job-auto")).ToBeHiddenAsync();
        await form.Locator("#job-options").ClickAsync();
        await Expect(form.Locator("#job-auto")).ToBeVisibleAsync();
        await Expect(form.Locator("#job-reference")).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page, "composer " + view);
    }

    [Fact]
    public async Task Composer_SendsOnceAndKeepsTheText_When_SubmittedTwiceAndRejected()
    {
        // Arrange
        await using var context = await browser.NewContextAsync(1440);
        var page = await context.NewPageAsync();
        var calls = 0;
        await page.RouteAsync("**/api/workspace/run", async route =>
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(400);
            await route.FulfillAsync(new() { Status = 400, Body = "This board is closed for new cards." });
        });
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        var form = page.Locator("#composer");
        var request = form.Locator("#job-request");
        await Expect(form.Locator("select[name=board]")).ToBeEnabledAsync();
        if (await form.Locator("select[name=board]").InputValueAsync() == "")
            await form.Locator("select[name=board]").SelectOptionAsync(new SelectOptionValue { Index = 1 });
        var text = "Show the build version on the health page.\n" + new string('x', 3000);

        // Act
        await request.PressAsync("Control+Enter");
        var blankCalls = calls;
        await request.FillAsync(text);
        await request.PressAsync("Control+Enter");
        await request.PressAsync("Control+Enter");
        await Expect(form.Locator("[role=status]")).ToContainTextAsync("closed for new cards");
        var grown = await request.EvaluateAsync<double[]>("t => [t.getBoundingClientRect().height, innerHeight, t.scrollHeight - t.clientHeight]");

        // Assert
        Assert.Equal(0, blankCalls);
        Assert.Equal(1, calls);
        await Expect(request).ToHaveValueAsync(text);
        Assert.True(grown[0] > 140, $"the box grows with long text, was {grown[0]}px");
        Assert.True(grown[0] <= grown[1] * 0.6, "the box stops growing before it takes the page");
        Assert.True(grown[2] > 0, "the rest of a long text scrolls inside the box");
    }
}
