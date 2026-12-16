using System.Net;
using Kugg.Engine;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class EnterpriseDemoTests(BrowserFixture browser)
{
    [Theory]
    [InlineData("Fast enterprise greeting", "story")]
    [InlineData("Unclear enterprise greeting", "bug")]
    [InlineData("issue: Missing enterprise greeting", "issue")]
    public async Task TheSameCardTravelsFromIntakeToSharedReview(string request, string type)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        var started = await ws.StartAsync(ws.Source.Id, request, auto: true);
        Assert.True(started.Status == HttpStatusCode.Accepted, started.Text);
        var id = started.Text.Trim() + "~orchestrator";

        Task<Card> NextStop(int after = 0) => WorkflowWorkspace.WaitForAsync(async () =>
        {
            foreach (var board in new[] { "orchestrator", "bug-factory", "dark-factory" })
            {
                var entry = (await ws.BoardAsync(board)).Jobs.SingleOrDefault();
                if (entry == null || entry.Live || entry.Job.Workflow!.Visit <= after) continue;
                Assert.True(entry.Job.Stage != "failed", entry.Job.Note);
                if (entry.Job.Stage is "needs-human" or "merged" or "rejected") return entry.Job;
            }
            return null;
        }, "the card to finish or ask for help", seconds: 100, pollMilliseconds: 350);

        var card = await NextStop();
        if (type == "bug")
        {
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
            card = await NextStop(card.Workflow.Visit);
        }
        Assert.Equal("merged", card.Stage);
        Assert.Equal(id, card.Id);
        Assert.Equal(type, card.Type);
        Assert.Equal("dark-factory", card.Workflow!.CurrentWorkspace);
        Assert.Empty((await ws.BoardAsync("orchestrator")).Jobs);
        Assert.Empty((await ws.BoardAsync("bug-factory")).Jobs);
        Assert.Single((await ws.BoardAsync("dark-factory")).Jobs);
        Assert.Contains(card.Events, e => e.StepId == "triage" && e.Outcome == type.ToUpperInvariant());
        Assert.Contains(card.CardFields!, f => f.Id == "classification");
        Assert.Contains(card.CardFields!, f => f.Id == "acceptance" && f.Scenarios?.Count == 1);
        Assert.Contains(card.Events, e => e.StepId == "review" && e.Outcome == "PASS");
        Assert.Contains(card.Events, e => e.StepId == "approve" && e.Outcome == "APPROVED");
        if (type == "story")
        {
            Assert.DoesNotContain("bug-factory", card.BoardVersions.Keys);
            Assert.Contains(card.Events, e => e.StepId == "spec" && e.Outcome == "READY_TO_BUILD");
            Assert.Contains(card.Steps, s => s.Step == "builder");
        }
        else
        {
            Assert.Contains("bug-factory", card.BoardVersions.Keys);
            Assert.Contains(card.CardFields!, f => f.Id == (type == "bug" ? "reproduction" : "problem"));
            Assert.DoesNotContain(card.Steps, s => s.Step == "spec-writer");
            Assert.Equal(2, card.Steps.Count(s => s.Step == "fixer"));
            Assert.Equal(2, card.Steps.Count(s => s.Step == "checks" && s.WorkspaceRun?.Workspace == "bug-factory"));
            Assert.Equal(["CHANGES", "PASS"], card.Steps.Where(s => s.Step == "verifier").Select(s => s.Outcome));
            Assert.Contains(card.Events, e => e.StepId == "verify" && e.Destination == "workspace/dark-factory/review");
            Assert.Equal("Hello.", File.ReadAllText(Path.Combine(ws.Repo, "greeting.txt")).Trim());
            if (type == "issue")
            {
                Assert.Equal(["CHANGES", "PASS", "PASS"], card.Steps.Where(s => s.Step == "code").Select(s => s.Outcome));
                Assert.Contains(card.Events, e => e.StepId == "review" && e.Destination == "build");
                Assert.Contains(card.Events, e => e.StepId == "gate" && e.Outcome == "PASS");
                Assert.Contains(card.Events, e => e.StepId == "acceptance" && e.Outcome == "PASS");
            }
        }
    }

    [Theory]
    [InlineData("Text enterprise greeting", false)]
    [InlineData("Text and code enterprise greeting", true)]
    public async Task ADecidedTextEditSkipsSpecificationChecksAndReview(string request, bool needsSpec)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        var started = await ws.StartAsync(ws.Source.Id, request, auto: true);
        Assert.True(started.Status == HttpStatusCode.Accepted, started.Text);

        var card = await WorkflowWorkspace.WaitForAsync(async () =>
        {
            var entry = (await ws.BoardAsync("dark-factory")).Jobs.SingleOrDefault();
            if (entry == null || entry.Live) return null;
            Assert.True(entry.Job.Stage != "failed", entry.Job.Note);
            return entry.Job.Stage is "needs-human" or "merged" ? entry.Job : null;
        }, "the text edit to merge or ask", seconds: 100, pollMilliseconds: 350);

        Assert.Equal("task", card.Type);
        Assert.Contains(card.Events, e => e.StepId == "triage" && e.Outcome == "TEXT_EDIT" && e.Destination == "workspace/dark-factory/edit");
        Assert.Empty((await ws.BoardAsync("orchestrator")).Jobs);
        if (needsSpec)
        {
            // The editor found more than wording: the card takes the full path from the specification.
            Assert.Contains(card.Events, e => e.StepId == "edit" && e.Outcome == "NEEDS_SPEC" && e.Destination == "spec");
            Assert.Contains(card.Steps, s => s.Step == "spec-writer");
            Assert.False(File.Exists(Path.Combine(ws.Repo, "docs", "greeting.md")));
            return;
        }
        Assert.Equal("merged", card.Stage);
        Assert.Contains(card.Events, e => e.StepId == "edit" && e.Outcome == "DONE" && e.Destination == "pr");
        Assert.Contains(card.Events, e => e.StepId == "approve" && e.Outcome == "APPROVED");
        Assert.Equal(["intake", "dispatcher", "editor", "pr-create", "approver", "merge"], card.Steps.Select(s => s.Step));
        Assert.Contains("Updated wording.", File.ReadAllText(Path.Combine(ws.Repo, "docs", "greeting.md")));
    }

    [Fact]
    public async Task ABuiltChangeThatTouchesOnlyDocumentationSkipsAcceptanceAndReview()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        var started = await ws.StartAsync(ws.Source.Id, "Docs only enterprise greeting", auto: true);
        Assert.True(started.Status == HttpStatusCode.Accepted, started.Text);

        var card = await WorkflowWorkspace.WaitForAsync(async () =>
        {
            var entry = (await ws.BoardAsync("dark-factory")).Jobs.SingleOrDefault();
            if (entry == null || entry.Live) return null;
            Assert.True(entry.Job.Stage is not ("failed" or "needs-human"), entry.Job.Note);
            return entry.Job.Stage == "merged" ? entry.Job : null;
        }, "the documentation change to merge", seconds: 100, pollMilliseconds: 350);

        Assert.Contains(card.Events, e => e.StepId == "triage" && e.Outcome == "STORY");
        Assert.Contains(card.Events, e => e.StepId == "gate" && e.Outcome == "DOCS_ONLY" && e.Destination == "pr");
        Assert.Equal(["intake", "dispatcher", "spec-writer", "builder", "checks", "pr-create", "approver", "merge"], card.Steps.Select(s => s.Step));
    }

    [Fact]
    public async Task WorkColumnsFollowTheirBoardAndFinalColumnsShareABlackTintWithDistinctIcons()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width: 1600);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-boards");
        var rows = page.Locator("#board .board-row");
        await Expect(rows).ToHaveCountAsync(3);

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
        Assert.Equal(3, colours.Count);

        var rejected = rows.Locator(".lane[aria-label='Rejected']");
        var done = rows.Locator(".lane[aria-label='Done']");
        await Expect(rejected).ToHaveCSSAsync("--tint", "#000000");
        await Expect(done).ToHaveCSSAsync("--tint", "#000000");
        var finalBackground = await rejected.EvaluateAsync<string>("el => getComputedStyle(el).backgroundColor");
        Assert.DoesNotContain(finalBackground, colours);
        await Expect(done).ToHaveCSSAsync("background-color", finalBackground);
        await Expect(rejected.Locator(".lane-head .ico")).ToHaveCSSAsync("color", "rgb(255, 79, 79)");
        await Expect(done.Locator(".lane-head .ico")).ToHaveCSSAsync("color", "rgb(108, 140, 255)");
    }

    [Fact]
    public async Task OnlyTheOrchestratorAcceptsNewWorkAndRejectsDuplicatesBeforeHandoff()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width: 1600);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-boards");
        var rows = page.Locator("#board .board-row");
        await Expect(rows.Locator(".board-row-head h2")).ToHaveTextAsync(["Orchestrator", "Bug Factory", "Dark Factory"]);
        await Expect(rows.Last.Locator(".board-row-head")).ToBeInViewportAsync();
        await Expect(rows.First.Locator(".board-summary")).ToContainTextAsync("0 cards");
        await rows.First.Locator(".board-name").ClickAsync();
        await Expect(rows.First.Locator("[data-fold]")).ToHaveAttributeAsync("aria-expanded", "false");
        await page.ReloadAsync();
        await Expect(rows.First.Locator("[data-fold]")).ToHaveAttributeAsync("aria-expanded", "false");
        await rows.First.Locator("[data-fold]").PressAsync("Enter");
        await Expect(rows.First.Locator("[data-fold]")).ToBeFocusedAsync();
        await Expect(rows.Locator("[aria-label='Needs you']")).ToHaveCountAsync(3);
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
        var card = await ws.RunAsync(ws.Source.Id, "Reject enterprise greeting");
        Assert.Equal("rejected", card.Stage);
        Assert.Single(card.BoardVersions);
        Assert.DoesNotContain(card.Steps, s => s.Step == "dispatcher");
    }

    [Fact]
    public async Task SavingEnterpriseOnTheStandaloneDemoShowsAllBoardsWithoutRestart()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-workspaces");
        var edit = page.Locator("[data-ws-rename]");
        await edit.ClickAsync();
        var form = page.Locator("dialog[open]");
        var template = form.Locator("[name=template]");
        await Expect(template).ToHaveValueAsync("dark-factory");
        await template.SelectOptionAsync("enterprise");
        await Expect(form.Locator("[data-boards] input:checked")).ToHaveCountAsync(3);
        await Expect(form.Locator("[name=replace]")).ToBeVisibleAsync();
        await form.GetByRole(AriaRole.Button, new() { Name = "Save workspace" }).ClickAsync();
        await Expect(form).ToBeVisibleAsync();
        await Expect(page.Locator("[data-edit-board]")).ToHaveCountAsync(1);
        await form.Locator("[name=replace]").CheckAsync();
        await form.GetByRole(AriaRole.Button, new() { Name = "Save workspace" }).ClickAsync();
        await Expect(page.Locator("[data-workspace=demo-workspace]")).ToContainTextAsync("Inherits from Enterprise");
        await Expect(page.Locator(".ws-row:has([data-edit-board]) .ws-name")).ToHaveTextAsync(["Orchestrator", "Bug Factory", "Dark Factory"]);
        await Expect(page.Locator(".ws-link-state")).ToHaveTextAsync(["Inherited", "Inherited", "Inherited"]);
        await edit.ClickAsync();
        await Expect(template).ToHaveValueAsync("enterprise");
        await form.Locator("[name=inherit]").UncheckAsync();
        await Expect(form.Locator("[name=importBoard] [value=enterprise]")).ToHaveCountAsync(0);
        await form.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(page.Locator("[data-edit-board]")).ToHaveCountAsync(3);
        await page.Locator("[data-monitor='boards']").First.ClickAsync();
        await Expect(page.Locator("#board .board-row-head h2")).ToHaveTextAsync(["Orchestrator", "Bug Factory", "Dark Factory"]);
        await Expect(page.Locator("#board .lane-trigger")).ToHaveCountAsync(1);
        await page.ReloadAsync();
        await Expect(page.Locator("#board .board-row-head h2")).ToHaveTextAsync(["Orchestrator", "Bug Factory", "Dark Factory"]);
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
        var labels = page.Locator(".ws-link-state");
        await Expect(labels).ToHaveTextAsync(["Inherited", "Independent", "Inherited"]);
        await edit.ClickAsync();
        await Expect(form.Locator("[data-boards] input:checked")).ToHaveCountAsync(2);
        await inherit.UncheckAsync();
        await form.Locator("[type=submit]").ClickAsync();
        await Expect(labels).ToHaveTextAsync(["Independent", "Independent", "Independent"]);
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
        await form.Locator("[name=from]").SelectOptionAsync("enterprise");
        await Expect(form.Locator("[name=inherit]")).Not.ToBeCheckedAsync();
        await Expect(form.Locator("[data-preset]")).ToBeVisibleAsync();
        await form.Locator("[type=submit]").ClickAsync();
        var row = page.Locator("[data-workspace=pilot]");
        await Expect(row).ToContainTextAsync("3 boards");
        await Expect(row).ToContainTextAsync("Independent");
        var remove = row.Locator("[data-ws-delete]");
        await remove.ClickAsync();
        await form.GetByRole(AriaRole.Textbox).FillAsync("pilot");
        await Expect(form.GetByRole(AriaRole.Button, new() { Name = "Delete workspace" })).ToBeDisabledAsync();
        await form.GetByText("Keep workspace").ClickAsync();
        await remove.ClickAsync();
        await form.GetByRole(AriaRole.Textbox).FillAsync("Pilot");
        await form.GetByRole(AriaRole.Button, new() { Name = "Delete workspace" }).ClickAsync();
        await Expect(row).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-workspace=demo-workspace]")).ToContainTextAsync("1 board");
    }
}
