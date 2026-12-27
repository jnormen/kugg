using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Boards;

public sealed class ReworkEditorTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task DarkFactoryDistinguishesCorrectionsFromWaiting(int width)
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?board=demo-workspace%2Fdark-factory#view-editor");
        var sut = page.Locator("#be-form");
        await Expect(sut.GetByLabel("Name", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(sut).Not.ToContainTextAsync("Ask you after");
        await page.Locator("#be-canvas [data-sel='step:review']").First.ClickAsync();
        ILocator Mark(string outcome) => sut.Locator(".be-card").Filter(new() { Has = page.Locator(".be-route-head", new() { HasText = outcome }) }).GetByLabel("Counts as rework");
        await Expect(Mark("CHANGES")).ToBeCheckedAsync();
        await Expect(Mark("WAITING")).Not.ToBeCheckedAsync();
        await Expect(sut).Not.ToContainTextAsync("Starts rework");
        await page.Locator("#be-canvas [data-sel='step:build']").First.ClickAsync();
        var limit = sut.GetByLabel("Maximum automatic rework attempts");
        await Expect(limit).ToHaveValueAsync("2");
        await Expect(Mark("FAIL")).ToBeCheckedAsync();
    }

    [Fact]
    public async Task TestJobHonoursTheSafetyLimitWithoutMarkedRoutes()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var folder = await workspace.TransferBoardAsync("circle", "act", "Accept?");
        File.AppendAllText(Path.Combine(folder, "board.yaml"), "maxVisits: 3\n");
        var step = Path.Combine(folder, "steps/act.yaml");
        File.WriteAllLines(step, File.ReadAllLines(step).Where(line => !line.Contains("approval:")).ToArray());
        var board = (await workspace.BoardAsync("circle")).Id;
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?board=" + Uri.EscapeDataString(board) + "#view-editor");
        await page.Locator("[data-be=test]").ClickAsync();
        var sut = page.Locator("#be-test");

        for (int i = 0; i < 3; i++)
            await sut.GetByRole(AriaRole.Button, new() { Name = "completed" }).ClickAsync();

        await Expect(sut).ToContainTextAsync("step visit limit");
        await Expect(page.Locator("#be-answer")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task CustomStepSavesReworkAndPausesOnlyAfterMarkedReturns()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var folder = await workspace.TransferBoardAsync("fruit", "done", "Accept?");
        var file = Path.Combine(folder, "steps/act.yaml");
        File.WriteAllText(file, """
            id: act
            name: Sort
            askAfterVisits: 5
            agents:
              - id: worker
                skill: code
            routes:
              - outcome: WAIT
                when: Wait for fruit
                to: act
              - outcome: REDO
                when: Sort again
                to: act
                measurement: {result: failed}
              - outcome: OK
                when: All sorted
                to: done
            """);
        var board = (await workspace.BoardAsync("fruit")).Id;
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?board=" + Uri.EscapeDataString(board) + "#view-editor");
        var step = page.Locator("#be-canvas [data-sel='step:act']").First;
        await step.ClickAsync();
        var form = page.Locator("#be-form");
        var mark = form.GetByLabel("Counts as rework").Nth(1);
        var limit = form.GetByLabel("Maximum automatic rework attempts");
        await Expect(form).ToContainTextAsync("5 visits");

        await mark.CheckAsync();
        await limit.FillAsync("2");
        await limit.PressAsync("Tab");
        await Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
        await page.Locator("[data-be=publish]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(page.Locator("#be-status")).ToContainTextAsync("Published.");
        await page.ReloadAsync();
        await step.ClickAsync();

        await Expect(mark).ToBeCheckedAsync();
        await Expect(limit).ToHaveValueAsync("2");
        var yaml = File.ReadAllText(file);
        Assert.Contains("result: failed", yaml);
        Assert.DoesNotContain("askAfterVisits", yaml);
        await page.Locator("[data-be=test]").ClickAsync();
        var sut = page.Locator("#be-test");
        foreach (var choice in new[] { "WAIT", "REDO", "WAIT", "REDO", "REDO" })
            await sut.GetByRole(AriaRole.Button, new() { Name = choice, Exact = true }).ClickAsync();
        await Expect(sut).ToContainTextAsync("automatic rework limit");
        await page.Locator("#be-answer").FillAsync("Proceed");
        await sut.GetByRole(AriaRole.Button, new() { Name = "Send answer" }).ClickAsync();
        await sut.GetByRole(AriaRole.Button, new() { Name = "OK", Exact = true }).ClickAsync();
        await Expect(sut).ToContainTextAsync("Finished in done");
        await sut.GetByRole(AriaRole.Button, new() { Name = "End test" }).ClickAsync();
        await mark.UncheckAsync();
        await limit.FillAsync("0");
        await limit.PressAsync("Tab");
        await Expect(form).ToContainTextAsync("before rework attempt 1");
        await Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
        await page.Locator("[data-be=publish]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(page.Locator("#be-status")).ToContainTextAsync("Published.");
        await page.ReloadAsync();
        await step.ClickAsync();
        await Expect(mark).Not.ToBeCheckedAsync();
        await Expect(limit).ToHaveValueAsync("0");
        Assert.Contains("result: failed", File.ReadAllText(file));
    }
}
