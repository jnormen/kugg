using System.Text.Json.Nodes;

namespace Kugg.Browser.Tests.Features.Boards;

public sealed class RepolessBoardUiTests(BrowserFixture browser)
{
    [Fact]
    public async Task InterruptedCreationKeepsTheRequestForRecovery()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-overview");
        await page.RouteAsync("**/api/workspace/run", route => route.AbortAsync());
        var composer = page.Locator("#composer");
        await composer.Locator("textarea").FillAsync("Unclaimed discovery question");
        // The harnesses take a row on a phone when they arrive, which moves Send away from a press that is already down.
        await Assertions.Expect(composer.Locator("[data-clis] .chip").First).ToBeVisibleAsync();
        await composer.Locator("[type=submit]").ClickAsync();
        await Assertions.Expect(composer.Locator("[role=status]")).ToContainTextAsync("Check Jobs");
        await composer.GetByRole(AriaRole.Link, new() { Name = "Open Jobs" }).ClickAsync();
        await page.Locator("[data-new-job]").ClickAsync();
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
        await Assertions.Expect(mode).ToHaveValueAsync("none");
        var queue = page.GetByLabel("Queue by target branch");
        await Assertions.Expect(queue).ToHaveCountAsync(0);
        await mode.SelectOptionAsync("required");
        await Assertions.Expect(queue).ToHaveCountAsync(0);
        var publication = page.GetByLabel("Branch publication");
        await Assertions.Expect(publication).ToHaveCountAsync(0);
        await Assertions.Expect(page.GetByLabel("Keep published branch")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("#be-form")).ToContainTextAsync("Ask for a repository when none is attached.");
        await Assertions.Expect(mode.Locator("option")).ToHaveCountAsync(3);
        await mode.SelectOptionAsync("none");
        await Assertions.Expect(publication).ToHaveCountAsync(0);

        await BrowserLayout.CheckAsync(page, "board editor (repo-less)", allSizes: true);

        var form = page.Locator("#be-form");
        await Assertions.Expect(form.GetByLabel("Leads to")).ToHaveValueAsync("@next");
        await Assertions.Expect(form).ToContainTextAsync("Next step → Done");
        var resultName = form.GetByLabel("Result name");
        await resultName.FillAsync("Research notes");
        await resultName.PressAsync("Tab");
        await Assertions.Expect(work).ToContainTextAsync("Research notes");
        await page.Locator("[data-add-step='1']").ClickAsync();
        await Assertions.Expect(form.GetByLabel("Leads to")).ToHaveValueAsync("@next");
        await form.GetByRole(AriaRole.Button, new() { Name = "Open or reuse GitHub PR" }).ClickAsync();
        await Assertions.Expect(resultName).ToHaveValueAsync("Pull request");
        await Assertions.Expect(form).ToContainTextAsync("KUGG_GITHUB_PR_REPOSITORY");
        await Assertions.Expect(mode).ToHaveCountAsync(0);
        var removeAction = form.GetByRole(AriaRole.Button, new() { Name = "Remove action" });
        await removeAction.ClickAsync();
        await dialog.GetByText("Cancel").ClickAsync();
        await removeAction.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Remove action" }).ClickAsync();
        await form.GetByRole(AriaRole.Button, new() { Name = "GitHub PR with required checks" }).ClickAsync();
        await Assertions.Expect(resultName).ToHaveValueAsync("Pull request");
        await Assertions.Expect(form.GetByLabel("Leads to")).ToHaveCountAsync(4);
        await Assertions.Expect(form.Locator("[data-step-overview]")).ToContainTextAsync("PENDING");
        await removeAction.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Remove action" }).ClickAsync();
        await form.GetByRole(AriaRole.Button, new() { Name = "Merge reviewed GitHub PR" }).ClickAsync();
        await Assertions.Expect(form).ToContainTextAsync("KUGG_GITHUB_MERGE_REPOSITORY");
        await Assertions.Expect(form.GetByLabel("Queue by target branch")).ToHaveCountAsync(0);
        await removeAction.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Remove action" }).ClickAsync();
        await form.GetByRole(AriaRole.Button, new() { Name = "Check GitHub CI" }).ClickAsync();
        await Assertions.Expect(form.GetByLabel("Leads to")).ToHaveCountAsync(4);
        await Assertions.Expect(form).ToContainTextAsync("Verified merge");
        await Assertions.Expect(form.Locator("[data-step-overview]")).ToContainTextAsync("PENDING");
        await removeAction.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Remove action" }).ClickAsync();
        await form.GetByRole(AriaRole.Button, new() { Name = "Combine reports" }).ClickAsync();
        await Assertions.Expect(form.GetByLabel("Leads to")).ToHaveCountAsync(1);
        await form.GetByLabel("Name", new() { Exact = true }).FillAsync("Summary");
        await Assertions.Expect(form).ToContainTextAsync("Select at least one result");
        await Assertions.Expect(form.GetByRole(AriaRole.Heading, new() { Name = "Inputs" })).ToBeVisibleAsync();
        var sources = form.GetByLabel("Use result from");
        await sources.SelectOptionAsync("result:Research notes");
        var remove = form.GetByRole(AriaRole.Button, new() { Name = "Remove input Research notes" });
        await remove.ClickAsync();
        await dialog.GetByText("Cancel").ClickAsync();
        await remove.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Remove input" }).ClickAsync();
        await Assertions.Expect(remove).ToHaveCountAsync(0);
        await sources.SelectOptionAsync("result:Research notes");
        var connect = form.GetByRole(AriaRole.Button, new() { Name = "Connect from Work", Exact = true });
        await Assertions.Expect(form).ToContainTextAsync("Connected from Work");
        await Assertions.Expect(connect).ToHaveCountAsync(0);
        var disconnect = form.GetByRole(AriaRole.Button, new() { Name = "Disconnect from Work" });
        await disconnect.ClickAsync();
        await dialog.GetByText("Cancel").ClickAsync();
        await disconnect.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Disconnect" }).ClickAsync();
        await connect.ClickAsync();
        await page.SetViewportSizeAsync(390, 844);
        var approval = form.GetByLabel("Require my approval before continuing");
        await approval.CheckAsync();
        await Assertions.Expect(form.GetByLabel("When to ask")).ToHaveValueAsync("always");
        await form.GetByLabel("When to ask").SelectOptionAsync("trial");
        await Assertions.Expect(form.Locator("[data-step-overview]")).ToContainTextAsync("Trial");
        await BrowserLayout.CheckAsync(page, "trial route", allSizes: true);
        await approval.UncheckAsync();
        await page.Locator("[data-add-step='1']").ClickAsync();
        var chooseAgent = form.GetByRole(AriaRole.Button, new() { Name = "Agent", Exact = true });
        await Assertions.Expect(chooseAgent).ToBeInViewportAsync();
        await chooseAgent.ClickAsync();
        await form.GetByLabel("Task instructions", new() { Exact = true }).FillAsync("Check the selected research and give a recommendation.");
        await sources.SelectOptionAsync("result:Combined report");
        await Assertions.Expect(form).ToContainTextAsync("Connected from Summary");
        var unlink = form.GetByRole(AriaRole.Button, new() { Name = "Disconnect from Summary" });
        await Assertions.Expect(unlink).ToBeVisibleAsync();
        Assert.True(await unlink.EvaluateAsync<bool>("el => { const r = document.createRange(); r.selectNodeContents(el.querySelector('span')); return r.getClientRects().length === 1 }"));
        await page.SetViewportSizeAsync(1440, 900);
        await BrowserLayout.CheckAsync(page, "combined report", allSizes: true);
        await work.ClickAsync();
        await resultName.FillAsync("Market research");
        await resultName.PressAsync("Tab");
        await Assertions.Expect(form.GetByLabel("Leads to")).ToHaveValueAsync("step");

        // 3. Add the Dashboard trigger to the Work column and publish the board so it appears in New job.
        await page.Locator("#be-canvas [data-sel='column:1']").ClickAsync();
        var dashboard = page.Locator("#be-form").GetByRole(AriaRole.Checkbox, new() { Name = "Dashboard", Exact = true });
        await Assertions.Expect(dashboard).Not.ToBeCheckedAsync();
        await dashboard.CheckAsync();
        await Assertions.Expect(dashboard).ToBeCheckedAsync();
        var publishBtn = page.Locator("[data-be='publish']");
        await Assertions.Expect(publishBtn).ToBeEnabledAsync();
        await publishBtn.ClickAsync();
        var confirmDialog = page.Locator("dialog[open]");
        await Assertions.Expect(confirmDialog).ToBeVisibleAsync();
        await confirmDialog.GetByRole(AriaRole.Button, new() { Name = "Publish board" }).ClickAsync();
        await Assertions.Expect(page.Locator("#be-status")).ToContainTextAsync("Published.");

        // 4. Leave the view for New job, then return to Settings › Boards and confirm state persists (AGENTS.md rule 8).
        await page.GetByRole(AriaRole.Link, new() { Name = "New job" }).ClickAsync();
        await Assertions.Expect(page.Locator("#composer")).ToBeVisibleAsync();

        await page.GetByRole(AriaRole.Link, new() { Name = "Settings" }).ClickAsync();
        await page.Locator("[data-pick='board:discovery']").ClickAsync();
        await page.Locator("[data-edit-board='demo-workspace/discovery']").ClickAsync();
        await work.ClickAsync();
        await Assertions.Expect(mode).ToHaveValueAsync("none");

        await page.Locator("#be-canvas [data-sel='step:step']").ClickAsync();
        await Assertions.Expect(form.GetByText("Combine reports", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(form.GetByRole(AriaRole.Button, new() { Name = "Remove input Market research" })).ToBeVisibleAsync();

        // 5. Filter the views to another board, which must not hide the job created below. Then open New job:
        //    verify Repository selector is hidden for Discovery and visible for Dark Factory.
        await page.Locator("#factory-rail [data-monitor=boards]").ClickAsync();
        await page.Locator("#workspace").SelectOptionAsync("dark-factory");
        await page.GetByRole(AriaRole.Link, new() { Name = "New job" }).ClickAsync();
        var composer = page.Locator("#composer");
        var boardSelect = composer.Locator("select[name='board']");
        var repoSelect = composer.Locator("[data-repos]");

        var discoveryId = (await workspace.BoardAsync("discovery")).Id;
        var discoveryOption = boardSelect.Locator("option").Filter(new() { HasText = "Discovery" });
        await Assertions.Expect(discoveryOption).ToHaveAttributeAsync("value", discoveryId);
        var discoveryChip = composer.Locator($"[data-boards] [data-value='{discoveryId}']");
        await discoveryChip.ClickAsync();
        await Assertions.Expect(repoSelect).ToBeHiddenAsync();

        await BrowserLayout.CheckAsync(page, "new job (repo-less)", allSizes: true);

        await composer.Locator($"[data-boards] [data-value='{workspace.Source.Id}']").ClickAsync();
        await Assertions.Expect(repoSelect).ToBeVisibleAsync();

        // 6. Create an unclaimed card from the dashboard composer (no hardcoded CLI/model), verify it sits
        //    in its trigger column with a Copy CLI command button, and check layout on narrow and wide screens.
        await Assertions.Expect(discoveryOption).ToHaveAttributeAsync("value", discoveryId);
        await discoveryChip.ClickAsync();
        await Assertions.Expect(repoSelect).ToBeHiddenAsync();
        await composer.Locator("textarea[name='request']").FillAsync("Unclaimed discovery question");
        await composer.GetByRole(AriaRole.Button, new() { Name = "Create" }).ClickAsync();
        await Assertions.Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("#view-jobs$"));
        await Assertions.Expect(composer).ToBeHiddenAsync();
        var createdRow = page.Locator(".job-row", new() { HasTextString = "Unclaimed discovery question" });
        await Assertions.Expect(createdRow.Locator("[data-copy-cli]")).ToBeVisibleAsync();
        await Assertions.Expect(createdRow.Locator(".monitor-open-job")).ToBeFocusedAsync();

        await page.GetByRole(AriaRole.Link, new() { Name = "Boards", Exact = true }).ClickAsync();
        await page.Locator("#workspace").SelectOptionAsync(new SelectOptionValue { Label = "Discovery" });
        var unclaimedCard = page.Locator(".card", new() { HasTextString = "Unclaimed discovery question" });
        await Assertions.Expect(unclaimedCard).ToBeVisibleAsync();
        await Assertions.Expect(unclaimedCard.Locator(".c-title .c-source")).ToHaveAccessibleNameAsync("Started via Dashboard");
        await Assertions.Expect(unclaimedCard.Locator(".c-state")).ToContainTextAsync("waiting for CLI");
        await Assertions.Expect(unclaimedCard.Locator("[data-copy-cli]")).ToBeVisibleAsync();
        await Assertions.Expect(unclaimedCard.Locator(".c-path, .c-crew, .wk, .wk-bar")).ToHaveCountAsync(0);
        Assert.Equal("none", await unclaimedCard.EvaluateAsync<string>("el => getComputedStyle(el, '::after').animationName"));
        await BrowserLayout.CheckAsync(page, "unclaimed card on board", allSizes: true);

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
        await page.Locator("[data-pick='board:discovery']").ClickAsync();
        await page.Locator("[data-edit-board='demo-workspace/discovery']").ClickAsync();
        await work.ClickAsync();
        await Assertions.Expect(page.Locator("#be-form h2")).ToContainTextAsync("Work Step");
        await Assertions.Expect(mode).ToHaveValueAsync("none");
        await mode.SelectOptionAsync("required");
        await Assertions.Expect(publishBtn).ToBeEnabledAsync();
        await publishBtn.ClickAsync();
        await Assertions.Expect(confirmDialog).ToBeVisibleAsync();
        await confirmDialog.GetByRole(AriaRole.Button, new() { Name = "Publish board" }).ClickAsync();
        await Assertions.Expect(page.Locator("#be-status")).ToContainTextAsync("Published.");

        await page.GetByRole(AriaRole.Link, new() { Name = "New job" }).ClickAsync();
        await Assertions.Expect(boardSelect).ToHaveValueAsync(discoveryId);
        await Assertions.Expect(repoSelect).ToBeVisibleAsync();

        // The only repository of the workspace is already ticked.
        await Assertions.Expect(repoSelect.Locator("[aria-pressed=true]")).ToHaveCountAsync(1);
        await Assertions.Expect(composer.Locator("[name=repository]")).Not.ToHaveValueAsync("");
        await page.GetByRole(AriaRole.Link, new() { Name = "Settings" }).ClickAsync();
        await page.Locator("[data-pick='board:discovery']").ClickAsync();
        await page.Locator("[data-edit-board='demo-workspace/discovery']").ClickAsync();
        await work.ClickAsync();
        await Assertions.Expect(mode).ToHaveValueAsync("required");
        await mode.SelectOptionAsync("optional");
        await publishBtn.ClickAsync();
        await confirmDialog.GetByRole(AriaRole.Button, new() { Name = "Publish board" }).ClickAsync();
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
