using System.Text.Json.Nodes;

namespace Kugg.Browser.Tests.Features.Boards;

/// <summary>What a card says about its job: who runs it, what it waits for and when it needs the owner.</summary>
public sealed class CardStateTests(BrowserFixture browser)
{
    private static async Task<IPage> DemoAsync(IBrowserContext context, string change = "")
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards");
        await Assertions.Expect(page.Locator("#board .card").First).ToBeVisibleAsync();
        await page.EvaluateAsync("""
            change => {
              pollLoop = () => {}
              const entry = id => data.repos[0].jobs.find(e => e.job.id.startsWith(id))
              const ago = minutes => new Date(now() - minutes * 60000).toISOString()
              // A job that has reached its step without an agent running in it.
              const queued = (id, minutes) => {
                const {job} = entry(id)
                job.steps = job.steps.filter(s => s.status !== 'running')
                job.events = [...(job.events || []).filter(e => !/^Entered /.test(e.text)), {at: ago(minutes), text: 'Entered ' + job.stage}]
                return job
              }
              new Function('entry', 'ago', 'queued', 'now', change)(entry, ago, queued, now)
              render()
            }
            """, change);
        return page;
    }

    private static ILocator Card(IPage page, string id) => page.Locator($"#board .card[data-job^='{id}-']");

    [Fact]
    public async Task WorkingCard_NamesTheHarnessModelAndThinkingLevel()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();

        // Act
        var page = await DemoAsync(context, "entry('004').job.steps.find(s => s.status === 'running').requestedEffort = 'high'");
        var sut = Card(page, "004");

        // Assert
        await Assertions.Expect(sut.Locator(".c-run")).ToHaveTextAsync("claude-sonnet-5.5high");
        await Assertions.Expect(sut.Locator(".c-run")).ToHaveAttributeAsync("title", "GitHub Copilot · claude-sonnet-5.5 · thinking high");
        await Assertions.Expect(sut.Locator(".c-run .cli-logo svg")).ToBeVisibleAsync();
        await Assertions.Expect(sut.Locator(".c-now, .c-state, .c-source, .cost")).ToHaveCountAsync(0);
        await Assertions.Expect(Card(page, "005").Locator(".c-run")).ToHaveTextAsync("claude-sonnet-5.5");
    }

    [Fact]
    public async Task SilentAgent_SaysHowLong_AndItsRingStops()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();

        // Act
        var page = await DemoAsync(context, "Object.assign(entry('004').job.steps.find(s => s.status === 'running'), {started: ago(20), lastEventAt: ago(6)})");
        var sut = Card(page, "004");

        // Assert
        await Assertions.Expect(sut.Locator(".c-now.stall")).ToHaveTextAsync("No output for 6m");
        await Assertions.Expect(sut.Locator(".wk.silent")).ToBeVisibleAsync();
        Assert.Equal("none", await sut.Locator(".wk-ring").EvaluateAsync<string>("el => getComputedStyle(el).animationName"));
        Assert.Equal("none", await sut.Locator(".visit.run").EvaluateAsync<string>("el => getComputedStyle(el).animationName"));
    }

    [Fact]
    public async Task CardWaitingForARunner_ShowsForHowLong_AndTheReasonAfterTenMinutes()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        const string queue = """
            for (const [id, minutes] of [['004', 4], ['005', 42]]) {
              const job = queued(id, minutes)
              job.assignment = {id: 'wait-' + id, step: job.stage, visit: 1, attempt: 0}
              job.events.push({at: ago(minutes), text: "Step 'Build' waits for a runner: anyone's, with copilot"})
            }
            """;

        // Act
        var page = await DemoAsync(context, queue);
        ILocator fresh = Card(page, "004"), old = Card(page, "005");

        // Assert
        await Assertions.Expect(fresh.Locator(".wt")).ToHaveTextAsync("Waiting for runner4m");
        await Assertions.Expect(fresh.Locator(".wt")).ToHaveAttributeAsync("title", "Step 'Build' waits for a runner: anyone's, with copilot");
        await Assertions.Expect(fresh.Locator(".c-now, .c-state, .c-run, .wk")).ToHaveCountAsync(0);
        await Assertions.Expect(old.Locator(".wt")).ToHaveTextAsync("Waiting for runner42m");
        await Assertions.Expect(old.Locator(".c-now")).ToHaveTextAsync("Anyone's, with copilot");
        Assert.Equal("dashed", await Border(fresh, "borderTopStyle"));
        Assert.NotEqual(await Border(fresh, "borderTopColor"), await Border(old, "borderTopColor"));
    }

    [Fact]
    public async Task PullRequestChecksAndLaterStarts_WaitCalmly()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        const string waits = """
            const checks = queued('004', 55)
            checks.pullRequest = {id: 7, url: 'https://github.com/acme/shop/pull/7', status: 'active', observationStep: checks.stage, waitReason: 'Two checks are running.'}
            const later = queued('005', 55), start = new Date(now() + 60000)
            later.workflow = {...later.workflow, notBefore: start.toISOString()}
            """;

        // Act
        var page = await DemoAsync(context, waits);
        ILocator checks = Card(page, "004"), later = Card(page, "005");

        // Assert
        await Assertions.Expect(checks.Locator(".wt")).ToHaveTextAsync("Waiting for checks55m");
        await Assertions.Expect(checks.Locator(".wt")).ToHaveAttributeAsync("title", "Two checks are running.");
        await Assertions.Expect(later.Locator(".wt")).ToContainTextAsync("Starts at");
        await Assertions.Expect(page.Locator("#board .card.long, #board .card.waits .c-now")).ToHaveCountAsync(0);
        Assert.Equal(await Border(checks, "borderTopColor"), await Border(later, "borderTopColor"));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task OnlyACardThatNeedsYouOrFailed_StandsOut(bool dark)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(dark: dark);

        // Act
        var page = await DemoAsync(context, "Object.assign(entry('006').job, {stage: 'failed', ended: ago(1)})");
        ILocator working = Card(page, "004"), done = Card(page, "007"), asks = Card(page, "001"), failed = Card(page, "006");

        // Assert
        Assert.Equal(await Border(done, "borderTopColor"), await Border(working, "borderTopColor"));
        Assert.Equal(await Border(done, "backgroundColor"), await Border(working, "backgroundColor"));
        var grounds = new[] { await Border(done, "backgroundColor"), await Border(asks, "backgroundColor"), await Border(failed, "backgroundColor") };
        Assert.Equal(3, grounds.Distinct().Count());
        Assert.Equal("needs-breathe", await asks.EvaluateAsync<string>("el => getComputedStyle(el, '::after').animationName"));
        Assert.Equal("step-breathe", await working.Locator(".visit.run").EvaluateAsync<string>("el => getComputedStyle(el).animationName"));
        await Assertions.Expect(asks.Locator(".c-state")).ToHaveTextAsync("needs you");
        await Assertions.Expect(failed.Locator(".c-state")).ToHaveTextAsync("failed");
        await Assertions.Expect(done.Locator(".c-state")).ToHaveTextAsync("done");
    }

    [Fact]
    public async Task RepositoryFilter_CountsJobs_AndFindsAJobOnEachOfItsRepositories()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await DemoAsync(context, """
            data.repos[0].jobs.forEach((e, i) => e.job.repo = 'github.com/acme/' + (i % 2 ? 'orders-api' : 'billing-api'))
            entry('004').job.repo = 'github.com/acme/orders-api'
            entry('004').job.otherRepositories = [{repo: 'github.com/acme/infra'}]
            """);
        var filter = page.Locator("#card-repo");
        var sut = Card(page, "004").Locator(".c-where");
        await Assertions.Expect(sut).ToHaveTextAsync("orders-api+1");
        await Assertions.Expect(sut).ToHaveAttributeAsync("title", "github.com/acme/orders-api, github.com/acme/infra");

        // Act
        await filter.SelectOptionAsync(new SelectOptionValue { Label = "infra (1)" });

        // Assert
        await Assertions.Expect(page.Locator("#board .card")).ToHaveCountAsync(1);
        await Assertions.Expect(sut).ToHaveCountAsync(0);
        await filter.SelectOptionAsync("");
        await Assertions.Expect(sut).ToBeVisibleAsync();
    }

    [Fact]
    public async Task OpenedCard_SaysHowTheJobWasStarted()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await DemoAsync(context);

        // Act
        await Card(page, "004").Locator(".open-btn").ClickAsync();

        // Assert
        await Assertions.Expect(page.Locator("#d-people")).ToContainTextAsync("Started via Codex");
    }

    [Theory]
    [InlineData(false, false, 1440)]
    [InlineData(true, false, 1440)]
    [InlineData(false, true, 1440)]
    [InlineData(false, false, 390)]
    public async Task CardWaitingWithNoRunnerOnline_SaysSoAndHowToStartOne_UntilOneIsBack(bool online, bool team, int width)
    {
        // Arrange: a personal runner is online or away, and a job has waited for three minutes.
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/runners?workspace=demo-workspace", route => route.FulfillAsync(new()
        {
            Json = new { runners = new[] { new { name = "studio", team = false, online, active = 0, clis = new[] { "codex" } } }, waiting = Array.Empty<object>() },
        }));
        await page.RouteAsync("**/api/boards*", async route =>
        {
            await using var response = await route.FetchAsync();
            var json = JsonNode.Parse(await response.TextAsync())!;
            QueueJob(json, team);
            await route.FulfillAsync(new() { Response = response, Json = json });
        });

        // Act
        await page.GotoAsync("/?workspace=demo-workspace#view-boards");
        var sut = page.Locator("#board .card.waits");

        // Assert
        if (online)
        {
            await Task.WhenAll(page.WaitForResponseAsync("**/api/runners?workspace=demo-workspace"), Assertions.Expect(sut).ToBeVisibleAsync());
            await page.WaitForTimeoutAsync(300);
            await Assertions.Expect(sut.Locator(".wt")).ToHaveTextAsync("Waiting for runner3m");
            await Assertions.Expect(sut.Locator(".c-now")).ToHaveCountAsync(0);
            return;
        }
        await Assertions.Expect(sut.Locator(".wt")).ToHaveTextAsync("No runner online3m", new() { Timeout = 10000 });
        await Assertions.Expect(sut).ToHaveClassAsync(new System.Text.RegularExpressions.Regex(@"\blong\b"));
        if (team) await Assertions.Expect(sut.Locator(".c-now")).ToHaveCountAsync(0);
        else await Assertions.Expect(sut.Locator(".c-now")).ToHaveTextAsync("Start it with kugg start.");
        await BrowserLayout.ShotAsync(page, $"no-runner-{width}-{team}");

        // A runner that is back clears the warning without a change to the board.
        await page.UnrouteAsync("**/api/runners?workspace=demo-workspace");
        await page.RouteAsync("**/api/runners?workspace=demo-workspace", route => route.FulfillAsync(new()
        {
            Json = new { runners = new[] { new { name = "a", team = false, online = true }, new { name = "b", team = true, online = true } }, waiting = Array.Empty<object>() },
        }));
        await Assertions.Expect(sut.Locator(".wt")).ToHaveTextAsync("Waiting for runner3m", new() { Timeout = 10000 });
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task RunningCounters_LeaveOutAJobThatWaitsForARunner(bool taken)
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/boards*", async route =>
        {
            await using var response = await route.FetchAsync();
            var json = JsonNode.Parse(await response.TextAsync())!;
            QueueJob(json, team: false);
            if (taken)
            {
                var job = json["repos"]!.AsArray().First(repo => (string?)repo!["teamId"] == "demo-workspace")!["jobs"]![0]!["job"]!;
                job["assignment"]!["leaseId"] = "active";
                job["assignment"]!["lastContact"] = DateTimeOffset.UtcNow;
                job["assignment"]!["expires"] = DateTimeOffset.UtcNow.AddMinutes(10);
            }
            await route.FulfillAsync(new() { Response = response, Json = json });
        });
        var expected = taken ? "1 running" : "0 running";

        // Act
        await page.GotoAsync("/?workspace=demo-workspace#view-boards");

        // Assert
        await Assertions.Expect(page.Locator("#board .card")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("#kpis .kpi").First).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^\s*" + expected.Replace(" ", @"\s*") + @"\s*$"));
        await Assertions.Expect(page.Locator("#board .board-row").First.Locator(".board-summary")).ToContainTextAsync(expected);
        await page.GotoAsync("/");
        await Assertions.Expect(page.Locator(".ws-summary[data-workspace=demo-workspace] .ws-counts")).ToContainTextAsync(expected);
    }

    /// <summary>Give the workspace's first board one job that has been offered to runners for three minutes.</summary>
    private static void QueueJob(JsonNode json, bool team)
    {
        var board = json["repos"]!.AsArray().First(repo => (string?)repo!["teamId"] == "demo-workspace")!;
        var step = board["stepDefinitions"]!.AsObject().First().Key;
        var since = DateTimeOffset.UtcNow.AddMinutes(-3).AddSeconds(-10);
        json["runners"] = true;
        board["jobs"] = System.Text.Json.JsonSerializer.SerializeToNode(new[]
        {
            new { live = true, actions = Array.Empty<string>(), files = Array.Empty<string>(), job = new
            {
                id = "004-orchard", title = "Plant trees", type = "story", stage = step, isWorking = true, teamRuns = team, startedBy = "Test", tool = "codex",
                created = since, updated = since, workflow = new { visit = 1, stepName = "Plant" }, running = new { }, steps = Array.Empty<string>(),
                assignment = new { id = "wait", step, visit = 1, attempt = 0 },
                events = new[] { new { at = since, text = "Step 'Plant' waits for a runner: anyone's, with codex" } },
            } },
        });
    }

    private static Task<string> Border(ILocator card, string property) => card.EvaluateAsync<string>("(el, p) => getComputedStyle(el)[p]", property);
}
