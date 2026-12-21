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
    public async Task PullRequestsSeparateAutomaticAndHumanTimeAndExcludeUntimedReports()
    {
        await using var context = await browser.NewContextAsync(390, false);
        var page = await OpenJobsAsync(context);
        await page.Locator("[data-monitor=insights]").ClickAsync();
        await page.Locator("[data-insights-tab=prs]").ClickAsync();
        await Expect(page.Locator("#monitor-body")).ToContainTextAsync("No pull requests reported");
        await page.EvaluateAsync("""
            () => {
                const [a,b]=visible()
                const at=m=>new Date(Date.UTC(2026,0,1,1,m)).toISOString()
                const pr=(n,review,minutes)=>({url:'https://example.invalid/org/repo/pull/'+n,review,created:true,
                  openedAt:at(0),finishedAt:minutes?at(minutes):null,state:minutes?'merged':'unconfirmed'})
                const saved=e=>e.repo.jobs.find(item=>item.job===e.job)
                saved(a).pullRequests=[pr(1,'automatic',2),pr(2,'human',40),pr(3,'unknown',null)]
                saved(b).pullRequests=[pr(2,'automatic',40)]
                a.job.steps=[{step:'sample',started:at(-1),ended:at(1)},{step:'sample',started:at(0),ended:at(3)}]
                b.job.steps=[]
                render()
            }
            """);
        var metrics = page.Locator("#monitor-body .metric");
        await Expect(metrics.Filter(new() { HasText = "PRs created" }).Locator("strong")).ToHaveTextAsync("3");
        await Expect(metrics.Filter(new() { HasText = "Median · human" }).Locator("strong")).ToHaveTextAsync("40m 00s");
        await Expect(metrics.Filter(new() { HasText = "Median · automatic" }).Locator("strong")).ToHaveTextAsync("2m 00s");
        var rows = page.Locator("#monitor-body tbody tr");
        await Expect(rows).ToHaveCountAsync(3);
        await Expect(rows.Filter(new() { HasText = "pull/2" })).ToContainTextAsync("37m 00s");
        await Expect(rows.Filter(new() { HasText = "pull/3" })).ToContainTextAsync("Unknown");
        await BrowserLayout.CheckAsync(page, "PR metrics on a phone");
    }

    [Fact]
    public async Task CodeHealthShowsEachReportedRevisionAndKeepsUnknownValuesDistinctFromZero()
    {
        await using var context = await browser.NewContextAsync(390, false);
        var page = await OpenJobsAsync(context);
        await page.Locator("[data-monitor=insights]").ClickAsync();
        await page.Locator("[data-insights-tab=health]").ClickAsync();
        await Expect(page.Locator("#monitor-body")).ToContainTextAsync("No code health comparisons");
        await page.EvaluateAsync("""
            () => {
                const job = visible()[0].job
                const event = (id, offset, counts) => ({text:'Result', at:new Date(now()+offset).toISOString(),
                    comparison:'a'.repeat(40)+' '+id.repeat(40)+' '+counts})
                job.events.push(event('b',-1000,'cycles=0/1 boundaries=?/?'),event('c',0,'cycles=1/0 boundaries=0/0'))
                render()
            }
            """);
        var rows = page.Locator("#monitor-body tbody tr");
        await Expect(rows).ToHaveCountAsync(2);
        await Expect(rows.First).ToContainTextAsync("cccccccc");
        await Expect(rows.First).ToContainTextAsync("1 → 0");
        await Expect(rows.First).ToContainTextAsync("0 → 0");
        await Expect(rows.Last).ToContainTextAsync("unmeasured");
        await BrowserLayout.CheckAsync(page, "code health comparisons");
    }

    [Theory, ClassData<DashboardConfigurations>]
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
        foreach (var part in new[] { ".jr-badge[role=img]", ".monitor-open-job", ".jr-when" })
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
    public async Task SelectingRowFocusesItsBoardCard(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await OpenJobsAsync(context);
        var row = page.Locator("#monitor-body .job-row").First;
        var job = await row.Locator(".monitor-open-job").GetAttributeAsync("data-job");
        await row.Locator(".jr-badge").ClickAsync();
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

    [Theory, ClassData<DashboardConfigurations>]
    public async Task RespondFromJobsKeepsTheFilterAndReturnsFocus(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await OpenJobsAsync(context);
        await Expect(page.Locator("#composer")).ToBeHiddenAsync();
        await page.Locator("#toggle-composer").ClickAsync();
        await Expect(page.Locator("#job-request")).ToBeFocusedAsync();
        await page.Locator("#toggle-composer").ClickAsync();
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
        await Expect(page.Locator(".job-row:has([data-job='008-acceptance-coverage']) .jr-time > span")).ToHaveCountAsync(1);
        await review.ClickAsync();
        await Expect(page.Locator("#review")).ToBeVisibleAsync();
        await Expect(page.Locator("#rv-foot")).ToContainTextAsync("This example is read-only");
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#review")).ToBeHiddenAsync();
        await Expect(filter).ToHaveAttributeAsync("aria-pressed", "true");
    }

    [Fact]
    public async Task SelectingJobWithRetiredStageFocusesItsCardInTheOwningWorkspace()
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
        await Expect(page.Locator($"#unplaced .card.lit[data-repo='local/shared'][data-job='{jobId}'] .open-btn")).ToBeFocusedAsync();
        await Expect(page.Locator("body.open #drawer")).ToHaveCountAsync(0);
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
        var rejected = page.Locator(".job-row").Filter(new() { Has = page.Locator(".jr-badge[aria-label=rejected]") }).First;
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

