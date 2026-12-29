namespace Kugg.Browser.Tests.Infrastructure.Web;

/// <summary>Light and dark follow the computer until someone picks one in Settings.</summary>
public sealed class ThemeTests(BrowserFixture browser)
{
    private const string Ground = "() => getComputedStyle(document.documentElement).getPropertyValue('--bg').trim()";
    private static ILocator Choice(IPage page) => page.GetByRole(AriaRole.Combobox, new() { Name = "Theme" });

    [Fact]
    public async Task Theme_FollowsTheComputer_WhileThePageIsOpen()
    {
        // Arrange
        await using var context = await browser.NewContextAsync(dark: true);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards");
        var dark = await page.EvaluateAsync<string>(Ground);

        // Act
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });

        // Assert
        await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "light");
        Assert.NotEqual(dark, await page.EvaluateAsync<string>(Ground));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task ThemeSavedByAnOldVersion_IsNotUsed(bool dark)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(dark: dark);
        await context.AddInitScriptAsync($"localStorage.setItem('factory.theme', '{(dark ? "light" : "dark")}')");
        var page = await context.NewPageAsync();

        // Act
        await page.GotoAsync("/demo#view-jobs");

        // Assert
        await Assertions.Expect(page.Locator("html")).ToHaveCSSAsync("color-scheme", dark ? "dark" : "light");
    }

    [Theory, ClassData<Hosting.DashboardConfigurations>]
    public async Task ChosenTheme_StaysOnEveryPage_UntilSystemIsChosenAgain(int width, bool dark)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-workspaces");
        await Assertions.Expect(Choice(page)).ToHaveValueAsync("system");
        var (other, own) = dark ? ("light", "dark") : ("dark", "light");

        // Act
        await Choice(page).SelectOptionAsync(other);

        // Assert
        var html = page.Locator("html");
        await Assertions.Expect(html).ToHaveAttributeAsync("data-theme", other);
        await BrowserLayout.CheckAsync(page, "settings with the theme choice");
        foreach (var path in new[] { "/guide", "/guide/wiki/intro", "/icons", "/demo#view-workspaces" })
        {
            await page.GotoAsync(path);
            await Assertions.Expect(html).ToHaveAttributeAsync("data-theme", other);
        }
        await Assertions.Expect(Choice(page)).ToHaveValueAsync(other);
        await Choice(page).SelectOptionAsync("system");
        await Assertions.Expect(html).ToHaveAttributeAsync("data-theme", own);
    }
}
