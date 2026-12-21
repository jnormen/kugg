using System.Net;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Insights;

public sealed class QualityTests(BrowserFixture browser)
{
    [Fact]
    public async Task CustomRouteClassifiesAJobWithoutInferringQualityFromItsDestination()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        var folder = await ws.TransferBoardAsync("library", "done", "Accept the translation?");
        var board = (await ws.BoardAsync("library")).Id;
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var url = ws.Url + "/?workspace=demo-workspace";
        await page.GotoAsync(url + "#view-editor?board=library");
        await page.Locator("[data-sel='step:act']").ClickAsync();
        await page.Locator(".be-measure summary").ClickAsync();
        await page.GetByLabel("Quality result").SelectOptionAsync("passed");
        await page.GetByLabel("Delivery if this ends the job").SelectOptionAsync("delivered");
        await Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
        await page.Locator("[data-be=publish]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(page.Locator("#be-status")).ToContainTextAsync("Published.", new() { Timeout = 30_000 });
        Assert.Contains("result: passed", File.ReadAllText(Path.Combine(folder, "steps/act.yaml")));
        var card = await ws.RunAsync(board, "Translation");
        Assert.Equal("needs-human", card.Stage);
        var rework = await ws.PostAsync("/api/workspace/answer", new
        {
            workspace = board, job = card.Id, visit = card.Workflow!.Visit, answer = "Use the revised terminology.", rework = true
        });
        Assert.Equal(HttpStatusCode.Accepted, rework.Status);
        var updated = await WorkflowWorkspace.WaitForAsync(async () =>
            (await ws.BoardAsync("library")).Jobs.SingleOrDefault(e => !e.Live && e.Job.Stage == "needs-human"
                && e.Job.Workflow!.Visit > card.Workflow.Visit)?.Job, "the second owner request");
        Assert.Equal(HttpStatusCode.Accepted, await ws.SubmitAsync(board, updated));
        var done = await ws.SettledAsync(board, card.Id);
        Assert.Equal("done", done.Stage);
        Assert.Equal(2, done.QualityEvents!.Count(e => e.Question == "approval"));
        await page.GotoAsync(url + "#view-insights");
        await page.Locator("[data-insights-tab=quality]").ClickAsync();
        var view = page.Locator("[data-quality]");
        await Expect(view).ToContainTextAsync("approval · 2");
        await Expect(view.Locator(".metric").Filter(new() { HasText = "First pass yield" })).ToContainTextAsync("0%");
        var jobRow = view.Locator("tr").Filter(new() { HasText = "Translation" });
        await Expect(jobRow.Locator("td").Nth(1)).ToHaveTextAsync("2");
        await Expect(jobRow.Locator("td").Nth(2)).ToHaveTextAsync("0");
        await Expect(jobRow.Locator("td").Nth(3)).ToHaveTextAsync("1");
        await page.Locator("[data-quality-details] > summary").ClickAsync();
        await page.Locator("[data-quality-filter=metric]").SelectOptionAsync("needs");
        await page.Locator("[data-quality-filter=group]").SelectOptionAsync("version");
        await Expect(view.Locator(".eval-bar")).ToContainTextAsync("2.00");
        await jobRow.Locator("summary").ClickAsync();
        await Expect(jobRow).ToContainTextAsync("Rework visits · 2");
        await BrowserLayout.CheckAsync(page, "quality on a custom board", allSizes: true);
    }
}
