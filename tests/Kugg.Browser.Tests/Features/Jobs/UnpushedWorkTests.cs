using System.Text.Json;
using System.Text.Json.Nodes;
using Kugg.Browser.Tests.Features.Repositories;
using Kugg.Domain.Cards;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Jobs;

public sealed class UnpushedWorkTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task Job_ShowsWhoHasTheUnpushedWorkAndLetsOldWorkGo(int width)
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var card = await workspace.RunAsync(workspace.Source.Id, "Show the delivery date");
        Change(workspace, card, job =>
        {
            job["stage"] = "build";
            job["localWork"] = JsonSerializer.SerializeToNode(new { head = new string('a', 40), board = "dark-factory", step = "build" });
            job["workPlace"] = JsonSerializer.SerializeToNode(new { runnerId = "studio-1", runnerName = "studio", owner = "Anna" });
        });
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await OpenAsync(page, workspace, card);
        var sut = page.Locator("#d-work");

        // Assert: the work is on one computer.
        await Expect(sut).ToContainTextAsync("only on Anna's computer (studio)");
        await Expect(sut).Not.ToContainTextAsync("take_over_card");
        await Expect(sut).ToBeInViewportAsync(new() { Ratio = 1 });
        await BrowserLayout.CheckAsync(page, "job with unpushed work");
        await BrowserLayout.ShotAsync(page, $"unpushed-work-{width}");
        await page.Locator("[data-delete-card]").ClickAsync();
        var archive = page.GetByRole(AriaRole.Alertdialog);
        await Expect(archive).ToContainTextAsync("Work that is not pushed stays on studio.");
        await archive.GetByText("Cancel", new() { Exact = true }).ClickAsync();

        // Arrange: a colleague finished it from the start.
        Change(workspace, card, job =>
        {
            job["stage"] = "needs-human";
            job["localWork"] = null;
            job["oldWork"] = JsonSerializer.SerializeToNode(new[]
            {
                new { runnerId = "studio-1", runnerName = "studio", owner = "Anna", repository = "example.org/acme/api", detail = "2 commits that were never pushed" },
                new { runnerId = "laptop-1", runnerName = "laptop", owner = "Bo", repository = "example.org/acme/api", detail = "1 changed file" },
            });
        });
        await OpenAsync(page, workspace, card);

        // Act: keep one, change your mind about the other, then throw it away.
        await Expect(sut.Locator("[data-old-work]")).ToHaveCountAsync(2);
        await Expect(sut).ToContainTextAsync("2 commits that were never pushed");
        await Expect(sut).ToBeInViewportAsync(new() { Ratio = 1 });
        await BrowserLayout.CheckAsync(page, "job with old work");
        await BrowserLayout.ShotAsync(page, $"old-work-{width}");
        await sut.Locator("[data-old-work=laptop-1]").GetByRole(AriaRole.Button, new() { Name = "Keep" }).ClickAsync();
        await Expect(sut.Locator("[data-old-work]")).ToHaveCountAsync(1);
        var away = sut.GetByRole(AriaRole.Button, new() { Name = "Throw away" });
        await away.ClickAsync();
        await page.Locator("dialog[open]").GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(sut.Locator("[data-old-work]")).ToHaveCountAsync(1);
        await away.ClickAsync();
        await page.Locator("dialog[open]").GetByRole(AriaRole.Button, new() { Name = "Throw away" }).ClickAsync();

        // Assert
        await Expect(sut).ToBeHiddenAsync();
        var log = (await workspace.BoardsAsync()).SelectMany(board => board.Jobs).Single(entry => entry.Job.Id == card.Id).Job.Events.Select(e => e.Text).ToList();
        Assert.Contains("Chose to keep the old work on laptop", log);
        Assert.Contains("Chose to throw away the old work on studio", log);
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task Details_FormatsTheResult(int width)
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var card = await workspace.RunAsync(workspace.Source.Id, "Show the delivery date");
        Change(workspace, card, job =>
        {
            job["stage"] = "done";
            job["ended"] = JsonSerializer.SerializeToNode(DateTimeOffset.UtcNow);
            job["note"] = "Merged into `main`.\n\n## Checks\n\n- **Approval:** yes\n- <img src=x>";
        });
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();

        // Act
        await OpenAsync(page, workspace, card);
        await page.Locator(".d-tab[data-tab=details]").ClickAsync();
        var sut = page.Locator("#drawer [data-job-state]");

        // Assert
        await Expect(sut.GetByRole(AriaRole.Heading, new() { Name = "Checks" })).ToBeVisibleAsync();
        await Expect(sut.Locator("li strong, li b").First).ToHaveTextAsync("Approval:");
        await Expect(sut.Locator("code").First).ToHaveTextAsync("main");
        await Expect(sut).Not.ToContainTextAsync("##");
        await Expect(sut.Locator("img")).ToHaveCountAsync(0);
        await BrowserLayout.CheckAsync(page, "job with a formatted result");
    }

    [Fact]
    public async Task Job_LinksEveryPullRequestItHas()
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var card = await workspace.RunAsync(workspace.Source.Id, "Show the delivery date");
        Change(workspace, card, job => job["milestones"] = JsonSerializer.SerializeToNode(new[]
        {
            new { name = "pr.created", resource = "https://github.com/acme/api/pull/7", at = DateTimeOffset.UtcNow, visit = 1 },
            new { name = "pr.created", resource = "https://github.com/acme/web/pull/12", at = DateTimeOffset.UtcNow, visit = 1 },
        }));
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();

        // Act
        await OpenAsync(page, workspace, card);

        // Assert
        var sut = page.Locator("#d-meta [data-pull-request]");
        await Expect(sut).ToHaveCountAsync(2);
        await Expect(sut.First).ToContainTextAsync("api #7");
        await Expect(sut.Last).ToContainTextAsync("web #12");
        await Expect(sut.Last).ToHaveAttributeAsync("href", "https://github.com/acme/web/pull/12");
        await BrowserLayout.CheckAsync(page, "job with two pull requests", allSizes: true);
        await BrowserLayout.ShotAsync(page, "pull-requests-1440");
    }

    private static async Task OpenAsync(IPage page, WorkflowWorkspace workspace, Card card)
    {
        await page.GotoAsync(workspace.Url + "/#view-boards");
        await page.ReloadAsync();
        await page.Locator($".card[data-job='{card.Id}'] .open-btn").ClickAsync();
        await Expect(page.Locator("#d-title")).ToHaveTextAsync(card.Title);
    }

    private static void Change(WorkflowWorkspace workspace, Card card, Action<JsonNode> change)
    {
        var jobFolder = Path.GetDirectoryName(Assert.Single(workspace.CardFiles(card.Id + "/feature.md")))!;
        var file = Path.Combine(Path.GetDirectoryName(jobFolder)!, "..", "board.json");
        var state = JsonNode.Parse(File.ReadAllText(file))!;
        change(state["jobs"]!.AsArray().Single(item => (string?)item!["id"] == card.Id)!);
        File.WriteAllText(file, state.ToJsonString());
    }
}
