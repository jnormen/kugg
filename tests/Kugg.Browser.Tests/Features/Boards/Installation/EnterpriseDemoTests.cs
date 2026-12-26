using System.Net;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Infrastructure.Storage;
using Kugg.Browser.Tests.Features.CardExecution;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Boards.Installation;

public sealed class EnterpriseDemoTests(BrowserFixture browser)
{
    [Fact]
    public async Task UnclearWorkWaitsForScopeThenForVisualFeedbackEvenOnAuto()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true, greeting: GreetingCase.Design);
        var started = await ws.StartAsync(ws.Source.Id, "Design a greeting", auto: true);
        Assert.True(started.Status == HttpStatusCode.Accepted, started.Text);
        var question = await ws.NextStopAsync();
        Assert.Equal("intake", question.Workflow!.PausedAt);
        Assert.Equal(HttpStatusCode.Accepted, await ws.SubmitAsync(ws.Source.Id, question, "Add a greeting screen."));
        var preview = await ws.NextStopAsync(question.Workflow.Visit);
        Assert.Equal("present", preview.Workflow!.PausedAt);
        Assert.Equal("ux-factory", preview.Workflow.CurrentWorkspace);
        Assert.Equal("Needs you", preview.Workflow.QuestionColumn);
        Assert.DoesNotContain(preview.Steps, s => s.Step is "spec-writer" or "builder" or "checks" or "pr-create" or "merge");

        const string board = "demo-workspace/ux-factory";
        await using var context = await browser.NewContextAsync(width: 1440);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-boards");
        await page.Locator($"[data-row='{board}'] .lane[aria-label='Needs you'] .card [data-reply]").ClickAsync();
        var images = page.Locator(".card-preview img");
        await Expect(images).ToHaveCountAsync(2);
        await page.WaitForFunctionAsync("() => [...document.querySelectorAll('.card-preview img')].every(i => i.naturalWidth > 0)");
        await page.SetViewportSizeAsync(390, 844);
        await Expect(images.Last).ToBeVisibleAsync();
        Assert.True(await images.EvaluateAllAsync<bool>("items => items.every(i => i.getBoundingClientRect().right <= innerWidth)"));
        foreach (var file in new[] { "../feature.md", "../previews/before.png", "remote.svg" })
            Assert.Equal(HttpStatusCode.NotFound, (await ws.GetAsync("/api/card-preview",
                ("repo", board), ("job", preview.Id), ("file", file))).Status);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await ws.GetAsync("/api/card-preview",
            ("repo", board), ("job", preview.Id), ("file", "invalid.png"))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ws.GetAsync("/api/card-preview",
            ("repo", ws.Source.Id), ("job", preview.Id), ("file", "before.png"))).Status);

        await page.Locator("#reply-text").FillAsync("Use a full stop.");
        await page.Locator("#reply-actions [value=rework]").ClickAsync();
        var revised = await ws.NextStopAsync(preview.Workflow.Visit);
        Assert.Equal("present", revised.Workflow!.PausedAt);
        foreach (var member in new[] { "designer", "visual", "journey", "presenter" })
            Assert.Equal(2, revised.Steps.Count(s => s.Step == member));
        Assert.Contains("revised.png", revised.Note);
        Assert.DoesNotContain(revised.Steps, s => s.Step is "spec-writer" or "builder" or "checks" or "pr-create" or "merge");
        Assert.False(File.Exists(Path.Combine(ws.Repo, "greeting.txt")));
        await Expect(page.Locator(".card-preview img[src*='revised.png']")).ToBeVisibleAsync();
        var approve = page.Locator("#reply-actions").GetByRole(AriaRole.Button, new() { Name = "Approve", Exact = true });
        await approve.ClickAsync();
        await Expect(page.Locator("#reply-text")).ToHaveAttributeAsync("aria-invalid", "true");
        await page.Locator("#reply-text").FillAsync("Approved for implementation.");
        await approve.ClickAsync();
        var done = await ws.NextStopAsync(revised.Workflow.Visit);
        Assert.Equal("merged", done.Stage);
        Assert.Equal("dark-factory", done.Workflow!.CurrentWorkspace);
        Assert.Contains(done.Steps, s => s.Step == "spec-writer");
        Assert.Contains(done.Steps, s => s.Step == "reviewer");
        Assert.Contains(done.Steps, s => s.Step == "builder");
        Assert.Contains(done.Steps, s => s.Step == "pr-create");
        Assert.Equal("Hello.", File.ReadAllText(Path.Combine(ws.Repo, "greeting.txt")).Trim());
    }

    [Fact]
    public async Task OwnerQuestionAppearsOnTheReceivingBoardUntilAnswered()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true, greeting: GreetingCase.UnclearBug);
        var started = await ws.StartAsync(ws.Source.Id, "Repair the greeting", auto: true);
        Assert.True(started.Status == HttpStatusCode.Accepted, started.Text);
        var id = started.Text.Trim() + "~orchestrator";
        var card = await ws.NextStopAsync();
        Assert.Equal("needs-human", card.Stage);
        Assert.Equal(id, card.Id);
        Assert.Equal("bug-factory", card.Workflow!.CurrentWorkspace);
        Assert.Equal("Needs you", card.Workflow.QuestionColumn);
        Assert.Equal("diagnose", card.Workflow.PausedAt);
        Assert.DoesNotContain(card.Steps, step => step.Step == "fixer");
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-boards");
        var waiting = page.Locator($"[data-row='demo-workspace/bug-factory'] .lane[aria-label='Needs you'] .card[data-job='{id}']");
        await Expect(waiting.Locator(".c-state")).ToHaveTextAsync("needs you");
        await Expect(waiting.Locator("[data-reply]")).ToBeVisibleAsync();
        Assert.Equal(HttpStatusCode.Accepted, await ws.SubmitAsync("demo-workspace/bug-factory", card, "Hello."));
        await Expect(waiting).ToHaveCountAsync(0);
        card = await ws.NextStopAsync(card.Workflow.Visit);
        await EnterpriseDeliveryTests.AssertDeliveryAsync(ws, card, id, "bug");
    }

    [Fact]
    public async Task PreviewShowsSpecialistsBeforeTheDecision()
    {
        await using var context = await browser.NewContextAsync(width: 390);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards");
        await Expect(page.Locator(".lane[aria-label='Deliver']")).ToHaveCountAsync(1);
        Assert.Equal(["spec", "build", "pr", "specialists", "review", "merge"],
            await page.EvaluateAsync<string[]>("Object.keys(data.repos[0].stepDefinitions)"));
        Assert.True(await page.EvaluateAsync<bool>("data.repos[0].jobs.filter(j => j.live).every(j => j.job.stage === 'needs-human' || j.job.stage in data.repos[0].stepDefinitions)"));
    }

    [Fact]
    public async Task DeliveryEditorShowsSpecialistsAndDecisionAndOnlyNamesBoardsOnHandoffs()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width: 1440);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-workspaces");
        await page.Locator("[data-pick='board:dark-factory']").ClickAsync();
        await page.Locator("[data-edit-board='demo-workspace/dark-factory']").ClickAsync();
        var cards = page.Locator("#be-canvas .be-step");
        await Expect(cards).ToHaveCountAsync(6);
        var routes = page.Locator("#be-canvas [data-sel='step:build'] .be-routes");
        await Expect(routes).ToContainTextAsync("Pull request");
        Assert.DoesNotContain("Dark Factory /", await routes.InnerTextAsync());
        await page.Locator("[data-open-board='demo-workspace/orchestrator']").ClickAsync();
        await Expect(page.Locator("#be-canvas [data-sel='step:intake'] .be-routes")).ToContainTextAsync("Dark Factory / Build & test");
    }

    [Fact]
    public async Task WorkColumnsFollowTheirBoardAndFinalColumnsShareABlackTintWithDistinctIcons()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width: 1600);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-boards");
        var rows = page.Locator("#board .board-row");
        await Expect(rows).ToHaveCountAsync(4);

        var delivery = rows.Locator("[aria-label='Deliver']");
        await Expect(delivery).ToHaveCountAsync(1);
        await Expect(rows.Locator("[aria-label='Prepare']")).ToHaveCountAsync(0);
        var colours = new HashSet<string>();
        foreach (var row in await rows.AllAsync())
        {
            var work = row.Locator(".lane:not([aria-label='Needs you'], [aria-label='Rejected'], [aria-label='Done'])");
            var background = await work.First.EvaluateAsync<string>("el => getComputedStyle(el).backgroundColor");
            colours.Add(background);
            foreach (var column in await work.AllAsync())
                await Expect(column).ToHaveCSSAsync("background-color", background);
            await Expect(row.Locator(".lane[aria-label='Needs you']")).Not.ToHaveCSSAsync("background-color", background);
        }
        Assert.Equal(4, colours.Count);

        var rejected = rows.Locator(".lane[aria-label='Rejected']");
        var done = rows.Locator(".lane[aria-label='Done']");
        await Expect(rejected).ToHaveCSSAsync("--tint", "#000000");
        await Expect(done).ToHaveCountAsync(1);
        await Expect(page.Locator("[data-row='demo-workspace/ux-factory'] .lane[aria-label='Done']")).ToHaveCountAsync(0);
        var finalBackground = await rejected.EvaluateAsync<string>("el => getComputedStyle(el).backgroundColor");
        Assert.DoesNotContain(finalBackground, colours);
        await Expect(rejected.Locator(".lane-head .ico")).ToHaveCSSAsync("color", "rgb(242, 105, 107)");
        foreach (var column in await done.AllAsync())
        {
            await Expect(column).ToHaveCSSAsync("--tint", "#000000");
            await Expect(column).ToHaveCSSAsync("background-color", finalBackground);
            await Expect(column.Locator(".lane-head .ico")).ToHaveCSSAsync("color", "rgb(108, 140, 255)");
        }
    }

    [Fact]
    public async Task OnlyTheOrchestratorAcceptsNewWorkAndRejectsDuplicatesBeforeHandoff()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true, greeting: GreetingCase.Reject);
        await using var context = await browser.NewContextAsync(width: 1600);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-boards");
        var rows = page.Locator("#board .board-row");
        await Expect(rows.Locator(".board-row-head h2")).ToHaveTextAsync(["Orchestrator", "UX Factory", "Bug Factory", "Dark Factory"]);
        await Expect(rows.Nth(2).Locator(".board-row-head")).ToBeInViewportAsync();
        await Expect(rows.First.Locator(".board-summary")).ToContainTextAsync("0 jobs");
        await rows.First.Locator(".board-name").ClickAsync();
        await Expect(rows.First.Locator("[data-fold]")).ToHaveAttributeAsync("aria-expanded", "false");
        await page.ReloadAsync();
        await Expect(rows.First.Locator("[data-fold]")).ToHaveAttributeAsync("aria-expanded", "false");
        await rows.First.Locator("[data-fold]").PressAsync("Enter");
        await Expect(rows.First.Locator("[data-fold]")).ToBeFocusedAsync();
        await Expect(rows.Locator("[aria-label='Needs you']")).ToHaveCountAsync(4);
        await Expect(rows.Locator(".lane-trigger")).ToHaveCountAsync(1);
        foreach (var width in new[] { 1440, 390 })
        {
            await page.SetViewportSizeAsync(width, 900);
            Assert.True(await rows.Locator(".board-row-lanes").EvaluateAllAsync<bool>(
                "rows => rows.every(el => el.clientHeight >= 300 && el.scrollWidth <= el.clientWidth + 1)"));
            await rows.Last.Locator(".board-row-lanes").ScrollIntoViewIfNeededAsync();
            await Expect(rows.Last.Locator(".board-row-lanes")).ToBeInViewportAsync();
            Assert.True(await page.Locator("#board").EvaluateAsync<bool>("el => el.scrollTop > 0"));
        }
        await page.Locator("#new-card").ClickAsync();
        await Expect(page.Locator("#composer select[name=board] option")).ToHaveCountAsync(1);
        await Expect(page.Locator("#composer select[name=board]")).ToHaveValueAsync(ws.Source.Id);
        var card = await ws.RunAsync(ws.Source.Id, "Duplicate greeting");
        Assert.Equal("needs-human", card.Stage);
        Assert.Equal("rejected", card.Workflow!.Destination);
        Assert.Single(card.BoardVersions);
        Assert.DoesNotContain(card.Steps, s => s.Step == "dispatcher");
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task SavingEnterpriseOnTheStandaloneDemoShowsAllBoardsWithoutRestart()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var edit = page.Locator("[data-ws-rename]");
        await LiveChecks.ClickDuringBoardLoadAsync(page, edit,
            () => page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-workspaces"), page.Locator("[data-pick^='board:']"));
        var form = page.Locator("dialog[open]");
        var template = form.Locator("[name=template]");
        await Expect(template).ToHaveValueAsync("dark-factory");
        await template.SelectOptionAsync("enterprise");
        await Expect(form.Locator("[data-boards] input:checked")).ToHaveCountAsync(4);
        await Expect(form.Locator("[name=replace]")).ToBeVisibleAsync();
        await form.GetByRole(AriaRole.Button, new() { Name = "Save workspace" }).ClickAsync();
        await Expect(form).ToBeVisibleAsync();
        await Expect(page.Locator("[data-pick^='board:']")).ToHaveCountAsync(1);
        await form.Locator("[name=replace]").CheckAsync();
        await form.GetByRole(AriaRole.Button, new() { Name = "Save workspace" }).ClickAsync();
        await Expect(page.Locator("[data-workspace=demo-workspace]")).ToContainTextAsync("Inherits from Enterprise");
        await Expect(page.Locator("[data-pick^='board:']")).ToHaveTextAsync(["Orchestrator", "UX Factory", "Bug Factory", "Dark Factory"]);
        await edit.ClickAsync();
        await Expect(template).ToHaveValueAsync("enterprise");
        await form.Locator("[name=inherit]").UncheckAsync();
        await Expect(form.Locator("[name=importBoard] [value=enterprise]")).ToHaveCountAsync(0);
        await form.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(page.Locator("[data-pick^='board:']")).ToHaveCountAsync(4);
        await page.Locator("[data-monitor='boards']").First.ClickAsync();
        await Expect(page.Locator("#board .board-row-head h2")).ToHaveTextAsync(["Orchestrator", "UX Factory", "Bug Factory", "Dark Factory"]);
        await Expect(page.Locator("#board .lane-trigger")).ToHaveCountAsync(1);
        await page.Locator("#workspace").SelectOptionAsync("ux-factory");
        await Expect(page.Locator("#workspace option:checked")).ToHaveTextAsync("UX Factory");
        await Expect(page.Locator("#board [aria-label='Needs you']")).ToHaveCountAsync(1);
        await page.Locator("[data-monitor='boards']").First.ClickAsync();
        await Expect(page.Locator("#board .board-row-head h2")).ToHaveCountAsync(4);
        await Expect(page.Locator("#workspace")).ToHaveValueAsync("");
        await page.ReloadAsync();
        await Expect(page.Locator("#board .board-row-head h2")).ToHaveTextAsync(["Orchestrator", "UX Factory", "Bug Factory", "Dark Factory"]);
    }

    [Fact]
    public async Task TemplateUpdatesCanBeTurnedOffForOneBoardOrTheEntireWorkspace()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url);
        await page.Locator("[data-ws-new]").ClickAsync();
        var form = page.Locator("dialog[open]");
        await form.Locator("[name=name]").FillAsync("Linked");
        var inherit = form.Locator("[name=inherit]");
        await inherit.CheckAsync();
        await form.Locator("[type=submit]").ClickAsync();
        await Expect(page.Locator("[data-workspace=linked]")).ToContainTextAsync("Inherits from Enterprise");
        await page.GotoAsync(ws.Url + "/?workspace=linked#view-workspaces");
        var edit = page.Locator("[data-ws-rename]");
        await edit.ClickAsync();
        await Expect(inherit).ToBeCheckedAsync();
        await form.Locator("[data-boards] input[value=bug-factory]").UncheckAsync();
        await form.Locator("[type=submit]").ClickAsync();
        var state = page.Locator(".wp-top .wp-note");
        await Expect(form).ToHaveCountAsync(0);
        foreach (var (board, expected) in new[] { ("bug-factory", "Independent"), ("dark-factory", "Inherited") })
        {
            await page.Locator($"[data-pick='board:{board}']").ClickAsync();
            await Expect(state).ToContainTextAsync(expected);
        }
        await page.Locator("[data-pick=':']").ClickAsync();
        await edit.ClickAsync();
        await Expect(form.Locator("[data-boards] input:checked")).ToHaveCountAsync(3);
        await inherit.UncheckAsync();
        await form.Locator("[type=submit]").ClickAsync();
        await Expect(form).ToHaveCountAsync(0);
        await page.Locator("[data-pick='board:dark-factory']").ClickAsync();
        await Expect(state).ToContainTextAsync("Independent");
    }

    [Fact]
    public async Task ExistingUsersCanTryAndRemoveAnEditableCopyOnMobile()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width: 390);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url);
        await page.Locator("[data-ws-new]").ClickAsync();
        var form = page.Locator("dialog[open]");
        await form.Locator("[name=name]").FillAsync("Pilot");
        await Expect(form.Locator("[name=from]")).ToHaveValueAsync("enterprise");
        await Expect(form.Locator("[name=inherit]")).Not.ToBeCheckedAsync();
        await form.Locator("[name=inherit]").CheckAsync();
        await form.Locator("[name=from]").SelectOptionAsync("#copy");
        await Expect(form.Locator("[name=inherit]")).ToBeHiddenAsync();
        await form.Locator("[name=from]").SelectOptionAsync("#empty");
        await Expect(form.Locator("[name=inherit]")).ToBeHiddenAsync();
        await form.Locator("[name=from]").SelectOptionAsync("github-factory");
        await Expect(form.Locator("[data-preset]")).ToContainTextAsync("KUGG_GITHUB_PR_REPOSITORY");
        await Expect(form.Locator("[data-preset]")).ToContainTextAsync("KUGG_GITHUB_MERGE_REPOSITORY");
        Assert.True(await form.EvaluateAsync<bool>("el => el.scrollWidth <= el.clientWidth"));
        await form.Locator("[name=from]").SelectOptionAsync("enterprise");
        await Expect(form.Locator("[name=inherit]")).Not.ToBeCheckedAsync();
        await Expect(form.Locator("[data-preset]")).ToBeVisibleAsync();
        await form.Locator("[type=submit]").ClickAsync();
        var row = page.Locator("[data-workspace=pilot]");
        await Expect(row).ToContainTextAsync("4 boards");
        await Expect(row).ToContainTextAsync("Independent");
        var remove = row.Locator("[data-ws-delete]");
        await remove.ClickAsync();
        await form.GetByRole(AriaRole.Textbox).FillAsync("pilot");
        await Expect(form.GetByRole(AriaRole.Button, new() { Name = "Delete workspace" })).ToBeDisabledAsync();
        await form.Locator("[value=no]").ClickAsync();
        await remove.ClickAsync();
        await form.GetByRole(AriaRole.Textbox).FillAsync("Pilot");
        await form.GetByRole(AriaRole.Button, new() { Name = "Delete workspace" }).ClickAsync();
        await Expect(row).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-workspace=demo-workspace]")).ToContainTextAsync("1 board");
    }
}
