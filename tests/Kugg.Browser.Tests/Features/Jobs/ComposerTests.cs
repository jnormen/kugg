using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Jobs;

public sealed class ComposerTests(BrowserFixture browser)
{
    [Fact]
    public async Task HomeListsTheModelsFromTheFirstRunnerReportsWithoutStartingAJob()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync(alreadyLinked: true);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-overview");
        var sut = page.Locator("#composer");

        foreach (var (cli, model) in new[] { ("claude", "claude-fable-5-2"), ("codex", "fixture-code"), ("copilot", "fixture-copilot") })
        {
            await sut.Locator($"[data-clis] [data-value={cli}]").ClickAsync(new() { Timeout = 8000 });
            if (cli == "claude")
                await Expect(sut.Locator("[name=model] option")).ToHaveTextAsync(["Default model", "Fable 5.2", "Fable 5.1", "Opus 5.5"]);
            await Expect(sut.Locator($"[name=model] option[value='{model}']")).ToHaveCountAsync(1);
        }
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task Composer_ShowsABoundedWritingSurfaceWithOnlyRelevantControls(int width)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        var form = page.Locator("#composer");
        var box = form.Locator(".composer-box");
        await Expect(box).ToBeVisibleAsync();

        // Act
        var surface = await box.EvaluateAsync<double[]>("""
            el => { const s = getComputedStyle(el), t = el.querySelector('textarea')
              return [parseFloat(s.borderTopWidth), t.getBoundingClientRect().height, s.backgroundColor === getComputedStyle(el.closest('.composer')).backgroundColor ? 0 : 1] }
            """);
        await page.Locator("#monitor-title").FocusAsync();
        await box.ClickAsync(new() { Position = new() { X = 6, Y = 6 } });

        // Assert
        Assert.True(surface[0] >= 1, "the writing surface has a visible edge");
        Assert.True(surface[1] >= (width == 390 ? 88 : 112), $"generous writing area, was {surface[1]}px");
        Assert.Equal(1, surface[2]);
        await Expect(form.Locator("#job-request")).ToBeFocusedAsync();
        await Expect(form.Locator("#job-request")).ToHaveAttributeAsync("placeholder", new System.Text.RegularExpressions.Regex("Describe a change"));
        await Expect(box.Locator("select[name=board]")).ToBeHiddenAsync();
        await Expect(form.Locator(".composer-manage")).ToHaveCountAsync(0);
        await Expect(form.Locator("[name=board]")).Not.ToHaveValueAsync("");
        await Expect(box.Locator("button[type=submit].primary")).ToBeVisibleAsync();
        await Expect(box.Locator("button[type=submit]")).ToHaveAttributeAsync("title", new System.Text.RegularExpressions.Regex("Enter"));
        // Send stands alone at the right edge. Attach files starts the row on the left.
        await box.Locator("[data-clis] button").First.ClickAsync();
        Assert.True(await box.EvaluateAsync<bool>("""
            el => {
              const edge = el.getBoundingClientRect(), place = part => el.querySelector(part).getBoundingClientRect(), send = place('[type=submit]'), clip = place('#job-attach')
              return edge.right - send.right < 14 && clip.left - edge.left < 14 && send.left - clip.right > 40
                && Math.abs(send.top + send.height / 2 - clip.top - clip.height / 2) < 4
            }
            """));
        await BrowserLayout.CheckAsync(page, "composer");
        await BrowserLayout.ShotAsync(page, $"composer-{width}");
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task HomeRefreshesLateModelReportsWithoutResettingTheRequestOrHarness(int width)
    {
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        var ready = false;
        await page.RouteAsync("**/api/boards*", async route =>
        {
            var response = await route.FetchAsync();
            var data = System.Text.Json.Nodes.JsonNode.Parse(await response.TextAsync())!;
            var board = data["repos"]!.AsArray().First(r => (string?)r!["teamId"] == "demo-workspace")!;
            board["repositories"] = System.Text.Json.JsonSerializer.SerializeToNode(new[]
            {
                new { name = "acme/api", identity = "api" }, new { name = "acme/storefront", identity = "store" }
            });
            await route.FulfillAsync(new() { ContentType = "application/json", Body = data.ToJsonString() });
        });
        await page.RouteAsync("**/api/agents?*", r => r.FulfillAsync(new() { Json = new {
            personal = new[] { new { name = "Desk", clis = new[] { "claude", "codex", "copilot" } } } } }));
        await page.RouteAsync("**/api/harnesses", r => r.FulfillAsync(new() { Json = new { harnesses = new[] {
            new { id = "claude", label = "Claude Code", added = true, models = ready ? new[] { "automatic", "claude-opus-5-5", "claude-sonnet-5-5" } : new[] { "automatic" } },
            new { id = "codex", label = "Codex", added = true, models = new[] { "automatic", "code-model" } },
            new { id = "copilot", label = "GitHub Copilot", added = true, models = new[] { "automatic", "claude-fable-5.2", "claude-fable-5.1", "claude-fable-5" } }
        } } }));
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        var sut = page.Locator("#composer");
        var model = sut.Locator("select[name=model]");
        await sut.Locator("[data-value=claude]").ClickAsync();
        await Expect(model.Locator("option")).ToHaveCountAsync(1);
        await sut.Locator("[data-repos] [data-value=api]").ClickAsync();
        await sut.Locator("textarea").FillAsync("Keep this draft");
        ready = true;

        await Expect(model.Locator("option")).ToHaveTextAsync(["Default model", "Opus 5.5", "Sonnet 5.5"]);
        await model.SelectOptionAsync("claude-sonnet-5-5");
        await Expect(sut.Locator("textarea")).ToHaveValueAsync("Keep this draft");
        await Expect(sut.Locator("[name=tool]")).ToHaveValueAsync("claude");
        await Expect(sut.Locator("[name=repository]")).ToHaveValueAsync("api");
        await sut.Locator("[data-value=codex]").ClickAsync();
        await Expect(model.Locator("option")).ToHaveTextAsync(["Default model", "code-model"]);
        await Expect(model).ToHaveValueAsync("");
        await sut.Locator("[data-value=copilot]").ClickAsync();
        await Expect(model.Locator("option")).ToHaveTextAsync(["Default model", "claude-fable-5.2", "claude-fable-5.1", "claude-fable-5"]);
        await model.SelectOptionAsync("claude-fable-5.1");
        await BrowserLayout.CheckAsync(page, "Home with models");
    }

    [Fact]
    public async Task HomeRequiresAnExplicitDestinationWhenTwoBoardsAcceptJobs()
    {
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        var sut = page.Locator("#composer");
        await Expect(sut.Locator("[name=board]")).Not.ToHaveValueAsync("");
        await page.EvaluateAsync("""
            () => {
              const first = repoSources().find(takesDashboardCards)
              data.repos.push({...first,id:'other',workspaceName:'Other team',workspaceId:'other'})
              $('composer').elements.board.value=''
              offerBoards()
            }
            """);

        await Expect(sut.Locator("[type=submit]")).ToBeDisabledAsync();
        await Expect(sut.Locator("select[name=board]")).ToBeHiddenAsync();
        await sut.GetByRole(AriaRole.Button, new() { Name = "Other team" }).ClickAsync();

        await Expect(sut.Locator("[name=board]")).ToHaveValueAsync("other");
        await Expect(sut.Locator("[type=submit]")).ToBeEnabledAsync();
        await BrowserLayout.CheckAsync(page, "Multiple receiving boards");
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task Composer_SendsOnceAndKeepsTheText_When_SubmittedTwiceAndRejected()
    {
        // Arrange
        await using var context = await browser.NewContextAsync(1440);
        var page = await context.NewPageAsync();
        var calls = 0;
        await page.RouteAsync("**/api/workspace/run", async route =>
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(400);
            await route.FulfillAsync(new() { Status = 400, Body = "This board is closed for new cards." });
        });
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        var form = page.Locator("#composer");
        var request = form.Locator("#job-request");
        await Expect(form.Locator("select[name=board]")).ToBeEnabledAsync();
        if (await form.Locator("select[name=board]").InputValueAsync() == "")
            await form.Locator("[data-boards] button").First.ClickAsync();
        var text = "Show the build version on the health page.\n" + new string('x', 3000);

        // Act
        await request.PressAsync("Control+Enter");
        var blankCalls = calls;
        await request.FillAsync(text);
        await request.PressAsync("Control+Enter");
        await request.PressAsync("Control+Enter");
        await Expect(form.Locator("[role=status]")).ToContainTextAsync("closed for new cards");
        var grown = await request.EvaluateAsync<double[]>("t => [t.getBoundingClientRect().height, innerHeight, t.scrollHeight - t.clientHeight]");

        // Assert
        Assert.Equal(0, blankCalls);
        Assert.Equal(1, calls);
        await Expect(request).ToHaveValueAsync(text);
        Assert.True(grown[0] > 140, $"the box grows with long text, was {grown[0]}px");
        Assert.True(grown[0] <= grown[1] * 0.6, "the box stops growing before it takes the page");
        Assert.True(grown[2] > 0, "the rest of a long text scrolls inside the box");
    }

    [Fact]
    public async Task Composer_FillsAStarterAndSendsTheChosenModel_When_TheOwnerPicksAnAddedHarness()
    {
        // Arrange
        await using var context = await browser.NewContextAsync(1440);
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/agents?*", r => r.FulfillAsync(new() { Json = new {
            personal = new[] { new { name = "My laptop", clis = new[] { "claude", "codex", "local-tool" } } } } }));
        await page.RouteAsync("**/api/harnesses", r => r.FulfillAsync(new() { Json = new { harnesses = new object[] {
            new { id = "claude", label = "Claude Code", added = true, models = new[] { "automatic", "claude-fable-5-2", "claude-fable-5-1" }, own = Array.Empty<string>() },
            new { id = "codex", label = "Codex", added = false, models = new[] { "automatic" }, own = Array.Empty<string>() } } } }));
        string? submitted = null;
        await page.RouteAsync("**/api/workspace/run", r => {
            submitted = r.Request.PostData;
            return r.FulfillAsync(new() { Status = 202, Body = "042-sample" });
        });
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        var sut = page.Locator("#composer");
        var board = sut.Locator("select[name=board]");
        await Expect(board).ToBeEnabledAsync();
        if (await board.InputValueAsync() == "")
            await sut.Locator("[data-boards] button").First.ClickAsync();
        var chips = sut.Locator("[data-clis] .chip");
        var starters = sut.Locator("[data-starters]");
        var request = sut.Locator("#job-request");
        await Expect(chips).ToHaveTextAsync(["Claude Code", "local-tool"]);
        await Expect(sut.Locator("[data-model]")).ToBeHiddenAsync();
        await Expect(starters).ToBeVisibleAsync();
        await Expect(starters).ToContainTextAsync("Fix a bug");
        await Expect(starters).ToContainTextAsync("Build a feature");
        Assert.True(await starters.Locator("button").First.EvaluateAsync<bool>("el => el.offsetHeight >= 40"));

        // Act
        await chips.First.ClickAsync();
        await sut.Locator("select[name=model]").SelectOptionAsync(new Microsoft.Playwright.SelectOptionValue { Label = "Fable 5.1" });
        var starter = await starters.Locator("[data-starter]").First.GetAttributeAsync("data-starter") ?? "";
        await starters.Locator("[data-starter]").First.ClickAsync();
        var selected = await request.EvaluateAsync<string>("t => t.value.slice(t.selectionStart, t.selectionEnd)");
        await page.Keyboard.TypeAsync("the total is wrong");
        await sut.Locator("[type=submit]").ClickAsync();

        // Assert
        Assert.Matches(@"^\[[^\]]+\]$", selected);
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("#view-jobs$"));
        await Expect(sut).ToBeHiddenAsync();
        await Expect(request).ToHaveValueAsync("");
        Assert.Contains("\"tool\":\"claude\"", submitted);
        Assert.Contains("\"model\":\"claude-fable-5-1\"", submitted);
        Assert.Contains(starter.Replace(selected, "the total is wrong"), submitted);
        await page.Locator("[data-new-job]").ClickAsync();
        await Expect(starters).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page, "composer starters", allSizes: true);
    }

    [Fact]
    public async Task Starters_InsertAtTheCaretAndKeepTheText_When_TheOwnerHasWritten()
    {
        // Arrange
        await using var context = await browser.NewContextAsync(1440);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        var request = page.Locator("#job-request");
        var starters = page.Locator("[data-starters] [data-starter]");
        await Expect(starters.First).ToBeVisibleAsync();
        var starter = await starters.First.GetAttributeAsync("data-starter") ?? "";
        // WebKit on a Mac undoes simulated typing and the starter in one step. Text set here stays out of the undo history.
        await request.EvaluateAsync("t => { t.focus(); t.value = 'Before\\nAfter'; t.dispatchEvent(new Event('input', {bubbles: true})); t.setSelectionRange(0, 6) }");

        // Act
        await starters.First.ClickAsync();
        var inserted = await request.InputValueAsync();
        var selected = await request.EvaluateAsync<string>("t => t.value.slice(t.selectionStart, t.selectionEnd)");
        var stillVisible = await starters.First.IsVisibleAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+z");

        // Assert
        Assert.Equal("Before\n" + starter + "\nAfter", inserted);
        Assert.Matches(@"^\[[^\]]+\]$", selected);
        Assert.True(stillVisible, "starters stay while the owner writes");
        await Expect(request).ToHaveValueAsync("Before\nAfter");
    }
}
