using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Repositories;

public sealed class RepositoryQuestionTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task ContinueWithoutRepositoryAnswersTheWaitingCard(int width)
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync(runners: true);
        var created = await workspace.PostAsync("/api/workspaces/create", new { name = "UX team" });
        var board = JsonNode.Parse(created.Text)!["id"] + "/dark-factory";
        Assert.Equal(HttpStatusCode.Accepted, (await workspace.StartAsync(board, "Draw a proposal")).Status);
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?board=" + Uri.EscapeDataString(board) + "#view-boards");
        await page.GetByRole(AriaRole.Button, new() { Name = "Choose repository", Exact = true }).First.ClickAsync();
        var sut = page.Locator("#reply-form").GetByRole(AriaRole.Button, new() { Name = "Continue without repository" });
        await Expect(sut).ToBeVisibleAsync();
        await Expect(page.Locator("#drawer")).ToContainTextAsync("This job needs a repository for the next step.");
        await Expect(page.Locator("body")).Not.ToContainTextAsync("runner identity");
        await BrowserLayout.CheckAsync(page, "repository question");
        await BrowserLayout.ShotAsync(page, $"repository-question-{width}");

        // Act
        await sut.ClickAsync();

        // Assert
        await WorkflowWorkspace.WaitForAsync(async () =>
        {
            var json = JsonNode.Parse(await workspace.GetTextAsync("/api/boards"))!;
            var source = json["repos"]!.AsArray().Single(r => (string?)r!["id"] == board);
            var card = Assert.Single(source!["jobs"]!.AsArray())!["job"]!;
            return card["awaitingRepositoryAt"] == null && (bool?)card["withoutRepository"] == true ? card : null;
        }, "the card to go on without a repository");
        await Expect(sut).ToHaveCountAsync(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Category", "Smoke")]
    public async Task ChooseRepositoryAnswersTheWaitingCard(bool runners)
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync(runners);
        var created = await workspace.PostAsync("/api/workspaces/create", new { name = "Review team" });
        Assert.Equal(HttpStatusCode.OK, created.Status);
        var board = JsonNode.Parse(created.Text)!["id"] + "/dark-factory";
        var started = await workspace.StartAsync(board, "Which repository?");
        Assert.Equal(HttpStatusCode.Accepted, started.Status);

        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?board=" + Uri.EscapeDataString(board) + "#view-boards");
        await page.GetByRole(AriaRole.Button, new() { Name = "Choose repository", Exact = true }).First.ClickAsync();
        var form = page.Locator("#reply-form");
        if (runners)
        {
            using var runner = new HttpClient();
            using var body = new StringContent(JsonSerializer.Serialize(new
            {
                home = "test-runner", clis = new[] { "codex" }, repositories = new[] { "example.org/team/project" },
                protocolVersion = 1, waitSeconds = 0,
            }), Encoding.UTF8, "application/json");
            using var poll = await runner.PostAsync(workspace.Url + "/api/runner/take", body, TestContext.Current.CancellationToken);
            Assert.True(poll.IsSuccessStatusCode, await poll.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            await page.SetViewportSizeAsync(390, 844);
        }
        var add = form.GetByRole(AriaRole.Button, new() { Name = "Add repository" });
        await add.ClickAsync();
        var dialog = page.Locator("dialog[open]");
        if (runners)
        {
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
            await add.ClickAsync();
            await dialog.GetByRole(AriaRole.Textbox).FillAsync("example.org/team/unknown");
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Add repository" }).ClickAsync();
            await Expect(dialog.GetByRole(AriaRole.Status)).ToContainTextAsync("online runner");
        }
        await dialog.GetByRole(AriaRole.Textbox).FillAsync(runners ? "example.org/team/project" : workspace.Repo);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Add repository" }).ClickAsync();
        await form.GetByRole(AriaRole.Combobox).SelectOptionAsync(new SelectOptionValue { Label = runners ? "project" : "Smoke repository" });

        await form.GetByRole(AriaRole.Button, new() { Name = "Send answer" }).ClickAsync();
        var job = await WorkflowWorkspace.WaitForAsync(async () =>
        {
            var json = JsonNode.Parse(await workspace.GetTextAsync("/api/boards"))!;
            var source = json["repos"]!.AsArray().Single(r => (string?)r!["id"] == board);
            var card = Assert.Single(source!["jobs"]!.AsArray())!["job"]!;
            var startedWork = runners ? card["assignment"] != null : card["steps"]?.AsArray().Count > 0;
            return card["awaitingRepositoryAt"] == null && startedWork ? card : null;
        }, "the card to leave the repository question");
        if (runners)
        {
            Assert.Equal("example.org/team/project", (string?)job["repo"]);
            var next = await workspace.PostAsync("/api/workspace/run", new
            {
                workspace = board, request = "Use an attached runner", repository = "example.org/team/project",
            });
            Assert.Equal(HttpStatusCode.Accepted, next.Status);
            await page.GotoAsync(workspace.Url + "/?workspace=" + board.Split('/')[0] + "#view-workspaces?repo=example.org%2Fteam%2Fproject");
            var remove = page.Locator("[data-repo-remove][data-identity='example.org/team/project']");
            await remove.ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Cancel", Exact = true }).ClickAsync();
            await remove.ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Remove repository" }).ClickAsync();
            await Expect(remove).ToHaveCountAsync(0);
            var rejected = await workspace.PostAsync("/api/workspace/run", new
            {
                workspace = board, request = "Detached", repository = "example.org/team/project",
            });
            Assert.Equal(HttpStatusCode.Conflict, rejected.Status);
        }
        else
        {
            static string Canonical(string p) => p.StartsWith("/private/var/", StringComparison.Ordinal) ? p["/private".Length..] : p;
            Assert.Equal(Canonical(workspace.Repo), Canonical((string?)job["repo"] ?? ""));
        }
    }
}
