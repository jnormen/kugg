using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.WorkspaceFolders;

public sealed class WorkspaceGuideTests(BrowserFixture browser)
{
    private static async Task<ILocator> Start(IPage page, string url, string name)
    {
        await page.GotoAsync(url);
        await page.Locator("[data-ws-new]").ClickAsync();
        var form = page.Locator("dialog[open]").Last;
        await form.Locator("[name=name]").FillAsync(name);
        if (name == "Store development")
            await BrowserLayout.ShotAsync(page, $"workspace-start-{page.ViewportSize?.Width}");
        await form.GetByText("Guide me", new() { Exact = true }).ClickAsync(new() { Timeout = 6000 });
        return form;
    }

    [Fact]
    public async Task HelpAndCancellationLeaveTheWorkspaceListUntouched()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width: 390);
        var page = await context.NewPageAsync();
        var sut = await Start(page, ws.Url, "Do not create");
        async Task OpenHelp(string section)
        {
            var help = await context.RunAndWaitForPageAsync(() => sut.Locator(".handbook-help").ClickAsync());
            await Expect(help.Locator("#" + section)).ToBeInViewportAsync();
            await help.CloseAsync();
            await Expect(sut).ToBeVisibleAsync();
        }
        await OpenHelp("workspaces-own-the-boards");
        await sut.GetByText("Choose factories").ClickAsync();
        await OpenHelp("templates-and-updates");
        await sut.GetByText("Back", new() { Exact = true }).ClickAsync();
        await sut.GetByText("Back to form").ClickAsync();
        await Expect(sut.Locator("[name=name]")).ToHaveValueAsync("Do not create");
        await sut.Locator("[name=storage]").SelectOptionAsync("open");
        await Expect(sut.Locator("[data-guide=start]")).ToBeHiddenAsync();
        await sut.Locator("[name=storage]").SelectOptionAsync("global");
        await sut.Locator("[name=from]").SelectOptionAsync("#copy");
        await Expect(sut.Locator("[data-guide=start]")).ToBeHiddenAsync();
        await sut.GetByText("Cancel").ClickAsync();
        await Expect(page.Locator("dialog[open]")).ToHaveCountAsync(0);
        Assert.False(Directory.Exists(Path.Combine(ws.Home, "workspaces", "do-not-create")));
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task IndependentBoardsCanBeCreatedAndRenamedWithoutLosingUpdates(int width)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        var sut = await Start(page, ws.Url, "Store development");
        await Expect(sut.Locator("[name=name]")).ToHaveValueAsync("Store development");
        await BrowserLayout.ShotAsync(page, $"workspace-choice-{width}");
        await sut.GetByText("Back to form").ClickAsync();
        await Expect(sut.Locator("[name=name]")).ToHaveValueAsync("Store development");
        await sut.GetByText("Guide me").ClickAsync();
        await sut.GetByText("Choose factories").ClickAsync();
        await sut.GetByText("Choose individual factories").ClickAsync();
        await Expect(sut.GetByText("Review setup")).ToBeDisabledAsync();
        await sut.GetByText("UX Factory", new() { Exact = true }).ClickAsync();
        await sut.GetByText("Bug Factory", new() { Exact = true }).ClickAsync();
        await BrowserLayout.ShotAsync(page, $"workspace-pick-{width}");
        await sut.GetByText("Review setup").ClickAsync();
        await sut.Locator("[name=inherit]").CheckAsync();
        await sut.GetByText("Back", new() { Exact = true }).ClickAsync();
        await Expect(sut.Locator("input[type=checkbox]:checked:visible")).ToHaveCountAsync(2);
        await sut.GetByText("Review setup").ClickAsync();
        await Expect(sut.Locator("[name=inherit]")).ToBeCheckedAsync();
        await BrowserLayout.ShotAsync(page, $"workspace-review-{width}");
        await sut.GetByText("Create workspace").ClickAsync();
        await Expect(sut).ToContainTextAsync("Bug Factory needs a repository");
        await Expect(sut).Not.ToContainTextAsync("UX Factory needs a repository");
        await BrowserLayout.ShotAsync(page, $"workspace-status-{width}");
        await sut.GetByText("Later", new() { Exact = true }).ClickAsync();
        await Expect(page.Locator(".wp-node")).ToHaveCountAsync(2);
        await Expect(page.Locator(".wp-wire")).ToHaveCountAsync(0);
        await page.Locator("[data-ws-rename]").ClickAsync();
        await Expect(sut.Locator("[data-boards] input:checked")).ToHaveCountAsync(2);
        await sut.Locator("[name=name]").FillAsync("Renamed");
        await sut.Locator("[type=submit]").ClickAsync();
        await Expect(page.Locator("dialog[open]")).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await Expect(page.Locator(".wp-top")).ToContainTextAsync("Renamed");
        await page.Locator("[data-ws-rename]").ClickAsync();
        await Expect(sut.Locator("[data-boards] input:checked")).ToHaveCountAsync(2);
        await page.Keyboard.PressAsync("Escape");
        await page.Locator("[data-ws-guide]").ClickAsync();
        await Expect(sut).ToContainTextAsync("Bug Factory needs a repository");
        await BrowserLayout.CheckAsync(page, "Workspace guide");
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task EnterprisePreviewsItsRealHandoffsAndUsesOneIntake(int width)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        var sut = await Start(page, ws.Url, "Delivery");
        await sut.GetByText("Choose factories").ClickAsync();
        await Expect(sut.Locator("[data-summary]")).ToContainTextAsync("Bug Factory");
        await BrowserLayout.ShotAsync(page, $"workspace-set-{width}");
        await sut.GetByText("Review setup").ClickAsync();
        await Expect(sut.Locator("[data-handoffs]")).ToContainTextAsync("Pull request");
        await Expect(sut.Locator("[data-handoffs]")).ToContainTextAsync("Confirm requirements");
        await Expect(sut.Locator("[data-handoffs]")).ToContainTextAsync("Establish the baseline");
        await Expect(sut.Locator("[data-handoffs]")).ToContainTextAsync("Design brief");
        Assert.True(await sut.EvaluateAsync<bool>("el => el.scrollWidth <= el.clientWidth"));
        await BrowserLayout.ShotAsync(page, $"workspace-enterprise-{width}");
        await sut.GetByText("Create workspace").ClickAsync();
        await Expect(sut).ToContainTextAsync("Dark Factory needs a repository");
        await sut.GetByText("Later", new() { Exact = true }).ClickAsync();
        await Expect(page.Locator(".wp-node")).ToHaveCountAsync(4);
        await Expect(page.Locator(".wp-wire")).ToHaveCountAsync(5);
        await page.Locator("#factory-rail").GetByRole(AriaRole.Link, new() { Name = "New job", Exact = true }).ClickAsync();
        await Expect(page.Locator("#composer [name=board]")).ToHaveValueAsync("delivery/orchestrator");
    }

    [Theory]
    [InlineData("Build my own factory", true)]
    [InlineData("Empty workspace", false)]
    public async Task TemplateFreeStartsNeverInstallBoards(string option, bool openBoard)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width: 390);
        var page = await context.NewPageAsync();
        var sut = await Start(page, ws.Url, "Research");
        await sut.GetByText(option, new() { Exact = true }).ClickAsync();
        await sut.GetByText("Create workspace").ClickAsync();
        await Expect(page.Locator("[data-ws-board]")).ToBeVisibleAsync();
        if (!openBoard)
        {
            await Expect(page.Locator("dialog[open]")).ToHaveCountAsync(0);
            await page.Locator("[data-ws-guide]").ClickAsync();
        }
        await Expect(sut.Locator("[name=from]:checked")).ToHaveValueAsync("empty");
        await sut.GetByText("Cancel").ClickAsync();
        await page.ReloadAsync();
        await Expect(page.Locator("[data-ws-board]")).ToBeVisibleAsync();
        await Expect(page.Locator(".wp-node, dialog[open]")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task AFailedCreationCanBeCorrectedAndChecksCanBeRepeatedWithoutStartingAJob()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var sut = await Start(page, ws.Url, "Design");
        await sut.Locator("[name=storage]").SelectOptionAsync("repo");
        await sut.Locator("[name=folder]").FillAsync("relative-path");
        await sut.GetByText("Choose factories").ClickAsync();
        await sut.GetByText("Choose individual factories").ClickAsync();
        await sut.GetByText("UX Factory", new() { Exact = true }).ClickAsync();
        await sut.GetByText("Review setup").ClickAsync();
        await sut.GetByText("Create workspace").ClickAsync();
        await Expect(sut.Locator("[role=status]")).ToContainTextAsync("absolute folder");
        await Expect(sut.Locator("[name=folder]")).ToHaveValueAsync("relative-path");
        await sut.Locator("[name=storage]").SelectOptionAsync("global");
        var status = 503;
        var body = """{"personal":[]}""";
        await page.RouteAsync("**/api/workspaces/design/setup", route =>
            route.FulfillAsync(new() { Status = status, ContentType = "application/json", Body = body }));
        await sut.GetByText("Create workspace").ClickAsync();
        await Expect(sut).ToContainTextAsync("Runner status unknown");
        status = 200;
        await sut.GetByRole(AriaRole.Button, new() { Name = "Check again" }).ClickAsync();
        await Expect(sut).ToContainTextAsync("No personal runner online");
        body = """{"personal":[{"name":"Lab","clis":["codex"],"signedIn":{"codex":false}}]}""";
        await sut.GetByRole(AriaRole.Button, new() { Name = "Check again" }).ClickAsync();
        await Expect(sut).ToContainTextAsync("Codex signed out");
        body = body.Replace("false","true");
        await sut.GetByRole(AriaRole.Button, new() { Name = "Check again" }).ClickAsync();
        await Expect(sut).ToContainTextAsync("Workspace ready");
        await BrowserLayout.ShotAsync(page, "workspace-ready");
        await sut.GetByText("New job", new() { Exact = true }).ClickAsync();
        await Expect(page.Locator("#composer")).ToBeVisibleAsync();
        await Expect(page.Locator("#composer [name=board]")).ToHaveValueAsync("design/ux-factory");
    }

    [Fact]
    public async Task ARepoWorkspaceKeepsBothFactoriesAndOnlyItsOwnCheckout()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        var path = Path.GetFullPath(Path.Combine(ws.Home, "..", "project"));
        await ws.GitAsync("init", "-q", "-b", "main", path);
        path = (await ws.GitAsync("-C", path, "rev-parse", "--show-toplevel")).Trim();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var sut = await Start(page, ws.Url, "Project");
        await sut.Locator("[name=storage]").SelectOptionAsync("repo");
        await sut.Locator("[name=folder]").FillAsync(path);
        await sut.GetByText("Choose factories").ClickAsync();
        await sut.GetByText("Choose individual factories").ClickAsync();
        await sut.GetByText("UX Factory", new() { Exact = true }).ClickAsync();
        await sut.GetByText("Bug Factory", new() { Exact = true }).ClickAsync();
        await sut.GetByText("Review setup").ClickAsync();
        await sut.GetByText("Create workspace").ClickAsync();
        await Expect(sut).ToContainTextAsync("Repository connected");
        await Expect(sut.Locator("[data-guide=repo]")).ToHaveCountAsync(0);
        await sut.Locator("[data-guide=close]").ClickAsync();
        await page.ReloadAsync();
        await Expect(page.Locator(".wp-node")).ToHaveCountAsync(2);
        await Expect(page.Locator("[data-pick^='repo:']")).ToHaveCountAsync(1);
        Assert.True(File.Exists(Path.Combine(path, ".kugg", "workspaces", "project", "workspace.yaml")));
    }

    [Fact]
    public async Task OnlyTheSelectedRunnerCanConfirmItsCheckout()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(runners: true, freshDemo: true);
        await using var context = await browser.NewContextAsync(width: 390);
        var page = await context.NewPageAsync();
        var sut = await Start(page, ws.Url, "Store");
        await sut.GetByText("Choose factories").ClickAsync();
        await sut.GetByText("Review setup").ClickAsync();
        using var runner = new HttpClient();
        foreach (var host in new[] { "Desk", "Laptop" })
        {
            using var request = new StringContent(JsonSerializer.Serialize(new
            {
                home = host + ":/user", clis = new[] { "codex" }, repositories = new[] { "example.org/team/" + host.ToLowerInvariant() },
                harnesses = new { codex = new { models = new[] { "example" }, signedIn = host == "Desk" } },
                protocolVersion = 1, waitSeconds = 0
            }), System.Text.Encoding.UTF8, "application/json");
            using var poll = await runner.PostAsync(ws.Url + "/api/runner/take", request, TestContext.Current.CancellationToken);
            Assert.True(poll.IsSuccessStatusCode, await poll.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
        await sut.GetByText("Create workspace").ClickAsync();
        await sut.GetByText("Add repository", new() { Exact = true }).ClickAsync();
        var picker = sut.Locator("[name=runnerId]");
        await Expect(picker).ToBeVisibleAsync();
        async Task Choose(string host)
        {
            var id = await picker.Locator("option").Filter(new() { HasText = host }).GetAttributeAsync("value");
            await picker.SelectOptionAsync(id!);
        }
        await Choose("Desk");
        await sut.Locator("[name=path]").FillAsync("example.org/team/laptop");
        await sut.Locator("[type=submit]").ClickAsync();
        await Expect(sut.Locator("[role=status]")).ToContainTextAsync("online runner");
        await Choose("Laptop");
        await BrowserLayout.ShotAsync(page, "workspace-runner-390");
        await sut.Locator("[type=submit]").ClickAsync();
        await Expect(sut).ToContainTextAsync("example.org/team/laptop");
        await Expect(sut).ToContainTextAsync("Codex signed in");
        await Expect(sut).ToContainTextAsync("Codex signed out");
        await Expect(sut).Not.ToContainTextAsync("Workspace ready");
        await Expect(sut).ToContainTextAsync("Sign in on a runner with a connected repository");
        await sut.GetByText("Add repository", new() { Exact = true }).ClickAsync();
        await Expect(sut).ToContainTextAsync("Already connected");
        await sut.Locator("[name=location]").SelectOptionAsync("server");
        await Expect(picker).ToBeHiddenAsync();
    }

    [Fact]
    public async Task RepositoriesCanBeConnectedAndRemovedFromTheSameOverview()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var sut = await Start(page, ws.Url, "Repairs");
        await sut.GetByText("Choose factories").ClickAsync();
        await sut.GetByText("Choose individual factories").ClickAsync();
        await sut.GetByText("Bug Factory", new() { Exact = true }).ClickAsync();
        await sut.GetByText("Review setup").ClickAsync();
        await sut.GetByText("Create workspace").ClickAsync();
        await Expect(sut).ToContainTextAsync("Bug Factory needs a repository");
        await sut.GetByText("Add repository", new() { Exact = true }).ClickAsync();
        await sut.GetByText("Cancel").ClickAsync();
        await Expect(sut).ToContainTextAsync("Bug Factory needs a repository");
        foreach (var name in new[] { "catalog", "checkout" })
        {
            var path = Path.Combine(ws.Home, "..", name);
            await ws.GitAsync("init", "-q", "-b", "main", path);
            await sut.GetByText("Add repository", new() { Exact = true }).ClickAsync();
            if (await sut.Locator("[name=location]").CountAsync() > 0)
                await sut.Locator("[name=location]").SelectOptionAsync("server");
            await sut.Locator("[name=path]").FillAsync(Path.GetFullPath(path));
            await sut.Locator("[type=submit]").ClickAsync();
            await Expect(sut).ToContainTextAsync(name);
            await Expect(sut).Not.ToContainTextAsync("needs a repository");
        }
        await sut.Locator("[data-guide=close]").ClickAsync();
        await Expect(page.Locator("dialog[open]")).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-pick^='repo:']")).ToHaveCountAsync(2);
        await page.Locator("[data-pick^='repo:']").First.ClickAsync();
        await page.Locator("[data-repo-remove]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(page.Locator("[data-pick^='repo:']")).ToHaveCountAsync(1);
        Assert.True(Directory.Exists(Path.Combine(ws.Home, "..", "catalog", ".git")));
        Assert.True(Directory.Exists(Path.Combine(ws.Home, "..", "checkout", ".git")));
    }
}
