using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class ConnectionTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task WorkspaceTriggersStartWithAConnectionAndNoBoardSelection(int width)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width, width > 400);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-triggers");
        await Expect(page.Locator("#factory-links [data-monitor=triggers]")).ToHaveAttributeAsync("aria-current", "page");
        await Expect(page.Locator("#monitor-title")).ToHaveTextAsync("Triggers");
        await Expect(page.Locator("#monitor-controls .handbook-help")).ToHaveAttributeAsync("href", "/guide?scope=demo-workspace#manage-workspace-triggers");
        await Expect(page.Locator("#workspace")).ToBeHiddenAsync();
        await Expect(page.Locator("#cx-view")).ToContainTextAsync("First connect a project");
        await BrowserLayout.CheckAsync(page, "empty workspace triggers");
        await page.Locator("#monitor-controls [href='#view-connections']").ClickAsync();
        await Expect(page.Locator("[data-cx-add]")).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData(1440, "jira")]
    [InlineData(390, "azure-devops")]
    public async Task SwitchViewsWhileAddingAnIncompleteConnection(int width, string provider)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width, width > 400);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-connections");
        await page.Locator($"#cx-view [data-provider='{provider}']").ClickAsync();
        var dialog = page.Locator(".cx-dialog[open]");
        var form = dialog.Locator("[data-mode=form]");
        var code = dialog.Locator("[data-mode=yaml]");
        var yaml = dialog.Locator("textarea");
        var name = dialog.Locator("[data-name]");
        var error = dialog.Locator("[role=alert]");

        await code.ClickAsync();
        await Expect(yaml).ToBeVisibleAsync();
        await form.ClickAsync();
        await Expect(name).ToBeVisibleAsync();
        await Expect(error).ToBeEmptyAsync();
        await Expect(dialog.Locator("[data-provider]")).ToHaveValueAsync(provider);

        await name.FillAsync("Store");
        await Expect(dialog.Locator("[data-id]")).ToHaveValueAsync("store");
        await code.ClickAsync();
        await Expect(yaml).ToBeVisibleAsync();
        Assert.Contains("name: Store", await yaml.InputValueAsync());
        var draft = $"kind: Connection\nid: custom\nspec:\n  name: Retail\n  provider: {provider}\n  project:\n";
        await yaml.FillAsync(draft + "  token: rejected\n");
        await form.ClickAsync();
        await Expect(error).ToContainTextAsync("Invalid Connection");
        await Expect(yaml).ToBeVisibleAsync();
        await yaml.FillAsync(draft);
        await form.ClickAsync();
        await Expect(name).ToHaveValueAsync("Retail");
        await Expect(dialog.Locator("[data-project]")).ToHaveValueAsync("");
        await name.FillAsync("Another name");
        await Expect(dialog.Locator("[data-id]")).ToHaveValueAsync("custom");
        await dialog.Locator("[type=submit]").ClickAsync();
        await Expect(error).ToContainTextAsync(provider == "jira" ? "Cloud ID" : "organization");
        await dialog.Locator("[data-cancel]").ClickAsync();
        await page.ReloadAsync();
        await Expect(page.Locator("#cx-view [data-provider]").First).ToBeVisibleAsync();
    }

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
        var addTrigger = page.Locator("[data-add-trigger]");
        await addTrigger.ClickAsync();
        await BrowserLayout.CheckAsync(page, "trigger editor");
        await dialog.Locator("[data-cancel]").ClickAsync();
        await addTrigger.ClickAsync();
        await Expect(dialog.Locator("[data-board],[data-column]")).ToHaveCountAsync(0);
        await dialog.Locator("[data-mode=yaml]").ClickAsync();
        await Expect(yaml).ToBeVisibleAsync();
        await dialog.Locator("[data-mode=form]").ClickAsync();
        await dialog.Locator("[data-name]").FillAsync("POS Bugs");
        await dialog.Locator("[data-interval]").FillAsync("0m");
        await save.ClickAsync();
        await Expect(dialog.Locator("[role=alert]")).ToContainTextAsync("interval");
        await dialog.Locator("[data-interval]").FillAsync("5m");
        await dialog.Locator("[data-issue-type]").FillAsync("Bug");
        await Expect(dialog.Locator("[data-connection]")).ToHaveValueAsync("store");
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
        await Expect(root.Locator("h2")).ToHaveTextAsync("POS Bugs");
        await Expect(root).ToContainTextAsync("Unlinked");
        await Expect(root).ToContainTextAsync("trigger-pos-bugs.yaml");
        await BrowserLayout.CheckAsync(page, "unlinked trigger");
        await root.Locator("[data-yaml]").ClickAsync();
        await Expect(yaml).ToBeVisibleAsync();
        var triggerYaml = await yaml.InputValueAsync();
        Assert.Contains("kind: Trigger", triggerYaml);
        Assert.Contains("issueType: Bug", triggerYaml);
        Assert.DoesNotContain("board:", triggerYaml);
        await yaml.FillAsync(triggerYaml.Replace("5m", "15m"));
        await dialog.Locator("[data-mode=form]").ClickAsync();
        await Expect(dialog.Locator("[data-interval]")).ToHaveValueAsync("15m");
        await save.ClickAsync();
        await Expect(root).ToContainTextAsync("15m");
        await root.Locator(".cx-link").ClickAsync();
        await page.Locator("[data-sel='column:0']").First.ClickAsync();
        var linkTrigger = page.GetByRole(AriaRole.Button, new() { Name = "Link trigger", Exact = true });
        await linkTrigger.ClickAsync();
        await Expect(dialog.Locator("[data-link-trigger]")).ToHaveValueAsync("pos-bugs");
        await dialog.Locator("[data-cancel]").ClickAsync();
        await linkTrigger.ClickAsync();
        await save.ClickAsync();
        await Expect(page.Locator("#be-form")).ToContainTextAsync("pos-bugs");
        await linkTrigger.ClickAsync();
        await Expect(dialog.Locator("[data-summary]")).ToContainTextAsync("All triggers are linked");
        await Expect(save).ToBeDisabledAsync();
        await dialog.Locator("[data-cancel]").ClickAsync();
        var triggers = page.Locator("[data-monitor=triggers]");
        await triggers.ClickAsync();
        await Expect(root.Locator(".cx-row")).ToContainTextAsync("Draft");
        var delete = root.Locator("[data-delete-trigger]");
        await delete.ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(root.Locator("[role=alert]")).ToContainTextAsync("draft");
        await root.Locator(".cx-row").ClickAsync();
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
        await page.Locator("[data-monitor=triggers]").ClickAsync();
        await Expect(page.Locator("[data-cx-add]")).ToHaveCountAsync(0);
        await Expect(root.Locator(".cx-row")).ToContainTextAsync("Published");
        await Expect(root).ToContainTextAsync("Preview only");
        await BrowserLayout.CheckAsync(page, "external trigger");
        await root.Locator(".cx-row").ClickAsync();
        var remove = page.Locator(".be-card").Filter(new() { HasText = "pos-bugs" }).Locator("[title='Remove trigger']");
        await remove.ClickAsync();
        await page.Locator("dialog[open] [value=no]").ClickAsync();
        await remove.ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await triggers.ClickAsync();
        await Expect(root.Locator(".cx-row")).ToContainTextAsync("Removed in draft");
        await delete.ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(root.Locator("[role=alert]")).ToContainTextAsync("draft");
        await root.Locator(".cx-row").ClickAsync();
        await Publish();
        await triggers.ClickAsync();
        await Expect(root).ToContainTextAsync("Unlinked");
        await delete.ClickAsync();
        await page.Locator("dialog[open] [value=no]").ClickAsync();
        await delete.ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(root).ToContainTextAsync("Which items");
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
