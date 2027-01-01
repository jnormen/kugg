using System.Text.RegularExpressions;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.WorkspaceFolders;

/// <summary>Settings > Overview: the workspace with its boards and repositories.</summary>
public sealed class WorkspaceOverviewTests(BrowserFixture browser)
{
    private const string Address = "example.test/team/greeting";

    [Theory]
    [InlineData(1440)]
    [InlineData(1024)]
    [InlineData(390)]
    public async Task Map_ShowsHowJobsMoveAndOpensTheBoards(int width)
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        var sut = page.Locator(".wp-node");

        // Act
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");

        // Assert: every board is there, and each link stands for a route of a board.
        await Expect(sut).ToHaveCountAsync(4);
        await Expect(page.Locator(".wp-wire")).ToHaveCountAsync(5);
        await Expect(page.Locator(".wp-node[aria-label^='Orchestrator, hands over to']")).ToHaveCountAsync(1);
        Assert.True(await page.Locator(".wp-map").EvaluateAsync<bool>("map => map.scrollWidth <= map.clientWidth"));
        await BrowserLayout.CheckAsync(page, "workspace overview");
        if (width == 390) await page.SetViewportSizeAsync(width, 1300);
        await BrowserLayout.ShotAsync(page, $"overview-workspace-{width}");

        // Act and assert: a board opens from the map, and its connections lead on.
        await sut.Filter(new() { HasText = "Bug Factory" }).ClickAsync();
        await Expect(page.Locator(".wp-top h2")).ToHaveTextAsync("Bug Factory");
        await Expect(page.Locator(".wp-top h2")).ToBeFocusedAsync();
        await Expect(page.Locator(".wp-links dd").First).ToContainTextAsync("Orchestrator");
        await BrowserLayout.CheckAsync(page, "board overview");
        await BrowserLayout.ShotAsync(page, $"overview-board-{width}");
        await page.Locator(".wp-links dd").Nth(1).Locator("a").ClickAsync();
        await Expect(page.Locator(".wp-top h2")).ToHaveTextAsync("Dark Factory");
        await Expect(page.Locator(".wp-links dd").Nth(1)).ToContainTextAsync("Jobs finish here.");
        await page.GoBackAsync();
        await Expect(page.Locator(".wp-top h2")).ToHaveTextAsync("Bug Factory");
        await page.Locator(width == 390 ? ".wp-back" : "[data-pick=':']").ClickAsync();
        await Expect(sut).ToHaveCountAsync(4);
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(1024)]
    [InlineData(390)]
    public async Task Map_KeepsManyBoardsApartAlsoWhenALinkLeadsBack(int width)
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.RouteAsync(new Regex("/api/boards"), async route =>
        {
            var response = await route.FetchAsync();
            var body = System.Text.Json.Nodes.JsonNode.Parse(await response.TextAsync())!;
            var boards = body["repos"]!.AsArray();
            var links = new Dictionary<string, string[]>
            {
                ["orchestrator"] = ["ux-factory", "bug-factory", "dark-factory", "security", "experience"], ["ux-factory"] = ["dark-factory"],
                ["bug-factory"] = ["dark-factory"], ["dark-factory"] = ["release", "docs", "bug-factory"], ["security"] = ["dark-factory"],
                ["experience"] = ["dark-factory"], ["incidents"] = ["bug-factory"],
            };
            foreach (var (id, name) in new[] { ("security", "Security Review"), ("release", "Release Factory"), ("experience", "Customer Experience and Accessibility"),
                ("docs", "Docs"), ("incidents", "Incident Factory"), ("research", "Night Research") })
            {
                var copy = boards[0]!.DeepClone();
                (copy["id"], copy["workspaceId"], copy["workspaceName"]) = ("demo-workspace/" + id, id, name);
                boards.Add(copy);
            }
            foreach (var board in boards)
                board!["handoffs"] = new System.Text.Json.Nodes.JsonArray([.. links.GetValueOrDefault((string)board["workspaceId"]!, []).Select(to => System.Text.Json.Nodes.JsonValue.Create(to))]);
            await route.FulfillAsync(new() { Response = response, Body = body.ToJsonString() });
        });

        // Act
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");
        var sut = page.Locator(".wp-node");

        // Assert
        await Expect(sut).ToHaveCountAsync(10);
        await Expect(page.Locator(".wp-wire")).ToHaveCountAsync(13);
        await Expect(page.Locator(".wp-wire.back")).ToHaveCountAsync(1);
        Assert.True(await page.Locator(".wp-map").EvaluateAsync<bool>("""
            map => {
                const edge = map.getBoundingClientRect(), boxes = [...map.querySelectorAll('.wp-node')].map(node => node.getBoundingClientRect())
                return boxes.every((a, i) => a.left >= edge.left && a.right <= edge.right && a.top >= edge.top && a.bottom <= edge.bottom
                    && boxes.every((b, j) => i === j || a.right <= b.left || b.right <= a.left || a.bottom <= b.top || b.bottom <= a.top))
            }
            """));
        await BrowserLayout.CheckAsync(page, "workspace with ten boards");
        if (width == 390) await page.SetViewportSizeAsync(width, 1900);
        await BrowserLayout.ShotAsync(page, $"overview-ten-{width}");
    }

    [Theory]
    [InlineData(ReducedMotion.NoPreference, "Pause animation", "Play animation")]
    [InlineData(ReducedMotion.Reduce, "Play animation", "Pause animation")]
    public async Task Map_CanBePausedAndStandsStillForReducedMotion(ReducedMotion preference, string before, string after)
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.EmulateMediaAsync(new() { ReducedMotion = preference });
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");
        var sut = page.Locator(".wp-pause");
        async Task<bool> StillAsync() => await page.Locator(".wp-map > svg").EvaluateAsync<bool>("svg => svg.animationsPaused()");
        await Expect(sut).ToHaveAccessibleNameAsync(before);
        Assert.Equal(preference == ReducedMotion.Reduce, await StillAsync());

        // Act
        await sut.ClickAsync();

        // Assert
        await Expect(sut).ToHaveAccessibleNameAsync(after);
        Assert.Equal(preference != ReducedMotion.Reduce, await StillAsync());
    }

    [Fact]
    public async Task IgnoreFile_IsSavedToABranchFromThePage()
    {
        // Arrange: the server's own computer has a checkout of a repository with an origin.
        await using var workspace = await WorkflowWorkspace.CreateAsync(alreadyLinked: true, prepareHome: home =>
        {
            var git = Directory.CreateDirectory(Path.Combine(home, "..", "Smoke repository", ".git"));
            var origin = new Uri(Path.GetFullPath(Path.Combine(home, "..", "origin.git"))).AbsoluteUri;
            File.WriteAllText(Path.Combine(git.FullName, "config"),
                $"[remote \"origin\"]\n\turl = https://{Address}\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n[url \"{origin}\"]\n\tinsteadOf = https://{Address}\n");
        });
        await workspace.GitAsync("clone", "-q", "--bare", ".", Path.Combine("..", "origin.git"));
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");
        await page.Locator("[data-pick^='repo:']").ClickAsync();
        var sut = page.GetByRole(AriaRole.Textbox, new() { Name = ".gitignore" });
        var save = page.GetByRole(AriaRole.Button, new() { Name = "Save to a branch" });
        await Expect(sut).ToBeVisibleAsync(new() { Timeout = 20_000 });
        await Expect(save).ToBeDisabledAsync();

        // Act: the text survives a look at another page, then it is saved.
        await sut.FillAsync("local/\nsecrets.json");
        await page.Locator("[data-pick='board:dark-factory']").ClickAsync();
        await Expect(page.Locator("[data-pick='board:dark-factory']")).ToBeFocusedAsync();
        await page.Locator("[data-pick^='repo:']").ClickAsync();
        await Expect(sut).ToHaveValueAsync("local/\nsecrets.json");
        await save.ClickAsync();

        // Assert
        var branch = page.Locator(".wp-save code");
        await Expect(branch).ToHaveTextAsync(new Regex("^kugg/ignore-file-"), new() { Timeout = 20_000 });
        await Expect(save).ToBeDisabledAsync();
        await workspace.GitAsync("fetch", "-q", "origin");
        Assert.Equal("local/\nsecrets.json\n", await workspace.GitAsync("show", $"origin/{await branch.InnerTextAsync()}:.gitignore"));
        Assert.DoesNotContain(".gitignore", await workspace.GitAsync("status", "--porcelain"));
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task IgnoreFile_ShowsWhatWentWrongAndKeepsTheText(int width)
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync(alreadyLinked: true);
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        var asked = 0;
        await page.RouteAsync("**/api/workspaces/ignore-file", route => ++asked switch
        {
            1 => route.FulfillAsync(new() { Status = 409, Body = "No computer with this repository is connected." }),
            2 => route.FulfillAsync(new() { ContentType = "application/json", Body = """{"base":"main","version":"1","text":"node_modules/\ndist/\n*.log\n\n# Secrets\n.env\n.env.*\n!.env.example\n"}""" }),
            3 => route.FulfillAsync(new() { Status = 409, Body = "The computer did not answer in time. Try again in a moment." }),
            _ => route.FulfillAsync(new() { ContentType = "application/json", Body = """{"base":"main","branch":"kugg/ignore-file-1a2b3c4d","link":"https://github.com/acme/api/compare/main...kugg/ignore-file-1a2b3c4d?expand=1"}""" }),
        });
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");
        await page.Locator("[data-pick^='repo:']").ClickAsync();
        await Expect(page.Locator("[data-ignore] [role=alert]")).ToContainTextAsync("No computer");
        await BrowserLayout.CheckAsync(page, "ignore file without a computer");
        await page.GetByRole(AriaRole.Button, new() { Name = "Try again" }).ClickAsync();
        var sut = page.GetByRole(AriaRole.Textbox, new() { Name = ".gitignore" });
        var status = page.Locator(".wp-save [role=status]");
        await Expect(status).ToHaveTextAsync("Counts when it is merged to main.");
        await BrowserLayout.CheckAsync(page, "ignore file");
        if (width == 390) await page.SetViewportSizeAsync(width, 1300);
        await BrowserLayout.ShotAsync(page, $"overview-repository-{width}");

        // Act: the first save is refused, the second succeeds.
        await sut.FillAsync("local/");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save to a branch" }).ClickAsync();
        await Expect(status).ToContainTextAsync("did not answer in time");
        await Expect(sut).ToHaveValueAsync("local/");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save to a branch" }).ClickAsync();

        // Assert
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Create the pull request" })).ToHaveAttributeAsync("href", new Regex("^https://github.com/acme/api/compare/"));
        await BrowserLayout.CheckAsync(page, "saved ignore file");
        await BrowserLayout.ShotAsync(page, $"overview-repository-saved-{width}");
    }

    [Fact]
    public async Task IgnoreFile_ContinuesAfterItsOwnMergeAndStopsForSomeoneElsesChange()
    {
        // Arrange: main has what was saved here, then somebody else changes it.
        await using var workspace = await WorkflowWorkspace.CreateAsync(alreadyLinked: true);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        string[] answers =
        [
            """{"base":"main","version":"1","text":"a\n"}""",
            """412{"base":"main","version":"2","text":"a\n","problem":"changed"}""",
            """{"base":"main","branch":"kugg/ignore-file-1"}""",
            """412{"base":"main","version":"3","text":"theirs\n","problem":".gitignore has changed on main since you opened it."}""",
            """{"base":"main","version":"3","text":"theirs\n"}""",
        ];
        List<string> asked = [];
        await page.RouteAsync("**/api/workspaces/ignore-file", route =>
        {
            asked.Add(route.Request.PostData!);
            var answer = answers[asked.Count - 1];
            var refused = answer.StartsWith("412", StringComparison.Ordinal);
            return route.FulfillAsync(new() { Status = refused ? 412 : 200, ContentType = "application/json", Body = refused ? answer[3..] : answer });
        });
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");
        await page.Locator("[data-pick^='repo:']").ClickAsync();
        var sut = page.GetByRole(AriaRole.Textbox, new() { Name = ".gitignore" });
        var save = page.GetByRole(AriaRole.Button, new() { Name = "Save to a branch" });

        // Act: the first save goes on by itself. The text also survives another settings page.
        await sut.FillAsync("a\nb");
        await page.Locator("#settings-tabs [data-monitor=editor]").ClickAsync();
        await Expect(page.Locator("#be-canvas .lane").First).ToBeVisibleAsync();
        await page.GoBackAsync();
        await Expect(sut).ToHaveValueAsync("a\nb");
        await save.ClickAsync();
        await Expect(page.Locator(".wp-save code")).ToHaveTextAsync("kugg/ignore-file-1");
        await sut.FillAsync("a\nb\nc");
        await save.ClickAsync();

        // Assert
        await Expect(page.Locator(".wp-save [role=status]")).ToContainTextAsync("has changed on main");
        await Expect(sut).ToHaveValueAsync("a\nb\nc");
        await BrowserLayout.CheckAsync(page, "changed ignore file", allSizes: true);
        await BrowserLayout.ShotAsync(page, "overview-repository-changed");
        Assert.Contains("\"version\":\"2\"", asked[2]);
        await page.GetByRole(AriaRole.Button, new() { Name = "Open the new version" }).ClickAsync();
        await Expect(sut).ToHaveValueAsync("theirs\n");
        Assert.Equal(answers.Length, asked.Count);
    }

    [Fact]
    public async Task IgnoreFile_ShowsTheSaveThatEndedWhileAnotherItemWasOpen()
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync(alreadyLinked: true);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var release = new TaskCompletionSource();
        await page.RouteAsync("**/api/workspaces/ignore-file", async route =>
        {
            var saving = route.Request.PostData!.Contains("\"text\"", StringComparison.Ordinal);
            if (saving) await release.Task;
            await route.FulfillAsync(new() { ContentType = "application/json", Body = saving ? """{"base":"main","branch":"kugg/ignore-file-1"}""" : """{"base":"main","text":""}""" });
        });
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");
        await page.Locator("[data-pick^='repo:']").ClickAsync();
        var sut = page.GetByRole(AriaRole.Textbox, new() { Name = ".gitignore" });
        await sut.FillAsync("local/");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save to a branch" }).ClickAsync();

        // Act
        await page.Locator("[data-pick=':']").ClickAsync();
        await page.Locator("[data-pick^='repo:']").ClickAsync();
        await Expect(sut).Not.ToBeEditableAsync();
        release.SetResult();

        // Assert
        await Expect(page.Locator(".wp-save code")).ToHaveTextAsync("kugg/ignore-file-1");
        await Expect(sut).ToBeEditableAsync();
        await Expect(sut).ToHaveValueAsync("local/");
    }

    [Fact]
    public async Task ALinkPressedWhileTheWorkspacesAreReadAgain_StillOpens()
    {
        // Arrange: the list is read again and comes back with another name while the link is held down.
        await using var workspace = await WorkflowWorkspace.CreateAsync(alreadyLinked: true);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");
        var sut = page.Locator("[data-pick^='repo:']");
        await Expect(page.Locator("[data-pick^='board:']")).ToBeVisibleAsync();
        var asked = new TaskCompletionSource();
        var answer = new TaskCompletionSource();
        await page.RouteAsync("**/api/workspaces", async route =>
        {
            await using var response = await route.FetchAsync();
            var body = (await response.TextAsync()).Replace("Demo Workspace", "Renamed Workspace", StringComparison.Ordinal);
            asked.TrySetResult();
            await answer.Task;
            await route.FulfillAsync(new() { Response = response, Body = body });
        });
        await page.EvaluateAsync("() => { renderWorkspaces(true) }");
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        // Act
        await sut.HoverAsync();
        await page.Mouse.DownAsync();
        answer.SetResult();
        await page.WaitForTimeoutAsync(400);
        await page.Mouse.UpAsync();

        // Assert
        await Expect(sut).ToHaveAttributeAsync("aria-current", "page");
        await Expect(page.Locator("[data-pick=':']")).ToContainTextAsync("Renamed Workspace");
    }
}
