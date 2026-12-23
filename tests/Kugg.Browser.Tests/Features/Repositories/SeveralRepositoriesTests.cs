using System.Text.Json;
using System.Text.Json.Nodes;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Repositories;

public sealed class SeveralRepositoriesTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task NewJob_SendsEveryMarkedRepository(int width)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await OfferAsync(page, "api", "web", "docs");
        JsonNode? sent = null;
        await page.RouteAsync("**/api/workspace/run", async route =>
        {
            sent = JsonNode.Parse(route.Request.PostData!);
            await route.FulfillAsync(new() { Status = 409, Body = "Not in this test." });
        });
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        var sut = page.Locator("#composer");
        ILocator Chip(string name) => sut.Locator("[data-repos]").GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

        // Act: all of them, then one less.
        await Chip("All").ClickAsync();
        await Expect(sut.Locator("[data-repos] [aria-pressed=true]")).ToHaveCountAsync(4);
        await BrowserLayout.CheckAsync(page, "New job in several repositories");
        await Chip("acme/api").ClickAsync();
        await Expect(Chip("All")).ToHaveAttributeAsync("aria-pressed", "false");
        await sut.Locator("textarea").FillAsync("Show the delivery date in the shop");
        await NeverPushTests.ShotAsync(page, $"new-job-{width}");
        await sut.Locator("[type=submit]").ClickAsync();
        await Expect(sut.GetByRole(AriaRole.Status)).ToContainTextAsync("Not in this test.");

        // Assert
        Assert.Equal("web", (string?)sent!["repository"]);
        Assert.Equal(["docs"], sent["otherRepositories"].Deserialize<string[]>()!);

        // Act and assert: none is also a choice.
        await Chip("acme/web").ClickAsync();
        await Chip("acme/docs").ClickAsync();
        await sut.Locator("[type=submit]").ClickAsync();
        await page.WaitForFunctionAsync("() => !document.querySelector('#composer [type=submit][aria-busy=true]')");
        Assert.Null((string?)sent["repository"]);
        Assert.Empty(sent["otherRepositories"].Deserialize<string[]>()!);
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task NewJob_SaysThatNoRepositoryIsConnected(int width)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await OfferAsync(page);

        // Act
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        var sut = page.Locator("#composer [data-repos]");

        // Assert
        await Expect(sut).ToContainTextAsync("No repository is connected");
        await BrowserLayout.CheckAsync(page, "New job without a repository");
        await NeverPushTests.ShotAsync(page, $"new-job-no-repository-{width}");
        await sut.GetByRole(AriaRole.Button, new() { Name = "Add repository" }).ClickAsync();
        await Expect(page.Locator("dialog[open]")).ToContainTextAsync("Add a repository");
        await page.Locator("dialog[open]").GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(page.Locator("#composer textarea")).ToBeVisibleAsync();
    }

    private static Task OfferAsync(IPage page, params string[] names) => page.RouteAsync("**/api/boards*", async route =>
    {
        var response = await route.FetchAsync();
        var data = JsonNode.Parse(await response.TextAsync())!;
        foreach (var board in data["repos"]!.AsArray().Where(r => (string?)r!["teamId"] == "demo-workspace"))
            board!["repositories"] = JsonSerializer.SerializeToNode(names.Select(name => new { name = "acme/" + name, identity = name }));
        await route.FulfillAsync(new() { ContentType = "application/json", Body = data.ToJsonString() });
    });
}
