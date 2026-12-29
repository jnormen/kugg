using System.Text.RegularExpressions;
using Kugg.Browser.Tests.Infrastructure.Hosting;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Jobs;

public sealed class JobsTests(BrowserFixture browser)
{
    private static readonly Dictionary<string, string[]> FilterTones = new()
    {
        ["needs"] = ["tone-warn"],
        ["running"] = [],
        ["failed"] = ["tone-stop"],
        ["rejected"] = ["tone-quiet"],
        ["cancelled"] = ["tone-quiet"],
        ["done"] = ["tone-done"]
    };

    private static async Task<IPage> OpenJobsAsync(IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs", new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        await page.WaitForFunctionAsync("() => typeof firstPoll !== 'undefined' && firstPoll.then(() => { clearTimeout(pollTimer); return true })");
        await Expect(page.Locator("[data-monitor=jobs]")).ToHaveAttributeAsync("aria-current", "page");
        return page;
    }

    private static Task<int> CountAsync(ILocator chip) => chip.Locator(".count").EvaluateAsync<int>("el => Number(el.textContent)");

    [Theory]
    [InlineData(ReducedMotion.NoPreference, "job-pulse")]
    [InlineData(ReducedMotion.Reduce, "none")]
    public async Task OnlyJobsThatWorkOrWaitHaveAPulsingFrame(ReducedMotion motion, string animation)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(1440);
        var page = await context.NewPageAsync();
        await page.EmulateMediaAsync(new() { ReducedMotion = motion });

        // Act
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".is-needs .job-row:not(.sk-row)").First).ToBeVisibleAsync();

        // Assert
        Task<string[]> Frames(string rows) => page.Locator(rows).EvaluateAllAsync<string[]>(
            "rows => rows.map(row => getComputedStyle(row, '::after')).map(s => s.content === 'none' ? 'still' : s.animationName)");
        var needs = await Frames(".is-needs .job-row");
        var running = await Frames(".is-running .job-row");
        var finished = await Frames(".job-group:not(.is-needs, .is-running) .job-row");
        Assert.NotEmpty(needs);
        Assert.NotEmpty(running);
        Assert.NotEmpty(finished);
        Assert.All(needs.Concat(running), frame => Assert.Equal(animation, frame));
        Assert.All(finished, frame => Assert.Equal("still", frame));
    }

    [Theory, ClassData<DashboardConfigurations>]
    public async Task CardTitleShowsTheOriginalTriggerAfterTakeover(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards");
        ILocator Source(string id) => page.Locator($".card[data-job^='{id}-'] .c-title .c-source");
        await Expect(Source("004")).ToHaveAccessibleNameAsync("Started via Codex");
        await Expect(Source("005")).ToHaveAccessibleNameAsync("Started via Claude Code");
        await Expect(Source("006")).ToHaveAccessibleNameAsync("Started via GitHub Copilot");
        await Expect(Source("001")).ToHaveAccessibleNameAsync("Started via Dashboard");
        await page.EvaluateAsync("""
            () => {
              const job = id => data.repos[0].jobs.find(e => e.job.id.startsWith(id)).job
              job('004').tool = 'claude'
              job('005').sourceCli = null
              job('006').source = null
              render()
            }
            """);
        await Expect(Source("004")).ToHaveAttributeAsync("title", "Started via Codex");
        await Expect(Source("005")).ToHaveAccessibleNameAsync("Started via CLI / MCP");
        await Expect(Source("006")).ToHaveCountAsync(0);
        await BrowserLayout.CheckAsync(page, "card source icons");
        await Source("004").ClickAsync();
        await Expect(page.Locator("#d-title")).ToHaveTextAsync("Make acceptance criteria readable");
    }

    [Fact]
    public async Task ClickOpensTheJob_When_TheListChangesWhileTheButtonIsHeld()
    {
        // Arrange
        await using var context = await browser.NewContextAsync(1440);
        var page = await OpenJobsAsync(context);
        var job = page.Locator("#monitor-body .monitor-open-job").First;
        var id = await job.GetAttributeAsync("data-job");
        var box = (await job.BoundingBoxAsync())!;
        await page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);

        // Act
        await page.Mouse.DownAsync();
        await page.EvaluateAsync("""
            id => {
              data.repos.flatMap(r => r.jobs).find(e => e.job.id === id).job.title = 'Changed while pressed'
              pollLoop()
              return new Promise(done => setTimeout(done, 150))
            }
            """, id);
        await page.Mouse.UpAsync();

        // Assert
        await Expect(page.Locator($"#board .card[data-job='{id}']")).ToBeVisibleAsync();
        await Expect(page.Locator($"#board .card[data-job='{id}']")).ToContainTextAsync("Changed while pressed");
    }

    [Theory]
    [InlineData(1440, true)]
    [InlineData(1440, false)]
    [InlineData(390, true)]
    [InlineData(390, false)]
    public async Task DashboardAndHandbookStayDarkWithAnySystemOrStoredPreference(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        await context.AddInitScriptAsync("localStorage.setItem('factory.theme', 'light')");
        var page = await OpenJobsAsync(context);
        await Expect(page.Locator("#theme")).ToHaveCountAsync(0);
        await Expect(page.Locator("html")).ToHaveCSSAsync("color-scheme", "dark");
        await Expect(page.Locator(".factory-rail a .rail-tile svg").First).ToHaveCSSAsync("filter", "none");
        foreach (var route in new[] { "/guide", "/guide/wiki/intro" })
        {
            await page.GotoAsync(route);
            await Expect(page.Locator("html")).ToHaveCSSAsync("color-scheme", "dark");
        }
        Assert.Equal(dark, await page.EvaluateAsync<bool>("matchMedia('(prefers-color-scheme: dark)').matches"));
    }

    [Theory, ClassData<DashboardConfigurations>]
    public async Task AllJobsShowBadgeTitleAndTime(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await OpenJobsAsync(context);
        var all = page.Locator("[data-jobs-all]");
        await Expect(all).ToHaveAttributeAsync("aria-pressed", "true");
        var total = await CountAsync(all);
        Assert.True(total > 1);
        var rows = page.Locator("#monitor-body .job-row");
        await Expect(rows).ToHaveCountAsync(total);
        foreach (var part in new[] { ".jr-type[role=img]", ".monitor-open-job", ".jr-when" })
            await Expect(rows.Locator(part)).ToHaveCountAsync(total);
        await BrowserLayout.CheckAsync(page, "all demo jobs");
    }

    [Theory, ClassData<DashboardConfigurations>]
    public async Task FilterShowsOnlyItsJobsAndAllRestoresList(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await OpenJobsAsync(context);
        foreach (var kind in FilterTones.Keys)
            await CheckFilterAndRestoreAsync(page, kind);
    }

    private static async Task CheckFilterAndRestoreAsync(IPage page, string kind)
    {
        var chip = page.Locator($"[data-jobs-filter={kind}]");
        var all = page.Locator("[data-jobs-all]");
        if (!await chip.IsVisibleAsync()) await page.Locator("[data-more-filters]").ClickAsync();
        var count = await CountAsync(chip);
        await chip.ClickAsync();
        await Expect(chip).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(all).ToHaveAttributeAsync("aria-pressed", "false");
        foreach (var other in FilterTones.Keys.Where(k => k != kind))
            await Expect(page.Locator($"[data-jobs-filter={other}]")).ToHaveAttributeAsync("aria-pressed", "false");
        var rows = page.Locator("#monitor-body .job-row");
        await Expect(rows).ToHaveCountAsync(count);
        if (count == 0) await Expect(page.Locator("#monitor-body .lane-empty")).ToHaveTextAsync("No job matches these filters.");
        var tones = await rows.EvaluateAllAsync<string[]>("rows => rows.map(r => [...r.classList].find(c => c.startsWith('tone-')))");
        foreach (var tone in tones)
        {
            if (kind == "running") Assert.DoesNotContain(tone, FilterTones.Values.SelectMany(t => t));
            else Assert.Contains(tone, FilterTones[kind]);
        }
        await all.ClickAsync();
        await Expect(all).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(rows).ToHaveCountAsync(await CountAsync(all));
    }

    [Theory]
    [InlineData("/demo#view-jobs", ".jobs-filter button:visible")]
    [InlineData("/demo#view-insights", ".insights-tabs .d-tab")]
    [InlineData("/demo#view-insights", "#monitor-controls .seg button")]
    public async Task Buttons_StayInPlace_When_AnotherIsChosen(string address, string selector)
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(address);
        var sut = page.Locator(selector);
        await Expect(sut.First).ToBeVisibleAsync();
        Task<double[]> LeftEdgesAsync() => sut.EvaluateAllAsync<double[]>("all => all.map(b => Math.round(b.getBoundingClientRect().left))");
        var before = await LeftEdgesAsync();

        for (var i = 0; i < before.Length; i++)
        {
            // Act
            await sut.Nth(i).ClickAsync();

            // Assert
            Assert.Equal(before, await LeftEdgesAsync());
        }
    }

    [Fact]
    public async Task CancelledJobMovesFromRunningToCancelledInCountsAndResults()
    {
        await using var context = await browser.NewContextAsync();
        var page = await OpenJobsAsync(context);
        var all = page.Locator("[data-jobs-all]");
        var cancelled = page.Locator("[data-jobs-filter=cancelled]");
        var running = page.Locator("[data-jobs-filter=running]");
        var originalTotal = await CountAsync(all);
        var originalCancelled = await CountAsync(cancelled);
        var originalRunning = await CountAsync(running);
        var jobId = await page.EvaluateAsync<string>("""
            () => {
              const {job} = data.repos.flatMap(repo => repo.jobs).find(entry => entry.job.stage === 'build' && entry.live)
              job.stage = 'rejected'
              job.decision = 'cancelled'
              render()
              return job.id
            }
            """);
        Assert.Equal(originalTotal, await CountAsync(all));
        Assert.Equal(originalCancelled + 1, await CountAsync(cancelled));
        Assert.Equal(originalRunning - 1, await CountAsync(running));
        var job = page.Locator($".monitor-open-job[data-job='{jobId}']");
        await running.ClickAsync();
        await Expect(job).ToHaveCountAsync(0);
        await all.ClickAsync();
        await cancelled.ClickAsync();
        await Expect(job).ToBeVisibleAsync();
    }

    [Theory, ClassData<DashboardConfigurations>]
    public async Task WaitingCardKeepsConversationLeftAndTimeBesideParticipants(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards");
        var card = page.Locator("#board .card[data-job='001-dashboard-status']");
        await Expect(card.Locator("[data-reply]")).ToBeVisibleAsync();
        var footer = card.Locator(".c-end");
        await Expect(footer.Locator(".c-step")).ToHaveCountAsync(0);
        await Expect(footer.Locator("[data-since]")).Not.ToBeEmptyAsync();
        await card.ScrollIntoViewIfNeededAsync();
        Assert.True(await footer.EvaluateAsync<bool>("""
            row => {
              const box = row.getBoundingClientRect()
              const [talk, time, people] = ['.c-talk', '[data-since]', '.c-by'].map(s => row.querySelector(s).getBoundingClientRect())
              return Math.abs(talk.left - box.left) < 1 && Math.abs(people.right - box.right) < 1
                && talk.right < time.left && time.right < people.left
                && time.top >= talk.top && time.bottom <= people.bottom
            }
            """), "The question, elapsed time and participants should fit on one row in that order.");
    }

    [Theory, ClassData<DashboardConfigurations>]
    [Trait("Category", "Smoke")]
    public async Task SelectingRowFocusesItsBoardCard(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await OpenJobsAsync(context);
        var row = page.Locator("#monitor-body .job-row").First;
        var job = await row.Locator(".monitor-open-job").GetAttributeAsync("data-job");
        await row.Locator(".jr-type").ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("#view-boards$"));
        await Expect(page.Locator("#monitor-page")).ToBeHiddenAsync();
        await using var focused = await page.WaitForFunctionAsync("id => document.activeElement?.closest('.card')?.dataset.job === id", job);
        await BrowserLayout.CheckAsync(page, "board opened from job");
        await page.Locator("#clear-focus").ClickAsync();
        await Expect(page.Locator(".card.dim")).ToHaveCountAsync(0);
        await Expect(page.Locator("#clear-focus")).ToBeHiddenAsync();
        if (width <= 650)
        {
            await page.Locator("#jump-column").SelectOptionAsync(new SelectOptionValue { Index = 1 });
            await Expect(page.Locator("#board .lane").First).ToBeFocusedAsync();
        }
        await page.Locator("#card-density").SelectOptionAsync("compact");
        await Expect(page.Locator(".card .c-path").First).ToBeHiddenAsync();
        await page.Locator("#card-density").SelectOptionAsync("detailed");
        await Expect(page.Locator(".card .c-path").First).ToBeVisibleAsync();
    }

    [Fact]
    public async Task AnswerBeingWrittenStaysWhenAnEarlierAnswerArrives()
    {
        // Arrange: two jobs wait, and the server is slow to take the first answer.
        await using var context = await browser.NewContextAsync(1440);
        var page = await context.NewPageAsync();
        var now = DateTimeOffset.UtcNow;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.RouteAsync("**/api/boards*", async route =>
        {
            var response = await route.FetchAsync();
            var data = System.Text.Json.Nodes.JsonNode.Parse(await response.TextAsync())!;
            var board = data["repos"]!.AsArray().First(r => (string?)r!["teamId"] == "demo-workspace")!;
            board["jobs"] = System.Text.Json.JsonSerializer.SerializeToNode(new[] { "004-orchard", "005-harvest" }.Select(id => new
            {
                live = false, actions = new[] { new { id = "answer", label = "Send answer" } }, files = Array.Empty<string>(),
                job = new { id, title = id, stage = "needs-human", startedBy = "Test", tool = "codex", created = now, updated = now,
                    workflow = new { visit = 1, stepName = "Plant", pausedAt = "plant" }, note = "Which field?", running = new { },
                    steps = Array.Empty<string>(), events = Array.Empty<string>() }
            }));
            await route.FulfillAsync(new() { ContentType = "application/json", Body = data.ToJsonString() });
        });
        await page.RouteAsync("**/api/workspace/answer", async route =>
        {
            await release.Task;
            await route.FulfillAsync(new() { Status = 202, Body = "Accepted" });
        });
        await page.GotoAsync("/?workspace=demo-workspace#view-jobs");
        var text = page.Locator("#reply-text");
        var send = page.Locator("#reply-actions [value=answer]");

        // Act
        await page.Locator(".job-row [data-reply][data-job='004-orchard']").ClickAsync();
        await text.FillAsync("The north field");
        var answered = page.WaitForResponseAsync("**/api/workspace/answer");
        await send.ClickAsync();
        await Expect(send).ToBeDisabledAsync();
        await page.Keyboard.PressAsync("Escape");
        await page.Locator(".job-row [data-reply][data-job='005-harvest']").ClickAsync();
        await text.FillAsync("The south field");
        release.SetResult();
        await (await answered).FinishedAsync();
        await page.EvaluateAsync("() => new Promise(done => setTimeout(done, 300))");

        // Assert
        await Expect(text).ToBeVisibleAsync();
        await Expect(text).ToHaveValueAsync("The south field");
        await Expect(send).ToBeEnabledAsync();
    }

    [Theory, ClassData<DashboardConfigurations>]
    public async Task RespondFromJobsKeepsTheFilterAndReturnsFocus(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await OpenJobsAsync(context);
        await Expect(page.Locator("#composer")).ToBeHiddenAsync();
        await page.Locator("[data-new-job]").ClickAsync();
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("#view-overview$"));
        await Expect(page.Locator("#job-request")).ToBeFocusedAsync();
        await page.GoBackAsync();
        await Expect(page.Locator("#composer")).ToBeHiddenAsync();
        var filter = page.Locator("[data-jobs-filter=needs]");
        await filter.ClickAsync();
        var respond = page.Locator(".job-row [data-reply]").First;
        await respond.ClickAsync();
        await Expect(page.Locator("#drawer")).ToBeVisibleAsync();
        await Expect(page.Locator("#reply-text")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#drawer")).ToBeHiddenAsync();
        await Expect(page).ToHaveURLAsync(new Regex("#view-jobs$"));
        await Expect(filter).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(respond).ToBeFocusedAsync();
        var review = page.Locator(".job-row [data-review][data-job='008-acceptance-coverage']");
        await Expect(page.Locator(".job-row:has([data-job='008-acceptance-coverage']) .jr-time > span")).ToHaveTextAsync([new Regex("^started .* ago$"), new Regex(@"^worked \d")]);
        await review.ClickAsync();
        await Expect(page.Locator("#review")).ToBeVisibleAsync();
        await Expect(page.Locator("#rv-foot")).ToContainTextAsync("This example is read-only");
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#review")).ToBeHiddenAsync();
        await Expect(filter).ToHaveAttributeAsync("aria-pressed", "true");
    }

    [Fact]
    public async Task SelectingJobWithRetiredStageFocusesItsCardInAColumnOfTheOwningWorkspace()
    {
        await using var context = await browser.NewContextAsync();
        var page = await OpenJobsAsync(context);
        await page.EvaluateAsync("""
            () => {
              const original = data.repos.find(repo => repo.jobs.length && repo.columns)
              original.workspaceId = 'shared'
              const local = structuredClone(original)
              Object.assign(local, {id: 'local/shared', teamId: 'local', teamName: 'Local', workspaceId: 'shared'})
              local.jobs = [local.jobs[0]]
              Object.assign(local.jobs[0].job, {stage: 'retired', ended: local.jobs[0].job.created})
              data.repos.push(local)
              render()
            }
            """);

        var link = page.Locator(".monitor-open-job[data-repo='local/shared']");
        var jobId = await link.GetAttributeAsync("data-job");
        await link.ClickAsync();

        await Expect(page).ToHaveURLAsync(new Regex("#view-boards$"));
        await Expect(page.Locator("#repo")).ToHaveValueAsync("team:local");
        await Expect(page.Locator("#workspace")).ToHaveValueAsync("shared");
        await Expect(page.Locator($"#board .lane .card.lit[data-repo='local/shared'][data-job='{jobId}'] .open-btn")).ToBeFocusedAsync();
        await Expect(page.Locator("body.open #drawer")).ToHaveCountAsync(0);
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task Filters_ActOnlyOnBoards_When_AnotherViewOpens(int width)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await OpenJobsAsync(context);
        await page.EvaluateAsync("""
            () => {
              pollLoop = () => {}
              const jobs = data.repos.flatMap(r => r.jobs)
              jobs.forEach((e, i) => e.job.repo = i ? 'acme/storefront' : null)
              render()
            }
            """);
        var rows = page.Locator(".job-list .job-row");
        var before = await rows.CountAsync();
        var filter = page.Locator("#card-repo");
        await Expect(filter).ToBeHiddenAsync();
        await Expect(page.Locator("header #workspace, header #card-repo, header #new-card")).ToHaveCountAsync(0);

        // Act
        await page.Locator("#factory-rail [data-monitor=boards]").ClickAsync();
        var unfiltered = await filter.Locator("option:checked").TextContentAsync();
        await filter.SelectOptionAsync(new SelectOptionValue { Label = "No repository" });
        var shown = await page.Locator(".card[data-job]").CountAsync();
        await BrowserLayout.CheckAsync(page, "board filters");
        await page.Locator("#factory-rail [data-monitor=jobs]").ClickAsync();

        // Assert
        Assert.Equal("All repositories", unfiltered);
        Assert.Equal(1, shown);
        await Expect(rows).ToHaveCountAsync(before);
        await Expect(filter).ToBeHiddenAsync();
    }

    [Theory, ClassData<DashboardConfigurations>]
    public async Task LongTitlesActionsAndDaysOldStartsFit(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await OpenJobsAsync(context);
        await page.EvaluateAsync("""
            () => {
              const jobs = data.repos.flatMap(r => r.jobs)
              const building = jobs.find(e => e.job.stage === 'build').job
              const merged = jobs.find(e => e.job.stage === 'merged').job
              building.steps.find(s => s.status === 'running').recent.push('Rewrite ' + 'the very long last action of the builder '.repeat(8))
              merged.stage = 'rejected'
              merged.startedBy = 'A long owner name '.repeat(5)
              merged.title = 'A finished job ' + 'with a title far too long for one line '.repeat(8)
              for (const e of jobs.filter(e => !e.job.ended)) e.job.created = new Date(Date.now() - 141 * 3600000 - 7 * 60000).toISOString()
              render()
            }
            """);
        await Expect(page.Locator(".jr-when").Filter(new() { HasText = "started 5d 21h ago" }).First).ToBeVisibleAsync();
        await Expect(page.Locator(".monitor-open-job").Filter(new() { HasText = "far too long for one line" })).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page, "jobs with long titles and days-old starts");
        var rejected = page.Locator(".job-row").Filter(new() { Has = page.Locator(".c-state", new() { HasTextString = "Rejected" }) }).First;
        if (width <= 650) await page.Locator("[data-more-filters]").ClickAsync();
        await page.Locator("[data-jobs-filter=done]").ClickAsync();
        await Expect(rejected).ToHaveCountAsync(0);
        await page.Locator("[data-jobs-all]").ClickAsync();
        await page.Locator("[data-jobs-filter=rejected]").ClickAsync();
        await Expect(rejected.Locator(".jr-status .c-state")).ToHaveTextAsync("Rejected");
        await Expect(page.Locator(".job-row")).ToHaveCountAsync(await CountAsync(page.Locator("[data-jobs-filter=rejected]")));
        await Expect(rejected.Locator(".monitor-open-job")).ToHaveCSSAsync("text-decoration-line", "line-through");
        await page.Locator("[data-monitor=boards]").ClickAsync();
        await page.Locator("[data-monitor=jobs]").ClickAsync();
        await Expect(rejected.Locator(".jr-status .c-state")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Jobs_AreGroupedBySituation_When_OneHasFailed()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await OpenJobsAsync(context);

        // Act
        await page.EvaluateAsync("""
            () => {
              clearTimeout(pollTimer)
              const {job} = data.repos.flatMap(repo => repo.jobs).find(entry => entry.job.stage === 'build' && entry.live)
              Object.assign(job, {stage: 'failed', failedAt: 'build'})
              render()
            }
            """);

        // Assert
        var sut = page.Locator(".job-group");
        await Expect(sut.Locator(".job-group-head")).ToHaveTextAsync(["Needs you 5", "Failed 1", "Running 2", "Finished 1"]);
        var question = sut.First.Locator(".job-row", new() { Has = page.Locator("[data-job='001-dashboard-status']") });
        await Expect(question.Locator(".jr-marks")).ToHaveAccessibleNameAsync("Build & test, column 2 of 4");
        await Expect(question.Locator(".jr-where")).ToHaveTextAsync("Build & test");
        await Expect(page.Locator(".jr-place")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task JobRow_NamesItsBoard_When_RowsComeFromSeveralBoards()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await OpenJobsAsync(context);

        // Act
        await page.EvaluateAsync("""
            () => {
              clearTimeout(pollTimer)
              const second = structuredClone(data.repos[0])
              Object.assign(second, {id: 'second', name: 'Second board', workspaceName: 'Second board', jobs: [second.jobs[0]]})
              second.jobs[0].job.id = '500-second'
              data.repos.push(second)
              render()
            }
            """);

        // Assert
        var sut = page.Locator(".job-row");
        await Expect(sut.Locator(".jr-place")).ToHaveCountAsync(await sut.CountAsync());
        await Expect(sut.Filter(new() { Has = page.Locator("[data-job='500-second']") }).Locator(".jr-place")).ToContainTextAsync("Second board");
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    [Trait("Category", "Smoke")]
    public async Task WorkingJob_ShowsARunningClock_When_ItsAgentsWork(int width)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await OpenJobsAsync(context);
        var id = await page.EvaluateAsync<string>("""
            () => {
              const {job} = data.repos.flatMap(repo => repo.jobs).find(entry => entry.job.stage === 'build' && entry.live)
              const at = minutes => new Date(Date.now() - minutes * 60000).toISOString()
              const [first, last] = [job.steps[0], job.steps.find(step => step.status === 'running')]
              // Two minutes of work, a pause of 57 minutes that must not count, and one minute so far.
              job.created = at(60)
              job.steps = [{...first, status: 'done', started: at(60), ended: at(58)}, {...last, started: at(1), lastEventAt: at(0)}]
              render()
              return job.id
            }
            """);
        var clock = new Regex(@"^Working3m \d\ds$");

        // Act
        var sut = page.Locator($".job-row:has([data-job='{id}']) .wk");
        await Expect(sut).ToHaveTextAsync(clock);
        var before = await sut.TextContentAsync();

        // Assert
        await Expect(sut).Not.ToHaveTextAsync(before!);
        await page.EvaluateAsync("location.hash = '#view-boards'");
        var card = page.Locator($"#board .card[data-job='{id}']");
        await Expect(card.Locator(".wk")).ToHaveTextAsync(clock);
        await Expect(card.Locator(".c-people [data-since]")).ToHaveCountAsync(0);
        await card.Locator(".open-btn").ClickAsync();
        await Expect(page.Locator("#d-meta .wk")).ToHaveTextAsync(clock);
    }

    [Fact]
    public async Task WorkingJob_StopsItsRing_When_TheAgentGoesSilent()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await OpenJobsAsync(context);
        var ring = page.Locator(".job-row .wk-ring").First;
        await Expect(ring).ToHaveCSSAsync("animation-name", "work-spin");

        // Act
        var id = await page.EvaluateAsync<string>("""
            () => {
              clearTimeout(pollTimer)
              const {job} = data.repos.flatMap(repo => repo.jobs).find(entry => entry.job.stage === 'build' && entry.live)
              const step = job.steps.find(step => step.status === 'running')
              step.started = step.lastEventAt = new Date(Date.now() - 10 * 60000).toISOString()
              render()
              return job.id
            }
            """);

        // Assert
        var row = page.Locator($".job-row:has([data-job='{id}'])");
        var sut = row.Locator(".wk.silent .wk-ring");
        await Expect(sut).ToHaveCSSAsync("animation-name", "none");
        await Expect(sut).ToHaveCSSAsync("border-top-color", "rgb(240, 179, 74)");
        await Expect(row.Locator(".jr-now")).ToContainTextAsync("no output for");
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task WorkingJob_KeepsItsRunnerBelowTheClock_When_ARunnerHasIt(int width)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await OpenJobsAsync(context);

        // Act
        await page.EvaluateAsync("""
            () => {
              clearTimeout(pollTimer)
              const {job} = data.repos.flatMap(repo => repo.jobs).find(entry => entry.job.stage === 'build' && entry.live)
              data.runners = true
              job.assignment = {leaseId: 'lease', runnerName: 'Office machine with a long name', lastContact: new Date().toISOString()}
              render()
            }
            """);

        // Assert
        var sut = page.Locator(".jr-side:has(.runner-detail)");
        var clock = (await sut.Locator(".wk").BoundingBoxAsync())!;
        var runner = (await sut.Locator(".runner-detail").BoundingBoxAsync())!;
        Assert.True(runner.Y >= clock.Y + clock.Height, "The runner should sit below the clock.");
        await BrowserLayout.CheckAsync(page, "a working job with its runner");
    }

    [Theory]
    [InlineData("001", "Asked in Build & test")]
    [InlineData("002", "Stopped in Pull request")]
    public async Task WaitingCard_NamesTheStepItStoppedIn(string id, string expected)
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();

        // Act
        await page.GotoAsync("/demo#view-boards");

        // Assert
        await Expect(page.Locator("#board .lane").First).ToHaveAttributeAsync("aria-label", "Needs you");
        await Expect(page.Locator($"#board .card[data-job^='{id}-'] .c-stopped")).ToHaveTextAsync(expected);
        await Expect(page.Locator("#board .card[data-job^='004-'] .c-stopped")).ToHaveCountAsync(0);
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task CardTabs_StayInPlace_When_AnotherTabOpens(int width)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards");
        await page.Locator("#board .card[data-job='001-dashboard-status'] .open-btn").ClickAsync();
        var tabs = page.Locator("#drawer .d-tabs");
        await Expect(tabs).ToBeVisibleAsync();
        await page.Locator("#drawer").EvaluateAsync("el => Promise.all(el.getAnimations().map(a => a.finished))");
        Task<double> TopAsync() => tabs.EvaluateAsync<double>("el => Math.round(el.getBoundingClientRect().top)");
        await page.Locator("#drawer [data-tab=details]").ClickAsync();
        var expected = await TopAsync();

        foreach (var tab in new[] { "conversation", "reports", "runs", "timeline" })
        {
            // Act
            await page.Locator($"#drawer [data-tab={tab}]").ClickAsync();

            // Assert
            Assert.Equal(expected, await TopAsync());
        }
    }

    [Fact]
    public async Task Trace_KeepsPausesOnTheRunsRow_When_JobWaitedForTheOwner()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards");
        await page.Locator("#board .card[data-job='001-dashboard-status'] .open-btn").ClickAsync();

        // Act
        await page.Locator("#drawer [data-tab=timeline]").ClickAsync();

        // Assert
        var sut = page.Locator("#drawer .gantt");
        var runs = await page.EvaluateAsync<int>("data.repos[0].jobs.find(e => e.job.id === '001-dashboard-status').job.steps.length");
        await Expect(sut.Locator(".g-row:not(.wait)")).ToHaveCountAsync(runs);
        await Expect(sut.Locator(".g-row.wait .lbl")).ToHaveTextAsync(["Waiting for you", "Waiting for you"]);
        await Expect(sut.Locator(".g-row:has(.g-pause) .g-bar.agent").First).ToBeVisibleAsync();
        await Expect(page.Locator("#drawer .g-legend span")).ToHaveTextAsync(["Agent run", "Tool run", "Waiting for you", "Pause between steps"]);
    }

    [Fact]
    public async Task InsightsCards_NameTheStateInTheOwnersWords()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-insights");

        // Act
        await page.Locator("[data-insights-tab=cards]").ClickAsync();

        // Assert
        var sut = page.Locator(".monitor-table");
        await Expect(sut).ToContainTextAsync("· Needs you");
        await Expect(sut).ToContainTextAsync("· Pull request");
        await Expect(sut).Not.ToContainTextAsync("needs-human");
    }

    [Fact]
    public async Task Menu_FitsWithoutScrolling_On_ALaptopScreen()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(1440, 800);

        // Act
        await page.GotoAsync("/demo#view-jobs");

        // Assert
        await Expect(page.Locator("#rail-slide")).ToBeInViewportAsync(new() { Ratio = 1 });
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task UntypedCardTypeBadgeHasReadableContrast(bool dark)
    {
        await using var context = await browser.NewContextAsync(dark: dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards", new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        await page.WaitForFunctionAsync("() => typeof firstPoll !== 'undefined' && firstPoll.then(() => { clearTimeout(pollTimer); return true })");
        await page.EvaluateAsync("""
            () => {
              const entry = data.repos.flatMap(r => r.jobs)[0]
              entry.job.type = null
              entry.job.stage = 'intake'
              render()
            }
            """);
        await Expect(page.Locator(".lane-body .card.t-none .c-type")).ToHaveTextAsync("Job");
        await BrowserLayout.CheckAsync(page, "untyped card in intake", allSizes: true);
    }
}

