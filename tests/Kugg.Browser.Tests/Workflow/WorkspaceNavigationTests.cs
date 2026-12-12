using System.Net;
using System.Text.RegularExpressions;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class WorkspaceNavigationTests(BrowserFixture browser)
{
    [Fact]
    public async Task SameBoardKeyInTwoWorkspacesKeepsJobsAndSettingsSeparate()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var created = await workspace.PostAsync("/api/workspaces/create", new { name = "Review team" });
        Assert.Equal(HttpStatusCode.OK, created.Status);
        const string reviewBoard = "review-team/dark-factory";
        foreach (var (board, request) in new[] { (workspace.Source.Id, "Original task"), (reviewBoard, "Review task") })
        {
            var result = await workspace.PostAsync("/api/workspace/run", new { workspace = board, request });
            Assert.Equal(HttpStatusCode.Accepted, result.Status);
        }

        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.AddInitScriptAsync("localStorage.setItem('factory.repo','team:demo-workspace')");
        await page.GotoAsync(workspace.Url + "/");
        await Expect(page.Locator(".ws-summary")).ToHaveCountAsync(2);
        await Expect(page.Locator("[data-workspace=review-team] .ws-counts")).ToContainTextAsync("1 needs you");
        await BrowserLayout.CheckAsync(page, "workspace index", allSizes: true);
        await page.Locator("[data-workspace=review-team] .ws-open").ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex(@"\?workspace=review-team#view-jobs$"));
        await Expect(page.Locator("#repo")).ToHaveCountAsync(0);
        await Expect(page.Locator(".job-row")).ToHaveCountAsync(1);
        await Expect(page.Locator(".job-row")).ToContainTextAsync("Review task");
        await Expect(page.Locator("#composer select[name=board]")).ToHaveValueAsync(reviewBoard);
        await Expect(page.Locator("#job-destination")).ToContainTextAsync("Review team");
        await Expect(page.Locator("#job-destination")).ToContainTextAsync("Intake");
        await Expect(page.Locator("#composer [name=repository]")).ToContainTextAsync("From your CLI");
        await page.Locator("#rail-slide").ClickAsync();
        await Expect(page.Locator("#rail-slide")).ToHaveAttributeAsync("aria-expanded", "true");
        await page.Locator("[data-monitor=boards]").ClickAsync();
        await Expect(page.Locator("#board .card")).ToHaveCountAsync(1);
        await Expect(page.Locator("#board .card")).ToHaveAttributeAsync("data-repo", reviewBoard);
        await page.Locator("[data-monitor=insights]").ClickAsync();
        await page.Locator("[data-insights-tab=signals]").ClickAsync();
        await Expect(page.Locator("#signal-board option")).ToHaveCountAsync(2);
        await Expect(page.Locator("#signal-board option").Last).ToHaveAttributeAsync("value", reviewBoard);
        await page.Locator(".rail-foot [data-settings]").ClickAsync();
        await Expect(page.Locator("[data-edit-board]")).ToHaveAttributeAsync("data-edit-board", reviewBoard);
        await Expect(page.Locator("#monitor-body")).Not.ToContainTextAsync("Smoke repository");
        await page.Locator("[data-edit-board]").ClickAsync();
        await Expect(page.Locator("#be-canvas .lane").First).ToBeVisibleAsync();
        await Expect(page.Locator(".be-board-list")).ToBeHiddenAsync();
        await Expect(page.Locator("[data-open-board]")).ToHaveAttributeAsync("data-open-board", reviewBoard);
        await page.Locator(".rail-foot .guide-link").ClickAsync();
        await Expect(page.Locator("button[data-board='review-team/dark-factory']")).ToHaveCountAsync(1);
        await Expect(page.Locator("button[data-board='demo-workspace/dark-factory']")).ToHaveCountAsync(0);
        await page.Locator(".dashboard-link").ClickAsync();
        await Expect(page.Locator("#workspace-name")).ToHaveTextAsync("Review team");
        await page.Locator(".workspace-path a").ClickAsync();
        await page.Locator("[data-workspace=demo-workspace] .ws-open").ClickAsync();
        await page.ReloadAsync();
        await Expect(page.Locator(".job-row")).ToHaveCountAsync(1);
        await Expect(page.Locator(".job-row")).ToContainTextAsync("Original task");
        await Expect(page.Locator("#composer select[name=board]")).ToHaveValueAsync(workspace.Source.Id);
        await Expect(page.Locator("#rail-slide")).ToHaveAttributeAsync("aria-expanded", "true");
        await page.Locator("#rail-slide").ClickAsync();
        await Expect(page.Locator("#rail-slide")).ToHaveAttributeAsync("aria-expanded", "false");
        await page.GotoAsync(workspace.Url + "/?workspace=missing#view-jobs");
        await Expect(page.Locator(".ws-summary")).ToHaveCountAsync(2);
        await Expect(page.Locator(".job-row")).ToHaveCountAsync(0);
    }
}
