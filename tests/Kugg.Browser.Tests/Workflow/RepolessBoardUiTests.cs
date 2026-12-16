using System.Text.Json.Nodes;

namespace Kugg.Browser.Tests;

public sealed class RepolessBoardUiTests(BrowserFixture browser)
{
    [Fact]
    public async Task InterruptedCreationKeepsTheRequestForRecovery()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-jobs");
        await page.RouteAsync("**/api/workspace/run", route => route.AbortAsync());
        var composer = page.Locator("#composer");
        await composer.Locator("textarea").FillAsync("Unclaimed discovery question");
        await composer.Locator("[type=submit]").ClickAsync();
        await Assertions.Expect(composer.Locator("[role=status]")).ToContainTextAsync("Check the list");
        await composer.GetByText("Refresh jobs").ClickAsync();
        await Assertions.Expect(composer.Locator("textarea")).ToHaveValueAsync("Unclaimed discovery question");
    }

    [Fact]
    public async Task CreateAndRunRepolessBoardHidesRepositoryPickerAndPassesLayoutChecks()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var consoleErrors = new List<string>();
        var pageErrors = new List<string>();
        var failedRequests = new List<string>();
        page.Console += (_, msg) => { if (msg.Type == "error") consoleErrors.Add(msg.Text); };
        page.PageError += (_, err) => pageErrors.Add(err);
        page.Response += (_, res) => { if (res.Status >= 400) failedRequests.Add($"{res.Status} {res.Url}"); };

        // 1. Open Settings › Boards and wait for the initial board to load before creating a new one.
        await page.GotoAsync(workspace.Url + "/#view-editor");
        await Assertions.Expect(page.Locator("#be-form h2")).ToContainTextAsync("demo-dark-factory");
        var newBoardBtn = page.GetByRole(AriaRole.Button, new() { Name = "New board" });
        await Assertions.Expect(newBoardBtn).ToBeVisibleAsync();
        await newBoardBtn.ClickAsync();

        var dialog = page.Locator("dialog[open]");
        await Assertions.Expect(dialog).ToBeVisibleAsync();
        await dialog.Locator("input[name='name']").FillAsync("Discovery");
        await Assertions.Expect(dialog.GetByLabel("Uses a Git repository")).ToHaveCountAsync(0);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Create board" }).ClickAsync();
        await Assertions.Expect(dialog).ToBeHiddenAsync();
        await Assertions.Expect(page.Locator("#be-form h2")).ToContainTextAsync("Discovery");

        // 2. Only the step has a repository selector.
        await Assertions.Expect(page.Locator("#be-form").GetByLabel("Uses a Git repository")).ToHaveCountAsync(0);
        var work = page.Locator("#be-canvas [data-sel='step:work']");
        await work.ClickAsync();
        var mode = page.Locator("#be-form").GetByRole(AriaRole.Combobox, new() { Name = "Repository" });
        await Assertions.Expect(mode).ToHaveValueAsync("required");
        await Assertions.Expect(mode.Locator("option")).ToHaveCountAsync(3);
        await mode.SelectOptionAsync("none");

        await BrowserLayout.CheckAsync(page, "board editor (repo-less, dark)", allSizes: true);
        await page.Locator("#theme").ClickAsync();
        await BrowserLayout.CheckAsync(page, "board editor (repo-less, light)", allSizes: true);
        await page.Locator("#theme").ClickAsync();

        // 3. Add the Dashboard trigger to the Work column and publish the board so it appears in Jobs.
        await page.Locator("#be-canvas [data-sel='column:0']").ClickAsync();
        var dashboard = page.Locator("#be-form").GetByRole(AriaRole.Checkbox, new() { Name = "Dashboard", Exact = true });
        await Assertions.Expect(dashboard).Not.ToBeCheckedAsync();
        await dashboard.CheckAsync();
        await Assertions.Expect(dashboard).ToBeCheckedAsync();
        var publishBtn = page.Locator("[data-be='publish']");
        await Assertions.Expect(publishBtn).ToBeEnabledAsync();
        await publishBtn.ClickAsync();
        var confirmDialog = page.Locator("dialog[open]");
        await Assertions.Expect(confirmDialog).ToBeVisibleAsync();
        await confirmDialog.GetByRole(AriaRole.Button, new() { Name = "Yes, publish" }).ClickAsync();
        await Assertions.Expect(page.Locator("#be-status")).ToContainTextAsync("Published.");

        // 4. Leave the view for Jobs, then return to Settings › Boards and confirm state persists (AGENTS.md rule 8).
        await page.GetByRole(AriaRole.Link, new() { Name = "Jobs" }).ClickAsync();
        await Assertions.Expect(page.Locator("#composer")).ToBeVisibleAsync();

        await page.GetByRole(AriaRole.Link, new() { Name = "Settings" }).ClickAsync();
        await page.Locator("[data-edit-board='demo-workspace/discovery']").ClickAsync();
        await work.ClickAsync();
        await Assertions.Expect(mode).ToHaveValueAsync("none");

        // 5. Return to Jobs: verify Repository selector is hidden for Discovery and visible for Dark Factory.
        await page.GetByRole(AriaRole.Link, new() { Name = "Jobs" }).ClickAsync();
        var composer = page.Locator("#composer");
        var boardSelect = composer.Locator("select[name='board']");
        var repoSelect = composer.Locator("select[name='repository']");

        await Assertions.Expect(boardSelect).ToBeVisibleAsync();
        var discoveryId = (await workspace.BoardAsync("discovery")).Id;
        var discoveryOption = boardSelect.Locator("option").Filter(new() { HasText = "Discovery" });
        await Assertions.Expect(discoveryOption).ToHaveAttributeAsync("value", discoveryId);
        await boardSelect.SelectOptionAsync(discoveryId);
        await Assertions.Expect(repoSelect).ToBeHiddenAsync();

        await BrowserLayout.CheckAsync(page, "jobs composer (repo-less, dark)", allSizes: true);
        await page.Locator("#theme").ClickAsync();
        await BrowserLayout.CheckAsync(page, "jobs composer (repo-less, light)", allSizes: true);
        await page.Locator("#theme").ClickAsync();

        var automatic = composer.Locator("[name=auto]");
        await automatic.CheckAsync();
        await boardSelect.SelectOptionAsync(workspace.Source.Id);
        await Assertions.Expect(automatic).Not.ToBeCheckedAsync();
        await Assertions.Expect(repoSelect).ToBeVisibleAsync();

        // 6. Create an unclaimed card from the dashboard composer (no hardcoded CLI/model), verify it sits
        //    in its trigger column with a Copy CLI command button, and check layout in both themes.
        await Assertions.Expect(discoveryOption).ToHaveAttributeAsync("value", discoveryId);
        await boardSelect.SelectOptionAsync(discoveryId);
        await Assertions.Expect(repoSelect).ToBeHiddenAsync();
        await automatic.CheckAsync();
        await composer.Locator("textarea[name='request']").FillAsync("Unclaimed discovery question");
        await composer.GetByRole(AriaRole.Button, new() { Name = "Create" }).ClickAsync();
        await Assertions.Expect(composer.Locator("[role=status]")).ToContainTextAsync("Created.");
        await Assertions.Expect(composer.Locator("[role=status] [data-copy-cli]")).ToBeVisibleAsync();
        await Assertions.Expect(automatic).Not.ToBeCheckedAsync();

        await page.GetByRole(AriaRole.Link, new() { Name = "Boards", Exact = true }).ClickAsync();
        await page.Locator("#workspace").SelectOptionAsync(new SelectOptionValue { Label = "Discovery" });
        var unclaimedCard = page.Locator(".card", new() { HasTextString = "Unclaimed discovery question" });
        await Assertions.Expect(unclaimedCard).ToBeVisibleAsync();
        await Assertions.Expect(unclaimedCard.Locator(".c-title .c-source")).ToHaveAccessibleNameAsync("Started via Dashboard");
        await Assertions.Expect(unclaimedCard.Locator(".c-state")).ToContainTextAsync("waiting for CLI");
        await Assertions.Expect(unclaimedCard.Locator("[data-copy-cli]")).ToBeVisibleAsync();
        await Assertions.Expect(unclaimedCard.Locator(".c-path, .c-crew, .run-light")).ToHaveCountAsync(0);
        Assert.Equal("none", await unclaimedCard.EvaluateAsync<string>("el => getComputedStyle(el, '::after').animationName"));
        await BrowserLayout.CheckAsync(page, "unclaimed card on board (dark)", allSizes: true);
        await page.Locator("#theme").ClickAsync();
        await BrowserLayout.CheckAsync(page, "unclaimed card on board (light)", allSizes: true);
        await page.Locator("#theme").ClickAsync();

        await unclaimedCard.ClickAsync();
        await Assertions.Expect(page.Locator("#d-title")).ToContainTextAsync("Unclaimed discovery question");
        await Assertions.Expect(page.Locator(".cli-cmd")).ToContainTextAsync("/factory take over ");
        await Assertions.Expect(page.Locator("#d-doc [data-copy-cli]")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");

        // 7. Start a card on Discovery with an explicit CLI (as a CLI/runner does) and verify it finishes cleanly.
        var started = await workspace.StartAsync(discoveryId, "Analyze market fit for enterprise rollout", useCheckout: false);
        Assert.Equal(System.Net.HttpStatusCode.Accepted, started.Status);
        var startedId = started.Text.Trim();

        JsonNode? lastDiscovery = null;
        var completed = await WorkflowWorkspace.WaitForAsync(async () =>
        {
            var json = JsonNode.Parse(await workspace.GetTextAsync("/api/boards"))!;
            lastDiscovery = json["repos"]!.AsArray().FirstOrDefault(r => (string?)r!["workspaceId"] == "discovery");
            var card = lastDiscovery?["jobs"]?.AsArray().Select(e => e?["job"]).FirstOrDefault(j => (string?)j?["id"] == startedId);
            var stage = (string?)card?["stage"];
            if (stage is "failed" or "rejected" or "needs-human")
                throw new InvalidOperationException($"Unexpected card stage '{stage}': {card?.ToJsonString()}");
            return stage == "done" ? card : null;
        }, "the repo-less card to finish");

        Assert.Null(completed["repo"]);
        Assert.Null(completed["awaitingRepositoryAt"]);

        // 8. Open the completed repo-less card drawer on the Discovery board:
        //    no Changes tab should be shown, and every visible tab opens cleanly with zero console/HTTP errors.
        await page.GetByRole(AriaRole.Link, new() { Name = "Boards", Exact = true }).ClickAsync();
        await page.Locator("#workspace").SelectOptionAsync(new SelectOptionValue { Label = "Discovery" });
        var doneCard = page.Locator(".card", new() { HasTextString = "Analyze market fit for enterprise rollout" });
        await Assertions.Expect(doneCard).ToBeVisibleAsync();
        await doneCard.ClickAsync();

        var drawer = page.Locator(".drawer[open], .drawer.open, #drawer");
        await Assertions.Expect(page.Locator("#d-title")).ToContainTextAsync("Analyze market fit for enterprise rollout");
        await Assertions.Expect(page.Locator("[data-tab='changes']")).ToBeHiddenAsync();
        foreach (var tab in new[] { "details", "conversation", "reports", "runs", "timeline" })
        {
            var btn = page.Locator($"[data-tab='{tab}']");
            if (await btn.IsVisibleAsync())
            {
                await btn.ClickAsync();
                await Assertions.Expect(btn).ToHaveAttributeAsync("aria-selected", "true");
            }
        }
        await page.Keyboard.PressAsync("Escape");

        // Require Git for this step and verify the composer offers a repository.
        await page.GetByRole(AriaRole.Link, new() { Name = "Settings" }).ClickAsync();
        await page.Locator("[data-edit-board='demo-workspace/discovery']").ClickAsync();
        await work.ClickAsync();
        await Assertions.Expect(page.Locator("#be-form h2")).ToContainTextAsync("Work step");
        await Assertions.Expect(mode).ToHaveValueAsync("none");
        await mode.SelectOptionAsync("required");
        await Assertions.Expect(publishBtn).ToBeEnabledAsync();
        await publishBtn.ClickAsync();
        await Assertions.Expect(confirmDialog).ToBeVisibleAsync();
        await confirmDialog.GetByRole(AriaRole.Button, new() { Name = "Yes, publish" }).ClickAsync();
        await Assertions.Expect(page.Locator("#be-status")).ToContainTextAsync("Published.");

        await page.GetByRole(AriaRole.Link, new() { Name = "Jobs" }).ClickAsync();
        await boardSelect.SelectOptionAsync((await workspace.BoardAsync("discovery")).Id);
        await Assertions.Expect(repoSelect).ToBeVisibleAsync();

        await Assertions.Expect(repoSelect).ToHaveValueAsync("");
        await page.GetByRole(AriaRole.Link, new() { Name = "Settings" }).ClickAsync();
        await page.Locator("[data-edit-board='demo-workspace/discovery']").ClickAsync();
        await work.ClickAsync();
        await Assertions.Expect(mode).ToHaveValueAsync("required");
        await mode.SelectOptionAsync("optional");
        await publishBtn.ClickAsync();
        await confirmDialog.GetByRole(AriaRole.Button, new() { Name = "Yes, publish" }).ClickAsync();
        await Assertions.Expect(page.Locator("#be-status")).ToContainTextAsync("Published.");
        await page.ReloadAsync();
        await work.ClickAsync();
        await Assertions.Expect(mode).ToHaveValueAsync("optional");
        await BrowserLayout.CheckAsync(page, "step repository", allSizes: true);

        Assert.Empty(consoleErrors);
        Assert.Empty(pageErrors);
        Assert.Empty(failedRequests);
    }
}
