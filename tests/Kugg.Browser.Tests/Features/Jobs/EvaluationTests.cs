using System.Net;
using System.Text.Json.Nodes;
using Kugg.Domain.Cards;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Jobs;

public sealed class EvaluationTests(BrowserFixture browser)
{
    [Fact]
    public async Task InsightsExplainsWhenEvaluationBecomesAvailableAndTabsOnlyScrollHorizontally()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        var job = await ws.RunAsync(ws.Source.Id, "Risky greeting");
        Assert.Equal("needs-human", job.Stage);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-insights");
        var tabs = page.Locator(".insights-tabs");
        await Expect(tabs).ToBeVisibleAsync();
        await page.EvaluateAsync("document.fonts.ready");
        Assert.True(await tabs.EvaluateAsync<bool>("el => el.scrollHeight === el.clientHeight"));
        await page.SetViewportSizeAsync(390, 800);
        await tabs.Locator("[data-insights-tab=evaluations]").ClickAsync();
        await Expect(page.Locator("#monitor-body")).ToContainTextAsync("Evaluate job becomes available");
        await Expect(page.Locator("#monitor-body [data-evaluate]")).ToHaveCountAsync(0);
        Assert.True(await tabs.EvaluateAsync<bool>("el => el.scrollWidth > el.clientWidth && el.scrollHeight === el.clientHeight"));
        await tabs.Locator("[data-insights-tab=evaluations]").PressAsync("End");
        var cards = tabs.Locator("[data-insights-tab=cards]");
        await Expect(cards).ToBeInViewportAsync();
        // A live update rebuilds the tab strip even when its selection has not changed.
        await page.EvaluateAsync("() => { shown.delete(document.getElementById('monitor-body')); renderMonitor(visible()) }");
        await Expect(cards).ToBeFocusedAsync();
        await Expect(cards).ToBeInViewportAsync();
        await cards.PressAsync("Home");
        await Expect(tabs.Locator("[data-insights-tab=overview]")).ToBeInViewportAsync();
    }

    [Fact]
    public async Task ResumedCustomBoardKeepsFailureHistorySeparateFromTheNewResult()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        WorkflowBoards.Neighbor(await ws.AddBoardAsync("neighbor", template: false));
        var repo = (await ws.BoardAsync("neighbor")).Id;
        var failed = await ws.RunAsync(repo, "Sequence", model: "inherited");
        Assert.Equal("failed", failed.Stage);
        var job = failed.Id;
        async Task<JsonNode> Preview() => JsonNode.Parse(await ws.GetTextAsync("/api/evaluation", ("repo", repo), ("job", job)))!;
        var first = await Preview();
        var revision = first["revision"]!.GetValue<string>();
        var edit = new { repo, job, revision };
        Assert.Equal(HttpStatusCode.OK, (await ws.PostAsync("/api/evaluation", edit)).Status);
        Assert.Equal(HttpStatusCode.Accepted, await ws.SubmitAsync(repo, failed, answer: "", interruptedAt: failed.Updated));
        var completed = await ws.SettledAsync(repo, job);
        Assert.Equal("done", completed.Stage);
        var later = await Preview();
        Assert.NotEqual(revision, later["revision"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Conflict, (await ws.PostAsync("/api/evaluation", edit)).Status);
        var saved = Assert.Single(later["history"]!.AsArray());
        Assert.NotEqual(completed.Ended, saved!["ended"]!.GetValue<DateTimeOffset>());
        Assert.True(saved["checks"]!.AsArray().Count < later["checks"]!.AsArray().Count);
    }

    [Fact]
    public async Task TraceEvaluatesTheSelectedVisitOfARepeatedStep()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        var folder = await ws.AddBoardAsync("guarded", template: false);
        WorkflowBoards.Guarded(folder);
        var config = Path.Combine(folder, "board.yaml");
        File.WriteAllText(config, File.ReadAllText(config).Replace("maxVisits: 3", "maxVisits: 4"));
        var repo = (await ws.BoardAsync("guarded")).Id;
        var job = await ws.RunAsync(repo, "Guarded card");
        Assert.Equal("needs-human", job.Stage);
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?board=" + Uri.EscapeDataString(repo) + "#view-boards");
        await page.Locator("#board .card .open-btn").ClickAsync();
        await page.Locator("[data-tab=timeline]").ClickAsync();
        var trace = page.Locator("#drawer .gantt");
        await Expect(trace).ToBeVisibleAsync();
        await Expect(trace.Locator("[data-evaluate]")).ToHaveCountAsync(0);
        Assert.Equal(HttpStatusCode.Accepted, await ws.SubmitAsync(repo, job, cancel: true));
        var loops = trace.Locator(".g-row").Filter(new() { HasText = "looper" }).Locator("[data-eval-visit]");
        await Expect(loops).ToHaveCountAsync(2);
        var visits = job.Steps.Where(s => s.Step == "looper").Select(s => s.WorkspaceRun!.Visit).ToArray();
        Assert.Equal(2, visits.Distinct().Count());
        var visit = visits.Last();
        await loops.Last.ClickAsync();
        var dialog = page.Locator("dialog.evaluation");
        await Expect(dialog.Locator(".handbook-help")).ToHaveAttributeAsync("href", new System.Text.RegularExpressions.Regex("#evaluate-jobs$"));
        await Expect(dialog.Locator("select[name=visit]")).ToHaveValueAsync(visit.ToString());
        await Expect(dialog.Locator(".eval-check")).ToHaveCountAsync(job.Steps.Count(s => s.WorkspaceRun?.Visit == visit));
        await dialog.Locator("[type=submit]").ClickAsync();
        await Expect(dialog.Locator("[role=status]")).ToContainTextAsync("saved");
        var state = JsonNode.Parse(await ws.GetTextAsync("/api/evaluation", ("repo", repo), ("job", job.Id)))!;
        Assert.Equal(visit, Assert.Single(state["history"]!.AsArray())!["visit"]!.GetValue<int>());
        await dialog.Locator("[data-dismiss]").ClickAsync();
        await Expect(trace).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page, "trace evaluation");
    }

    [Fact]
    public async Task EvaluateFinishedJobAndVisitFromDrawerAndInsights()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        var job = await ws.RejectAsync(ws.Source.Id);
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-jobs");
        await Expect(page.Locator(".job-row")).ToHaveCountAsync(1);
        await Expect(page.Locator(".job-row [data-evaluate]")).ToHaveCountAsync(0);
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-insights");
        await page.Locator("[data-insights-tab=evaluations]").ClickAsync();
        var evaluateRow = page.Locator("#monitor-body [data-evaluate='']");
        await evaluateRow.FocusAsync();
        await page.EvaluateAsync("""
            () => renderMonitor(visible().map(entry => ({...entry, job: {...entry.job, title: 'Updated title'}})))
            """);
        await Expect(evaluateRow).ToBeFocusedAsync();
        await evaluateRow.ClickAsync();
        await Expect(page.Locator("dialog.evaluation")).ToContainTextAsync("Report matched");
        await page.Locator("dialog.evaluation [data-dismiss]").ClickAsync();
        var evaluate = evaluateRow;
        await evaluate.ClickAsync();
        var dialog = page.Locator("dialog.evaluation");
        await Expect(dialog).ToContainTextAsync("Report matched");
        await dialog.GetByText("Cancel", new() { Exact = true }).ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        Assert.Empty(JsonNode.Parse(await ws.GetTextAsync("/api/evaluations"))!.AsArray());
        var first = JsonNode.Parse(await ws.GetTextAsync("/api/evaluation", ("repo", ws.Source.Id), ("job", job.Id)))!;
        Assert.Equal(HttpStatusCode.OK, (await ws.PostAsync("/api/evaluation", new
        {
            repo = ws.Source.Id, job = job.Id, revision = first["revision"]!.GetValue<string>(),
            ratings = new { goal = 1 }, reason = "Initial rating"
        })).Status);
        await evaluate.ClickAsync();
        await dialog.Locator("select[name=goal]").SelectOptionAsync("0");
        await dialog.Locator("[type=submit]").ClickAsync();
        await Expect(dialog.Locator("[role=status]")).ToContainTextAsync("Explain");
        await dialog.Locator("[name=reason]").FillAsync("The <request> did not match.");
        await dialog.Locator("[name=improvement]").FillAsync("Clarify the expected result.");
        var scope = dialog.Locator("[name=visit]");
        await scope.SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await Expect(dialog.Locator("[name=reason]")).ToHaveValueAsync("");
        await scope.SelectOptionAsync("");
        await Expect(dialog.Locator("[name=goal]")).ToHaveValueAsync("0");
        await Expect(dialog.Locator("[name=reason]")).ToHaveValueAsync("The <request> did not match.");
        await Expect(dialog.Locator("[name=improvement]")).ToHaveValueAsync("Clarify the expected result.");
        await dialog.Locator("[type=submit]").ClickAsync();
        await Expect(dialog.Locator("[role=status]")).ToContainTextAsync("saved");
        await Expect(dialog).ToContainTextAsync("The <request> did not match.");
        Assert.True(await dialog.EvaluateAsync<bool>("el => el.scrollWidth <= el.clientWidth"));
        await dialog.Locator("[data-dismiss]").ClickAsync();
        await page.Keyboard.PressAsync("Escape");
        await page.Locator("[data-insights-tab=overview]").ClickAsync();
        // A drawing between press and release takes the click with it, so let the page finish first.
        await Expect(page.Locator(".metric").Filter(new() { HasText = "Change failure rate" })).ToContainTextAsync("No delivery follow-ups yet");
        await page.Locator("[data-insights-tab=evaluations]").ClickAsync();
        await page.Locator("[data-eval-filter=metric]").SelectOptionAsync("goal");
        await Expect(page.Locator(".metric-grid")).ToContainTextAsync("1 / 1");
        await Expect(page.Locator(".eval-bar").First).ToContainTextAsync("0%");
        await page.ReloadAsync();
        await Expect(page.Locator("[data-evaluate]:not([data-evaluate=''])")).ToHaveCountAsync(2);
        await page.Locator("[data-evaluate]:not([data-evaluate=''])").First.ClickAsync();
        await Expect(dialog).ToContainTextAsync("Clarify the expected result.");
        await dialog.Locator("[name=history]").SelectOptionAsync("");
        await dialog.Locator("[name=visit]").SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await dialog.Locator("[name=improvement]").FillAsync("Visit only");
        await dialog.Locator("[name=history]").SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await dialog.Locator("[name=history]").SelectOptionAsync("");
        await Expect(scope).Not.ToHaveValueAsync("");
        await Expect(dialog.Locator("[name=improvement]")).ToHaveValueAsync("Visit only");
        await dialog.Locator("[type=submit]").ClickAsync();
        await Expect(dialog.Locator("[role=status]")).ToContainTextAsync("saved");
        await dialog.Locator("[data-dismiss]").ClickAsync();
        await page.Locator("[data-eval-filter=scope]").SelectOptionAsync("visit");
        await Expect(page.Locator(".metric-grid")).ToContainTextAsync("Evaluated visits");
        await page.Locator("[data-eval-filter=dimension]").SelectOptionAsync("skill");
        await Expect(page.Locator(".eval-bar").Last).ToContainTextAsync(job.Steps[0].Skills[0]);
        await page.Locator("[data-evaluate]:not([data-evaluate=''])").ClickAsync();
        await dialog.Locator("[data-delete-eval]").ClickAsync();
        await page.Locator("dialog.confirm[open] [value=no]").ClickAsync();
        await dialog.Locator("[data-delete-eval]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(dialog.Locator("[role=status]")).ToContainTextAsync("deleted");
        await dialog.Locator("[data-dismiss]").ClickAsync();
        await Expect(page.GetByText("No evaluations for this scope yet.", new() { Exact = false })).ToBeVisibleAsync();
        Assert.Equal(2, JsonNode.Parse(await ws.GetTextAsync("/api/evaluations"))!.AsArray().Count);
        Assert.Equal(job.Updated, Assert.Single((await ws.BoardAsync("dark-factory")).Jobs).Job.Updated);
    }

    [Fact]
    public async Task AFinishedCardAsksOneQuestionAndKeepsOneAnswer()
    {
        // Arrange
        await using var ws = await WorkflowWorkspace.CreateAsync();
        var job = await ws.RejectAsync(ws.Source.Id);
        async Task<JsonArray> Saved() => JsonNode.Parse(await ws.GetTextAsync("/api/evaluation", ("repo", ws.Source.Id), ("job", job.Id)))!["history"]!.AsArray();
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?board=" + Uri.EscapeDataString(ws.Source.Id) + "#view-boards");
        await page.Locator("#board .card .open-btn").ClickAsync();
        var sut = page.Locator("#d-verdict");
        await Expect(sut).ToContainTextAsync("Did this job turn out well?");
        await Expect(page.Locator("#drawer .d-actions [data-evaluate]")).ToHaveCountAsync(0);

        // Act: say no, and keep the text while the card refreshes under it
        await sut.Locator("[data-verdict=no]").ClickAsync();
        await sut.Locator("textarea").FillAsync("It <never> asked about tests.");
        await page.EvaluateAsync("() => refreshDrawer()");
        await Expect(sut.Locator("textarea")).ToHaveValueAsync("It <never> asked about tests.");
        await BrowserLayout.CheckAsync(page, "job question");
        await sut.Locator("[type=submit]").ClickAsync();

        // Assert
        await Expect(sut).ToContainTextAsync("This job did not turn out well.");
        await Expect(sut).ToContainTextAsync("It <never> asked about tests.");
        await Expect(sut.Locator("[data-verdict-edit]")).ToBeFocusedAsync();
        var first = Assert.Single(await Saved())!;
        Assert.False(first["good"]!.GetValue<bool>());
        Assert.Equal("It <never> asked about tests.", first["improvement"]!.GetValue<string>());

        // A changed answer replaces the first one and survives a reload.
        await sut.Locator("[data-verdict-edit]").ClickAsync();
        await sut.Locator("[data-verdict=yes]").ClickAsync();
        await Expect(sut).ToContainTextAsync("This job turned out well.");
        Assert.True(Assert.Single(await Saved())!["good"]!.GetValue<bool>());
        await page.ReloadAsync();
        await page.Locator("#board .card .open-btn").ClickAsync();
        await Expect(sut).ToContainTextAsync("This job turned out well.");

        // The answer is not a detailed evaluation, and it can be taken back.
        await sut.Locator("[data-verdict-edit]").ClickAsync();
        await sut.Locator("[data-verdict-remove]").ClickAsync();
        await Expect(sut.Locator("[data-verdict-remove]")).ToHaveCountAsync(0);
        await Expect(sut).ToContainTextAsync("Did this job turn out well?");
        Assert.Empty(await Saved());
    }

    [Fact]
    public async Task PreviewRejectsStaleEvidenceAndInvalidRatings()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        var repo = ws.Source.Id;
        var job = (await ws.RejectAsync(repo)).Id;
        async Task<JsonNode> Preview() => JsonNode.Parse(await ws.GetTextAsync("/api/evaluation", ("repo", repo), ("job", job)))!;
        var preview = await Preview();
        var revision = preview["revision"]!.GetValue<string>();
        var check = preview["checks"]![0]!;
        Assert.True(check["matches"]!.GetValue<bool>());
        const string api = "/api/evaluation";
        Assert.Equal(HttpStatusCode.BadRequest, (await ws.PostAsync(api, new { repo, job, revision, visit = -1 })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ws.PostAsync(api, new { repo, job, revision, ratings = new { goal = 2 }, reason = "Invalid" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ws.PostAsync(api, new { repo, job, revision, ratings = new { goal = 0 } })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ws.PostAsync(api, new { repo, job, revision, delete = Guid.NewGuid() })).Status);
        var report = Assert.Single(ws.CardFiles($"{job}/{check["report"]}"));
        File.AppendAllText(report, "Changed after delivery");
        Assert.Equal(HttpStatusCode.Conflict, (await ws.PostAsync(api, new { repo, job, revision })).Status);
        var changed = await Preview();
        Assert.False(changed["checks"]![0]!["matches"]!.GetValue<bool>());
        Assert.Empty(changed["history"]!.AsArray());
        File.Delete(report);
        Assert.Null((await Preview())["checks"]![0]!["matches"]);
        var paused = await ws.RunAsync(repo, "Risky greeting");
        Assert.Equal("needs-human", paused.Stage);
        Assert.Equal(HttpStatusCode.Conflict, (await ws.GetAsync(api, ("repo", repo), ("job", paused.Id))).Status);
    }
}
