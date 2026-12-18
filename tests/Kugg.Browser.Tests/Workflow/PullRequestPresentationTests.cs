using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kugg.Boards;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class PullRequestPresentationTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ApprovalShowsHumanDecisionPrSummaryAndSavedChangesAfterNavigation(bool externalReview, bool automaticWait)
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var card = await workspace.RunAsync(workspace.Source.Id, "Review the delivery with all its evidence");
        var jobFolder = Path.GetDirectoryName(Assert.Single(workspace.CardFiles(card.Id + "/feature.md")))!;
        var prUrl = "https://dev.azure.com/org/project/_git/repo/pullrequest/7";
        File.WriteAllText(Path.Combine(jobFolder, "summary.md"), "# Current delivery\n\n## Build\nImplemented the requested change.\n\n## Checks\nAll criteria verified.");
        File.WriteAllText(Path.Combine(jobFolder, "changes.json"), JsonSerializer.Serialize(new
        {
            range = new string('a', 40) + "..." + new string('b', 40),
            patch = "diff --git a/change.txt b/change.txt\nnew file mode 100644\n--- /dev/null\n+++ b/change.txt\n@@ -0,0 +1 @@\n+Saved delivery\n",
            truncated = false, url = prUrl
        }));
        var statePath = Path.Combine(Path.GetDirectoryName(jobFolder)!, "..", "board.json");
        var state = JsonNode.Parse(File.ReadAllText(statePath))!;
        var job = state["jobs"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == card.Id)!;
        job["title"] = "Review a long delivery title with repository changes, acceptance criteria, deployment notes and evidence for the next person";
        job["created"] = JsonSerializer.SerializeToNode(DateTimeOffset.UtcNow.AddDays(-5));
        job["note"] = "Review this high risk change before it can merge.";
        job["pullRequest"] = JsonSerializer.SerializeToNode(new { id = 7, url = prUrl, head = new string('a', 40), status = "active", requiresHuman = externalReview && !automaticWait, observationStep = "merge", waitReason = automaticWait ? "Waiting for required build checks." : "Human merge required. The target validation policy is missing." });
        // An existing card can still point at the old waiting location.
        job["workflow"]!["questionColumn"] = "Approve";
        job["workflow"]!["pausedAt"] = "approve";
        if (externalReview) job["stage"] = "merge";
        File.WriteAllText(statePath, state.ToJsonString());

        foreach (var dark in new[] { true, false })
        {
            await using var context = await browser.NewContextAsync(1440, dark);
            var page = await context.NewPageAsync();
            await page.GotoAsync(workspace.Url + "/#view-boards");
            var displayed = page.Locator($".card[data-job='{card.Id}']");
            await Expect(displayed).ToBeVisibleAsync();
            await Expect(displayed.Locator(".c-state")).ToHaveTextAsync(automaticWait ? "waiting" : "needs you");
            var lane = displayed.Locator("xpath=ancestor::section[@data-lane]");
            await Expect(lane).ToHaveAttributeAsync("aria-label", automaticWait ? "Approve" : "Needs you");
            await Expect(displayed.Locator(".c-path .visit")).ToHaveCountAsync(automaticWait ? 6 : 0);
            if (automaticWait)
                await Expect(displayed.Locator(".c-path .visit").Nth(3)).ToHaveAttributeAsync("title", "Refreshed branch health — not reached");
            if (!automaticWait) await Expect(displayed.Locator(".c-end .c-step")).ToHaveCountAsync(0);
            Assert.Equal(!automaticWait, await displayed.EvaluateAsync<bool>("el => el.matches('.asks')"));
            await Expect(page.Locator("#kpis .kpi").Filter(new() { HasText = "need you" }).Locator("b")).ToHaveTextAsync(automaticWait ? "0" : "1");
            if (externalReview && !automaticWait)
            {
                await Expect(displayed).ToContainTextAsync("The target validation policy is missing.");
                await Expect(displayed.GetByRole(Microsoft.Playwright.AriaRole.Link, new() { Name = "Open pull request" })).ToHaveAttributeAsync("href", prUrl);
            }
            await BrowserLayout.CheckAsync(page, "PR approval card", allSizes: true);
            await displayed.Locator(".open-btn").ClickAsync();
            await page.Locator("#drawer [data-tab=reports]").ClickAsync();
            await Expect(page.Locator("#d-doc [data-file='summary.md']")).ToHaveAttributeAsync("open", "");
            await Expect(page.Locator("#d-doc")).ToContainTextAsync("All criteria verified");
            await Expect(page.Locator("#d-doc a").Filter(new() { HasText = "Open pull request" })).ToHaveAttributeAsync("href", prUrl);
            await BrowserLayout.CheckAsync(page, "PR summary", allSizes: true);
            await page.Locator("#drawer [data-tab=changes]").ClickAsync();
            await Expect(page.Locator("#d-doc")).ToContainTextAsync("Saved delivery");
            await BrowserLayout.CheckAsync(page, "Saved PR diff", allSizes: true);
            await page.Locator("#drawer [data-tab=reports]").ClickAsync();
            await Expect(page.Locator("#d-doc")).ToContainTextAsync("Implemented the requested change.");
            if (externalReview && !automaticWait)
            {
                job["stage"] = "needs-human";
                job["note"] = "The pull request was abandoned. Rework or retry this delivery.";
                File.WriteAllText(statePath, state.ToJsonString());
                await page.GotoAsync(workspace.Url + "/#view-boards");
                await Expect(displayed.Locator("[data-reply]")).ToBeVisibleAsync();
                await Expect(lane).ToHaveAttributeAsync("aria-label", "Needs you");
                await Expect(displayed.GetByRole(Microsoft.Playwright.AriaRole.Link, new() { Name = "Open pull request" })).ToHaveCountAsync(0);
                job["stage"] = "build";
                File.WriteAllText(statePath, state.ToJsonString());
                await page.ReloadAsync();
                await Expect(displayed.GetByRole(Microsoft.Playwright.AriaRole.Link, new() { Name = "Open pull request" })).ToHaveCountAsync(0);
                await Expect(displayed.Locator(".c-state")).ToHaveTextAsync("stopped");
                job["stage"] = "merge";
                job["note"] = "Review this high risk change before it can merge.";
                File.WriteAllText(statePath, state.ToJsonString());
            }
        }
        if (Environment.GetEnvironmentVariable("KUGG_CAPTURE_REVIEW") == "1" && externalReview && !automaticWait)
            await CaptureAsync(workspace.Url, card.Id);
    }

    private static async Task CaptureAsync(string url, string id)
    {
        var folder = Path.Combine(BrowserFixture.RepoRoot, "artifacts", "pr-delivery");
        Directory.CreateDirectory(folder);
        foreach (var view in new[] { "board", "reports", "changes" })
        {
            var start = new ProcessStartInfo("node")
            {
                WorkingDirectory = BrowserFixture.RepoRoot, UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "tools/screenshot.mjs", url + "/#view-boards", Path.Combine(folder, $"{view}.png") }
            };
            start.ArgumentList.Add("--eval");
            start.ArgumentList.Add($"document.querySelector('.card[data-job=\"{id}\"]').scrollIntoView({{block:'nearest',inline:'center'}});"
                + (view == "board" ? "" : $"document.querySelector('.card[data-job=\"{id}\"] .open-btn').click(); document.querySelector('#drawer [data-tab={view}]').click()"));
            using var process = Process.Start(start)!;
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, process.ExitCode);
        }
    }
}
