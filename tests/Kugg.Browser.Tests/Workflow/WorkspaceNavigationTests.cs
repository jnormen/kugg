using System.Net;
using System.Text.RegularExpressions;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class WorkspaceNavigationTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(390, "Jobs")]
    [InlineData(1440, "Boards")]
    public async Task WorkspaceShortcutsUseTheLabelColourAndOpenTheirDestination(int width, string destination)
    {
        await using var context = await browser.NewContextAsync(width, dark: width > 400);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/");
        var shortcut = page.Locator(".ws-shortcuts").GetByRole(AriaRole.Link, new() { Name = destination, Exact = true }).First;
        var icon = shortcut.Locator("svg[aria-hidden=true]");
        await Expect(icon).ToBeInViewportAsync();
        Assert.True(await shortcut.EvaluateAsync<bool>("""
            link => {
                const color = getComputedStyle(link).color
                const shapes = [...link.querySelectorAll('svg *')].filter(s => s instanceof SVGGeometryElement)
                return shapes.length > 0 && shapes.every(shape => {
                    const {fill, stroke} = getComputedStyle(shape)
                    return [fill, stroke].includes(color) && [fill, stroke].every(p => p === 'none' || p === color)
                })
            }
            """));
        await icon.ClickAsync();
        var menu = page.Locator("#factory-rail").GetByRole(AriaRole.Link, new() { Name = destination, Exact = true });
        await Expect(menu.Locator("svg")).ToBeVisibleAsync();
        await Expect(page).ToHaveURLAsync(new Regex("#view-" + destination.ToLowerInvariant() + "$"));
    }

    [Theory]
    [InlineData("[data-edit-board]", "#be-canvas .lane")]
    [InlineData("[data-monitor=skills]", ".lib-item")]
    [InlineData("[data-monitor=memory]", ".lib-browser")]
    public async Task LateSettingsResponseCannotReplaceTheNextView(string destination, string expected)
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");
        await Expect(page.Locator("[data-edit-board]")).ToBeVisibleAsync();

        // Hold a real settings refresh across navigation, regardless of board polling cadence.
        await page.EvaluateAsync("""
            async () => {
                const read = workspaceList, list = await read()
                const gate = Promise.withResolvers()
                workspaceList = () => gate.promise
                const refresh = renderWorkspaces()
                window.finishRefresh = async () => {
                    workspaceList = read
                    gate.resolve(list)
                    await refresh
                }
            }
            """);
        await page.Locator(destination).ClickAsync();
        await Expect(page.Locator(expected).First).ToBeVisibleAsync();
        Assert.True(await page.EvaluateAsync<bool>("async selector => { await finishRefresh(); return !!document.querySelector(selector) }", expected));
    }

    [Fact]
    public async Task EditorCanRemoveAnInstructionFromADraftAndDiscardTheRemoval()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-editor?board=dark-factory");
        var file = page.Locator("#be-form label").Filter(new() { HasText = "Board instructions" }).Locator("select");
        var remove = page.GetByRole(AriaRole.Button, new() { Name = "Delete instruction file" });
        await Expect(file).ToHaveValueAsync("./instructions.md");
        await file.SelectOptionAsync("+new");
        await remove.ClickAsync();
        await page.GetByRole(AriaRole.Alertdialog).GetByText("Keep file").ClickAsync();
        await Expect(file).ToHaveValueAsync("./instructions/board-instructions.md");
        await Expect(page.Locator("#be-status")).ToContainTextAsync("Draft saved");
        var discard = page.Locator("[data-be=discard]");
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.RouteAsync("**/api/board-editor/save", async route =>
        {
            var response = await route.FetchAsync();
            saving.SetResult();
            await release.Task;
            await route.FulfillAsync(new() { Response = response });
        });
        try
        {
            await remove.ClickAsync();
            await LiveChecks.ConfirmDialogAsync(page);
            await Expect(file).ToHaveValueAsync("");
            await Expect(remove).ToHaveCountAsync(0);
            await saving.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            await Expect(discard).ToBeVisibleAsync();
            await Expect(discard).ToBeDisabledAsync();
        }
        finally { release.SetResult(); }
        await discard.ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(file).ToHaveValueAsync("./instructions.md");
    }

    [Fact]
    public async Task CardDeletionRejectsStaleConfirmationAndPreservesItsFilesAndNumber()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var id = workspace.Source.Id;
        var created = await workspace.StartAsync(id, "Pick pears", tool: null, model: null);
        Assert.Equal(HttpStatusCode.Accepted, created.Status);
        var card = Assert.Single((await workspace.BoardAsync(workspace.Source.WorkspaceId)).Jobs).Job;
        var stale = await workspace.PostAsync("/api/workspace/delete-card",
            new { workspace = id, job = card.Id, name = card.Id, updated = card.Updated.AddMinutes(-1) });
        Assert.Equal(HttpStatusCode.Conflict, stale.Status);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-jobs");
        await page.Locator(".job-row .monitor-open-job").ClickAsync();
        await page.Locator("#board .card .open-btn").ClickAsync();
        var button = page.Locator("[data-delete-card]");
        await button.ClickAsync();
        var dialog = page.GetByRole(AriaRole.Alertdialog);
        await dialog.GetByText("Keep card").ClickAsync();
        await button.ClickAsync();
        await dialog.GetByRole(AriaRole.Textbox).FillAsync(card.Id);
        await dialog.GetByText("Delete card", new() { Exact = true }).ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(page.Locator("#board .card")).ToHaveCountAsync(0);
        Assert.Empty((await workspace.BoardAsync(workspace.Source.WorkspaceId)).Jobs);
        Assert.Contains(Directory.EnumerateFiles(Path.Combine(workspace.Home, "cards"), "feature.md", SearchOption.AllDirectories),
            path => File.ReadAllText(path) == "Pick pears");
        var next = await workspace.StartAsync(id, "Pick pears", tool: null, model: null);
        Assert.Equal(HttpStatusCode.Accepted, next.Status);
        Assert.NotEqual(created.Text, next.Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("bug-factory")]
    [InlineData("ux-factory")]
    [InlineData("github-factory")]
    public async Task BoardDeletionRequiresThePublishedNameAndPreservesTheNeighbour(string? templateId)
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        const string id = "demo-workspace/orchard";
        const string name = "Spring harvest";
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        if (templateId == null)
        {
            var creation = await workspace.PostAsync("/api/board-editor/create", new
            {
                repository = workspace.Source.RepositoryId, id = "orchard", name, template = false
            });
            Assert.Equal(HttpStatusCode.OK, creation.Status);
        }
        else
        {
            await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-editor");
            await page.Locator("[data-be=new]").ClickAsync();
            var form = page.Locator("dialog[open]");
            await form.Locator("[name=name]").FillAsync(name);
            await form.Locator("[name=id]").FillAsync("orchard");
            if (templateId == "github-factory")
            {
                await page.SetViewportSizeAsync(390, 844);
                Assert.Contains("GitHub Factory", await form.InnerTextAsync());
                Assert.Contains("personal runner", await form.InnerTextAsync());
                Assert.True(await form.EvaluateAsync<bool>("el => el.scrollWidth <= el.clientWidth"));
            }
            await form.Locator($"[name=from][value='{templateId}']").CheckAsync();
            await form.Locator("[type=submit]").ClickAsync();
            await Expect(page.Locator("#be-form h2")).ToContainTextAsync(name);
            var expected = templateId switch
            {
                "bug-factory" => "diagnose",
                "github-factory" => "pr",
                _ => "present"
            };
            await Expect(page.Locator($"#be-canvas [data-sel='step:{expected}']").First).ToBeAttachedAsync();
        }
        var folder = workspace.Folder("orchard");
        Assert.Equal(HttpStatusCode.Conflict, (await workspace.PostAsync("/api/board-editor/delete", new { id, name = "orchard" })).Status);
        Assert.True(File.Exists(Path.Combine(folder, "board.yaml")));
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");
        await page.Locator($"[data-edit-board='{id}']").ClickAsync();
        await page.Locator("[data-be=delete]").ClickAsync();
        var dialog = page.GetByRole(AriaRole.Alertdialog);
        await Expect(dialog).ToContainTextAsync(name);
        await dialog.GetByText("Keep board").ClickAsync();
        await page.Locator("[data-monitor=workspaces]").ClickAsync();
        await page.SetViewportSizeAsync(390, 844);
        await page.Locator($"[data-delete-board='{id}']").ClickAsync();
        var input = dialog.GetByRole(AriaRole.Textbox);
        var confirm = dialog.GetByRole(AriaRole.Button, new() { Name = "Delete board" });
        await input.FillAsync("orchard");
        await Expect(confirm).ToBeDisabledAsync();
        await input.FillAsync(name);
        await confirm.ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-edit-board]")).ToHaveCountAsync(1);
        await Expect(page.Locator("[data-edit-board]")).ToHaveAttributeAsync("data-edit-board", workspace.Source.Id);
        Assert.False(Directory.Exists(folder));
        await page.ReloadAsync();
        await Expect(page.Locator("[data-edit-board]")).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task WorkspaceCanRemoveABrokenBoardByItsDisplayedKey()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        const string id = "demo-workspace/orchard";
        const string name = "Spring harvest";
        var creation = await workspace.PostAsync("/api/board-editor/create", new
        {
            repository = workspace.Source.RepositoryId, id = "orchard", name, template = false
        });
        Assert.Equal(HttpStatusCode.OK, creation.Status);
        var folder = workspace.Folder("orchard");
        File.WriteAllText(Path.Combine(folder, "board.yaml"), "[");
        Assert.Equal(HttpStatusCode.Conflict, (await workspace.PostAsync("/api/board-editor/delete", new { id, name })).Status);
        await using var context = await browser.NewContextAsync(width: 390);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");
        var remove = page.GetByRole(AriaRole.Button, new() { Name = "Delete board orchard", Exact = true });
        await remove.ClickAsync();
        var dialog = page.GetByRole(AriaRole.Alertdialog);
        await dialog.GetByText("Keep board").ClickAsync();
        Assert.True(Directory.Exists(folder));
        await remove.ClickAsync();
        var input = dialog.GetByRole(AriaRole.Textbox);
        var confirm = dialog.GetByRole(AriaRole.Button, new() { Name = "Delete board" });
        await input.FillAsync(name);
        await Expect(confirm).ToBeDisabledAsync();
        await input.FillAsync("orchard");
        await confirm.ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-edit-board]")).ToHaveCountAsync(1);
        await Expect(page.Locator("[data-edit-board]")).ToHaveAttributeAsync("data-edit-board", workspace.Source.Id);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task WorkspaceListRequiresTheCurrentExactNameBeforeDeletingOnlyThatWorkspace()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        const string name = "Tea & Coffee";
        var creation = await workspace.PostAsync("/api/workspaces/create", new { name, empty = true });
        Assert.Equal(HttpStatusCode.OK, creation.Status);
        using var created = System.Text.Json.JsonDocument.Parse(creation.Text);
        var id = created.RootElement.GetProperty("id").GetString();
        var delete = $"/api/workspaces/{id}/delete";
        Assert.Equal(HttpStatusCode.BadRequest, (await workspace.PostAsync(delete, new { })).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await workspace.PostAsync(delete, new { name = "tea & coffee" })).Status);

        await using var context = await browser.NewContextAsync(width: 390);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/");
        var row = page.Locator($"[data-workspace='{id}']");
        var button = row.GetByRole(AriaRole.Button, new() { Name = "Delete workspace " + name });
        await button.ClickAsync();
        var dialog = page.GetByRole(AriaRole.Alertdialog);
        var input = dialog.GetByRole(AriaRole.Textbox);
        var confirm = dialog.GetByRole(AriaRole.Button, new() { Name = "Delete workspace" });
        await Expect(input).ToBeFocusedAsync();
        await Expect(confirm).ToBeDisabledAsync();
        await input.FillAsync(name);
        await Expect(confirm).ToBeEnabledAsync();
        await input.FillAsync(name + " ");
        await Expect(confirm).ToBeDisabledAsync();
        await input.PressAsync("Enter");
        await Expect(dialog).ToBeVisibleAsync();
        await input.PressAsync("Escape");
        await Expect(row).ToBeVisibleAsync();
        await button.ClickAsync();
        await Expect(input).ToHaveValueAsync("");
        await input.FillAsync(name);
        var rename = await workspace.PostAsync("/api/workspaces/rename", new { workspace = id, name = "Bakery" });
        Assert.Equal(HttpStatusCode.OK, rename.Status);
        await confirm.ClickAsync();
        await Expect(dialog.GetByRole(AriaRole.Alert)).ToContainTextAsync("does not match");
        await dialog.GetByText("Keep workspace").ClickAsync();
        await page.ReloadAsync();
        await row.Locator("[data-ws-delete]").ClickAsync();
        await input.FillAsync("Bakery");
        await confirm.ClickAsync();
        await Expect(row).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-workspace=demo-workspace]")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task SameBoardKeyInTwoWorkspacesKeepsJobsAndSettingsSeparate()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var created = await workspace.PostAsync("/api/workspaces/create", new { name = "Review team" });
        Assert.Equal(HttpStatusCode.OK, created.Status);
        const string reviewBoard = "review-team/dark-factory";
        foreach (var (board, request) in new[] { (workspace.Source.Id, "Original task"), (reviewBoard, "Review task") })
        {
            var result = await workspace.PostAsync("/api/workspace/run", new { workspace = board, request });
            Assert.Equal(HttpStatusCode.Accepted, result.Status);
        }

        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.AddInitScriptAsync("localStorage.setItem('factory.repo','team:demo-workspace')");
        await page.GotoAsync(workspace.Url + "/");
        await Expect(page.Locator(".ws-summary")).ToHaveCountAsync(2);
        await Expect(page.Locator("[data-workspace=review-team] .ws-counts")).ToContainTextAsync("1 needs you");
        await BrowserLayout.CheckAsync(page, "workspace index", allSizes: true);
        await page.RouteAsync("**/api/workspaces/move", route => route.FulfillAsync(new() { Status = 409, Body = "Order changed" }));
        var first = page.Locator(".ws-summary").First;
        var workspaceId = await first.GetAttributeAsync("data-workspace");
        await first.Locator(".ws-open").PressAsync("Alt+ArrowDown");
        await Expect(first.Locator("[role=status]")).ToContainTextAsync("Order changed");
        Assert.Equal(workspaceId, await first.GetAttributeAsync("data-workspace"));
        await Expect(first.Locator(".ws-open")).ToBeFocusedAsync();
        await page.Locator("[data-workspace=review-team] .ws-open").ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex(@"\?workspace=review-team#view-jobs$"));
        await Expect(page.Locator("#repo")).ToHaveCountAsync(0);
        await Expect(page.Locator(".job-row")).ToHaveCountAsync(1);
        await Expect(page.Locator(".job-row")).ToContainTextAsync("Review task");
        await Expect(page.Locator("#composer select[name=board]")).ToHaveValueAsync(reviewBoard);
        await Expect(page.Locator("#job-destination")).ToContainTextAsync("Review team");
        await Expect(page.Locator("#job-destination")).ToContainTextAsync("Intake");
        await Expect(page.Locator("#composer [name=repository]")).ToContainTextAsync("From your CLI");
        await Expect(page.Locator("#rail-slide")).ToHaveAttributeAsync("aria-expanded", "true");
        await page.Locator("#rail-slide").ClickAsync();
        await Expect(page.Locator("#rail-slide")).ToHaveAttributeAsync("aria-expanded", "false");
        await page.Locator("#rail-slide").ClickAsync();
        await Expect(page.Locator("#rail-slide")).ToHaveAttributeAsync("aria-expanded", "true");
        await page.Locator("[data-monitor=boards]").ClickAsync();
        await Expect(page.Locator("#board .card")).ToHaveCountAsync(1);
        await Expect(page.Locator("#board .card")).ToHaveAttributeAsync("data-repo", reviewBoard);
        await page.Locator("[data-monitor=insights]").ClickAsync();
        var map = await page.RunAndWaitForResponseAsync(
            () => page.Locator("[data-insights-tab=signals]").ClickAsync(),
            response => new Uri(response.Url).AbsolutePath == "/guide/map");
        Assert.True(map.Ok);
        Assert.Equal(reviewBoard, System.Web.HttpUtility.ParseQueryString(new Uri(map.Url).Query)["id"]);
        await Expect(page.Locator("#workspace")).ToBeHiddenAsync();
        await Expect(page.Locator("#monitor-body select")).ToHaveCountAsync(0);
        await Expect(page.Locator(".signal-stage ul")).ToHaveCountAsync(1);
        await page.Locator(".rail-foot [data-settings]").ClickAsync();
        await Expect(page.Locator("[data-edit-board]")).ToHaveAttributeAsync("data-edit-board", reviewBoard);
        await Expect(page.Locator("#monitor-body")).Not.ToContainTextAsync("Smoke repository");
        await page.Locator("[data-edit-board]").ClickAsync();
        await Expect(page.Locator("#be-canvas .lane").First).ToBeVisibleAsync();
        await Expect(page.Locator(".be-board-list")).ToBeHiddenAsync();
        await Expect(page.Locator("[data-open-board]")).ToHaveAttributeAsync("data-open-board", reviewBoard);
        await page.Locator(".rail-foot .guide-link").ClickAsync();
        await Expect(page.Locator("button[data-board='review-team/dark-factory']")).ToHaveCountAsync(1);
        await Expect(page.Locator("button[data-board='demo-workspace/dark-factory']")).ToHaveCountAsync(0);
        await page.Locator(".dashboard-link").ClickAsync();
        await Expect(page.Locator("#workspace-name")).ToHaveTextAsync("Review team");
        await page.Locator(".workspace-path a").ClickAsync();
        await page.Locator("[data-workspace=demo-workspace] .ws-open").ClickAsync();
        await page.ReloadAsync();
        await Expect(page.Locator(".job-row")).ToHaveCountAsync(1);
        await Expect(page.Locator(".job-row")).ToContainTextAsync("Original task");
        await Expect(page.Locator("#composer select[name=board]")).ToHaveValueAsync(workspace.Source.Id);
        await Expect(page.Locator("#rail-slide")).ToHaveAttributeAsync("aria-expanded", "true");
        await page.Locator("#rail-slide").ClickAsync();
        await Expect(page.Locator("#rail-slide")).ToHaveAttributeAsync("aria-expanded", "false");
        await page.GotoAsync(workspace.Url + "/?workspace=missing#view-jobs");
        await Expect(page.Locator(".ws-summary")).ToHaveCountAsync(2);
        await Expect(page.Locator(".job-row")).ToHaveCountAsync(0);
    }
}
