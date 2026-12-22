using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Runners;

public sealed class HealthTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task ExplainsBlockedWorkAndKeepsTheSelectedCheckDuringRecovery(int width)
    {
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        var blocked = true;
        var now = DateTimeOffset.UtcNow;
        await page.RouteAsync("**/api/runners?workspace=demo-workspace", route => route.FulfillAsync(new()
        {
            Json = new
            {
                runners = new[] { new { name = "studio", team = false, online = true, active = 0, capacity = 8,
                    clis = new[] { "codex" }, lastSeen = now, signedIn = new { codex = true } } },
                waiting = blocked ? new[] { new { card = "export-labels", board = "Dark Factory", step = "Build",
                    cli = "codex", team = true, usesRepository = width == 1440, offered = now.AddMinutes(-12).AddSeconds(-15), matching = 0 } } : []
            }
        }));
        await page.GotoAsync("/?workspace=demo-workspace#view-health");
        var sut = page.Locator("#health-detail");
        await Expect(sut).ToContainTextAsync("No team runner online", new() { Timeout = 5000 });
        await Expect(sut).ToContainTextAsync("export-labels");
        await Expect(sut).ToContainTextAsync("Start a team runner");
        Assert.Equal(width == 1440, (await sut.InnerTextAsync()).Contains("repository", StringComparison.Ordinal));
        await Expect(sut).ToContainTextAsync("12 minutes");
        await Expect(page.Locator("#monitor-controls")).ToContainTextAsync("1 issue");
        await BrowserLayout.CheckAsync(page, "Health diagnosis");
        var help = sut.Locator(".handbook-help");
        await Expect(help).ToHaveAttributeAsync("href", "/guide?scope=demo-workspace#diagnose-a-queued-step");
        var guide = await context.RunAndWaitForPageAsync(() => help.ClickAsync());
        await Expect(guide.Locator("#diagnose-a-queued-step")).ToBeInViewportAsync();
        await guide.CloseAsync();
        await page.Locator("[data-check=queue]").PressAsync("ArrowDown");
        await Expect(sut).ToContainTextAsync("studio");
        blocked = false;
        await Expect(page.Locator("[data-check=queue]")).ToContainTextAsync("No steps waiting", new() { Timeout = 12000 });
        await Expect(page.Locator("[data-check=runners]")).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(page.Locator("[data-check=runners]")).ToBeFocusedAsync();
        await Expect(sut).ToContainTextAsync("0 of 8");
        await BrowserLayout.CheckAsync(page, "Health recovery");
    }

    [Fact]
    public async Task ALongAnswer_NeverMovesTheChecksOrTheHistory()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/runners?workspace=*", r => r.FulfillAsync(new() { Json = new {
            runners = Enumerable.Range(1, 6).Select(i => new { name = "studio " + i, online = true, active = 0, capacity = 1,
                clis = new[] { "claude", "codex", "copilot" } })
        } }));
        await page.GotoAsync("/?workspace=demo-workspace#view-health");
        var harnesses = page.Locator("[data-check=harnesses]");
        await page.Locator("[data-check=boards]").ClickAsync();
        Task<string> Places() => page.EvaluateAsync<string>("""
            () => [...document.querySelectorAll('#monitor-title, #health-grid > button, #health-history')]
              .map(el => { const box = el.getBoundingClientRect(); return [box.x, box.y, box.width, box.height].join() }).join(' ')
            """);
        var before = await Places();

        // Act
        await harnesses.ClickAsync();

        // Assert
        var detail = (await page.Locator("#health-detail").BoundingBoxAsync())!;
        var history = (await page.Locator("#health-history").BoundingBoxAsync())!;
        Assert.True(detail.Y + detail.Height > history.Y + history.Height, "The answer is longer than the rest of the page.");
        Assert.Equal(before, await Places());
    }

    [Fact]
    public async Task HistoryDistinguishesPastFailuresFromCurrentModelRejections()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/runners?workspace=*", r => r.FulfillAsync(new() { Json = new {
            runners = new[] { new { name = "studio", online = true, active = 0, clis = new[] { "codex" } } }
        } }));
        await page.GotoAsync("/?workspace=demo-workspace#view-health");
        await Expect(page.Locator("[data-check=models]")).ToBeVisibleAsync();
        await page.EvaluateAsync("""
            () => {
              const boards=repoSources()
              for (const board of boards) board.jobs=[]
              const steps = Array.from({length:42},(_,i)=>({
                tool:'codex', step:'work '+i, started:new Date(now()-(42-i)*60000).toISOString(),
                connectionFailed:i===0 || i===3, modelRejected:i===41, requestedModel:'requested-'+i
              }))
              steps.push({tool:'tool',started:new Date(now()).toISOString(),connectionFailed:true})
              boards[0].jobs.push({job:{id:'local-job',steps}})
              FactoryRunners.leave()
              document.getElementById('monitor-body').replaceChildren()
              FactoryRunners.render(true)
            }
            """);
        var sut = page.Locator("#health-history");
        await Expect(page.Locator("#health-detail")).ToContainTextAsync("requested-41");
        await Expect(page.Locator("#monitor-controls")).ToContainTextAsync("1 issue");
        await Expect(sut).ToContainTextAsync("2 errors in 40 attempts");
        await Expect(sut.Locator("button")).ToHaveCountAsync(40);
        await sut.GetByRole(AriaRole.Button, new() { Name = "Connection failed" }).ClickAsync();
        await Expect(sut).ToContainTextAsync("work 3");
        await sut.Locator("button").Last.ClickAsync();
        await Expect(sut).ToContainTextAsync("Model rejected");
        await Expect(sut).ToContainTextAsync("requested-41");
        await page.EvaluateAsync("() => {allJobs()[0].job.steps[41].modelRejected=false}");
        await Expect(page.Locator("#monitor-controls")).ToContainTextAsync("No current issues");
        await Expect(sut).ToContainTextAsync("1 error in 40 attempts");
        await Expect(sut.Locator("button").Last).ToHaveAttributeAsync("aria-pressed", "true");
    }

    [Fact]
    public async Task RealRunnerResponseDrivesTheWorkspaceCheck()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var response = await page.RunAndWaitForResponseAsync(
            () => page.GotoAsync("/?workspace=demo-workspace#view-health"),
            r => r.Url.Contains("/api/runners?workspace=demo-workspace", StringComparison.Ordinal));
        var runners = (await response.JsonAsync())!.Value.GetProperty("runners").EnumerateArray();
        var online = runners.Count(r => r.GetProperty("online").GetBoolean());
        var sut = page.Locator("[data-check=runners]");
        await Expect(sut).ToContainTextAsync(online == 0 ? "None online" : $"{online} online");
        await sut.ClickAsync();
        if (online == 0) await Expect(page.Locator("#health-detail")).ToContainTextAsync("kugg start");
    }
}
