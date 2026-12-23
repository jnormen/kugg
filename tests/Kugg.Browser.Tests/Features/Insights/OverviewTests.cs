using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Insights;

public sealed class OverviewTests(BrowserFixture browser)
{
    [Fact]
    public async Task Trend_ComparesWithThePreviousPeriod_When_APeriodIsChosen()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-row:not(.sk-row)").First).ToBeVisibleAsync();

        // Act
        var sut = await page.EvaluateAsync<string[]>("""
            () => {
              insightsPeriod='7'
              const shown=[trend(2,1,false),trend(2,1,true),trend(.5,.4,false,true),trend(1,1,true),trend(1,null,false),trend(1,0,false)]
              insightsPeriod='all'
              return [...shown,trend(2,1,false)]
            }
            """);

        // Assert
        Assert.Contains("good", sut[0]);
        Assert.Contains("↑ 100%", sut[0]);
        Assert.Contains("bad", sut[1]);
        Assert.Contains("↑ 10 pts", sut[2]);
        Assert.Contains("flat", sut[3]);
        Assert.Equal(["", "", ""], sut[4..]);
    }

    [Fact]
    public async Task Overview_ShowsEightMeasuresAndWastedSpend_When_ACardWasCancelled()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-row:not(.sk-row)").First).ToBeVisibleAsync();

        // Act
        var sut = await page.EvaluateAsync<string>("""
            () => {
              const [e,...rest]=allJobs()
              const cancelled={...e,job:{...e.job,decision:'cancelled',steps:[{step:'build',models:['m'],costUsd:3}]}}
              insightsTab='overview'
              return insightsPage([cancelled,...rest],[])
            }
            """);

        // Assert
        foreach (var label in new[] { "Deliveries per week", "Lead time", "Change failure rate", "Cost per delivery",
                     "First-pass yield", "Wait for you", "Rework", "Bugs fixed" })
            Assert.Contains("<span>" + label + "</span>", sut);
        Assert.Contains("Wasted spend", sut);
        Assert.Contains("$3.00", sut);
        Assert.Contains("No delivery follow-ups yet", sut);
        Assert.DoesNotContain("NaN", sut);
    }

    [Fact]
    public async Task Agents_NamesTheStepsEachAgentRanIn()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-insights");

        // Act
        await page.Locator("[data-insights-tab=agents]").ClickAsync();
        var sut = page.Locator(".monitor-table");

        // Assert
        await Expect(sut.Locator("th").Nth(1)).ToHaveTextAsync("Runs in step");
        await Expect(sut.Locator("tbody tr").Filter(new() { HasText = "spec-writer" }).Locator("td").Nth(1)).ToHaveTextAsync("Confirm requirements");
        await Expect(sut).Not.ToContainTextAsync("no skills assigned");
    }
}
