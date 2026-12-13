using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class ConnectionTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(1440, "jira")]
    [InlineData(390, "azure-devops")]
    public async Task EditPreviewPublishAndDisconnect(int width, string provider)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width, width > 400);
        var page = await context.NewPageAsync();
        var dialog = page.Locator(".cx-dialog[open]").Last;
        var root = page.Locator("#cx-view");
        var save = dialog.Locator("[type=submit]");
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-connections");
        var add = root.Locator($"[data-provider='{provider}']");
        await Expect(add).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page, "connection providers");
        await add.ClickAsync();
        await dialog.Locator("[data-cancel]").ClickAsync();
        await add.ClickAsync();
        var link = dialog.Locator("[data-project-link]");
        var use = dialog.Locator("[data-use-link]");
        await link.FillAsync("https://other.example.com/projects/OTHER");
        await use.ClickAsync();
        await Expect(dialog.Locator("[role=alert]")).ToContainTextAsync("Use");
        if (provider == "jira")
        {
            await page.RouteAsync("**/api/connections/lookup", route =>
            {
                var body = route.Request.PostData!;
                Assert.Contains("retail.atlassian.net", body);
                Assert.DoesNotContain("SD-123", body);
                Assert.DoesNotContain("private", body);
                return route.FulfillAsync(new() { Json = new { cloudId = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa" } });
            });
            await link.FillAsync("https://retail.atlassian.net/browse/SD-123?private=true");
            await use.ClickAsync();
            await Expect(dialog.Locator("[data-cloud]")).ToHaveValueAsync("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
            await Expect(dialog.Locator("[data-project]")).ToHaveValueAsync("SD");
        }
        else
        {
            await link.FillAsync("https://dev.azure.com/Example/Store%20Development/_boards/board/t/team");
            await use.ClickAsync();
            await Expect(dialog.Locator("[data-org]")).ToHaveValueAsync("Example");
            await Expect(dialog.Locator("[data-project]")).ToHaveValueAsync("Store Development");
        }
        await Expect(link).ToHaveValueAsync("");
        await BrowserLayout.CheckAsync(page, "connection form");
        await dialog.Locator("[data-name]").FillAsync("Store");
        await dialog.Locator("[data-mode=yaml]").ClickAsync();
        var yaml = dialog.Locator("textarea");
        await Expect(yaml).ToBeVisibleAsync();
        var text = await yaml.InputValueAsync();
        Assert.Contains("kind: Connection", text);
        await yaml.FillAsync(text.TrimEnd() + "\n  token: rejected");
        await save.ClickAsync();
        await Expect(dialog.Locator("[role=alert]")).ToContainTextAsync("Invalid Connection");
        await yaml.FillAsync(text.Replace("name: Store", "name: Retail"));
        await save.ClickAsync();
        await Expect(root.Locator("h2")).ToHaveTextAsync("Retail");
        await BrowserLayout.CheckAsync(page, "saved connection");
        await root.Locator("[data-test]").ClickAsync();
        await Expect(dialog.Locator("[data-secret]")).ToHaveAttributeAsync("type", "password");
        await dialog.Locator("[data-cancel]").ClickAsync();

        await root.Locator(".cx-link").ClickAsync();
        await page.Locator("[data-sel='column:0']").First.ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "External trigger" }).ClickAsync();
        await dialog.Locator("[data-state]").FillAsync("Active");
        await dialog.Locator("[data-label]").FillAsync("kugg-pos");
        await page.RouteAsync("**/api/connections/test", route => route.FulfillAsync(new() { Json = new { matches = new[] { "SD-42" } } }));
        await dialog.Locator("[data-preview]").ClickAsync();
        await dialog.Locator("[data-method]").SelectOptionAsync("bearer");
        await dialog.Locator("[data-secret]").FillAsync("fake-preview-token");
        await save.ClickAsync();
        await Expect(dialog.Locator("[role=status]")).ToContainTextAsync("SD-42");
        await Expect(dialog.Locator("[data-secret]")).ToHaveValueAsync("");
        await dialog.Locator("[data-cancel]").ClickAsync();
        await save.ClickAsync();
        await Expect(page.Locator(".cx-settings")).ToContainTextAsync("kugg-pos");
        async Task Publish()
        {
            await Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
            await page.Locator("[data-be=publish]").ClickAsync();
            await LiveChecks.ConfirmDialogAsync(page);
            await Expect(page.Locator("#be-status")).ToContainTextAsync("Published.");
        }
        await Publish();
        await page.Locator("[data-monitor=connections]").ClickAsync();
        await root.Locator("[data-disconnect]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(root.Locator("[role=alert]")).ToContainTextAsync("triggers");
        await root.Locator("[data-tab=triggers]").ClickAsync();
        await root.Locator(".cx-row").Filter(new() { HasText = "kugg-pos" }).ClickAsync();
        var remove = page.Locator(".be-card").Filter(new() { HasText = "kugg-pos" }).Locator("[title='Remove trigger']");
        await remove.ClickAsync();
        await page.Locator("dialog[open] [value=no]").ClickAsync();
        await remove.ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Publish();
        await page.Locator("[data-monitor=connections]").ClickAsync();
        await root.Locator("[data-disconnect]").ClickAsync();
        await page.Locator("dialog[open] [value=no]").ClickAsync();
        await root.Locator("[data-disconnect]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(add).ToBeVisibleAsync();
        await page.ReloadAsync();
        await Expect(add).ToBeVisibleAsync();
    }
}
