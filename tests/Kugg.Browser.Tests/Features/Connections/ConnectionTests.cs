using Kugg.Domain.Cards;

using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Connections;

public sealed class ConnectionTests(BrowserFixture browser)
{
    [Fact]
    public async Task WorkspaceAvoidsAnOccupiedPortBeforeReadingBoards()
    {
        var occupied = new Uri(browser.Url).Port;
        await using var workspace = await WorkflowWorkspace.CreateAsync(firstPort: occupied);
        Assert.NotEqual(occupied, new Uri(workspace.Url).Port);
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task CreateFromAColumnWithoutLeavingTheDraft(int width)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width, width > 400);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-editor");
        await page.Locator("[data-sel='column:1']").First.ClickAsync();
        var add = page.Locator("[data-new-trigger]");
        var dialog = page.Locator(".cx-dialog[open]").Last;
        var choose = dialog.Locator("[data-issue-trigger]");
        var submit = dialog.Locator("[type=submit]");
        await add.ClickAsync();
        await BrowserLayout.CheckAsync(page, "trigger types");
        await dialog.Locator("[data-cancel]").ClickAsync();
        await Expect(page.Locator("#be-status")).ToContainTextAsync("No changes");
        await add.ClickAsync();
        await choose.ClickAsync();
        await choose.ClickAsync();
        await dialog.Locator("[data-provider]").SelectOptionAsync("azure-devops");
        await dialog.Locator("[data-name]").FillAsync("Garden");
        await dialog.Locator("[data-org]").FillAsync("garden");
        await dialog.Locator("[data-project]").FillAsync("Greenhouse");
        await submit.ClickAsync();
        await Expect(dialog.Locator("[data-connection]")).ToHaveValueAsync("garden");
        await dialog.Locator("[data-cancel]").ClickAsync();
        await add.ClickAsync();
        await choose.ClickAsync();
        await Expect(dialog.Locator("[data-connection]")).ToHaveValueAsync("garden");
        await dialog.Locator("[data-name]").FillAsync("Plant orders");
        await submit.ClickAsync();
        var source = page.GetByRole(AriaRole.Checkbox, new() { Name = "Plant orders" });
        await Expect(source).ToBeCheckedAsync();
        await Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
        await BrowserLayout.CheckAsync(page, "column trigger checklist");
        await page.ReloadAsync();
        await page.Locator("[data-sel='column:1']").First.ClickAsync();
        await Expect(source).ToBeCheckedAsync();
        await page.Locator("[data-sel='column:2']").First.ClickAsync();
        await Expect(source).Not.ToBeCheckedAsync();
        await source.ClickAsync();
        await page.Locator("dialog[open] [value=no]").ClickAsync();
        await Expect(source).Not.ToBeCheckedAsync();
        await source.ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(source).ToBeCheckedAsync();
        await page.Locator("[data-sel='column:1']").First.ClickAsync();
        await Expect(source).Not.ToBeCheckedAsync();
        await page.Locator("[data-sel='column:2']").First.ClickAsync();
        await source.ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(source).Not.ToBeCheckedAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Manage Plant orders" }).ClickAsync();
        await Expect(page.Locator("#cx-view h2")).ToHaveTextAsync("Plant orders");
        await Expect(page.Locator("#cx-view")).ToContainTextAsync("Unlinked");
        await page.Locator("[data-delete-trigger]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(page.Locator("#cx-view .cx-list button")).ToHaveCountAsync(2);
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    [Trait("Category", "Smoke")]
    public async Task BuiltInTriggersWorkWithoutConnections(int width)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width, width > 400);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-triggers");
        await Expect(page.Locator("#factory-links [data-monitor=triggers]")).ToHaveAttributeAsync("aria-current", "page");
        await Expect(page.Locator("#monitor-title")).ToHaveTextAsync("Triggers");
        await Expect(page.Locator("#monitor-controls .handbook-help")).ToHaveAttributeAsync("href", "/guide?scope=demo-workspace#manage-workspace-triggers");
        await Expect(page.Locator("#workspace")).ToBeHiddenAsync();
        var root = page.Locator("#cx-view");
        await Expect(root.Locator(".cx-list button")).ToHaveCountAsync(2);
        await Expect(root.Locator("h2")).ToHaveTextAsync("Dashboard");
        await Expect(root.Locator(".cx-row")).ToContainTextAsync("Orchestrator");
        await root.Locator(".cx-list button").Filter(new() { HasText = "CLI / MCP" }).ClickAsync();
        await Expect(root.Locator("h2")).ToHaveTextAsync("CLI / MCP");
        await Expect(root.Locator("[data-delete-trigger],[data-edit]")).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-cx-add]")).ToHaveCountAsync(0);
        await BrowserLayout.CheckAsync(page, "built-in triggers");
        await page.Locator("[data-add-trigger]").ClickAsync();
        await Expect(page.Locator(".cx-types button:disabled")).ToHaveCountAsync(2);
        await page.Locator("[data-issue-trigger]").ClickAsync();
        await Expect(page.Locator(".cx-dialog")).ToContainTextAsync("needs a project");
        await page.Locator("[data-cancel]").ClickAsync();
        await page.Locator("[data-monitor=connections]").ClickAsync();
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
        await page.Locator("[data-cx-add]").ClickAsync();
        await page.Locator(".cx-dialog [data-provider]").SelectOptionAsync(provider);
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
        await Expect(page.Locator("[data-cx-add]")).ToBeVisibleAsync();
    }

    /// <summary>The page shows the fields the provider asks for, and says what Kugg does by itself.</summary>
    [Theory]
    [InlineData(1440, "jira")]
    [InlineData(390, "azure-devops")]
    public async Task SignInAndSeeTheTriggerBeingChecked(int width, string provider)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width, width > 400);
        var page = await context.NewPageAsync();
        var dialog = page.Locator(".cx-dialog[open]").Last;
        var root = page.Locator("#cx-view");
        var spec = provider == "jira" ? "project: SD\n  cloudId: aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa\n" : "project: Store\n  organization: garden\n";
        async Task SaveAsync(string action, string yaml)
        {
            var reply = await ws.PostAsync("/api/connections/" + action, new { workspace = "demo-workspace", yaml });
            Assert.True(reply.Status == System.Net.HttpStatusCode.OK, reply.Text);
        }
        await SaveAsync("save", $"kind: Connection\nid: garden\nspec:\n  name: Garden\n  provider: {provider}\n  {spec}");
        await SaveAsync("trigger-save", "kind: Trigger\nid: harvest\nspec:\n  name: Harvest\n  event: issue-matched\n  connection: garden\n  interval: 5m\n");

        // The provider is outside this test: answer the sign-in here and show the page a signed-in connection.
        var signedIn = false;
        string? sent = null;
        await page.RouteAsync("**/api/connections/sign-in", route => { sent = route.Request.PostData; signedIn = true; return route.FulfillAsync(new() { Json = new { signedIn } }); });
        await page.RouteAsync("**/api/connections/sign-out", route => { signedIn = false; return route.FulfillAsync(new() { Json = new { signedIn } }); });
        await page.RouteAsync("**/api/connections/list", async route =>
        {
            var response = await route.FetchAsync();
            var body = System.Text.Json.Nodes.JsonNode.Parse(await response.TextAsync())!;
            body["connections"]![0]!["signedIn"] = signedIn;
            body["connections"]![0]!["account"] = signedIn && provider == "jira" ? "pear@example.com" : null;
            body["usages"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse("""{"board":"dark-factory","name":"Dark Factory","column":"Intake","source":"trigger","triggerId":"harvest","draft":false,"removed":false}"""));
            if (signedIn) body["checks"]!["harvest"] = System.Text.Json.Nodes.JsonNode.Parse("""{"at":"2027-01-02T12:00:00+00:00","matches":2,"error":null}""");
            await route.FulfillAsync(new() { Response = response, Body = body.ToJsonString() });
        });
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-connections");
        await Expect(root.Locator("[data-sign-in-state]")).ToContainTextAsync("Not signed in");
        await root.Locator("[data-sign-in]").ClickAsync();
        await dialog.Locator("[data-cancel]").ClickAsync();
        await root.Locator("[data-sign-in]").ClickAsync();
        var account = dialog.Locator("[data-client]");
        if (provider == "jira")
        {
            await Expect(account).ToContainTextAsync("Email");
            await account.Locator("input").FillAsync("pear@example.com");
        }
        else await Expect(account).ToBeHiddenAsync();
        await dialog.Locator("[data-secret]").FillAsync("fake-token");
        await BrowserLayout.CheckAsync(page, "sign in");
        await dialog.Locator("[type=submit]").ClickAsync();
        await Expect(root.Locator("[data-sign-in-state]")).ToContainTextAsync(provider == "jira" ? "Signed in as pear@example.com" : "Signed in.");
        Assert.Contains(provider == "jira" ? "\"method\":\"api-token\"" : "\"method\":\"pat\"", sent);
        Assert.Contains("fake-token", sent);
        await BrowserLayout.CheckAsync(page, "signed in");
        await page.Locator("[data-monitor=triggers]").ClickAsync();
        await root.Locator(".cx-list button").Filter(new() { HasText = "Harvest" }).ClickAsync();
        await Expect(root.Locator(".cx-panel > small").First).ToContainTextAsync("Checks every 5m");
        await Expect(root.Locator(".cx-facts")).ToContainTextAsync("2 matches");
        await BrowserLayout.CheckAsync(page, "checked trigger");
        await page.Locator("[data-monitor=connections]").ClickAsync();
        await root.Locator("[data-sign-out]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(root.Locator("[data-sign-in]")).ToBeVisibleAsync();
        await page.Locator("[data-monitor=triggers]").ClickAsync();
        await root.Locator(".cx-list button").Filter(new() { HasText = "Harvest" }).ClickAsync();
        await Expect(root.Locator(".cx-panel > small").First).ToContainTextAsync("Sign-in needed");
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
        var add = page.Locator("[data-cx-add]");
        await Expect(root.Locator("[data-provider]")).ToHaveCountAsync(0);
        await Expect(add).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page, "connection providers");
        await add.ClickAsync();
        await dialog.Locator("[data-cancel]").ClickAsync();
        await add.ClickAsync();
        await dialog.Locator("[data-provider]").SelectOptionAsync(provider);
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
        await dialog.Locator("[data-issue-trigger]").ClickAsync();
        await BrowserLayout.CheckAsync(page, "trigger editor");
        await dialog.Locator("[data-cancel]").ClickAsync();
        await addTrigger.ClickAsync();
        await dialog.Locator("[data-issue-trigger]").ClickAsync();
        await Expect(dialog.Locator("[data-board],[data-column],[data-repo]")).ToHaveCountAsync(0);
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
        await page.RouteAsync("**/api/connections/test", route => route.FulfillAsync(new() { Json = new { matches = new[] { "SD-42" }, tags = new Dictionary<string, string[]> { ["SD-42"] = ["Payments"] } } }));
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
        Assert.DoesNotContain("repository:", triggerYaml);
        await yaml.FillAsync(triggerYaml.TrimEnd() + "\n  repository: forbidden");
        await save.ClickAsync();
        await Expect(dialog.Locator("[role=alert]")).ToContainTextAsync("repository");
        await yaml.FillAsync(triggerYaml.Replace("5m", "15m"));
        await dialog.Locator("[data-mode=form]").ClickAsync();
        await Expect(dialog.Locator("[data-interval]")).ToHaveValueAsync("15m");
        await save.ClickAsync();
        await Expect(root).ToContainTextAsync("15m");
        await root.Locator("[data-link-column]").ClickAsync();
        await Expect(dialog.Locator("[data-column-choice] option").First).ToBeAttachedAsync();
        await dialog.Locator("[data-cancel]").ClickAsync();
        await Expect(root).ToContainTextAsync("Unlinked");
        await root.Locator("[data-link-column]").ClickAsync();
        await save.ClickAsync();
        var linkTrigger = page.GetByRole(AriaRole.Checkbox, new() { Name = "POS Bugs", Exact = true });
        await Expect(linkTrigger).ToBeFocusedAsync();
        await Expect(linkTrigger).Not.ToBeCheckedAsync();
        await linkTrigger.CheckAsync();
        await Expect(linkTrigger).ToBeCheckedAsync();
        var triggers = page.Locator("[data-monitor=triggers]");
        await triggers.ClickAsync();
        await Expect(root.Locator(".cx-row")).ToContainTextAsync("Draft");
        await Expect(root.Locator("[data-receive]")).ToHaveCountAsync(0);
        var delete = root.Locator("[data-delete-trigger]");
        await delete.ClickAsync();
        var refusal = page.GetByRole(AriaRole.Alertdialog);
        await refusal.Locator("[value=yes]").ClickAsync();
        await Expect(refusal.Locator("[role=alert]")).ToContainTextAsync("draft");
        await refusal.Locator("[value=no]").ClickAsync();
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
        await LiveChecks.RefusedDialogAsync(page, "triggers");
        await page.Locator("[data-monitor=triggers]").ClickAsync();
        await Expect(page.Locator("[data-cx-add]")).ToHaveCountAsync(0);
        await Expect(root.Locator(".cx-row")).ToContainTextAsync("Published");
        var command = root.Locator("[data-receive]");
        Assert.Equal(1, await command.CountAsync());
        await Expect(command).ToContainTextAsync("kugg receive demo-workspace ");
        await Expect(command).ToContainTextAsync("--trigger pos-bugs");
        await Expect(command).Not.ToContainTextAsync("--accept");
        await BrowserLayout.CheckAsync(page, "external trigger");
        await root.Locator("[data-preview]").ClickAsync();
        await dialog.Locator("[data-method]").SelectOptionAsync("bearer");
        await dialog.Locator("[data-secret]").FillAsync("fake-preview-token");
        await save.ClickAsync();
        await Expect(dialog.Locator("[role=status]")).ToContainTextAsync("SD-42");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Draft job for SD-42" }).ClickAsync();
        var request = page.Locator("#job-request");
        await Expect(request).ToHaveValueAsync("SD-42: ");
        async Task<string?> ReferenceAsync() => await page.EvaluateAsync<string?>("() => draftedReference(document.getElementById('composer'))");
        Assert.Equal("SD-42", await ReferenceAsync());
        Assert.Equal("[\"Payments\"]", await page.Locator("#composer").GetAttributeAsync("data-tags"));
        await request.FillAsync("Something else");
        Assert.Null(await ReferenceAsync());
        await request.FillAsync("");
        await Expect(page.Locator("#composer")).Not.ToContainTextAsync("fake-preview-token");
        await triggers.ClickAsync();
        await root.Locator(".cx-list button").Filter(new() { HasText = "POS Bugs" }).ClickAsync();
        await root.Locator(".cx-row").ClickAsync();
        await linkTrigger.ClickAsync();
        await page.Locator("dialog[open] [value=no]").ClickAsync();
        await Expect(linkTrigger).ToBeCheckedAsync();
        await linkTrigger.ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await triggers.ClickAsync();
        await Expect(root.Locator(".cx-row")).ToContainTextAsync("Removed in draft");
        await delete.ClickAsync();
        var confirmation = page.GetByRole(AriaRole.Alertdialog);
        await confirmation.Locator("[value=yes]").ClickAsync();
        await Expect(confirmation.Locator("[role=alert]")).ToContainTextAsync("draft");
        await confirmation.Locator("[value=no]").ClickAsync();
        await root.Locator(".cx-row").ClickAsync();
        await Publish();
        await triggers.ClickAsync();
        await Expect(root).ToContainTextAsync("Unlinked");
        await delete.ClickAsync();
        await page.Locator("dialog[open] [value=no]").ClickAsync();
        await delete.ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(root.Locator("h2")).ToHaveTextAsync("Dashboard");
        await page.Locator("[data-monitor=connections]").ClickAsync();
        await root.Locator("[data-disconnect]").ClickAsync();
        await page.Locator("dialog[open] [value=no]").ClickAsync();
        await root.Locator("[data-disconnect]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(root).ToContainTextAsync("No connections yet");
        await page.ReloadAsync();
        await Expect(root).ToContainTextAsync("No connections yet");
    }
}
