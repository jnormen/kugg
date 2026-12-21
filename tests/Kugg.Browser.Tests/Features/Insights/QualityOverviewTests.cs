using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Insights;

public sealed class QualityOverviewTests(BrowserFixture browser)
{
    // Three demo jobs with classified outcomes: one verified first time, one reworked at review, one still open.
    private const string Render = """
        () => {
          const base = visible().slice(0, 3), day = 86400000, t0 = Date.parse('2026-12-01T08:00:00Z')
          const run = (tool, traced, extra) => ({step: 'reviewer', tool, skills: ['workflow/acceptance'], status: 'done',
            started: new Date(t0).toISOString(), ended: new Date(t0 + 60000).toISOString(),
            promptUsage: traced ? {chars: 900, included: [{id: 'workflow/acceptance', version: 'v1', chars: 400}]} : null,
            context: traced ? {events: 4, searches: 0, reads: 2, writes: 0, opaqueShell: 0, truncated: false, saved: true, groupsLimited: false,
              skillReads: [{id: 'workflow/acceptance', reads: 1}],
              scripts: [{source: 'skill', path: 'skills/workflow/acceptance/check.py', version: null, calls: 2, results: 2, failures: 0, timed: 0, elapsedMs: 0, repeats: 1, sized: 0, outputChars: null}]} : null, ...extra})
          const quality = (q) => ({questions: 0, changes: 0, passed: 1, failed: 0, unknown: 0, delivered: true, firstPass: true,
            technicalFailures: 0, stopped: 0, retries: 0, reworkVisits: [], unresolved: false, reworkUsd: 0, reworkMs: 0,
            totalUsd: 1, unpriced: 0, reworkTokens: 0, totalTokens: 100, verifiedDelivery: true, ...q})
          const decision = (visit, result, extra) => ({kind: 'decision', visit, board: 'dark', step: 'review', outcome: result === 'failed' ? 'CHANGES' : 'PASS', result, ...extra})
          const entries = [
            {...base[0], job: {...base[0].job, created: new Date(t0).toISOString(), ended: new Date(t0 + day).toISOString(), stage: 'done',
              steps: [run('claude', true)], qualityEvents: [decision(2, 'passed')]}, quality: quality({})},
            {...base[1], job: {...base[1].job, created: new Date(t0).toISOString(), ended: new Date(t0 + 3 * day).toISOString(), stage: 'done',
              steps: [run('codex', false)], qualityEvents: [decision(2, 'failed', {rework: true}), {kind: 'question', visit: 3, board: 'dark', step: 'review', question: 'approval'}, decision(4, 'failed', {rework: true}), decision(5, 'passed')]},
              quality: quality({questions: 1, changes: 2, passed: 1, failed: 2, firstPass: false, reworkVisits: [2, 4]})},
            {...base[2], job: {...base[2].job, created: new Date(t0).toISOString(), ended: null, steps: [], qualityEvents: []}, quality: quality({delivered: null, firstPass: null, verifiedDelivery: null, passed: 0})}
          ]
          window.qualityFixture = entries
          document.querySelector('#monitor-body').innerHTML = insightTabs() + Quality.page(entries)
          return entries.map(e => e.job.id)
        }
        """;

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task Quality_LeadsWithOutcomesProblemsAndEvidence_When_JobsHaveClassifiedOutcomes(int width)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-insights");
        await page.WaitForFunctionAsync("() => typeof firstPoll === 'object'");
        await page.EvaluateAsync("() => firstPoll.then(() => clearTimeout(pollTimer))");
        await page.Locator("[data-insights-tab=quality]").ClickAsync();

        // Act
        var ids = await page.EvaluateAsync<string[]>(Render);
        var view = page.Locator("[data-quality]");

        // Assert
        await Expect(view.Locator("[data-quality-summary]")).ToContainTextAsync("Verified deliveries");
        await Expect(view.Locator("[data-quality-summary]")).ToContainTextAsync("1 of 2 closed jobs");
        await Expect(view.Locator("[data-quality-dora]")).ToContainTextAsync("Lead time");
        await Expect(view.Locator("[data-quality-dora]")).ToContainTextAsync("2d 0h");
        await Expect(view.Locator("[data-quality-problems]")).ToContainTextAsync("dark / review");
        await Expect(view.Locator("[data-quality-problems] tbody tr").First).ToContainTextAsync("2");
        await Expect(view.Locator("[data-quality-advice]")).ToContainTextAsync("dark / review");
        var observed = view.Locator("[data-skill-observed] tbody tr").First;
        await Expect(observed).ToContainTextAsync("workflow/acceptance");
        Assert.Equal(["workflow/acceptance", "2", "1", "1", "1", "1"], await observed.Locator("td").AllInnerTextsAsync());
        var details = view.Locator("[data-quality-details]");
        await Expect(details).Not.ToHaveAttributeAsync("open", "");
        await Expect(view.Locator("[data-quality-filter=metric]")).ToBeHiddenAsync();
        await details.Locator("summary").ClickAsync();
        await Expect(view.Locator("[data-quality-filter=metric]")).ToBeVisibleAsync();
        await page.EvaluateAsync("() => { document.querySelector('#monitor-body').innerHTML = insightTabs() + Quality.page(window.qualityFixture) }");
        await Expect(page.Locator("[data-quality-details]")).ToHaveAttributeAsync("open", "");
        await BrowserLayout.CheckAsync(page, "quality overview");
        await view.Locator("[data-quality-problems] [data-job-detail][data-job='" + ids[1] + "']").ClickAsync();
        await Expect(page.Locator("#drawer")).ToBeVisibleAsync();
        await Expect(page.Locator("#drawer [role=tab][aria-selected=true]")).ToHaveTextAsync("Reports");
    }

    [Fact]
    public async Task Quality_ExplainsHowToStart_When_NoOutcomeIsClassified()
    {
        // Arrange
        await using var context = await browser.NewContextAsync(1440);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-insights");
        await page.WaitForFunctionAsync("() => typeof firstPoll === 'object'");
        await page.EvaluateAsync("() => firstPoll.then(() => clearTimeout(pollTimer))");
        await page.Locator("[data-insights-tab=quality]").ClickAsync();

        // Act
        await page.EvaluateAsync("""
            () => {
              const entries = visible().map(e => ({...e, job: {...e.job, qualityEvents: []}, quality: null}))
              document.querySelector('#monitor-body').innerHTML = insightTabs() + Quality.page(entries)
            }
            """);

        // Assert
        var summary = page.Locator("[data-quality-summary]");
        await Expect(summary).ToContainTextAsync("No classified outcomes yet");
        await Expect(summary).ToContainTextAsync("Quality measurements");
        await Expect(page.Locator("[data-quality-problems]")).ToHaveCountAsync(0);
    }
}
