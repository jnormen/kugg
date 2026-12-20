using System.Net;
using Kugg.Engine;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class EnterpriseDemoTests(BrowserFixture browser)
{
    private static Task<Card> NextStop(WorkflowWorkspace ws, int after = 0) =>
        WorkflowWorkspace.WaitForAsync(async () =>
        {
            foreach (var board in await ws.BoardsAsync())
            {
                var entry = board.Jobs.SingleOrDefault();
                if (entry == null || entry.Live || entry.Job.Workflow!.Visit <= after) continue;
                Assert.True(entry.Job.Stage != "failed", entry.Job.Note);
                if (entry.Job.Stage is "needs-human" or "merged" or "rejected") return entry.Job;
            }
            return null;
        }, "the card to finish or ask for help", seconds: 100, pollMilliseconds: 350);

    [Theory]
    [InlineData("bug-factory", "Standalone enterprise greeting", "bug", "merged")]
    [InlineData("ux-factory", "Fast standalone enterprise greeting", "story", "needs-human")]
    public async Task SpecialistIntakeClassifiesAndRunsWithoutAnOrchestrator(string templateId, string request, string type, string stage)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        var created = await ws.PostAsync("/api/board-editor/create", new
        {
            repository = ws.Source.RepositoryId, id = "studio", name = "Studio", template = true, templateId
        });
        Assert.True(created.Status == HttpStatusCode.OK, created.Text);
        var board = await ws.BoardAsync("studio");
        var card = await ws.RunAsync(board.Id, request, auto: true);
        Assert.True(card.Stage == stage, card.Note);
        Assert.Equal(type, card.Type);
        Assert.Equal("studio", Assert.Single(card.BoardVersions.Keys));
        Assert.DoesNotContain(card.Steps, step => step.Step == "dispatcher");
        if (type == "bug")
        {
            Assert.Equal(2, card.Steps.Count(s => s.Step == "fixer"));
            Assert.Contains(card.Steps, step => step.Step == "merge");
        }
        else
        {
            Assert.Equal("present", card.Workflow!.PausedAt);
            Assert.Equal("Approve", card.Workflow.QuestionColumn);
            Assert.Equal(HttpStatusCode.Accepted, await ws.SubmitAsync(board.Id, card));
            var approved = await ws.SettledAsync(board.Id, card.Id);
            Assert.Equal("done", approved.Stage);
            Assert.DoesNotContain(approved.Steps, step => step.Step is "builder" or "checks" or "pr-create" or "merge");
            Assert.False(File.Exists(Path.Combine(ws.Repo, "greeting.txt")));
        }
    }

    [Fact]
    public async Task UnclearWorkWaitsForScopeThenForVisualFeedbackEvenOnAuto()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        var started = await ws.StartAsync(ws.Source.Id, "Fast UX enterprise greeting", auto: true);
        Assert.True(started.Status == HttpStatusCode.Accepted, started.Text);
        var question = await NextStop(ws);
        Assert.Equal("triage", question.Workflow!.PausedAt);
        Assert.Equal(HttpStatusCode.Accepted, await ws.SubmitAsync(ws.Source.Id, question, "Add a greeting screen."));
        var preview = await NextStop(ws, question.Workflow.Visit);
        Assert.Equal("present", preview.Workflow!.PausedAt);
        Assert.Equal("ux-factory", preview.Workflow.CurrentWorkspace);
        Assert.Equal("Approve", preview.Workflow.QuestionColumn);
        Assert.DoesNotContain(preview.Steps, s => s.Step is "spec-writer" or "builder" or "checks" or "pr-create" or "merge");

        const string board = "demo-workspace/ux-factory";
        await using var context = await browser.NewContextAsync(width: 1440);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-boards");
        await page.Locator($"[data-row='{board}'] .lane[aria-label='Approve'] .card [data-reply]").ClickAsync();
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
        var revised = await NextStop(ws, preview.Workflow.Visit);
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
        var done = await NextStop(ws, revised.Workflow.Visit);
        Assert.Equal("merged", done.Stage);
        Assert.Equal("dark-factory", done.Workflow!.CurrentWorkspace);
        Assert.Contains(done.Steps, s => s.Step == "spec-writer");
        Assert.Contains(done.Steps, s => s.Step == "critic");
        Assert.Contains(done.Steps, s => s.Step == "builder");
        Assert.Contains(done.Steps, s => s.Step == "checks");
        Assert.Equal("Hello.", File.ReadAllText(Path.Combine(ws.Repo, "greeting.txt")).Trim());
    }

    [Fact]
    public async Task ServiceWorkReachesSpecificationWithoutAVisualDecision()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        var started = await ws.StartAsync(ws.Source.Id, "Fast REST endpoint enterprise greeting", auto: true);
        Assert.True(started.Status == HttpStatusCode.Accepted, started.Text);
        var card = await NextStop(ws);
        Assert.Equal("merged", card.Stage);
        Assert.Equal("dark-factory", card.Workflow!.CurrentWorkspace);
        Assert.DoesNotContain("ux-factory", card.BoardVersions.Keys);
        Assert.Contains(card.Events, e => e.StepId == "triage" && e.Destination == "workspace/dark-factory/spec");
        Assert.Contains(card.Steps, step => step.Step == "builder");
    }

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

        var card = await NextStop(ws);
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
            card = await NextStop(ws, card.Workflow.Visit);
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
            Assert.Equal(["CHANGES", "PASS"], card.Steps.Where(s => s.Step == "critic").Select(s => s.Outcome));
            Assert.Equal(2, card.Steps.Count(s => s.Step == "spec-writer"));
            var criterion = Assert.Single(card.CardFields!.Single(f => f.Id == "acceptance").Scenarios!);
            Assert.Equal("AC-1", criterion.Id);
            Assert.Contains("final character must be a period", criterion.Then);
            Assert.Equal(2, card.Steps.Count(s => s.Step == "builder"));
            Assert.Equal(["CHANGES", "PASS", "PASS"], card.Steps.Where(s => s.Step == "acceptance").Select(s => s.Outcome));
            Assert.Contains(card.Events, e => e.StepId == "acceptance" && e.Outcome == "CHANGES" && e.Destination == "build");
            Assert.Equal("Hello.\n", await ws.GitAsync("show", "main:greeting.txt"));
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
    public async Task ADecidedTextEditSkipsSpecificationButKeepsCodeHealth(string request, bool needsSpec)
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
        Assert.Contains(card.Events, e => e.StepId == "edit" && e.Outcome == "DONE" && e.Destination == "review-text");
        Assert.Contains(card.Events, e => e.StepId == "approve" && e.Outcome == "APPROVED");
        Assert.Equal(["intake", "dispatcher", "editor", "health", "pr-create", "approver", "merge"], card.Steps.Select(s => s.Step));
        Assert.Contains("Updated wording.", File.ReadAllText(Path.Combine(ws.Repo, "docs", "greeting.md")));
    }

    [Fact]
    public async Task DocumentationSkipsAcceptanceButKeepsCodeHealth()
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
        Assert.Contains(card.Events, e => e.StepId == "gate" && e.Outcome == "DOCS_ONLY" && e.Destination == "review-text");
        Assert.Equal(["intake", "dispatcher", "spec-writer", "critic", "builder", "checks", "health", "pr-create", "approver", "merge"], card.Steps.Select(s => s.Step));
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
        await Expect(rejected.Locator(".lane-head .ico")).ToHaveCSSAsync("color", "rgb(255, 79, 79)");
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
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width: 1600);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-boards");
        var rows = page.Locator("#board .board-row");
        await Expect(rows.Locator(".board-row-head h2")).ToHaveTextAsync(["Orchestrator", "Bug Factory", "Dark Factory", "UX Factory"]);
        await Expect(rows.Nth(2).Locator(".board-row-head")).ToBeInViewportAsync();
        await Expect(rows.First.Locator(".board-summary")).ToContainTextAsync("0 cards");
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
        var edit = page.Locator("[data-ws-rename]");
        await LiveChecks.ClickDuringBoardLoadAsync(page, edit,
            () => page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-workspaces"), page.Locator("[data-edit-board]"));
        var form = page.Locator("dialog[open]");
        var template = form.Locator("[name=template]");
        await Expect(template).ToHaveValueAsync("dark-factory");
        await template.SelectOptionAsync("enterprise");
        await Expect(form.Locator("[data-boards] input:checked")).ToHaveCountAsync(4);
        await Expect(form.Locator("[name=replace]")).ToBeVisibleAsync();
        await form.GetByRole(AriaRole.Button, new() { Name = "Save workspace" }).ClickAsync();
        await Expect(form).ToBeVisibleAsync();
        await Expect(page.Locator("[data-edit-board]")).ToHaveCountAsync(1);
        await form.Locator("[name=replace]").CheckAsync();
        await form.GetByRole(AriaRole.Button, new() { Name = "Save workspace" }).ClickAsync();
        await Expect(page.Locator("[data-workspace=demo-workspace]")).ToContainTextAsync("Inherits from Enterprise");
        await Expect(page.Locator(".ws-row:has([data-edit-board]) .ws-name")).ToHaveTextAsync(["Orchestrator", "Bug Factory", "Dark Factory", "UX Factory"]);
        await Expect(page.Locator(".ws-link-state")).ToHaveTextAsync(["Inherited", "Inherited", "Inherited", "Inherited"]);
        await edit.ClickAsync();
        await Expect(template).ToHaveValueAsync("enterprise");
        await form.Locator("[name=inherit]").UncheckAsync();
        await Expect(form.Locator("[name=importBoard] [value=enterprise]")).ToHaveCountAsync(0);
        await form.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(page.Locator("[data-edit-board]")).ToHaveCountAsync(4);
        await page.Locator("[data-monitor='boards']").First.ClickAsync();
        await Expect(page.Locator("#board .board-row-head h2")).ToHaveTextAsync(["Orchestrator", "Bug Factory", "Dark Factory", "UX Factory"]);
        await Expect(page.Locator("#board .lane-trigger")).ToHaveCountAsync(1);
        await page.ReloadAsync();
        await Expect(page.Locator("#board .board-row-head h2")).ToHaveTextAsync(["Orchestrator", "Bug Factory", "Dark Factory", "UX Factory"]);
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
        await Expect(labels).ToHaveTextAsync(["Inherited", "Independent", "Inherited", "Inherited"]);
        await edit.ClickAsync();
        await Expect(form.Locator("[data-boards] input:checked")).ToHaveCountAsync(3);
        await inherit.UncheckAsync();
        await form.Locator("[type=submit]").ClickAsync();
        await Expect(labels).ToHaveTextAsync(["Independent", "Independent", "Independent", "Independent"]);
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
        await form.GetByText("Keep workspace").ClickAsync();
        await remove.ClickAsync();
        await form.GetByRole(AriaRole.Textbox).FillAsync("Pilot");
        await form.GetByRole(AriaRole.Button, new() { Name = "Delete workspace" }).ClickAsync();
        await Expect(row).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-workspace=demo-workspace]")).ToContainTextAsync("1 board");
    }
}
