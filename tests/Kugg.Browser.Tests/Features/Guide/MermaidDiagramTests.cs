using System.Collections.Concurrent;
using System.Diagnostics;
using Kugg.Domain.Cards;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Guide;

public sealed class MermaidDiagramTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(390, false)]
    [InlineData(1440, true)]
    public async Task HandbookFollowsAJobAcrossComputers(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/guide/wiki/how-it-works");
        await Expect(page.Locator(".code-locations svg")).ToHaveCountAsync(3);
        await BrowserLayout.CheckAsync(page, "How it works");
        foreach (var id in new[] { "from-request-to-commit", "when-a-computer-goes-offline" })
        {
            await page.GotoAsync("/guide/wiki/" + id);
            var diagram = page.Locator($"[data-journey='{id}']");
            await diagram.ScrollIntoViewIfNeededAsync();
            await Expect(diagram).ToHaveAttributeAsync("data-diagram-theme", dark ? "dark" : "neutral", new() { Timeout = 30_000 });
            await Expect(diagram.Locator("svg[role=img]")).ToBeVisibleAsync();
            await BrowserLayout.CheckAsync(page, id);
        }
        await page.GotoAsync("/guide#recover-unfinished-code");
        await Expect(page.Locator(".crumbs a").Last).ToHaveTextAsync("How it works");
    }

    [Fact]
    public async Task EnterpriseDiagramShowsTheOwnerDecisionBeforeImplementation()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/guide/wiki/enterprise-demo");
        var diagram = page.Locator("#enterprise-demo ~ .diagram").First;
        await diagram.ScrollIntoViewIfNeededAsync();
        var svg = diagram.Locator("svg");
        await Expect(svg).ToBeVisibleAsync(new() { Timeout = 30_000 });
        foreach (var label in new[] { "ASK", "UX", "Build", "Owner reviews mockups", "Dark Factory Plan", "DIRECT_BUILD", "PR", "Review", "Merge", "Revise mockups", "Request changes", "Approve" })
            await Expect(svg).ToContainTextAsync(label);
        await BrowserLayout.CheckAsync(page, "Enterprise routes", allSizes: true);
    }

    [Fact]
    public async Task HandbookShowsTheDefaultBoardShortcutAndReturnRoutes()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/guide#default-board-routes");
        var diagram = page.Locator("#default-board-routes ~ .diagram").First;
        await Expect(diagram.Locator("svg")).ToBeVisibleAsync(new() { Timeout = 30_000 });
        foreach (var label in new[] { "DIRECT_BUILD", "ACCEPT", "REJECT", "OWNER_APPROVAL_REQUIRED", "Prepare", "CHANGES", "BLOCKED", "MERGED" })
            await Expect(diagram.Locator("svg")).ToContainTextAsync(label);
        await BrowserLayout.CheckAsync(page, "Default board routes", allSizes: true);
        await diagram.ScrollIntoViewIfNeededAsync();
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await Expect(diagram).ToHaveAttributeAsync("data-diagram-theme", "neutral");
        await BrowserLayout.CheckAsync(page, "Diagram with a light system preference", allSizes: true);
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task HandbookRendersOfflineOnDemandAndRedrawsWhenTheThemeChanges()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        // Playwright may still deliver requests while assertions enumerate the previous ones.
        var requests = new ConcurrentQueue<string>();
        page.Request += (_, request) => requests.Enqueue(request.Url);
        await page.GotoAsync("/guide");
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-guide", "map");
        Assert.DoesNotContain(requests, url => url.EndsWith("/mermaid.min.js", StringComparison.Ordinal));
        await page.GotoAsync("/guide#how-a-trigger-works");
        var diagram = page.Locator("#how-a-trigger-works ~ .diagram").First;
        await Expect(diagram.Locator("svg")).ToBeVisibleAsync(new() { Timeout = 30_000 });
        await Expect(diagram).ToHaveAttributeAsync("data-diagram-theme", "dark");
        await Expect(diagram).ToContainTextAsync("Which column lists");
        Assert.Contains(browser.Url + "/guide/mermaid.min.js", requests);
        Assert.DoesNotContain(requests, url => new Uri(url).Host != "localhost");
        await BrowserLayout.CheckAsync(page, "Mermaid handbook", allSizes: true);

        await diagram.ScrollIntoViewIfNeededAsync();
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await Expect(diagram).ToHaveAttributeAsync("data-diagram-theme", "neutral");
        await BrowserLayout.CheckAsync(page, "Diagram with a light system preference", allSizes: true);
        await page.ReloadAsync();
        await Expect(diagram).ToHaveAttributeAsync("data-diagram-theme", "neutral", new() { Timeout = 30_000 });
        await page.Locator(".guide-tabs a[href='/guide']").ClickAsync();
        await page.GoBackAsync();
        await diagram.ScrollIntoViewIfNeededAsync();
        await Expect(diagram.Locator("svg")).ToBeVisibleAsync(new() { Timeout = 30_000 });
        if (Environment.GetEnvironmentVariable("KUGG_MERMAID_SCREENSHOTS") == "after")
            await CaptureAsync(browser.Url + "/guide#how-a-trigger-works", "guide");
    }

    [Fact]
    public async Task HandbookKeepsReadableMermaidSourceWhenTheRuntimeCannotLoad()
    {
        await using var context = await browser.NewContextAsync(390);
        await context.RouteAsync("**/mermaid.min.js", route => route.AbortAsync());
        var page = await context.NewPageAsync();
        await page.GotoAsync("/guide#how-a-trigger-works");
        var diagram = page.Locator("#how-a-trigger-works ~ .diagram").First;
        await Expect(diagram.GetByRole(AriaRole.Status)).ToContainTextAsync("Mermaid source is shown below");
        await Expect(diagram.Locator("code.language-mermaid")).ToContainTextAsync("flowchart TD");
        await Expect(diagram.Locator("svg")).ToHaveCountAsync(0);
        await BrowserLayout.CheckAsync(page, "Mermaid source fallback", allSizes: true);
    }

    [Fact]
    public async Task HtmlPlanKeepsOnlyMermaidSourceAndRendersEveryDiagramOffline()
    {
        var path = Path.Combine(BrowserFixture.RepoRoot, "docs/spec-delad-server.html");
        var source = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("<svg", source, StringComparison.OrdinalIgnoreCase);
        foreach (var dark in new[] { true, false })
        {
            await using var context = await browser.NewContextAsync(1440, dark);
            var page = await context.NewPageAsync();
            await context.RouteAsync("http://**/*", route => route.AbortAsync());
            await context.RouteAsync("https://**/*", route => route.AbortAsync());
            await page.GotoAsync(new Uri(path).AbsoluteUri);
            var diagrams = page.Locator(".diagram");
            const int expectedDiagrams = 11;
            await Expect(diagrams).ToHaveCountAsync(expectedDiagrams);
            for (var index = 0; index < expectedDiagrams; index++)
            {
                var diagram = diagrams.Nth(index);
                await diagram.ScrollIntoViewIfNeededAsync();
                await Expect(diagram.Locator("svg")).ToBeVisibleAsync(new() { Timeout = 30_000 });
                await Expect(diagram.GetByRole(AriaRole.Img)).ToHaveAccessibleNameAsync(new System.Text.RegularExpressions.Regex(".+"));
                await Expect(diagram).ToHaveAttributeAsync("data-diagram-theme", "dark");
            }
            await BrowserLayout.CheckAsync(page, "Mermaid HTML plan", allSizes: true);
        }
        if (Environment.GetEnvironmentVariable("KUGG_MERMAID_SCREENSHOTS") == "after")
            await CaptureAsync(new Uri(path).AbsoluteUri + "#g-delning", "plan");
    }

    private static async Task CaptureAsync(string url, string name)
    {
        var folder = Path.Combine(BrowserFixture.RepoRoot, "artifacts/mermaid");
        Directory.CreateDirectory(folder);
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = BrowserFixture.RepoRoot, UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "tools/screenshot.mjs", url, Path.Combine(folder, $"after-{name}.png"),
                "--at", "5000", "--eval",
                "document.querySelector(location.hash)?.scrollIntoView();" }
        };
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, process.ExitCode);
    }
}
