using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class LargeScreenTests(BrowserFixture browser)
{
    private const string Measure = """
        () => {
          const page = document.querySelector('#monitor-page')
          const body = document.querySelector('#monitor-body').getBoundingClientRect()
          return {
            text: parseFloat(getComputedStyle(document.body).fontSize),
            small: parseFloat(getComputedStyle(document.querySelector('.monitor-heading .eyebrow, .monitor-heading small, .monitor-heading p') ?? document.body).fontSize),
            content: body.width,
            offset: body.left + body.width / 2 - (page.getBoundingClientRect().left + page.clientWidth / 2)
          }
        }
        """;

    [Theory]
    [InlineData(390, 844, 14, 14, 0)]
    [InlineData(1440, 900, 14, 14, 1000)]
    [InlineData(1920, 1080, 14.8, 15.4, 1500)]
    [InlineData(2560, 1440, 15.7, 16, 1800)]
    public async Task Pages_ScaleTextAndContentWidth_When_TheScreenIsWide(int width, int height, double minText, double maxText, double minContent)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(width, height);

        foreach (var view in new[] { "jobs", "insights", "health" })
        {
            // Act
            await page.GotoAsync("/demo#view-" + view);
            await Expect(page.Locator("#monitor-body")).ToBeVisibleAsync();
            if (view == "health") await Expect(page.Locator("#health-grid")).ToBeVisibleAsync();
            var size = await page.EvaluateAsync<Size>(Measure);

            // Assert
            Assert.InRange(size.Text, minText, maxText);
            Assert.True(size.Small >= 11, $"{view}: secondary text stays readable ({size.Small}px)");
            // Health keeps the check list and its explanation together in a centered panel.
            if (view == "health" && minContent > 1140)
            {
                Assert.InRange(size.Content, 1139, 1141);
                Assert.InRange(size.Offset, -1, 1);
            }
            else Assert.True(size.Content >= minContent, $"{view}: content uses the screen ({size.Content}px at {width}px)");
            await BrowserLayout.CheckAsync(page, $"{view} at {width}px");
        }
    }

    [Theory]
    [InlineData(1440, 900)]
    [InlineData(2560, 1440)]
    public async Task EmptyJobs_AlignsTheHintWithTheComposer(int width, int height)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(width, height);

        // Act
        await page.GotoAsync("/?workspace=demo-workspace#view-jobs");
        var hint = page.Locator("#monitor-body .lane-empty", new() { HasText = "Start your first job above." });
        await Expect(hint).ToBeVisibleAsync();
        var composer = await page.Locator("#composer .composer-box").BoundingBoxAsync();
        var box = await hint.BoundingBoxAsync();

        // Assert
        Assert.NotNull(composer);
        Assert.NotNull(box);
        Assert.InRange(box.X, composer.X - 1, composer.X + 1);
        Assert.InRange(box.X + box.Width, composer.X + composer.Width - 1, composer.X + composer.Width + 1);
    }

    private sealed class Size
    {
        public double Text { get; set; }
        public double Small { get; set; }
        public double Content { get; set; }
        public double Offset { get; set; }
    }
}
