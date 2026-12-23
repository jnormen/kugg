using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Repositories;

public sealed class NeverPushTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task WorkspacePage_ChangesTheFilesNoJobPushes(int width)
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync(alreadyLinked: true);
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");
        var sut = page.Locator("[data-never-push]");
        var ofWorkspace = page.Locator("[data-never-push='']");
        var ofRepository = page.Locator("[data-never-push]:not([data-never-push=''])");
        var dialog = page.Locator("dialog[open]");
        var list = dialog.GetByRole(AriaRole.Textbox);
        await Expect(sut).ToHaveCountAsync(2);
        await Expect(page.Locator("[data-never-push-list]")).ToContainTextAsync(".env");
        await BrowserLayout.CheckAsync(page, "workspace repositories");
        await ShotAsync(page, $"repositories-{width}");

        // Act: cancel, then be refused, then save the workspace's list.
        await ofWorkspace.ClickAsync();
        await Expect(list).ToHaveValueAsync(new System.Text.RegularExpressions.Regex(@"^\.env\n"));
        await BrowserLayout.CheckAsync(page, "never pushed by the workspace");
        await ShotAsync(page, $"never-push-workspace-{width}");
        await list.FillAsync("nothing.txt");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await ofWorkspace.ClickAsync();
        await Expect(list).Not.ToHaveValueAsync("nothing.txt");
        await list.FillAsync(".env\n[broken");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Save list" }).ClickAsync();
        await Expect(dialog.GetByRole(AriaRole.Status)).ToContainTextAsync("'[broken' is not a file pattern");
        await list.FillAsync(".env\n\n  *.key  \n");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Save list" }).ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);

        // Act: one repository adds to it, and may not open what the workspace stops.
        await ofRepository.ClickAsync();
        await Expect(dialog.Locator("[data-inherited]")).ToContainTextAsync("*.key");
        await Expect(list).ToHaveValueAsync("");
        await list.FillAsync("!.env");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Save list" }).ClickAsync();
        await Expect(dialog.GetByRole(AriaRole.Status)).ToContainTextAsync("can only add files");
        await list.FillAsync("local/");
        await BrowserLayout.CheckAsync(page, "never pushed by one repository");
        await ShotAsync(page, $"never-push-repository-{width}");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Save list" }).ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);

        // Assert
        await Expect(ofRepository).ToContainTextAsync("+1");
        var saved = Assert.Single(JsonNode.Parse(await workspace.GetTextAsync("/api/workspaces"))!.AsArray())!;
        Assert.Equal([".env", "*.key"], saved["neverPush"].Deserialize<string[]>()!);
        Assert.Equal(["local/"], saved["repositories"]![0]!["neverPush"].Deserialize<string[]>()!);

        // Act and assert: the addition can be taken away again.
        await ofRepository.ClickAsync();
        await list.FillAsync("");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Save list" }).ClickAsync();
        await Expect(ofRepository).Not.ToContainTextAsync("+");
    }

    [Fact]
    public async Task WorkspacePage_ShowsThatTheListCannotBeRead()
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync(alreadyLinked: true);
        File.WriteAllText(Path.Combine(workspace.Home, "workspaces", "demo-workspace", "repository-settings.json"), "{ broken");
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();

        // Act
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");

        // Assert
        await Expect(page.Locator("[data-never-push-list]")).ToContainTextAsync("cannot be read");
        await Expect(page.Locator("[data-never-push]")).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-repo-remove]")).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData("no-such", null, HttpStatusCode.NotFound)]
    [InlineData("demo-workspace", "example.org/team/unknown", HttpStatusCode.NotFound)]
    public async Task NeverPush_IsRefusedForWhatTheWorkspaceDoesNotHave(string id, string? repository, HttpStatusCode expected)
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync(alreadyLinked: true);

        // Act
        var result = await workspace.PostAsync("/api/workspaces/never-push", new { workspace = id, repository, patterns = new[] { "local/" } });

        // Assert
        Assert.Equal(expected, result.Status);
    }

    internal static async Task ShotAsync(IPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("KUGG_REPO_SHOTS") is not { Length: > 0 } folder) return;
        await page.WaitForTimeoutAsync(400);
        await page.ScreenshotAsync(new() { Path = Path.Combine(folder, name + ".png") });
    }
}
