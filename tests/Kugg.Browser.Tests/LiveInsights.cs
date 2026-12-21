using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

internal sealed partial class LiveChecks
{
    private async Task CheckJobsAndInsightsAsync()
    {
        await Go("/");
        await Expect(Find(".ws-summary")).ToHaveCountAsync(1);
        await Click(".ws-open");
        await Expect(Find("[data-monitor=overview]")).ToHaveAttributeAsync("aria-current", "page");
        await Click("[data-monitor=jobs]");
        await Expect(Find("#repo")).ToBeHiddenAsync();
        var jobs = Find(".job-row");
        await Expect(Find("[data-monitor=jobs]")).ToHaveAttributeAsync("aria-current", "page");
        await Expect(Find("#toggle-composer")).ToBeVisibleAsync();
        await Expect(Find(".jobs-head [data-jobs-all] .count")).ToHaveTextAsync("1");
        await Expect(Find("[data-jobs-all]")).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(jobs).ToHaveCountAsync(1);
        await Expect(jobs.Locator(".monitor-open-job")).ToHaveCountAsync(1);
        await Layout("jobs");
        var listed = await jobs.Locator(".monitor-open-job").GetAttributeAsync("data-job");
        await jobs.Locator(".monitor-open-job").ClickAsync();
        await Wait("location.hash === '#view-boards' && getComputedStyle(document.querySelector('#monitor-page')).display === 'none' && document.activeElement?.closest('.card')?.dataset.job === arg",
            "A job leads to its focused card", listed);
        await Layout("the board");

        await page.EvaluateAsync("""
            () => {
                window.entered = 0;
                const animate = Element.prototype.animate;
                Element.prototype.animate = function(frames, options) {
                    if (options?.id === 'enter') entered++;
                    return animate.call(this, frames, options);
                };
            }
            """);
        await Click("[data-monitor=insights]");
        await Wait("entered > 1 && !document.querySelector('.sk')", "The blocks animate in sequence");
        var entrances = await page.EvaluateAsync<int>("entered");
        await page.EvaluateAsync("render()");
        Assert.Equal(entrances, await page.EvaluateAsync<int>("entered"));

        await Go("/#view-insights");
        await Click("[data-insights-tab=overview]");
        await Expect(Find("[data-insights-tab=overview]")).ToHaveAttributeAsync("aria-selected", "true");
        await Expect(page.GetByText("Tokens", new() { Exact = true }).And(Find(".metric span")).First).ToBeVisibleAsync();
        await Expect(page.GetByText("Median wait for you", new() { Exact = true }).And(Find(".metric span"))).ToBeVisibleAsync();
        await Layout("insights overview");
        await Click("[data-insights-tab=spending]");
        await Expect(page.GetByRole(AriaRole.Columnheader, new() { Name = "Adapter and model" })).ToBeVisibleAsync();
        await Expect(Find(".monitor-table .who .owner[data-owner]").First).ToBeVisibleAsync();
        await Expect(page.GetByText("Spend per day", new() { Exact = true }).And(Find(".panel-head h2"))).ToBeVisibleAsync();
        await Layout("insights spending");
        await Click("[data-insights-tab=agents]");
        await Expect(page.GetByRole(AriaRole.Columnheader, new() { Name = "Agent", Exact = true })).ToBeVisibleAsync();
        await Expect(page.GetByText("workflow/spec", new() { Exact = true }).And(Find(".monitor-table .who > span:not(.agent-icon)")).First).ToBeVisibleAsync();
        await Layout("insights agents");
        await Click("[data-insights-tab=cards]");
        await Expect(page.GetByText("Cards", new() { Exact = true }).And(Find(".panel-head h2"))).ToBeVisibleAsync();
        await Expect(Find(".monitor-table .monitor-open-job").First).ToBeVisibleAsync();
        var link = Find("#monitor-body a[download]").First;
        await Expect(link).ToBeVisibleAsync();
        var reportUrl = await link.GetAttributeAsync("href");
        Assert.StartsWith("/api/learning?", reportUrl);
        using var learning = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync(reportUrl, TestContext.Current.CancellationToken));
        Assert.Equal(listed, learning.RootElement.GetProperty("card").GetString());
        Assert.NotEmpty(learning.RootElement.GetProperty("runs").EnumerateArray());
        await Layout("insights cards");
        await Find("[data-insights-tab=cards]").PressAsync("ArrowRight");
        await Expect(Find("[data-insights-tab=overview]")).ToBeFocusedAsync();
        await Expect(Find("[data-insights-tab=overview]")).ToHaveAttributeAsync("aria-selected", "true");
        await Click("[data-period='7']");
        await Expect(Find("[data-period='7']")).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(Find("[data-period=all]")).ToHaveAttributeAsync("aria-pressed", "false");
        await Click("[data-period=all]");
        await Click("[data-monitor=jobs]");
        await Expect(Find(".jobs-head")).ToBeVisibleAsync();
        await Expect(Find(".insights-tabs")).ToHaveCountAsync(0);
        await Expect(Find("#toggle-composer")).ToBeVisibleAsync();
        await Click("[data-monitor=insights]");
        await Expect(Find(".jobs-head")).ToHaveCountAsync(0);
        await Expect(Find(".insights-tabs")).ToBeVisibleAsync();
        await Expect(Find("#monitor-body .metric, #monitor-body .monitor-table").First).ToBeVisibleAsync();
    }
}

