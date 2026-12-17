using System.Text.Json;
using System.Text.Json.Nodes;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class ContextViewTests(BrowserFixture browser)
{
    [Fact]
    public async Task DemoContextFiltersToOneAttempt()
    {
        await using var context = await browser.NewContextAsync(390, true);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo?example=context#view-boards");
        await Expect(page.Locator(".ctx-head .handbook-help")).ToHaveAttributeAsync("href", "/guide#read-metrics");
        await page.Locator("[data-ctx=filter]").SelectOptionAsync("1");
        await Expect(page.Locator(".ctx-dot.read.interval")).ToHaveCountAsync(5);
        await page.Locator(".ctx-skills summary").ClickAsync();
        await Expect(page.Locator(".ctx-skills")).ToContainTextAsync("Read observed");
        await BrowserLayout.CheckAsync(page, "demo context");
    }

    [Fact]
    public async Task OlderCardsKeepRelativeSignalsButWithholdExternalPaths()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        var card = await ws.RunAsync(ws.Source.Id, "Read notes");
        var feature = Assert.Single(ws.CardFiles(card.Id + "/feature.md"));
        var file = Path.Combine(Path.GetDirectoryName(feature)!, "..", "..", "board.json");
        var state = JsonNode.Parse(File.ReadAllText(file))!;
        var job = state["jobs"]!.AsArray().Single(n => n!["id"]!.GetValue<string>() == card.Id)!;
        var step = job["steps"]!.AsArray().First(s => s!["tool"]?.GetValue<string>() != "tool")!;
        step.AsObject().Remove("context");
        string[] paths = ["notes.md", "/home/private/a", @"C:\private\b", "../private/c", @"\\host\private\d"];
        step["signals"] = JsonSerializer.SerializeToNode(paths.Select((path, i) =>
            new { sequence = i + 1, at = card.Created, tool = "read", path }));
        File.WriteAllText(file, state.ToJsonString());

        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-boards");
        await page.Locator($".card[data-job='{card.Id}'] .open-btn").ClickAsync();
        await page.Locator("#drawer [data-tab=context]").ClickAsync();
        var view = page.Locator(".ctx-view");
        await Expect(view).ToContainTextAsync("notes.md");
        await Expect(view).Not.ToContainTextAsync("private/");
        await Expect(view).ToContainTextAsync("4 paths withheld");
    }

    [Fact]
    public async Task CardShowsAttemptFilesAndRepeatedReadsFromTheRunner()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        var folder = await ws.TransferBoardAsync("atlas", "done", "Accept map?");
        var step = Path.Combine(folder, "steps/act.yaml");
        File.WriteAllText(step, File.ReadAllText(step).Replace("handoff-agent", "map-reader")
            .Replace("to: done", "to: done\n    measurement: {result: passed, delivery: delivered}"));
        var board = (await ws.BoardAsync("atlas")).Id;
        var card = await ws.RunAsync(board, "Map the greeting");
        Assert.True(Assert.Single(card.Steps).Context?.Saved);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-boards");
        await page.Locator($".card[data-job='{card.Id}'] .open-btn").ClickAsync();
        await page.Locator("#drawer [data-tab=context]").ClickAsync();
        var view = page.Locator(".ctx-view");
        await Expect(view.Locator(".ctx-dot.read")).ToHaveCountAsync(2);
        await Expect(view.Locator(".ctx-dot.write")).ToHaveCountAsync(1);
        await Expect(view).ToContainTextAsync("skills/code/SKILL.md");
        await view.Locator("[data-ctx-mode=files]").ClickAsync();
        await page.GetByLabel("File source", new() { Exact = true }).SelectOptionAsync("project");
        await Expect(view.Locator(".ctx-row")).ToHaveCountAsync(2);
        await view.Locator("[data-ctx=query]").FillAsync("feature");
        await Expect(view.Locator(".ctx-row")).ToHaveCountAsync(1);
        await view.Locator("[data-ctx-mode=optimize]").ClickAsync();
        await view.Locator(".ctx-row summary").ClickAsync();
        await Expect(view.Locator(".ctx-row")).ToContainTextAsync("map-reader");
        await BrowserLayout.CheckAsync(page, "context optimization", allSizes: true);
        await view.Locator("[data-ctx=query]").FillAsync("");
        await view.Locator("[data-ctx=source]").SelectOptionAsync("skill");
        await view.Locator("[data-ctx-mode=timeline]").ClickAsync();
        await Expect(view.Locator(".ctx-row")).ToContainTextAsync("skills/code/SKILL.md");
        await BrowserLayout.CheckAsync(page, "context timeline", allSizes: true);
        Assert.Equal(System.Net.HttpStatusCode.Accepted, await ws.SubmitAsync(board, card));
        Assert.Equal("done", (await ws.SettledAsync(board, card.Id)).Stage);
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-insights");
        await Expect(page.Locator("#monitor-title .handbook-help")).ToHaveAttributeAsync("href", "/guide?scope=demo-workspace#read-metrics");
        await page.Locator("[data-insights-tab=quality]").ClickAsync();
        await page.Locator("[data-quality-filter=metric]").SelectOptionAsync("verifiedTokens");
        await page.Locator("[data-quality-filter=group]").SelectOptionAsync("model");
        await Expect(page.Locator(".eval-bar b")).ToHaveTextAsync("100");
        await page.Locator("[data-quality-filter=metric]").SelectOptionAsync("reads");
        await Expect(page.Locator(".eval-bar b")).ToHaveTextAsync("2.00");
    }
}
