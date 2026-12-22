using System.Net;
using System.Text.Json.Nodes;
using static Microsoft.Playwright.Assertions;
using Xunit;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;

namespace Kugg.Browser.Tests.Features.Runners;

public sealed class RecoveryTests(BrowserFixture browser)
{
    [Fact]
    [Trait("Category", "Smoke")]
    public async Task InterruptedCardResumesAcceptsInstructionsAndRefusesStaleActions()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await workspace.TransferBoardAsync("interrupted", "done", "Finish?");
        var id = (await workspace.BoardAsync("interrupted")).Id;
        Assert.Equal("needs-human", (await workspace.RunAsync(id, "Interrupted fixture")).Stage);
        var statePath = Assert.Single(workspace.CardFiles("board.json"), path => File.ReadAllText(path).Contains("Interrupted fixture"));
        foreach (var action in new[] { "resume", "instructions", "cancel" })
        {
            var state = JsonNode.Parse(File.ReadAllText(statePath))!;
            var card = Assert.Single(state["jobs"]!.AsArray())!.AsObject();
            card["stage"] = "act";
            foreach (var key in new[] { "pausedAt", "destination", "rework" }) card["workflow"]!.AsObject().Remove(key);
            File.WriteAllText(statePath, state.ToJsonString());

            var entry = Assert.Single((await workspace.BoardAsync("interrupted")).Jobs);
            Assert.False(entry.Live);
            var before = entry.Job;
            var answer = action == "instructions" ? "Use the revised scope" : "";
            Task<HttpStatusCode> Submit(DateTimeOffset? revision = null) =>
                workspace.SubmitAsync(id, before, answer: answer, cancel: action == "cancel", interruptedAt: revision ?? before.Updated);
            // Same card, visit, stage and available action. Only the revision is stale.
            Assert.Equal(HttpStatusCode.Conflict, await Submit(before.Updated.AddSeconds(-1)));
            if (action == "instructions") await workspace.CheckUiAsync(browser, "--interrupted", before.Id);
            else Assert.Equal(HttpStatusCode.Accepted, await Submit());

            var after = await WorkflowWorkspace.WaitForAsync(async () =>
            {
                // The question can be visible before the runner releases the card. Only then
                // can the stale request exercise revision checks and the next interruption start.
                var current = Assert.Single((await workspace.BoardAsync("interrupted")).Jobs);
                return current.Live || current.Job.Stage == "act" ? null : current.Job;
            }, $"interrupted card to process {action}");
            Assert.Equal(HttpStatusCode.Conflict, await Submit());
            Assert.NotEqual(before.Updated, after.Updated);
            if (action != "cancel")
            {
                Assert.Equal("needs-human", after.Stage);
                Assert.Equal("act", after.Workflow!.PausedAt);
                Assert.StartsWith("Finish?", after.Note);
            }
            Assert.Equal(before.Steps.Count + (action == "instructions" ? 1 : 0), after.Steps.Count);
            if (action == "instructions")
            {
                var saved = Assert.Single(workspace.CardFiles("instructions-*.md"));
                Assert.Equal(answer, File.ReadAllText(saved));
                Assert.Contains(workspace.CardFiles("*.prompt.txt"), path => File.ReadAllText(path).Contains(Path.GetFileName(saved)));
            }
            if (action == "cancel")
            {
                Assert.NotNull(after.Ended);
                Assert.Equal("cancelled", after.Decision);
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedCardConversationShowsLogButtonSuggestionsAndCleanLayout(bool dark)
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await workspace.TransferBoardAsync("failed-ui", "done", "Finish?");
        var id = (await workspace.BoardAsync("failed-ui")).Id;
        var card = await workspace.RunAsync(id, "Timeout diagnostics fixture with a deliberately long title for layout");
        Assert.Equal("needs-human", card.Stage);

        var statePath = Assert.Single(workspace.CardFiles("board.json"), path => File.ReadAllText(path).Contains(card.Id));
        var jobDir = Path.Combine(Path.GetDirectoryName(statePath)!, "jobs", card.Id);
        var logRel = "logs/1-worker-timeout.log";
        Directory.CreateDirectory(Path.Combine(jobDir, "logs"));
        File.WriteAllText(Path.Combine(jobDir, logRel), "[10:56:00] 💬 Running test suite\n[10:56:01] ▶ powershell: dotnet test\n[11:55:59] ▶ read_powershell\n");

        var state = JsonNode.Parse(File.ReadAllText(statePath))!;
        var job = Assert.Single(state["jobs"]!.AsArray())!.AsObject();
        job["stage"] = "failed";
        job["failedAt"] = "act";
        foreach (var key in new[] { "pausedAt", "destination", "rework" }) job["workflow"]!.AsObject().Remove(key);
        job["note"] = $"worker was stopped because it ran out of time after 60 min. Last note: 💬 Running test suite. Last tool: ▶ powershell: dotnet test (then ▶ read_powershell). Unfinished work in worktree (2 files: One.cs, Two.cs). Resume with instructions that tell it what to do differently (unfinished work stays in the worktree), or see {Path.Combine(jobDir, logRel)}";
        var step = job["steps"]!.AsArray().Last()!.AsObject();
        step["status"] = "timeout";
        step["access"] = "write";
        step["log"] = logRel;
        step["recent"] = new JsonArray("💬 Running test suite", "▶ powershell: dotnet test", "▶ read_powershell");
        File.WriteAllText(statePath, state.ToJsonString());

        await using var context = await browser.NewContextAsync(1440, dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "#view-boards", new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        var openCard = page.Locator($".card[data-job='{card.Id}'] .open-btn");
        await Expect(openCard).ToBeVisibleAsync();
        await openCard.ClickAsync();

        var cvCard = page.Locator("#d-doc .cv-post.stop .cv-card");
        await Expect(cvCard).ToBeVisibleAsync();
        await Expect(cvCard).ToContainTextAsync("ran out of time after 60 min");
        await Expect(cvCard).Not.ToContainTextAsync(logRel);

        var logBtn = cvCard.Locator("button[data-log]");
        await Expect(logBtn).ToBeVisibleAsync();
        await logBtn.ClickAsync();
        var logDialog = page.Locator("dialog.run-log");
        await Expect(logDialog).ToBeVisibleAsync();
        await Expect(logDialog).ToContainTextAsync("▶ powershell: dotnet test");
        await logDialog.Locator("button[type=submit]").ClickAsync();
        await Expect(logDialog).ToHaveCountAsync(0);

        var suggestions = page.Locator("#reply-suggestions");
        await Expect(suggestions).ToBeVisibleAsync();
        var diagnose = suggestions.GetByRole(AriaRole.Button, new() { Name = "Diagnose slow command" });
        await Expect(diagnose).ToBeVisibleAsync();
        await diagnose.ClickAsync();
        await Expect(page.Locator("#reply-text")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("diagnose why it took so long"));

        // Discard unfinished work button appears for unfinished-work failures and asks for confirmation.
        var discardBtn = page.Locator("#reply-actions button[value=discard]");
        await Expect(discardBtn).ToBeVisibleAsync();
        await discardBtn.ClickAsync();
        var confirm = page.Locator("dialog.confirm");
        await Expect(confirm).ToBeVisibleAsync();
        await Expect(confirm).ToContainTextAsync("Discard unfinished work and retry?");
        await confirm.Locator("button[value=no]").ClickAsync();
        await Expect(confirm).ToHaveCountAsync(0);

        // Leave Conversation and come back: suggestions and typed text stay intact.
        await page.Locator(".d-tab[data-tab=reports]").ClickAsync();
        await Expect(page.Locator("#d-doc .rp")).ToBeVisibleAsync();
        await page.Locator(".d-tab[data-tab=conversation]").ClickAsync();
        await Expect(suggestions).ToBeVisibleAsync();
        await Expect(page.Locator("#reply-text")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("diagnose why it took so long"));

        await BrowserLayout.CheckAsync(page, $"failed card conversation (system preference {(dark ? "dark" : "light")})", allSizes: true);

        // A metadata refresh replaces the concurrency token, but the reply still addresses this attempt.
        await page.Locator("#reply-text").FillAsync("Keep these instructions");
        await page.EvaluateAsync("""
            () => {
                const {repo, job} = findOpen()
                setUpReply(repo, {...job, updated: new Date(Date.parse(job.updated) + 1000).toISOString()})
            }
            """);
        await Expect(page.Locator("#reply-text")).ToHaveValueAsync("Keep these instructions");
        await page.EvaluateAsync("""
            () => {
                const {repo, job} = findOpen()
                setUpReply(repo, {...job, workflow: {...job.workflow, visit: job.workflow.visit + 1}})
            }
            """);
        await Expect(page.Locator("#reply-text")).ToHaveValueAsync("");

        // Signals highlights the failed card in red (--stop) with a clickable alert button that opens Conversation.
        await page.Locator("#drawer button[data-close]").ClickAsync();
        await page.Locator("#factory-rail [data-monitor=insights]").First.ClickAsync();
        await page.Locator("[data-insights-tab=signals]").First.ClickAsync();
        var status = page.Locator("#monitor-body [role=status]");
        await Expect(status).ToHaveAttributeAsync("data-alert", "stop");
        await Expect(status).ToContainTextAsync("1 failed");
        var alertBtn = page.Locator(".signal-alerts button.signal-card");
        await Expect(alertBtn).ToBeVisibleAsync();
        await Expect(alertBtn).ToContainTextAsync("Failed in");
        await BrowserLayout.CheckAsync(page, $"failed card signals (system preference {(dark ? "dark" : "light")})", allSizes: true);
        await alertBtn.ClickAsync();
        await Expect(page.Locator(".d-tab[data-tab=conversation]")).ToHaveAttributeAsync("aria-selected", "true");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task JourneyPointsShowSummariesReportsLogsAndCleanLayout(bool dark)
    {
        await using var context = await browser.NewContextAsync(dark: dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards", new() { WaitUntil = WaitUntilState.DOMContentLoaded });

        // Card with repeated gate failures and a Resumed instructions moment.
        var card = page.Locator(".card[data-job='001-dashboard-status']");
        await Expect(card).ToBeVisibleAsync();
        await card.Locator(".open-btn").ClickAsync();
        await Expect(page.Locator("#drawer")).ToBeVisibleAsync();
        await page.Locator(".d-tab[data-tab=runs]").ClickAsync();
        await Expect(page.Locator("#j-read")).ToBeVisibleAsync();

        // Click the last Tests & scans node: shows gate summary, outcome and Open report / Open log buttons.
        var gate = page.Locator(".jpt[aria-label^='Tests & scans:']").Last;
        await gate.ClickAsync();
        var read = page.Locator("#j-read");
        await Expect(gate).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(read).ToContainTextAsync("Unit tests: 857 passed");
        await Expect(read.GetByRole(AriaRole.Button, new() { Name = "Open report" })).ToBeVisibleAsync();
        await Expect(read.GetByRole(AriaRole.Button, new() { Name = "Open log" })).ToBeVisibleAsync();

        // Hovering another station while pinned must not replace the pinned summary.
        await page.Locator(".jpt[aria-label^='Added:']").First.HoverAsync();
        await Expect(read).ToContainTextAsync("Unit tests: 857 passed");

        // Click Resumed: shows the full instructions text and Open instructions button.
        var resumed = page.Locator(".jpt[aria-label^='Resumed:']").First;
        await resumed.ClickAsync();
        await Expect(read).ToContainTextAsync("Fix the two unit tests that fail on Linux first.");
        await Expect(read.GetByRole(AriaRole.Button, new() { Name = "Open instructions" })).ToBeVisibleAsync();

        // Open report jumps straight to the unfolded report in the Reports tab.
        await gate.ClickAsync();
        await Expect(read.GetByRole(AriaRole.Button, new() { Name = "Open report" })).ToBeVisibleAsync();
        await read.GetByRole(AriaRole.Button, new() { Name = "Open report" }).ClickAsync();
        await Expect(page.Locator(".d-tab[data-tab=reports]")).ToHaveAttributeAsync("aria-selected", "true");
        await Expect(page.Locator(".rp-entry[data-file='visit-7/checks.md']")).ToHaveAttributeAsync("open", "");

        // Leaving and returning to Runs & cost restores the journey cleanly, and parallel Review renders styled member buttons.
        await page.Locator(".d-tab[data-tab=runs]").ClickAsync();
        await Expect(page.Locator("#j-read")).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page, $"journey details (system preference {(dark ? "dark" : "light")})", allSizes: true);

        await page.Locator("#drawer button[data-close]").ClickAsync();
        var reviewCard = page.Locator(".card[data-job='008-acceptance-coverage']");
        await reviewCard.Locator(".open-btn").ClickAsync();
        await page.Locator(".d-tab[data-tab=runs]").ClickAsync();
        var review = page.Locator(".jpt[aria-label^='Review:']").First;
        await review.ClickAsync();
        await Expect(read).ToContainTextAsync("4 of 5 verified.");
        await Expect(read.Locator(".jread-links .btn").First).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page, $"parallel journey details (system preference {(dark ? "dark" : "light")})", allSizes: true);
    }
}
