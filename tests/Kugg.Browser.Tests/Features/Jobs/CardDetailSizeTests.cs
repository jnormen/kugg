using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Jobs;

public sealed class CardDetailSizeTests(BrowserFixture browser)
{
    private const string Measure = """
        () => {
          const d = document.querySelector('#drawer').getBoundingClientRect()
          const left = document.querySelector('#factory-rail').getBoundingClientRect().right
          const work = innerWidth - left
          return {share: d.width / work, height: d.height / innerHeight,
            centred: Math.abs((d.left - left) - (innerWidth - d.right)) < 2, inside: d.left >= left && d.right <= innerWidth}
        }
        """;

    [Theory]
    [InlineData(1440, 900, false)]
    [InlineData(1440, 900, true)]
    [InlineData(1920, 1080, false)]
    [InlineData(2560, 1440, true)]
    public async Task CardDetail_UsesMostOfTheWorkArea_When_OpenedFromBoardsOrJobs(int width, int height, bool wideMenu)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(width, height);
        await page.GotoAsync("/demo#view-boards");
        await page.EvaluateAsync("wide => document.body.classList.toggle('rail-wide', wide)", wideMenu);
        var opener = page.Locator("#board .card .open-btn").First;

        // Act
        await opener.ClickAsync();
        await Expect(page.Locator("#drawer .close")).ToBeFocusedAsync();
        await SettledAsync(page);
        var board = await page.EvaluateAsync<Size>(Measure);
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#drawer")).ToBeHiddenAsync();
        await Expect(opener).ToBeFocusedAsync();
        await page.GotoAsync("/demo#view-jobs");
        await page.EvaluateAsync("wide => document.body.classList.toggle('rail-wide', wide)", wideMenu);
        await page.Locator("#monitor-body [data-job-detail]").First.ClickAsync();
        await Expect(page.Locator("#drawer .close")).ToBeFocusedAsync();
        await SettledAsync(page);
        var jobs = await page.EvaluateAsync<Size>(Measure);

        // Assert
        foreach (var size in new[] { board, jobs })
        {
            Assert.InRange(size.Share, 0.74, 0.81);
            Assert.InRange(size.Height, 0.86, 0.95);
            Assert.True(size.Centred, "centred in the work area beside the menu");
            Assert.True(size.Inside, "never covers the menu");
        }
    }

    [Fact]
    public async Task CardDetail_FillsThePhone_And_ExpandsToTheWholeWindow()
    {
        // Arrange
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards");

        // Act
        await page.Locator("#board .card .open-btn").First.ClickAsync();
        await SettledAsync(page);
        var phone = await page.EvaluateAsync<double[]>("() => { const d = document.querySelector('#drawer').getBoundingClientRect(); return [d.left, d.width - innerWidth, d.height - innerHeight] }");
        await page.SetViewportSizeAsync(1440, 900);
        await page.Locator("#d-size").ClickAsync();
        await SettledAsync(page);
        var expanded = await page.EvaluateAsync<double[]>("() => { const d = document.querySelector('#drawer').getBoundingClientRect(); return [d.left, d.width - innerWidth, d.height - innerHeight] }");

        // Assert
        Assert.All(phone, value => Assert.InRange(value, -1, 1));
        Assert.All(expanded, value => Assert.InRange(value, -1, 1));
    }

    private sealed class Size
    {
        public double Share { get; set; }
        public double Height { get; set; }
        public bool Centred { get; set; }
        public bool Inside { get; set; }
    }

    private static Task SettledAsync(IPage page) =>
        page.WaitForFunctionAsync("() => document.querySelector('#drawer').getAnimations().length === 0");
}
