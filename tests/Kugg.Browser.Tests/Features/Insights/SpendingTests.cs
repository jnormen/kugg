using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Insights;

public sealed class SpendingTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task Spending_ShowsTheMostExpensiveBoardAndRepositoryFirst_WithCostAndTimePerJob(int width)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-insights");
        await Expect(page.Locator("[data-insights-tab=spending]")).ToBeVisibleAsync();
        await page.WaitForFunctionAsync("() => loaded");
        await page.EvaluateAsync("""
            () => {
              const source = data.repos[0], [first] = source.jobs
              const job = (id, repo, minutes, ...costs) => ({...first, job: {...first.job, id, repo,
                created: '2026-01-01T08:00:00Z', ended: '2026-01-01T12:00:00Z', steps: costs.map((costUsd, i) => ({
                  tool: 'claude', models: ['tiny'], tokensReported: true, inputTokens: 500, costUsd, status: 'done',
                  started: new Date(Date.parse('2026-01-01T08:00:00Z') + i * 3600000).toISOString(),
                  ended: new Date(Date.parse('2026-01-01T08:00:00Z') + i * 3600000 + minutes * 60000).toISOString()}))}})
              data.repos = [{...source, workspaceName: 'Orchard', jobs: [
                job('1', '', 1, 0.5),
                job('2', 'https://example.com/fruit/pears.git', 10, 4, 2), job('3', 'https://example.com/fruit/pears.git', 20, 2, null)]}]
              insightsPeriod = 'all'
            }
            """);

        // Act
        await page.Locator("[data-insights-tab=spending]").ClickAsync();

        // Assert
        var sut = page.Locator(".panel", new() { HasText = "By board and repository" }).Locator("tbody tr");
        await Expect(sut).ToHaveCountAsync(2);
        await Expect(sut.First.Locator("td")).ToHaveTextAsync(["Orchardpears", "2", "4", "$8.00+500 unpriced tokens", "94%", "$4.00+", "30m 00s"]);
        await Expect(sut.First.Locator("small").First).ToHaveAttributeAsync("title", "https://example.com/fruit/pears.git");
        await Expect(sut.Last.Locator("td")).ToHaveTextAsync(["OrchardNo repository", "1", "1", "$0.50", "6%", "$0.50", "1m 00s"]);
        await BrowserLayout.CheckAsync(page, "spending by board");
    }

    [Fact]
    public async Task Agents_OpenTheirSkillsInAList_AndStaySilentAboutTheirOwn()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-insights");
        await Expect(page.Locator("[data-insights-tab=agents]")).ToBeVisibleAsync();
        await page.WaitForFunctionAsync("() => loaded");
        await page.EvaluateAsync("""
            () => {
              const runs = allJobs().flatMap(entry => entry.job.steps).filter(run => run.workspaceRun && !isToolRun(run))
              for (const run of runs) run.skills = ['workflow/' + (run.agent || run.step)]
              for (const run of runs.filter(run => (run.agent || run.step) === (runs[0].agent || runs[0].step)))
                run.skills = ['workflow/build', 'pruning', 'review/pears', 'review/apples']
            }
            """);

        // Act
        await page.Locator("[data-insights-tab=agents]").ClickAsync();
        var sut = page.Locator("[data-agent-skills]");

        // Assert
        await Expect(sut).ToHaveTextAsync(["4 skills"]);
        await sut.ClickAsync();
        var dialog = page.GetByRole(AriaRole.Alertdialog);
        await Expect(dialog.Locator("h3")).ToHaveTextAsync(["Other", "Review", "Workflow"]);
        await Expect(dialog.Locator("li")).ToHaveTextAsync(["pruning", "apples", "pears", "build"]);
        await dialog.GetByText("Close").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
    }
}
