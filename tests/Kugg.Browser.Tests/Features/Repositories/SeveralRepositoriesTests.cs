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
        await BrowserLayout.ShotAsync(page, $"new-job-{width}");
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
    public async Task NewJob_ChoosesTheOnlyRepository_When_TheWorkspaceHasOne(int width)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await OfferAsync(page, "api");

        // Act
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        var form = page.Locator("#composer");
        var sut = form.Locator("[data-repos]");
        var only = sut.GetByRole(AriaRole.Button, new() { Name = "acme/api", Exact = true });

        // Assert
        await Expect(only).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(form.Locator("[name=repository]")).ToHaveValueAsync("api");
        await Expect(sut.Locator("[data-repo-hint]")).ToBeHiddenAsync();
        Assert.True(await form.Locator("[type=submit]").EvaluateAsync<bool>("el => { const r = el.getBoundingClientRect(); return el.contains(document.elementFromPoint(r.left + r.width / 2, r.bottom - 3)) }"), "nothing covers the send button");
        await BrowserLayout.CheckAsync(page, "New job with one repository");
        await BrowserLayout.ShotAsync(page, $"new-job-one-repository-{width}");

        // Act and assert: a job can do without it, also after the page has read the boards again.
        await only.ClickAsync();
        await Expect(sut.GetByText("None selected. Kugg asks if the job needs one.")).ToBeVisibleAsync();
        await page.EvaluateAsync("() => offerRepositories()");
        await Expect(only).ToHaveAttributeAsync("aria-pressed", "false");
        await Expect(form.Locator("[name=repository]")).ToHaveValueAsync("");
    }

    [Fact]
    public async Task NewJob_SaysWhenNoneOfTheRepositoriesIsSelected()
    {
        // Arrange
        await using var context = await browser.NewContextAsync(1440);
        var page = await context.NewPageAsync();
        await OfferAsync(page, "api", "web", "docs", "shop", "admin");
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        var sut = page.Locator("#composer [data-repos]");

        // Act and assert
        await Expect(sut.Locator("[aria-pressed=false]")).ToHaveCountAsync(6);
        await Expect(sut.GetByText("None selected")).ToBeVisibleAsync();
        await Expect(sut.GetByRole(AriaRole.Button, new() { Name = "Choose repositories" })).ToHaveCountAsync(0);
        await BrowserLayout.ShotAsync(page, "new-job-none-selected-1440");
        await sut.GetByRole(AriaRole.Button, new() { Name = "acme/web", Exact = true }).ClickAsync();
        await Expect(sut.Locator("[data-repo-hint]")).ToBeHiddenAsync();
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task NewJob_FindsRepositoriesInAList_When_ThereAreMany(int width)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await OfferAsync(page, [.. Enumerable.Range(1, 22).Select(n => $"service-{n:00}"), "billing", "customer-notifications-and-delivery-reports-service"]);
        JsonNode? sent = null;
        await page.RouteAsync("**/api/workspace/run", async route =>
        {
            sent = JsonNode.Parse(route.Request.PostData!);
            await route.FulfillAsync(new() { Status = 409, Body = "Not in this test." });
        });
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        var form = page.Locator("#composer");
        var sut = form.Locator("[data-repos]");
        var open = sut.Locator("[data-repo-pick]");
        var list = sut.GetByRole(AriaRole.Dialog, new() { Name = "Choose repositories" });
        var find = list.GetByRole(AriaRole.Searchbox);
        var chosen = sut.Locator("[aria-pressed=true]");
        await form.Locator("textarea").FillAsync("Show the delivery date");
        // The harnesses arrive on their own and take a row on a phone.
        await Expect(form.Locator("[data-clis] .chip").First).ToBeVisibleAsync();
        await Expect(open).ToHaveTextAsync("Choose repositories");
        await Expect(sut.Locator("[aria-pressed]")).ToHaveCountAsync(0);
        await Expect(sut.GetByText("None selected")).ToBeVisibleAsync();
        await Expect(list).ToBeHiddenAsync();

        // Act: find two of them. Enter in the search must not send the job.
        await open.ClickAsync();
        await Expect(find).ToBeFocusedAsync();
        await Expect(list.GetByRole(AriaRole.Checkbox)).ToHaveCountAsync(24);
        var place = (await list.BoundingBoxAsync())!.Y;
        await find.FillAsync("BILL");
        await Expect(list.GetByRole(AriaRole.Checkbox)).ToHaveCountAsync(1);
        await find.PressAsync("Enter");
        await list.GetByLabel("acme/billing").CheckAsync();
        await find.FillAsync("notifications");
        await list.GetByRole(AriaRole.Checkbox).CheckAsync();
        await find.FillAsync("nothing like it");
        await Expect(list.GetByText("No repository matches.")).ToBeVisibleAsync();
        await find.FillAsync("");
        await Expect(list).ToContainTextAsync("2 of 24 selected");
        await Expect(sut.Locator("[data-repo-hint]")).ToBeHiddenAsync();
        Assert.Equal(place, (await list.BoundingBoxAsync())!.Y);
        Assert.True(await list.EvaluateAsync<bool>("el => { const r = el.getBoundingClientRect(); return r.top >= 0 && r.bottom <= innerHeight }"), "the whole open list is on the screen");
        await BrowserLayout.CheckAsync(page, "New job with the list of repositories open");
        await BrowserLayout.ShotAsync(page, $"new-job-many-open-{width}");
        await find.PressAsync("Escape");

        // Assert
        await Expect(list).ToBeHiddenAsync();
        await Expect(open).ToBeFocusedAsync();
        await Expect(chosen).ToHaveTextAsync(["acme/billing", "acme/customer-notifications-and-delivery-reports-service"]);
        await BrowserLayout.CheckAsync(page, "New job with two of many repositories");
        await BrowserLayout.ShotAsync(page, $"new-job-many-chosen-{width}");
        Assert.Null(sent);
        await form.Locator("[type=submit]").ClickAsync();
        await Expect(form.GetByRole(AriaRole.Status)).ToContainTextAsync("Not in this test.");
        Assert.Equal("billing", (string?)sent!["repository"]);
        Assert.Equal(["customer-notifications-and-delivery-reports-service"], sent["otherRepositories"].Deserialize<string[]>()!);

        // Act and assert: a chosen one is removed on the row, and many chosen ones become a number.
        await chosen.First.ClickAsync();
        await Expect(chosen).ToHaveCountAsync(1);
        await open.ClickAsync();
        await list.GetByRole(AriaRole.Button, new() { Name = "Select all" }).ClickAsync();
        await Expect(list).ToContainTextAsync("24 of 24 selected");
        await form.Locator("textarea").ClickAsync();
        await Expect(list).ToBeHiddenAsync();
        await Expect(open).ToHaveTextAsync("24 selected");
        await Expect(chosen).ToHaveCountAsync(0);
        await open.ClickAsync();
        await find.FillAsync("billing");
        await list.GetByRole(AriaRole.Button, new() { Name = "Clear" }).ClickAsync();
        await find.PressAsync("Escape");
        await Expect(sut.GetByText("None selected")).ToBeVisibleAsync();
        await Expect(form.Locator("[name=repository]")).ToHaveValueAsync("");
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
        await BrowserLayout.ShotAsync(page, $"new-job-no-repository-{width}");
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
