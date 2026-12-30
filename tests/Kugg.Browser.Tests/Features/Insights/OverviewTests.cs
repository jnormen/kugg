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
    public async Task Overview_ReadsTheFollowUpsOnce_When_ItStaysOpen()
    {
        // Arrange
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await ws.RunAsync(ws.Source.Id, "Risky greeting");
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var sut = 0;
        page.Request += (_, request) => { if (request.Url.EndsWith("/api/evaluations", StringComparison.Ordinal)) Interlocked.Increment(ref sut); };

        // Act
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-insights");
        await Expect(page.Locator(".metric").Filter(new() { HasText = "Change failure rate" })).ToContainTextAsync("No delivery follow-ups yet");
        for (var i = 0; i < 3; i++) await page.EvaluateAsync("() => renderMonitor(visible())");
        await page.EvaluateAsync("() => pollLoop()");

        // Assert: opening Evaluations reads them again, since others can have added some.
        Assert.Equal(1, sut);
        await page.Locator("[data-insights-tab=evaluations]").ClickAsync();
        await Expect(page.Locator("#monitor-body")).ToContainTextAsync("No jobs in this selection are ready to evaluate");
        Assert.Equal(2, sut);
    }

    // Jobs are created evenly. Rate two doubles the pace of the current period only.
    [Theory]
    [InlineData("7", 1)]
    [InlineData("7", 3)]
    [InlineData("14", 3)]
    [InlineData("30", 3)]
    public async Task Overview_CountsDeliveriesWhenTheyFinish_When_JobsTakeDaysToClose(string period, int leadDays)
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-insights");
        await Expect(page.Locator(".metric").First).ToBeVisibleAsync();

        // Act
        var sut = await page.EvaluateAsync<string[][]>("""
            ([period, leadDays]) => {
              const day=86400000, at=now(), length=Number(period)*day, [e]=allJobs()
              for(const r of data.repos) r.archived=[]
              insightsPeriod=period
              insightsTab='overview'
              const job=(id,ended)=>({...e,pullRequests:[],job:{...e.job,id:String(id),type:'bug',stage:'done',decision:null,events:[],steps:[],
                created:new Date(ended-leadDays*day).toISOString(),ended:ended<=at?new Date(ended).toISOString():null}})
              const show=rate=>{
                const jobs=[]
                for(let i=0;i<4*120;i++) {
                  const ended=at+leadDays*day-(i+.5)*day/4
                  jobs.push(job(i,ended))
                  if(rate===2 && ended<=at && ended>=at-length) jobs.push(job('x'+i,ended))
                }
                renderMonitor(jobs)
                return ['Deliveries per week','Lead time','Bugs fixed'].map(label=>
                  [...document.querySelectorAll('#monitor-body .metric')].find(m=>m.firstElementChild.textContent===label).innerText.replace(/\s+/g,' '))
              }
              return [show(1),show(2)]
            }
            """, new object[] { period, leadDays });

        // Assert
        var (steady, doubled) = (sut[0], sut[1]);
        var count = 4 * int.Parse(period, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("28.0 ± 0%", steady[0]);
        Assert.Contains($"{count} delivered", steady[0]);
        Assert.Contains("± 0%", steady[1]);
        Assert.Contains($"{count} ± 0%", steady[2]);
        Assert.Contains("56.0 ↑ 100%", doubled[0]);
        Assert.Contains($"{2 * count} ↑ 100%", doubled[2]);
    }

    [Fact]
    public async Task Overview_ShowsADelivery_When_TheJobWasCreatedBeforeThePeriod()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-insights");
        await Expect(page.Locator(".metric").First).ToBeVisibleAsync();

        // Act
        var sut = await page.EvaluateAsync<string[]>("""
            () => {
              const day=86400000, at=now(), [e]=allJobs()
              for(const r of data.repos) r.archived=[]
              insightsPeriod='7'
              const job={...e,pullRequests:[],job:{...e.job,stage:'done',decision:null,events:[],steps:[],
                created:new Date(at-9*day).toISOString(),ended:new Date(at-day).toISOString()}}
              return ['overview','cards'].map(tab=>{insightsTab=tab;renderMonitor([job]);return document.getElementById('monitor-body').innerText})
            }
            """);

        // Assert
        Assert.Contains("1 delivered", sut[0]);
        Assert.DoesNotContain("NaN", sut[0]);
        Assert.Contains("No jobs match", sut[1]);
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

    [Fact]
    public async Task ATabPressedWhileTheBoardsLoadStillOpens()
    {
        // Arrange
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var sut = page.Locator("[data-insights-tab=evaluations]");

        // Act: the page draws the tabs again between press and release
        await LiveChecks.ClickDuringBoardLoadAsync(page, sut,
            async () => await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-insights"), page.Locator("#conn[title^=live]"));

        // Assert
        await Expect(sut).ToHaveAttributeAsync("aria-selected", "true");
    }
}
