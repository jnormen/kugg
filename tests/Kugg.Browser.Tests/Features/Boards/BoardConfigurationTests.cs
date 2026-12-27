using Microsoft.Playwright;
using Kugg.Domain.Cards;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Boards;

// Editor-only cases run serially in this class. Each owns a board and browser context.
// Whole-workspace and live-run checks below still get their own server.
public sealed class BoardConfigurationTests(BrowserFixture browser, BoardConfigurationTests.EditorServer server)
    : IClassFixture<BoardConfigurationTests.EditorServer>
{
    public sealed class EditorServer : IAsyncDisposable
    {
        private readonly Lazy<Task<WorkflowWorkspace>> _workspace = new(() => WorkflowWorkspace.CreateAsync());
        internal Task<WorkflowWorkspace> Workspace => _workspace.Value;
        public async ValueTask DisposeAsync()
        {
            if (_workspace.IsValueCreated && _workspace.Value.IsCompletedSuccessfully)
                await (await _workspace.Value).DisposeAsync();
        }
    }

    private static string NewBoard() => "orchard-" + Guid.NewGuid().ToString("N")[..8];

    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task EditStepPreservesBranchPolicyAndKeepsRoutesHelpBesideTheHeading(int width)
    {
        var workspace = await server.Workspace;
        var key = NewBoard();
        var folder = await workspace.TransferBoardAsync(key, "done", "Accept the harvest?");
        var manifest = Path.Combine(folder, "board.yaml");
        File.AppendAllText(manifest, "\nsyncCheckoutOn: done\nmaxCostUsd: 5\n");
        var step = Path.Combine(folder, "steps", "act.yaml");
        string[] policy = ["publication: origin", "exclusiveTarget: true", "retainBranch: false"];
        File.AppendAllLines(step, policy);
        var board = (await workspace.BoardAsync(key)).Id;
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?board=" + Uri.EscapeDataString(board) + "#view-editor");
        var form = page.Locator("#be-form");
        await Expect(form.GetByLabel("Name", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(form).Not.ToContainTextAsync("Sync personal checkout");
        await Expect(form).Not.ToContainTextAsync("Additional successful states");
        await Expect(form).Not.ToContainTextAsync("How a change reaches jobs");
        await Expect(form).Not.ToContainTextAsync("Enable cost limit");
        await Expect(form).Not.ToContainTextAsync("Cost limit (USD)");
        await form.GetByLabel("Name", new() { Exact = true }).FillAsync("Harvest");
        await Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
        var select = page.Locator("#be-canvas [data-sel='step:act']").First;
        await select.ClickAsync();
        var name = form.GetByLabel("Name", new() { Exact = true }).First;
        await name.FillAsync("Gather fruit");
        await Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
        await page.Locator("[data-be=publish]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(page.Locator("#be-status")).ToContainTextAsync("Published.");
        foreach (var line in policy) Assert.Contains(line, File.ReadAllText(step));
        Assert.DoesNotContain("syncCheckoutOn", File.ReadAllText(manifest));
        Assert.DoesNotContain("maxCostUsd", File.ReadAllText(manifest));
        await page.ReloadAsync();
        await select.ClickAsync();
        await Expect(name).ToHaveValueAsync("Gather fruit");
        foreach (var label in new[] { "Branch publication", "Queue by target branch", "Keep published branch" })
            await Expect(form.GetByLabel(label)).ToHaveCountAsync(0);
        var help = form.Locator("h3 a[href$='#route-and-approval-fields']");
        await Expect(help).ToBeVisibleAsync();
        Assert.True(await help.EvaluateAsync<bool>("""
            link => {
                const text = document.createRange()
                text.selectNodeContents(link.parentElement.firstChild)
                const title = text.getBoundingClientRect(), icon = link.getBoundingClientRect()
                return icon.left >= title.right && icon.top < title.bottom && title.top < icon.bottom
            }
            """));
        await name.FillAsync("Unpublished changes");
        await help.ScrollIntoViewIfNeededAsync();
        await help.FocusAsync();
        var inspector = page.Locator("#be-inspector");
        var scroll = await inspector.EvaluateAsync<double>("panel => panel.scrollTop");
        var guide = await context.RunAndWaitForPageAsync(() => width == 390 ? help.TapAsync() : help.PressAsync("Enter"));
        await Expect(guide.Locator("#route-and-approval-fields")).ToBeInViewportAsync();
        await guide.CloseAsync();
        await Expect(name).ToHaveValueAsync("Unpublished changes");
        Assert.Equal(scroll, await inspector.EvaluateAsync<double>("panel => panel.scrollTop"));
    }

    [Theory]
    [InlineData("skill: harvest", "harvest", false)]
    [InlineData("instructions: ./skills/harvest/SKILL.md", "harvest", false)]
    [InlineData("skill: harvest", "fruit/harvest", false)]
    [InlineData("skill: harvest", "harvest", true)]
    public async Task MemberDefaultsMatchThePrimarySkill(string assignment, string skillId, bool competingName)
    {
        var workspace = await server.Workspace;
        var key = NewBoard();
        var folder = await workspace.TransferBoardAsync(key, "done", "Accept the harvest?");
        void WriteSkill(string id, string access, string model)
        {
            var skill = Directory.CreateDirectory(Path.Combine(folder, "skills", id));
            File.WriteAllText(Path.Combine(skill.FullName, "SKILL.md"), $"---\naccess: {access}\nmodel: {model}\n---\nGather fruit.\n");
        }
        WriteSkill(skillId, "read-only", "pear");
        if (competingName) WriteSkill("fruit/harvest", "write", "plum");
        var step = Path.Combine(folder, "steps", "act.yaml");
        File.WriteAllText(step, File.ReadAllText(step).Replace("skill: code", assignment));
        var board = (await workspace.BoardAsync(key)).Id;
        var map = await workspace.MapAsync(("id", board));
        var member = map["steps"]![0]!["agents"]![0]!;
        Assert.Equal("read-only", member["access"]!.GetValue<string>());
        Assert.Empty(member["models"]!.AsArray());

        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?board=" + Uri.EscapeDataString(board) + "#view-editor");
        await page.Locator("[data-sel='step:act']").ClickAsync();
        await page.Locator("#be-form .be-agent-options > summary").ClickAsync();
        var form = page.Locator("#be-form .be-card").First;
        await Expect(form.GetByLabel("Access").Locator("option:checked")).ToHaveTextAsync("default from skill (read-only)");
        await page.Locator("#be-form .agentrow").First.ClickAsync();
        form = page.Locator("#be-form .be-agents");
        if (assignment == "skill: harvest")
        {
            var choice = form.Locator("select").First;
            await Expect(choice).ToHaveValueAsync("harvest");
            await Expect(choice.Locator("option:checked")).Not.ToContainTextAsync("not found");
        }
        await Expect(form.GetByLabel("Model", new() { Exact = true })).ToHaveValueAsync("");
        await form.GetByLabel("Agent name").FillAsync("Picker");
        await form.GetByRole(AriaRole.Button, new() { Name = "Save changes" }).ClickAsync();
        await Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
        await page.Locator("[data-be=publish]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(page.Locator("#be-status")).ToContainTextAsync("Published.");
        var yaml = File.ReadAllText(step);
        Assert.Contains("Picker", yaml);
        Assert.Contains(assignment, yaml);
        Assert.DoesNotContain("access:", yaml);
        Assert.DoesNotContain("pear", yaml);
    }

    [Theory]
    [InlineData("publish", false)]
    [InlineData("discard", false)]
    [InlineData("publish", true)]
    [InlineData("discard", true)]
    public async Task DraftCannotBeEditedWhileConfirmedActionIsInFlight(string action, bool navigate)
    {
        var workspace = await server.Workspace;
        var key = NewBoard();
        await workspace.TransferBoardAsync(key, "done", "Accept?");
        var board = (await workspace.BoardAsync(key)).Id;
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?board=" + Uri.EscapeDataString(board) + "#view-editor");
        var name = page.Locator("#be-form").GetByLabel("Name", new() { Exact = true });
        await name.FillAsync("Edited");
        await Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.RouteAsync("**/api/board-editor/" + action, async route =>
        {
            var response = await route.FetchAsync();
            pending.SetResult();
            await release.Task;
            await route.FulfillAsync(new() { Response = response });
        });
        try
        {
            await page.Locator($"[data-be={action}]").ClickAsync();
            var confirm = page.Locator("dialog.confirm[open] [value=yes]");
            await confirm.ClickAsync();
            await pending.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            await Expect(confirm).ToHaveAttributeAsync("aria-busy", "true");
            if (navigate)
            {
                await page.EvaluateAsync("location.hash = '#view-jobs'");
                await Expect(page.Locator("#be-root")).ToHaveCountAsync(0);
                await page.EvaluateAsync("location.hash = '#view-editor'");
                await Expect(name).ToBeVisibleAsync();
            }
            await name.FocusAsync();
            Assert.False(await name.EvaluateAsync<bool>("el => document.activeElement === el"));
        }
        finally { release.SetResult(); }
        await Expect(page.Locator("dialog.confirm")).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-be=discard]")).ToBeHiddenAsync();
        await Expect(name).ToHaveValueAsync(action == "discard" ? key : "Edited");
        await name.FillAsync("New edit");
        await Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
    }

    [Fact]
    public async Task AnotherTabCannotPublishOrDiscardANewerDraft()
    {
        var workspace = await server.Workspace;
        var key = NewBoard();
        var folder = await workspace.TransferBoardAsync(key, "done", "Accept?");
        var board = (await workspace.BoardAsync(key)).Id;
        var url = workspace.Url + "/?board=" + Uri.EscapeDataString(board) + "#view-editor";
        await using var context = await browser.NewContextAsync();
        var first = await context.NewPageAsync();
        var second = await context.NewPageAsync();
        static ILocator Name(IPage page) => page.Locator("#be-form").GetByLabel("Name", new() { Exact = true });
        await first.GotoAsync(url);
        await Name(first).FillAsync("Approved");
        await Expect(first.Locator("#be-status")).ToContainTextAsync("ready to publish");
        await first.Locator("[data-be=publish]").ClickAsync();
        await second.GotoAsync(url);
        await Expect(Name(second)).ToHaveValueAsync("Approved");
        await Name(second).FillAsync("Unreviewed");
        await Expect(second.Locator("#be-status")).ToContainTextAsync("ready to publish");

        await LiveChecks.RefusedDialogAsync(first, "changed");
        await first.Locator("[data-be=discard]").ClickAsync();
        await LiveChecks.RefusedDialogAsync(first, "changed");
        await first.Locator("[data-view=yaml]").ClickAsync();
        var yaml = first.Locator("#be-code-text");
        var local = (await yaml.InputValueAsync()).Replace("Approved", "Local edit");
        Assert.Contains("Local edit", local);
        await yaml.FillAsync(local);
        await yaml.BlurAsync();
        await Expect(first.Locator("#be-status")).ToContainTextAsync("Could not save the draft");
        await Expect(first.Locator("#be-check")).ToContainTextAsync("Copy your changes before reloading");
        await Expect(yaml).ToHaveValueAsync(local);
        await first.Locator("[data-view=board]").ClickAsync();
        var response = await first.RunAndWaitForResponseAsync(() => Name(first).FillAsync("My changes"), "**/api/board-editor/save");
        Assert.Equal(409, response.Status);
        await Expect(Name(first)).ToHaveValueAsync("My changes");
        await second.ReloadAsync();
        await Expect(Name(second)).ToHaveValueAsync("Unreviewed");
        Assert.Contains($"name: {key}", File.ReadAllText(Path.Combine(folder, "board.yaml")));
    }

    [Theory]
    [InlineData("--handbook")]
    [InlineData("--board-editor")]
    public async Task ConfiguredBoardSupportsItsDashboardView(string view)
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        workspace.AddAccessibilityReviewer();
        await workspace.CheckUiAsync(browser, view);
    }

    [Fact]
    public async Task WorkspaceSettingsJobsAndInsightsWorkWithAPausedCard()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var card = await workspace.RunAsync(workspace.Source.Id, "Review the greeting");
        Assert.Equal("needs-human", card.Stage);
        await workspace.CheckUiAsync(browser, "--workspace-overview");
    }
}
