using System.Text.Json;
using System.Text.Json.Nodes;
using Kugg.Domain.Cards;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Insights;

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
        await page.Locator("#drawer [data-tab=context]").ClickAsync();
        var view = page.Locator(".ctx-view");
        await Expect(view).ToContainTextAsync("notes.md");
        await Expect(view).Not.ToContainTextAsync("private/");
        await Expect(view).ToContainTextAsync("4 paths withheld");
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-insights");
        await page.Locator("[data-insights-tab=quality]").ClickAsync();
        await page.Locator("[data-history-read]").ClickAsync();
        var report = page.Locator("[data-history-report]");
        await Expect(report).ToContainTextAsync("Replayed 1");
        await Expect(report).ToContainTextAsync("tools/check.py");
        await Expect(report).Not.ToContainTextAsync("hiddenArgument");
        await Expect(page.Locator("[data-history-report]")).Not.ToContainTextAsync("private/");
        await BrowserLayout.CheckAsync(page, "history evidence", allSizes: true);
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
        await Expect(view).ToContainTextAsync("3 tool calls");
        await Expect(view).ToContainTextAsync("Prompt size");
        await Expect(view).ToContainTextAsync("At start");
        await Expect(view).ToContainTextAsync("Read evidence");
        await Expect(view).ToContainTextAsync("2 results");
        await Expect(view).ToContainTextAsync("1 file read repeatedly before the first write");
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
        var partial = await page.EvaluateAsync<string>("""
            () => {
              const row = visible()[0], sample = (verifiedDelivery, totalUsd) =>
                ({...row, quality: {...row.quality, verifiedDelivery, totalUsd}})
              const el = document.createElement('div')
              el.innerHTML = Quality.page([sample(true, 5), sample(false, null)])
              return [...el.querySelectorAll('.metric')].find(t=>t.textContent.includes('Cost per verified delivery')).textContent
            }
            """);
        Assert.Contains("—", partial);
        await page.Locator("[data-quality-details] > summary").ClickAsync();
        await page.Locator("[data-quality-filter=metric]").SelectOptionAsync("verifiedTokens");
        await page.Locator("[data-quality-filter=group]").SelectOptionAsync("model");
        await Expect(page.Locator(".eval-bar b")).ToHaveTextAsync("100");
        await page.Locator("[data-quality-filter=metric]").SelectOptionAsync("reads");
        await Expect(page.Locator(".eval-bar b")).ToHaveTextAsync("2.00");
        await page.Locator("[data-quality-filter=metric]").SelectOptionAsync("attemptTokens");
        await Expect(page.Locator(".eval-bar b")).ToHaveTextAsync("100");
        await page.Locator("[data-quality-filter=metric]").SelectOptionAsync("attemptCost");
        await Expect(page.Locator(".eval-bar b")).ToHaveTextAsync("—");
        await Expect(page.Locator(".eval-bar small")).ToHaveTextAsync("0 of 1");
        await page.Locator("[data-quality-filter=metric]").SelectOptionAsync("failures");
        await Expect(page.Locator(".eval-bar b")).ToHaveTextAsync("0.00");
        await page.Locator("[data-quality-filter=metric]").SelectOptionAsync("tool.failures");
        await Expect(page.Locator(".eval-bar b")).ToHaveTextAsync("0.00");
        await page.Locator("[data-quality-filter=metric]").SelectOptionAsync("tool.calls");
        await page.Locator("[data-quality-filter=group]").SelectOptionAsync("skills");
        await Expect(page.Locator(".eval-bar")).ToContainTextAsync("code");
        await Expect(page.Locator(".eval-bar b")).ToHaveTextAsync("3.00");
        await Expect(page.Locator("[data-coverage]")).ToContainTextAsync("1 of 1");
        await Expect(page.Locator("[data-attempts]")).ToContainTextAsync("map-reader");
        await page.Locator("[data-quality-filter=metric]").SelectOptionAsync("failureRate");
        await Expect(page.Locator(".eval-bar b")).ToHaveTextAsync("0%");
        await Expect(page.Locator("[data-skill-usage]")).ToContainTextAsync("code");
        await Expect(page.Locator("[data-flow-usage]")).ToContainTextAsync("act");
        await BrowserLayout.CheckAsync(page, "attempt metrics", allSizes: true);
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
