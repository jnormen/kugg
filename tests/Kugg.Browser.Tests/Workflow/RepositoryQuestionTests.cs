using System.Net;
using System.Text.Json.Nodes;

namespace Kugg.Browser.Tests;

public sealed class RepositoryQuestionTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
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
            await form.GetByLabel("Git remote address").FillAsync("https://example.org/team/project.git");
        else
        {
            await form.GetByRole(AriaRole.Button, new() { Name = "Add repository" }).ClickAsync();
            var dialog = page.Locator("dialog[open]");
            await dialog.GetByRole(AriaRole.Textbox).FillAsync(workspace.Repo);
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Add repository" }).ClickAsync();
            await form.GetByRole(AriaRole.Combobox).SelectOptionAsync(new SelectOptionValue { Label = "Smoke repository" });
        }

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
            Assert.Equal("example.org/team/project", (string?)job["repo"]);
        else
        {
            static string Canonical(string p) => p.StartsWith("/private/var/", StringComparison.Ordinal) ? p["/private".Length..] : p;
            Assert.Equal(Canonical(workspace.Repo), Canonical((string?)job["repo"] ?? ""));
        }
    }
}
