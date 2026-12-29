using System.Text.Json.Nodes;

namespace Kugg.Browser.Tests.Features.Boards;

public sealed class BoardTagTests(BrowserFixture browser)
{
    private static ILocator Tags(IPage page) => page.GetByRole(AriaRole.Group, new() { Name = "Show jobs by tag" });

    private async Task<IPage> DemoAsync(IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards");
        await Assertions.Expect(page.Locator("#board .card").First).ToBeVisibleAsync();
        return page;
    }

    [Fact]
    public async Task ATag_ShowsOnlyItsCards_AndAllBringsTheRestBack()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await DemoAsync(context);
        var cards = page.Locator("#board .card");
        await Assertions.Expect(cards).ToHaveCountAsync(9);

        // Act
        await Tags(page).GetByRole(AriaRole.Button, new() { Name = "Security 4" }).PressAsync("Enter");

        // Assert
        await Assertions.Expect(cards).ToHaveCountAsync(4);
        await Assertions.Expect(page.Locator("#board-total")).ToHaveTextAsync("4 of 9 cards");
        await Assertions.Expect(Tags(page).GetByRole(AriaRole.Button, new() { Name = "Security 4" })).ToBeFocusedAsync();
        await Assertions.Expect(Tags(page).GetByRole(AriaRole.Button, new() { Name = "Security 4" })).ToHaveAttributeAsync("aria-pressed", "true");
        var counts = await page.Locator("#board .lane .count").AllTextContentsAsync();
        Assert.Equal(4, counts.Sum(int.Parse));

        await Tags(page).GetByRole(AriaRole.Button, new() { Name = "All 9" }).ClickAsync();
        await Assertions.Expect(cards).ToHaveCountAsync(9);
    }

    [Fact]
    public async Task Cards_ShowTwoTagsAndTheRestAsANumber_ButNoneInCompact()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await DemoAsync(context);
        var sut = page.Locator("#board .card[data-job^='008'] .c-topics");

        // Act
        await page.Locator("#card-density").SelectOptionAsync("standard");

        // Assert
        await Assertions.Expect(sut).ToHaveTextAsync("PaymentsSecurity+1");
        await page.Locator("#card-density").SelectOptionAsync("compact");
        await Assertions.Expect(sut).ToBeHiddenAsync();
        await Assertions.Expect(Tags(page)).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Tags_StayOnOneRow_OnAPhone()
    {
        // Arrange
        await using var context = await browser.NewContextAsync(390);
        var page = await DemoAsync(context);

        // Act
        var sut = await Tags(page).EvaluateAsync<double[]>("row => [new Set([...row.children].map(b => b.offsetTop)).size, row.scrollWidth - row.clientWidth, document.documentElement.scrollWidth - innerWidth]");

        // Assert
        Assert.Equal(1, sut[0]);
        Assert.True(sut[1] > 0);
        Assert.True(sut[2] <= 0);
    }

    [Fact]
    public async Task TagsSentWithAJob_ReachTheBoard_AndNoRowShowsBeforeThat()
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-boards");
        await Assertions.Expect(page.Locator("#board .lane").First).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#board-tags")).ToBeHiddenAsync();

        // Act
        var sent = await workspace.PostAsync("/api/workspace/run", new { workspace = workspace.Source.Id, request = "Lock the export", tags = new[] { "Security", " exports ", "security" } });

        // Assert
        Assert.True((int)sent.Status < 300, sent.Text);
        await Assertions.Expect(Tags(page).GetByRole(AriaRole.Button, new() { Name = "exports 1" })).ToBeVisibleAsync();
        await Assertions.Expect(Tags(page).GetByRole(AriaRole.Button)).ToHaveCountAsync(3);
        await Assertions.Expect(page.Locator("#board .c-topics")).ToHaveTextAsync("Securityexports");
    }
}
