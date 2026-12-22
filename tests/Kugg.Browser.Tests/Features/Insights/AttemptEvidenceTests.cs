using System.Text.Json;
using System.Text.Json.Nodes;
using Kugg.Domain.Cards;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Insights;

public sealed class AttemptEvidenceTests(BrowserFixture browser)
{
    [Fact]
    public async Task DemoRunListsPromptAndReadFiles()
    {
        await using var context = await browser.NewContextAsync(390, true);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards");
        await page.Locator(".card[data-job='001-dashboard-status'] .open-btn").ClickAsync();
        await page.Locator("#drawer [data-tab=files]").ClickAsync();

        var files = page.Locator("#d-doc .cf");

        await Expect(files.Locator(".cf-row").Filter(new() { HasText = "instructions.md" }).Locator(".cf-dot.prompt").First).ToBeAttachedAsync();
        await Expect(files.Locator(".cf-dot.read").First).ToBeAttachedAsync();
        await files.Locator("[data-cf-run='1']").ClickAsync();
        await Expect(page.Locator("#d-doc [data-cf-run='1']")).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(page.Locator("#drawer [data-tab=context]")).ToHaveCountAsync(0);
        await BrowserLayout.CheckAsync(page, "demo card files");
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task Files_KeepsEveryDotVisible_When_ShortRunsAreFarApart(int width)
    {
        // Arrange
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards");
        await page.Locator(".card[data-job='001-dashboard-status'] .open-btn").ClickAsync();

        // Act
        await page.Locator("#drawer [data-tab=files]").ClickAsync();
        var sut = page.Locator("#d-doc .cf-row").Filter(new() { HasText = "dashboard.html" }).Locator(".cf-dot");

        // Assert
        await Expect(sut).ToHaveCountAsync(12);
        var edges = await sut.EvaluateAllAsync<double[]>("dots => dots.map(d => d.getBoundingClientRect().left).sort((a, b) => a - b)");
        Assert.All(edges.Zip(edges.Skip(1)), pair => Assert.True(pair.Second - pair.First >= 8, $"Dots overlap at {pair.First}"));
        await Expect(page.Locator("#d-doc .cf-mark b")).ToHaveTextAsync(
            ["1 · Intake", "2 · Build & test", "3 · Build & test", "4 · Build & test", "5 · Build & test"]);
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
        step["tool"] = "codex";
        step["log"] = "logs/past.log";
        var logs = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(feature)!, "logs"));
        File.WriteAllText(Path.Combine(logs.FullName, "past.jsonl"), """
            {"type":"item.started","item":{"type":"command_execution","id":"a","command":"python3 tools/check.py hiddenArgument"}}
            {"type":"item.completed","item":{"type":"command_execution","id":"a","exit_code":0}}
            {"type":"turn.completed","usage":{"input_tokens":10,"output_tokens":4}}
            """);
        string[] paths = ["notes.md", "/home/private/a", @"C:\private\b", "../private/c", @"\\host\private\d"];
        step["signals"] = JsonSerializer.SerializeToNode(paths.Select((path, i) =>
            new { sequence = i + 1, at = card.Created, tool = "read", path }));
        File.WriteAllText(file, state.ToJsonString());

        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-boards");
        await page.Locator($".card[data-job='{card.Id}'] .open-btn").ClickAsync();
        await page.Locator("#drawer [data-tab=files]").ClickAsync();
        var files = page.Locator("#d-doc .cf");
        await Expect(files).ToContainTextAsync("notes.md");
        await Expect(files).Not.ToContainTextAsync("private");
        await Expect(files).ToContainTextAsync("4 outside the repository withheld");
    }

    [Fact]
    [Trait("Category", "Smoke")]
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
        await page.Locator("#drawer [data-tab=files]").ClickAsync();
        var files = page.Locator("#d-doc .cf");
        await Expect(files).ToContainTextAsync("skills/code/SKILL.md");
        await Expect(files.Locator(".cf-dot.write").First).ToBeAttachedAsync();
        await Expect(files.Locator(".cf-dot.again").First).ToHaveAttributeAsync("title", new System.Text.RegularExpressions.Regex("^Read again before a change · "));
        await BrowserLayout.CheckAsync(page, "card files", allSizes: true);
        Assert.Equal(System.Net.HttpStatusCode.Accepted, await ws.SubmitAsync(board, card));
        Assert.Equal("done", (await ws.SettledAsync(board, card.Id)).Stage);
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-insights");
        await Expect(page.Locator("#monitor-title .handbook-help")).ToHaveAttributeAsync("href", "/guide?scope=demo-workspace#read-metrics");
        await page.Locator("[data-insights-tab=evaluations]").ClickAsync();
        await page.Locator("#monitor-body [data-evaluate]").First.ClickAsync();
        var evaluation = page.Locator("dialog.evaluation");
        await evaluation.GetByText("Discovery · optional answer key").ClickAsync();
        await evaluation.Locator("[name=expected]").FillAsync("feature.md");
        await evaluation.Locator("[name=candidates]").FillAsync("docs/README.md\nfeature.md");
        await evaluation.Locator("button[type=submit]").ClickAsync();
        await Expect(evaluation).ToContainTextAsync("First matching read at rank 1");
        await Expect(evaluation).ToContainTextAsync("Names-only rank 2");
        await BrowserLayout.CheckAsync(page, "discovery assessment", allSizes: true);
        await evaluation.Locator("[data-cancel]").ClickAsync();
        await page.Locator("[data-eval-filter=dimension]").SelectOptionAsync("version");
        foreach (var measure in new[] { "topOne", "topThree", "names" })
        {
            await page.Locator("[data-eval-filter=metric]").SelectOptionAsync(measure);
            await Expect(page.Locator(".eval-bar b").First).ToHaveTextAsync("100%");
        }
        await VerifyFollowUpAsync(ws, page, board, card.Id);
    }

    private static async Task VerifyFollowUpAsync(WorkflowWorkspace ws, Microsoft.Playwright.IPage page, string board, string id)
    {
        var file = Assert.Single(ws.CardFiles("board.json"), f => File.ReadAllText(f).Contains(id));
        var state = JsonNode.Parse(File.ReadAllText(file))!;
        var job = state["jobs"]!.AsArray().Single(j => j!["id"]!.GetValue<string>() == id)!;
        job["mergeCommit"] = new string('a', 40);
        File.WriteAllText(file, state.ToJsonString());
        var preview = JsonNode.Parse(await ws.GetTextAsync("/api/evaluation", ("repo", board), ("job", id)))!;
        var revision = preview["revision"]!.GetValue<string>();
        foreach (var kind in new[] { "clean", "revert", "invented" })
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await ws.PostAsync("/api/evaluation",
                new { repo = board, job = id, revision, followUp = new { kind, evidence = "Issue 45" } })).Status);
        await page.ReloadAsync();
        await page.Locator("[data-insights-tab=evaluations]").ClickAsync();
        await page.Locator("#monitor-body [data-evaluate]:not([data-evaluate-id])").Last.ClickAsync();
        var dialog = page.Locator("dialog.evaluation");
        await dialog.Locator("[data-follow-up] summary").ClickAsync();
        await dialog.Locator("[name=kind]").SelectOptionAsync("regression");
        await dialog.Locator("[name=followEvidence]").FillAsync("Issue 45");
        await dialog.Locator("[name=control]").FillAsync("Add a ninth item and expect nine.");
        await dialog.Locator("[type=submit]").ClickAsync();
        await Expect(dialog).ToContainTextAsync("Issue 45");
        await Expect(dialog.Locator("[data-copy-control]")).ToBeVisibleAsync();
        await Expect(dialog).ToContainTextAsync(new string('a', 40));
        var plan = dialog.Locator("[data-revert-plan]");
        Assert.Equal(1, await plan.CountAsync());
        await plan.Locator("summary").ClickAsync();
        await Expect(plan).ToContainTextAsync("Add a ninth item and expect nine.");
        await Expect(plan).ToContainTextAsync("separate pull request");
        await Expect(plan).ToContainTextAsync(new string('a', 40));
        await BrowserLayout.CheckAsync(page, "delivery follow-up", allSizes: true);
        var prepare = plan.Locator("[data-prepare-revert]");
        await Expect(prepare).ToBeVisibleAsync(new() { Timeout = 1200 });
        await prepare.ClickAsync();
        await Expect(page.Locator("#job-request")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("Issue 45"));
        await Expect(page.Locator("#job-auto input")).Not.ToBeCheckedAsync();
        await page.Locator("#factory-rail [data-monitor=insights]").ClickAsync();
        await Expect(page.Locator("[data-delivery-follow-up]")).ToContainTextAsync("1 confirmed");
        await page.Locator("[data-eval-filter=metric]").SelectOptionAsync("topOne");
        await Expect(page.Locator(".eval-bar b").First).ToHaveTextAsync("100%");
        job["mergeCommit"] = new string('b', 40);
        File.WriteAllText(file, state.ToJsonString());
        Assert.Equal(System.Net.HttpStatusCode.Conflict, (await ws.PostAsync("/api/evaluation",
            new { repo = board, job = id, revision })).Status);
    }
}