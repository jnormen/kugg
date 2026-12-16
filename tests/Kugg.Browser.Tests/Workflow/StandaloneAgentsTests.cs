using System.Text.Json.Nodes;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class StandaloneAgentsTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(1440, true)]
    [InlineData(390, false)]
    public async Task EditScheduleRunAndReviewWithoutARealProvider(int width, bool dark)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-agents");
        var form = page.Locator(".ag-form");
        ILocator Action(string id) => page.Locator($"[data-agent-action='{id}']:visible").First;
        await Expect(page.Locator(".ag-empty")).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page, "empty agents");
        await Action("new").ClickAsync();
        await form.Locator("[name=name]").FillAsync("Weekly digest");
        await form.Locator("[name=markdown]").FillAsync("Report your findings.");
        await form.Locator("[name=scheduled]").CheckAsync();
        await Action("night").ClickAsync();
        await Expect(form.Locator("[data-next]")).ToContainTextAsync("If enabled");
        await Action("yaml").ClickAsync();
        var yaml = form.Locator("[name=yaml]");
        await Expect(yaml).ToBeVisibleAsync();
        var text = await yaml.InputValueAsync();
        Assert.Contains("kind: Agent", text);
        Assert.Contains("0 2 * * *", text);
        await yaml.FillAsync(text.Replace("0 2 * * *", "not-a-schedule"));
        await Action("save").ClickAsync();
        await Expect(page.Locator(".ag-dialog .ag-error")).ToContainTextAsync("cron");
        await yaml.FillAsync(text);
        await Action("form").ClickAsync();
        await Action("save").ClickAsync();
        var row = page.Locator("[data-agent-id=weekly-digest]");
        await Expect(row).ToContainTextAsync("Paused");
        await Action("run").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(row.Locator(".ag-status")).ToHaveTextAsync("completed");
        await Action("history").ClickAsync();
        await Expect(page.Locator(".ag-dialog pre")).ToContainTextAsync("Completed Weekly digest");
        await Action("close").ClickAsync();
        await page.ReloadAsync();
        await Expect(row).ToContainTextAsync("Weekly digest");
        await BrowserLayout.CheckAsync(page, "saved agent");
        await row.Locator("[data-agent-action=delete]").ClickAsync();
        await page.GetByText("Keep agent").ClickAsync();
        if (width > 400)
        {
            await Action("edit").ClickAsync();
            await form.Locator("[data-agent-action=delete]").ClickAsync();
        }
        else await row.Locator("[data-agent-action=delete]").ClickAsync();
        await page.Locator("dialog[open] [name=confirmation]").FillAsync("Weekly digest");
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(row).ToHaveCountAsync(0);
        await page.Locator("[data-monitor=insights]").ClickAsync();
        await page.Locator("[data-optimize]").ClickAsync();
        // Optimizing is asked for from the owner's agent CLI: the dashboard words the request.
        var prompt = page.Locator(".ag-dialog [name=prompt]");
        await Expect(page.Locator(".ag-dialog .handbook-help")).ToHaveAttributeAsync("href", "/guide?scope=demo-workspace#optimize-flows");
        var first = await page.Locator(".ag-dialog [name=skill]").InputValueAsync();
        await Expect(prompt).ToHaveValueAsync($"/factory optimize the skill {first} in workspace demo-workspace");
        await page.Locator(".ag-dialog [name=skill]").SelectOptionAsync("workflow/spec");
        await Expect(prompt).ToHaveValueAsync("/factory optimize the skill workflow/spec in workspace demo-workspace");
        await Expect(page.Locator(".ag-dialog")).ToContainTextAsync("SkillOpt is not installed");
        await Expect(page.Locator(".ag-dialog select[name=cli]")).ToHaveCountAsync(0);
        await BrowserLayout.CheckAsync(page, "optimize prompt");
        await Action("copy").ClickAsync();
        await Action("close").ClickAsync();
        await Expect(page.Locator(".ag-dialog")).ToHaveCountAsync(0);
        await page.Locator("[data-optimize]").ClickAsync();
        await Action("schedule").ClickAsync();
        await Expect(form.Locator("[name=source]")).ToHaveValueAsync("codex");
        Assert.Equal(Path.GetFileName(ws.Repo), Path.GetFileName(await form.Locator("[name=repository]").InputValueAsync()));
        await Expect(Action("install")).ToBeVisibleAsync();
        await Action("start").ClickAsync();
        await Expect(page.Locator(".ag-dialog .ag-error")).ToContainTextAsync("Install SkillOpt");
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task AnOptimizerSuggestionIsAppliedAndUndoneFromTheRunHistory(int width)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-agents");
        var form = page.Locator(".ag-form");
        ILocator Action(string id) => page.Locator($"[data-agent-action='{id}']:visible").First;
        await Action("new").ClickAsync();
        await form.Locator("[name=name]").FillAsync("Heron tuner");
        await form.Locator("[name=markdown]").FillAsync("Report your findings.");
        await Action("save").ClickAsync();
        var row = page.Locator("[data-agent-id=heron-tuner]");
        await Action("run").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(row.Locator(".ag-status")).ToHaveTextAsync("completed");

        // An optimizer run leaves the instructions it proposes on its run. Record one as it would.
        // The demo workspace has its own copy of the packaged skill, beside the global one.
        bool Intake(string file) => file.Replace('\\', '/').EndsWith("/skills/workflow/intake/SKILL.md", StringComparison.Ordinal);
        var files = Directory.EnumerateFiles(ws.Home, "SKILL.md", SearchOption.AllDirectories).Where(Intake).ToList();
        var copy = Assert.Single(files, file => file.Replace('\\', '/').Contains("/workspaces/demo-workspace/"));
        var shared = Assert.Single(files, file => file != copy);
        var original = File.ReadAllText(copy);
        var text = original.ReplaceLineEndings("\n");
        var body = text[(text.IndexOf("\n---\n", 4, StringComparison.Ordinal) + 5)..].TrimStart('\n');
        var stateFile = Assert.Single(Directory.EnumerateFiles(ws.Home, "state.json", SearchOption.AllDirectories),
            file => Path.GetFileName(Path.GetDirectoryName(file)) == "heron-tuner");
        var state = JsonNode.Parse(File.ReadAllText(stateFile))!;
        state["runs"]![0]!["proposal"] = new JsonObject { ["skill"] = "workflow/intake", ["base"] = body, ["body"] = body + "\n- Count the herons before asking.\n", ["status"] = "pending" };
        File.WriteAllText(stateFile, state.ToJsonString());

        await page.ReloadAsync();
        await Expect(row).ToContainTextAsync("Suggestion to review");
        await Action("history").ClickAsync();
        var suggestion = page.Locator(".ag-dialog .ag-proposal");
        await Expect(suggestion).ToContainTextAsync("Suggestion for workflow/intake");
        await Expect(suggestion.Locator(".ag-status")).ToHaveTextAsync("Not applied");
        await suggestion.Locator("summary").ClickAsync();
        await Expect(suggestion.Locator("pre")).ToContainTextAsync("Count the herons before asking.");
        await BrowserLayout.CheckAsync(page, "suggestion to review");

        // Cancelling changes nothing.
        await Action("apply").ClickAsync();
        await Expect(page.Locator("dialog.confirm")).ToContainTextAsync("own copy of workflow/intake");
        await page.Locator("dialog.confirm button[value=no]").ClickAsync();
        await Expect(suggestion.Locator(".ag-status")).ToHaveTextAsync("Not applied");
        Assert.Equal(original, File.ReadAllText(copy));

        await Action("apply").ClickAsync();
        // Every board of the demo inherits its template: the owner is told the change will not last.
        await Expect(page.Locator("dialog.confirm")).ToContainTextAsync("next template update");
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(suggestion.Locator(".ag-status")).ToHaveTextAsync("Applied");
        Assert.Contains("Count the herons before asking.", File.ReadAllText(copy));
        Assert.StartsWith("---", File.ReadAllText(copy));
        Assert.DoesNotContain("Count the herons", File.ReadAllText(shared));
        await BrowserLayout.CheckAsync(page, "applied suggestion");

        // An edit after applying is the owner's: undoing is refused and says why.
        var written = File.ReadAllText(copy);
        File.WriteAllText(copy, written + "\nOwner's rule.\n");
        await Action("revert").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(page.Locator(".ag-dialog .ag-error")).ToContainTextAsync("edited after");
        File.WriteAllText(copy, written);

        await Action("revert").ClickAsync();
        await page.Locator("dialog.confirm button[value=no]").ClickAsync();
        Assert.Equal(written, File.ReadAllText(copy));
        await Action("revert").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(suggestion.Locator(".ag-status")).ToHaveTextAsync("Not applied");
        Assert.Equal(original, File.ReadAllText(copy));
        await Expect(Action("apply")).ToBeVisibleAsync();
    }
}
