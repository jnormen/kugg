using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Jobs;

public sealed class ArchivedJobsTests(BrowserFixture browser)
{
    private static async Task<(string Board, string Job)> ArchiveAsync(WorkflowWorkspace workspace, string title)
    {
        var board = await workspace.BoardAsync("orchard");
        var started = await workspace.StartAsync(board.Id, title, tool: null, model: null, useCheckout: false);
        Assert.True(started.Status == HttpStatusCode.Accepted, started.Text);
        var card = (await workspace.BoardAsync("orchard")).Jobs.Single(entry => entry.Job.Id == started.Text).Job;
        var archived = await workspace.PostAsync("/api/workspace/delete-card", new { workspace = board.Id, job = card.Id, name = card.Id, updated = card.Updated });
        Assert.True(archived.Status == HttpStatusCode.OK, archived.Text);
        return (board.Id, card.Id);
    }

    private static async Task<WorkflowWorkspace> OrchardAsync()
    {
        var workspace = await WorkflowWorkspace.CreateAsync();
        var folder = await workspace.AddBoardAsync("orchard", template: false);
        File.AppendAllText(Path.Combine(folder, "columns/work.yaml"), "\ntriggers: [mcp, dashboard]\n");
        return workspace;
    }

    [Fact]
    public async Task ArchivedJobs_LoadOnlyWhereTheyAreShown_When_ThePageRefreshes()
    {
        // Arrange
        await using var workspace = await OrchardAsync();
        var (board, job) = await ArchiveAsync(workspace, "Pick pears");
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var snapshots = new ConcurrentQueue<IResponse>();
        page.Response += (_, response) => { if (new Uri(response.Url).AbsolutePath == "/api/boards") snapshots.Enqueue(response); };
        var sut = page.Locator("#monitor-body");
        var chip = page.Locator("[data-jobs-archived]");

        // Act and assert: the list says how many there are, and shows them when asked.
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-jobs");
        await Expect(chip.Locator(".count")).ToHaveTextAsync("1");
        foreach (var snapshot in snapshots) Assert.DoesNotContain("Pick pears", await snapshot.TextAsync());
        await chip.ClickAsync();
        await Expect(sut.Locator(".job-row")).ToContainTextAsync("Pick pears");
        await sut.Locator(".monitor-open-job").ClickAsync();
        await Expect(page.Locator("#d-title")).ToHaveTextAsync("Pick pears");
        await page.Keyboard.PressAsync("Escape");

        // A job archived meanwhile joins the open list.
        await ArchiveAsync(workspace, "Pick plums");
        await Expect(sut.Locator(".job-row")).ToHaveCountAsync(2);
        await Expect(chip.Locator(".count")).ToHaveTextAsync("2");

        // Insights counts them, and a link to one opens it on a page that has not read the archive.
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace&fresh=1#view-insights");
        await page.Locator("[data-insights-tab=cards]").ClickAsync();
        await Expect(sut.Locator(".monitor-table tbody tr")).ToHaveCountAsync(2);
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace&fresh=2#view-boards?repo=" + Uri.EscapeDataString(board) + "&job=" + Uri.EscapeDataString(job));
        await Expect(page.Locator("#d-title")).ToHaveTextAsync("Pick pears");
    }

    [Fact]
    public async Task ArchivedJobs_ShowNoTotalsWithoutThem_When_TheArchiveCannotBeRead()
    {
        // Arrange
        await using var workspace = await OrchardAsync();
        await ArchiveAsync(workspace, "Pick pears");
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var fail = true;
        var tries = 0;
        await page.RouteAsync("**/api/archived-jobs", route =>
        {
            Interlocked.Increment(ref tries);
            return fail ? route.FulfillAsync(new() { Status = 500, Body = "Storage unavailable" }) : route.ContinueAsync();
        });
        var sut = page.Locator("#monitor-body");

        // Act
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-insights");
        await Expect(page.Locator("#sync-status")).ToContainTextAsync("Disconnected");
        var loading = await sut.Locator("[aria-busy=true]").CountAsync();
        var totals = await sut.Locator(".metric strong").CountAsync();
        var asked = Volatile.Read(ref tries);
        fail = false;

        // Assert: it tries again by itself, without hurrying.
        Assert.InRange(asked, 1, 2);
        Assert.Equal((1, 0), (loading, totals));
        await Expect(sut.Locator(".metric strong").First).ToBeVisibleAsync();
        await Expect(page.Locator("#sync-status")).ToHaveTextAsync("");
        await page.Locator("[data-monitor=boards]").First.ClickAsync();
        await Expect(page.Locator("#board-total")).ToContainTextAsync("0 cards");
    }

    [Fact]
    public async Task ArchivedJobs_StayOpenInTheDrawer_When_TheJobIsArchivedElsewhere()
    {
        // Arrange
        await using var workspace = await OrchardAsync();
        var board = await workspace.BoardAsync("orchard");
        var started = await workspace.StartAsync(board.Id, "Pick pears", tool: null, model: null, useCheckout: false);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-boards?repo=" + Uri.EscapeDataString(board.Id) + "&job=" + Uri.EscapeDataString(started.Text));
        await Expect(page.Locator("#d-title")).ToHaveTextAsync("Pick pears");
        var card = (await workspace.BoardAsync("orchard")).Jobs.Single().Job;

        // Act
        var archived = await workspace.PostAsync("/api/workspace/delete-card", new { workspace = board.Id, job = card.Id, name = card.Id, updated = card.Updated });

        // Assert
        Assert.Equal(HttpStatusCode.OK, archived.Status);
        await Expect(page.Locator("#d-meta")).ToContainTextAsync("archived");
        await Expect(page.Locator("#d-title")).ToHaveTextAsync("Pick pears");
    }
}
