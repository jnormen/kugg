using System.Text.Json.Nodes;
using Kugg.Domain.Cards;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Runners;

public sealed class RunnerHandoffTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task RunnerOverviewUpdatesWorkAndQueueWithoutNavigation(int width)
    {
        await using var context = await browser.NewContextAsync(width, true);
        var page = await context.NewPageAsync();
        var finished = false;
        var now = DateTimeOffset.UtcNow;
        await page.RouteAsync("**/api/runners?workspace=*", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Json = new
            {
                runners = new object[]
                {
                    new { name = "studio · c23df0", online = true, team = false, polling = true, recoveryEnabled = true,
                        clis = new[] { "codex", "claude" }, checkouts = 3, capacity = finished ? 0 : 8, active = finished ? 0 : 6, lastSeen = now,
                        measurements = new { codex = new { tokens = true, turns = true } },
                        tasks = finished ? [] : Enumerable.Range(1, 6).Select(i => new { agent = $"AI Optimization Review {i}", cli = "codex" }).ToArray() },
                    new { name = "worker-east · b7f832", online = true, team = true, polling = false, clis = new[] { "claude" },
                        active = 1, checkouts = 2, capacity = 1, lastSeen = now, tasks = new[] { new { card = "042-order-history",
                            board = "orders", step = "Verify changes", cli = "claude" } } },
                    new { name = "laptop · f8de19", online = false, team = false, clis = new[] { "copilot" },
                        checkouts = 1, active = 0, lastSeen = now.AddMinutes(-4) }
                },
                waiting = finished ? Array.Empty<object>() : [new { agent = "Weekly digest", cli = "copilot", team = true,
                    matching = 0, offered = now.AddMinutes(-2) }, new { card = "019-queued", board = "orders", step = "Measure", team = false,
                    matching = 1, offered = now.AddMinutes(-4) }]
            }
        }));
        await page.GotoAsync("/?workspace=demo-workspace#view-runners");
        var list = page.Locator("#rn-list");
        var machines = list.Locator(".rn-machines article");
        var personal = machines.First;
        await Expect(personal).ToContainTextAsync("6 / 8 running", new() { Timeout = 3000 });
        await Expect(personal).ToContainTextAsync("Personal");
        await Expect(personal).ToContainTextAsync("Online");
        await Expect(personal.Locator(".rn-tools li")).ToHaveTextAsync(["Codex", "Claude Code"]);
        await Expect(personal.Locator(".rn-tools .cli-logo")).ToHaveCountAsync(2);
        await Expect(machines.Nth(1)).ToContainTextAsync("1 / 1 running");
        await Expect(machines.Nth(1)).ToContainTextAsync("Team");
        await Expect(machines.Last).ToContainTextAsync("Offline");
        await Expect(personal.Locator(".rn-work li")).ToHaveCountAsync(6);
        await Expect(personal).ToContainTextAsync("AI Optimization Review 6");
        await Expect(machines.Nth(1).Locator(".rn-work li")).ToContainTextAsync("042-order-history · Verify changes");
        await Expect(machines.Last).ToContainTextAsync("Last seen");
        await Expect(list.Locator(".rn-stats strong")).ToHaveTextAsync(["2", "1", "7", "2"]);
        await Expect(list).ToContainTextAsync("Weekly digest");
        await Expect(list).ToContainTextAsync("No matching runner online");
        await Expect(list.Locator(".rn-queue .rn-task").First).ToContainTextAsync("1 · 019-queued", new() { Timeout = 1200 });
        await Expect(list).Not.ToContainTextAsync("can report");
        await Expect(list).ToContainTextAsync("studio");
        await Expect(list).ToContainTextAsync("Up to 9 steps at once");
        await page.Locator("#quick-open").ClickAsync();
        await page.Locator("#quick-query").FillAsync("health");
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("#quick-access")).ToContainTextAsync("Up to 9 steps at once", new() { Timeout = 2500 });
        await page.Keyboard.PressAsync("Escape");
        await BrowserLayout.CheckAsync(page, "Runner overview");
        finished = true;
        await Expect(list).Not.ToContainTextAsync("Weekly digest", new() { Timeout = 12000 });
        await Expect(personal).ToContainTextAsync("Idle. Ready for the next step.");
        await Expect(personal.Locator(".rn-work li")).ToHaveCountAsync(0);
        await Expect(list).Not.ToContainTextAsync("Up to");
        await Expect(list).Not.ToContainTextAsync("Capacity unknown");
        await Expect(list.Locator(".rn-stats strong")).ToHaveTextAsync(["2", "1", "1", "0"]);
        await Expect(page.Locator("#monitor-page .handbook-help:visible")).ToHaveCountAsync(1);
        var help = page.Locator("#monitor-title .handbook-help");
        await Expect(help).ToHaveAttributeAsync("href", "/guide?scope=demo-workspace#understand-runners");
        var guide = await context.RunAndWaitForPageAsync(() => help.ClickAsync());
        await Expect(guide.Locator("#understand-runners")).ToBeInViewportAsync();
        await guide.CloseAsync();
        await Expect(personal).ToBeVisibleAsync();
        await page.Locator("#factory-rail [data-monitor=health]").ClickAsync(new() { Timeout = 1500 });
        var health = page.Locator("#monitor-body");
        await health.Locator("[data-check=runners]").ClickAsync();
        await Expect(health).ToContainTextAsync("no step limit");
        await Expect(health).ToContainTextAsync("up to 1 step at once");
        await Expect(health).Not.ToContainTextAsync("Up to 1 step at once");
        await Expect(health).Not.ToContainTextAsync("has not reported its capacity");
        await health.Locator("[data-check=harnesses]").ClickAsync();
        await Expect(health).ToContainTextAsync("codex can report tokens, turns");
        await Expect(health).Not.ToContainTextAsync("copilot");
        await Expect(health).ToContainTextAsync("1 running");
        await Expect(health.Locator("a[href^='#view-']")).ToHaveCountAsync(0);
        await BrowserLayout.CheckAsync(page, "Health and harnesses");
        await page.RouteAsync("**/api/runners?workspace=*", r => r.FulfillAsync(new() { Status = 403 }));
        await page.ReloadAsync();
        await Expect(health).ToContainTextAsync("Runner status unavailable");
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task RunnerStatusAndExplicitResumeKeepTheChoiceUntilConfirmed(int width)
    {
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        const string machine = "desk · abc123";
        var now = DateTimeOffset.UtcNow;
        var available = false;
        var accepted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.RouteAsync("**/api/runners*", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Json = new
            {
                runners = new[] { new { name = machine, online = true, polling = true, team = false, recoveryEnabled = true,
                    clis = new[] { "codex" }, checkouts = 1, active = 0, lastSeen = now } },
                targets = available ? new[] { new { id = "target", name = machine } } : []
            }
        }));
        await page.RouteAsync("**/api/boards*", async route =>
        {
            var response = await route.FetchAsync();
            var data = JsonNode.Parse(await response.TextAsync())!;
            data["runners"] = true;
            var board = data["repos"]!.AsArray().First(r => (string?)r!["teamId"] == "demo-workspace")!;
            board["stepDefinitions"]!["plant"] = new JsonObject { ["repository"] = "required" };
            board["jobs"] = System.Text.Json.JsonSerializer.SerializeToNode(new[]
            {
                new { live = false, actions = new[] { new { id = "resume", label = "Resume" } }, files = Array.Empty<string>(),
                    job = new { id = "004-orchard", title = "Plant trees", stage = "failed", startedBy = "Test",
                        failedAt = "plant", tool = "codex", created = now, updated = now, publishedHead = "abcdef123456",
                        workflow = new { visit = 1, stepName = "Plant" }, note = "Lost connection", running = new { },
                        steps = Array.Empty<string>(), events = Array.Empty<string>() } }
            });
            var active = board["jobs"]![0]!.DeepClone();
            active["live"] = true;
            active["actions"] = new JsonArray();
            var job = active["job"]!;
            job["id"] = "005-harvest";
            job["title"] = "Harvest";
            job["stage"] = "collect";
            job["recovery"] = System.Text.Json.JsonSerializer.SerializeToNode(new { savedAt = now, baseHead = "abcdef123456" });
            job["assignment"] = System.Text.Json.JsonSerializer.SerializeToNode(new
            {
                leaseId = "active", runnerName = "laptop", lastContact = now.AddMinutes(-3), expires = now.AddMinutes(7)
            });
            board["jobs"]!.AsArray().Add(active);
            await route.FulfillAsync(new() { ContentType = "application/json", Body = data.ToJsonString() });
        });
        await page.RouteAsync("**/api/workspace/answer", route =>
        {
            accepted.TrySetResult(route.Request.PostData!);
            return route.FulfillAsync(new() { Status = 202, Body = "Accepted" });
        });
        await page.GotoAsync("/?workspace=demo-workspace#view-jobs");
        await Expect(page.Locator("#monitor-controls [data-runners]")).ToHaveCountAsync(0);
        await page.Locator("#factory-rail [data-monitor=runners]").ClickAsync();
        await Expect(page.Locator("#rn-list")).ToContainTextAsync("Personal runner · abc123");
        await Expect(page.Locator(".rn-machines")).ToContainTextAsync("Idle");
        await Expect(page.Locator(".rn-machines")).Not.ToContainTextAsync("0 /");
        await Expect(page.Locator("#rn-list")).ToContainTextAsync("Capacity unknown");
        if (width == 390)
        {
            const string runners = "**/api/runners?workspace=*";
            await page.RouteAsync(runners, route => route.FulfillAsync(new() { Status = 503 }));
            await Expect(page.Locator("#rn-list")).ToContainTextAsync("Runner status unavailable", new() { Timeout = 12000 });
            await page.UnrouteAsync(runners);
            await Expect(page.Locator("#rn-list")).ToContainTextAsync("Personal runner · abc123", new() { Timeout = 12000 });
        }
        await BrowserLayout.CheckAsync(page, "runner status");
        await page.Locator("#factory-rail [data-monitor=jobs]").ClickAsync();
        await page.Locator(".runner-detail[data-job='005-harvest']").ClickAsync();
        await Expect(page.Locator("#d-runner")).ToContainTextAsync("laptop · No contact");
        await Expect(page.Locator("#d-runner")).ToContainTextAsync("Lease expires in");
        await Expect(page.Locator("#d-recovery")).ToContainTextAsync("Encrypted draft saved");
        await Expect(page.Locator("#d-recovery")).ToContainTextAsync("abcdef1234");
        await Expect(page.Locator("#d-recovery a")).ToHaveAttributeAsync("href", "/guide#recover-unfinished-code");
        await BrowserLayout.CheckAsync(page, "recovery details");
        await Expect(page.Locator("#runner-choice")).ToBeHiddenAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#drawer")).ToBeHiddenAsync();
        await Expect(page.Locator(".job-row [data-resume-here]")).ToHaveCountAsync(1);
        await page.Locator(".job-row [data-resume-here]").ClickAsync();
        var preview = page.Locator(".resume-cli .cli-cmd");
        await Expect(preview).ToContainTextAsync("/factory resume here 004-orchard on ");
        await Expect(preview).ToContainTextAsync("from " + browser.Url + " interruptedAt ");
        await Expect(page.Locator(".resume-cli")).ToContainTextAsync("abcdef1234");
        await BrowserLayout.CheckAsync(page, "resume in CLI");
        await page.EvaluateAsync("Object.defineProperty(navigator, 'clipboard', {value: {writeText: async text => { window.copiedCommand = text }}})");
        await page.Locator(".resume-cli [data-label]").ClickAsync();
        await Expect(page.Locator(".resume-cli [data-label]")).ToContainTextAsync("Copied");
        Assert.Equal(await preview.TextContentAsync(), await page.EvaluateAsync<string>("window.copiedCommand"));
        await page.Keyboard.PressAsync("Escape");
        Assert.False(accepted.Task.IsCompleted);
        await page.Locator(".job-row [data-reply][data-job='004-orchard']").ClickAsync();
        await Expect(page.Locator("#runner-choice")).ToBeHiddenAsync();
        var availability = page.Locator("#runner-availability");
        await Expect(availability).ToBeVisibleAsync();
        await Expect(availability).ToContainTextAsync("No matching personal runner");
        await Expect(availability).ToContainTextAsync("kugg start");
        await Expect(page.Locator("#reply-actions [value=resume]")).ToBeEnabledAsync();
        available = true;
        await page.Locator("#runner-options summary").ClickAsync();
        await page.Locator("#runner-refresh").ClickAsync();
        await Expect(availability).ToContainTextAsync("Matching personal runners online: 1");
        await page.Locator("#runner-choice").SelectOptionAsync("target");
        await page.Locator("#runner-options summary").ClickAsync();
        await Expect(page.Locator("#runner-options summary")).ToContainTextAsync(machine);
        await Expect(page.Locator("#runner-note")).ToContainTextAsync("abcdef1234");
        await Expect(page.Locator("#runner-note")).ToContainTextAsync("Unpushed work");
        await BrowserLayout.CheckAsync(page, "choose a runner");
        var resume = page.Locator("#reply-actions [value=resume]");
        await resume.ClickAsync();
        await Expect(page.Locator("#confirm-body")).ToContainTextAsync(machine);
        await page.Locator("dialog.confirm [value=no]").ClickAsync();
        Assert.False(accepted.Task.IsCompleted);
        await Expect(page.Locator("#runner-choice")).ToHaveValueAsync("target");
        await resume.ClickAsync();
        await page.Locator("dialog.confirm [value=yes]").ClickAsync();
        var body = JsonNode.Parse(await accepted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken))!;
        Assert.Equal("target", (string?)body["runner"]);
        Assert.Equal("004-orchard", (string?)body["job"]);
    }
}
