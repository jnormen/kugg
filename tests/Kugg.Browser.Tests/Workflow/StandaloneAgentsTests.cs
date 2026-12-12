using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class StandaloneAgentsTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(1440, true)]
    [InlineData(390, false)]
    public async Task EditScheduleRunAndReviewWithoutARealProvider(int width, bool dark)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-agents");
        var form = page.Locator(".ag-form");
        ILocator Action(string id) => page.Locator($"[data-agent-action='{id}']:visible").First;
        await Expect(page.Locator(".ag-empty")).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page, "empty agents");
        await Action("new").ClickAsync();
        await form.Locator("[name=name]").FillAsync("Weekly digest");
        await form.Locator("[name=markdown]").FillAsync("Report your findings.");
        await form.Locator("[name=scheduled]").CheckAsync();
        await Action("night").ClickAsync();
        await Expect(form.Locator("[data-next]")).ToContainTextAsync("If enabled");
        await Action("yaml").ClickAsync();
        var yaml = form.Locator("[name=yaml]");
        await Expect(yaml).ToBeVisibleAsync();
        var text = await yaml.InputValueAsync();
        Assert.Contains("kind: Agent", text);
        Assert.Contains("0 2 * * *", text);
        await yaml.FillAsync(text.Replace("0 2 * * *", "not-a-schedule"));
        await Action("save").ClickAsync();
        await Expect(page.Locator(".ag-dialog .ag-error")).ToContainTextAsync("cron");
        await yaml.FillAsync(text);
        await Action("form").ClickAsync();
        await Action("save").ClickAsync();
        var row = page.Locator("[data-agent-id=weekly-digest]");
        await Expect(row).ToContainTextAsync("Paused");
        await Action("run").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(row.Locator(".ag-status")).ToHaveTextAsync("completed");
        await Action("history").ClickAsync();
        await Expect(page.Locator(".ag-dialog pre")).ToContainTextAsync("Completed Weekly digest");
        await Action("close").ClickAsync();
        await page.ReloadAsync();
        await Expect(row).ToContainTextAsync("Weekly digest");
        await BrowserLayout.CheckAsync(page, "saved agent");
        await row.Locator("[data-agent-action=delete]").ClickAsync();
        await page.GetByText("Keep agent").ClickAsync();
        if (width > 400)
        {
            await Action("edit").ClickAsync();
            await form.Locator("[data-agent-action=delete]").ClickAsync();
        }
        else await row.Locator("[data-agent-action=delete]").ClickAsync();
        await page.Locator("dialog[open] [name=confirmation]").FillAsync("Weekly digest");
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(row).ToHaveCountAsync(0);
        await page.Locator("[data-monitor=insights]").ClickAsync();
        await page.Locator("[data-optimize]").ClickAsync();
        await Expect(form.Locator("[name=source]")).ToHaveValueAsync("codex");
        Assert.Equal(Path.GetFileName(ws.Repo), Path.GetFileName(await form.Locator("[name=repository]").InputValueAsync()));
        await Expect(Action("install")).ToBeVisibleAsync();
        await Action("start").ClickAsync();
        await Expect(page.Locator(".ag-dialog .ag-error")).ToContainTextAsync("Install SkillOpt");
    }
}
