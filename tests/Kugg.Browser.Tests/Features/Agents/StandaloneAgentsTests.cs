using System.Text.Json.Nodes;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Agents;

public sealed class StandaloneAgentsTests(BrowserFixture browser)
{
    [Fact]
    public void EveryProviderIsShadowedBeforeTheOperatorsPath()
    {
        var root = Directory.CreateTempSubdirectory("kugg-shims-");
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo();
            start.Environment["PATH"] = "installed";
            BrowserFixture.UseTestTools(start, root.FullName);
            var path = start.Environment["PATH"]!.Split(Path.PathSeparator);
            Assert.Equal("installed", path[1]);
            foreach (var cli in Kugg.Features.Agents.AgentCli.Supported)
            {
                var file = Path.Combine(path[0], cli + (OperatingSystem.IsWindows() ? ".cmd" : ""));
                Assert.Contains("KUGG_TEST_AGENT_DLL", File.ReadAllText(file));
                if (!OperatingSystem.IsWindows()) Assert.True(File.GetUnixFileMode(file).HasFlag(UnixFileMode.UserExecute));
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task AgentToolsFollowTheSelectedRunner()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(runners: true);
        var settings = JsonNode.Parse(await ws.GetTextAsync("/api/agents", ("workspace", "demo-workspace"), ("setup", "false")))!;
        Assert.Empty(settings["clis"]!.AsArray());
        settings["teamClis"] = new JsonArray("studio-tool");
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/agents?*", r => r.FulfillAsync(new() { ContentType = "application/json", Body = settings.ToJsonString() }));
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-agents");
        await VisibleAction(page, "new").ClickAsync();
        var form = page.Locator(".ag-form");
        var cli = form.Locator("[name=cli]");
        await Expect(cli).ToHaveValueAsync("", new() { Timeout = 1200 });
        await Expect(cli).ToBeDisabledAsync();
        await form.Locator("[name=execution]").SelectOptionAsync("team");
        await Expect(cli).ToBeEnabledAsync();
        await Expect(cli.Locator("option")).ToHaveTextAsync(["studio-tool"]);
        await form.Locator("[name=execution]").SelectOptionAsync("personal");
        await Expect(cli).ToBeDisabledAsync();
        await Expect(cli).Not.ToContainTextAsync("studio-tool");
    }

    [Fact]
    public async Task RunOrSchedule_KeepsTheSkillChosenInOptimize()
    {
        // Arrange
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-insights");
        await page.Locator("[data-optimize]").ClickAsync();
        await page.Locator(".ag-dialog [name=skill]").SelectOptionAsync("workflow/spec");
        var sut = page.Locator(".ag-form");

        // Act
        await VisibleAction(page, "schedule").ClickAsync();

        // Assert
        await Expect(sut.Locator("[name=name]")).ToHaveValueAsync("Optimize workflow/spec");
        await Expect(sut.Locator("[name=skill]")).ToHaveValueAsync("workflow/spec");
        await Expect(sut.Locator("[name=skill] option")).ToHaveCountAsync(1);
        await sut.Locator("[data-agent-action=save]").ClickAsync();
        await Expect(sut).ToHaveCountAsync(0);
        var saved = JsonNode.Parse(await ws.GetTextAsync("/api/agents", ("workspace", "demo-workspace"), ("setup", "false")))!;
        var agent = saved["agents"]!.AsArray().Single(a => a!["id"]!.GetValue<string>() == "optimize-workflow-spec")!;
        Assert.Equal("workflow/spec", agent["spec"]!["skill"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task SlowAgentSaveLocksBothCommandsAndAllowsRetryAfterFailure(int width)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        var reduced = width == 390;
        await page.EmulateMediaAsync(new() { ReducedMotion = reduced ? ReducedMotion.Reduce : ReducedMotion.NoPreference });
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-insights");
        await page.Locator("[data-optimize]").ClickAsync();
        await VisibleAction(page, "schedule").ClickAsync();
        var form = page.Locator(".ag-form");
        var save = form.Locator("[data-agent-action=save]");
        Assert.Equal(!reduced, await save.EvaluateAsync<bool>("el => getComputedStyle(el).transitionProperty.includes('scale')"));
        var start = form.Locator("[data-agent-action=start]");
        var cancel = form.Locator("[data-agent-action=close]");
        await Expect(form.Locator("footer button svg.i")).ToHaveCountAsync(3);
        await BrowserLayout.CheckAsync(page, "optimization actions");
        var last = (await start.BoundingBoxAsync())!;
        var close = (await cancel.BoundingBoxAsync())!;
        Assert.True(close.X + close.Width < last.X || close.Y + close.Height < last.Y || close.Y > last.Y + last.Height);

        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        await page.RouteAsync("**/api/agents/preview", async route =>
        {
            Interlocked.Increment(ref requests);
            await pending.Task;
            await route.FulfillAsync(new() { Status = 503, Body = "Preview unavailable" });
        });
        try
        {
            await save.ClickAsync();
            await Expect(save).ToHaveAttributeAsync("aria-busy", "true");
            await Expect(save).ToBeDisabledAsync();
            await Expect(start).ToBeDisabledAsync();
            await Expect(cancel).ToBeDisabledAsync();
            Assert.True(await save.EvaluateAsync<bool>("el => getComputedStyle(el, '::before').borderTopWidth === '2px'"));
            Assert.Equal(reduced, await save.EvaluateAsync<bool>("el => getComputedStyle(el, '::before').animationName === 'none'"));
            await save.EvaluateAsync("el => el.click()");
            await start.EvaluateAsync("el => el.click()");
            await page.Keyboard.PressAsync("Escape");
            await Expect(form).ToBeVisibleAsync();
        }
        finally { pending.TrySetResult(); }
        await Expect(page.Locator(".ag-dialog .ag-error")).ToHaveTextAsync("Preview unavailable");
        await Expect(save).ToBeEnabledAsync();
        await Expect(start).ToBeEnabledAsync();
        await Expect(cancel).ToBeEnabledAsync();
        Assert.Equal(1, requests);
        await start.ClickAsync();
        await Expect(start).ToBeEnabledAsync();
        Assert.Equal(2, requests);
        await cancel.ClickAsync();
        await Expect(form).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task EnterpriseReviewCanRunOnceOnRealCardMetricsAndBeRemoved()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await CompleteMeasuredCardAsync(ws);

        await using var context = await browser.NewContextAsync(1440, true);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-agents");
        var row = page.Locator("[data-agent-id=optimization-review]");
        await Expect(row).ToContainTextAsync("Paused");
        await Expect(row).ToContainTextAsync("No runs yet");
        await Expect(row).ToContainTextAsync("Personal runner");
        await page.Locator("[data-monitor=insights]").ClickAsync();
        await page.Locator("[data-optimize]").ClickAsync();
        await page.Locator(".ag-dialog a[href='#view-agents']").ClickAsync();
        await Expect(row).ToBeVisibleAsync();
        await Expect(page.Locator("#review")).ToBeHiddenAsync();
        var settings = JsonNode.Parse(await ws.GetTextAsync("/api/agents", ("workspace", "demo-workspace"), ("setup", "false")))!;
        var agent = settings["agents"]!.AsArray().Single(a => a?["id"]?.GetValue<string>() == "optimization-review")!;
        var denied = await ws.PostAsync("/api/agents/run", new { workspace = "demo-workspace", id = "optimization-review",
            revision = agent["revision"]!.GetValue<string>(), confirm = false });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, denied.Status);
        await BrowserLayout.CheckAsync(page, "Enterprise review agent", allSizes: true);
        await row.Locator("[data-agent-action=run]").ClickAsync();
        await Expect(page.Locator("dialog[open]")).ToContainTextAsync("20 closed jobs");
        var machine = settings["personal"]!.AsArray().Single()!;
        await Expect(page.Locator("dialog[open]")).ToContainTextAsync(machine["name"]!.GetValue<string>());
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(row.Locator(".ag-status")).ToHaveTextAsync("completed", new() { Timeout = 30000 });
        await Expect(row).ToContainTextAsync("Paused");
        await CheckImprovementDraftAsync(page, row);
        await EnablePersonalScheduleAsync(page, row, machine);
        await page.SetViewportSizeAsync(390, 800);
        await row.Locator("[data-agent-action=delete]").ClickAsync();
        await page.Locator("dialog[open] [value=no]").ClickAsync();
        await row.Locator("[data-agent-action=delete]").ClickAsync();
        await page.Locator("dialog[open] [name=confirmation]").FillAsync("AI Optimization Review");
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(row).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await Expect(page.Locator(".ag-list")).ToBeVisibleAsync();
        await Expect(row).ToHaveCountAsync(0);
    }

    private static async Task CompleteMeasuredCardAsync(WorkflowWorkspace ws)
    {
        var boardFolder = await ws.TransferBoardAsync("atlas", "done", "Accept map?");
        var step = Path.Combine(boardFolder, "steps/act.yaml");
        File.WriteAllText(step, File.ReadAllText(step).Replace("handoff-agent", "map-reader")
            .Replace("to: done", "to: done\n    measurement: {result: passed, delivery: delivered}"));
        var board = (await ws.BoardAsync("atlas")).Id;
        var card = await ws.RunAsync(board, "Map the greeting");
        Assert.Equal(System.Net.HttpStatusCode.Accepted, await ws.SubmitAsync(board, card));
        Assert.Equal("done", (await ws.SettledAsync(board, card.Id)).Stage);
    }

    private static async Task CheckImprovementDraftAsync(IPage page, ILocator row)
    {
        await row.Locator("[data-agent-action=history]").ClickAsync();
        await Expect(page.Locator(".ag-dialog pre")).ToContainTextAsync("1 repeated project file");
        await page.Locator(".ag-dialog [data-agent-action=draft]").ClickAsync();
        await Expect(page.Locator("#job-request")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("1 repeated project file"));
        await page.Locator("#job-request").FillAsync("Keep my existing draft");
        await page.Locator("[data-monitor=agents]").ClickAsync();
        await row.Locator("[data-agent-action=history]").ClickAsync();
        await page.Locator(".ag-dialog [data-agent-action=draft]").ClickAsync();
        await Expect(page.Locator(".ag-dialog .ag-error")).ToContainTextAsync("already have a draft");
        await Expect(page.Locator("#job-request")).ToHaveValueAsync("Keep my existing draft");
        await page.Locator(".ag-dialog [data-agent-action=close]").ClickAsync();
    }

    private static async Task EnablePersonalScheduleAsync(IPage page, ILocator row, JsonNode machine)
    {
        await row.Locator("[data-agent-action=edit]").ClickAsync();
        var form = page.Locator(".ag-form");
        await Expect(form.Locator("[name=metrics]")).ToBeCheckedAsync();
        await Expect(form.Locator("[name=execution]")).ToHaveValueAsync("personal");
        await Expect(form.Locator("[name=runner]")).ToBeVisibleAsync();
        await form.Locator("[name=execution]").SelectOptionAsync("team");
        await Expect(form.Locator("[name=runner]")).ToBeHiddenAsync();
        await Expect(form.Locator("[name=cli]")).ToBeDisabledAsync();
        await form.Locator("[name=execution]").SelectOptionAsync("personal");
        await form.Locator("[data-agent-action=yaml]").ClickAsync();
        await Expect(form.Locator("[name=yaml]")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("execution: personal"));
        await form.Locator("[data-agent-action=form]").ClickAsync();
        await Expect(form.Locator("[name=enabled]")).Not.ToBeCheckedAsync();
        await form.Locator("[name=enabled]").CheckAsync();
        await form.Locator("[data-agent-action=save]").ClickAsync();
        await Expect(page.Locator("dialog[open]").Last).ToContainTextAsync(machine["name"]!.GetValue<string>());
        var save = await page.RunAndWaitForRequestAsync(() => LiveChecks.ConfirmDialogAsync(page), "**/api/agents/save");
        Assert.Equal(machine["id"]!.GetValue<string>(), JsonNode.Parse(save.PostData!)!["expectedRunner"]!.GetValue<string>());
        await Expect(row).ToContainTextAsync("Next ·");
        await page.ReloadAsync();
        await row.Locator("[data-agent-action=edit]").ClickAsync();
        await Expect(form.Locator("[name=execution]")).ToHaveValueAsync("personal");
        await Expect(form.Locator("[name=enabled]")).ToBeCheckedAsync();
        await form.Locator("[data-agent-action=close]").ClickAsync();
    }

    private static ILocator VisibleAction(IPage page, string id) => page.Locator($"[data-agent-action='{id}']:visible").First;

    [Theory]
    [InlineData(1440, true)]
    [InlineData(390, false)]
    [Trait("Category", "Smoke")]
    public async Task EditScheduleRunAndReviewWithoutARealProvider(int width, bool dark)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-agents");
        await CreateWeeklyDigestAsync(page);
        await RunAndRemoveDigestAsync(page, width);
        await CheckOptimizationPromptAsync(page, ws);
    }

    private static async Task CreateWeeklyDigestAsync(IPage page)
    {
        var form = page.Locator(".ag-form");
        await Expect(page.Locator(".ag-empty")).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page, "empty agents");
        await VisibleAction(page, "new").ClickAsync();
        await form.Locator("[name=name]").FillAsync("Weekly digest");
        await form.Locator("[name=cli]").SelectOptionAsync("codex");
        await form.Locator("[name=markdown]").FillAsync("Report your findings.");
        await form.Locator("[name=scheduled]").CheckAsync();
        await VisibleAction(page, "night").ClickAsync();
        await Expect(form.Locator("[data-next]")).ToContainTextAsync("If enabled");
        await VisibleAction(page, "yaml").ClickAsync();
        var yaml = form.Locator("[name=yaml]");
        await Expect(yaml).ToBeVisibleAsync();
        var text = await yaml.InputValueAsync();
        Assert.Contains("kind: Agent", text);
        Assert.Contains("0 2 * * *", text);
        await yaml.FillAsync(text.Replace("0 2 * * *", "not-a-schedule"));
        await VisibleAction(page, "save").ClickAsync();
        await Expect(page.Locator(".ag-dialog .ag-error")).ToContainTextAsync("cron");
        await yaml.FillAsync(text);
        await VisibleAction(page, "form").ClickAsync();
        await VisibleAction(page, "save").ClickAsync();
    }

    private static async Task RunAndRemoveDigestAsync(IPage page, int width)
    {
        var form = page.Locator(".ag-form");
        var row = page.Locator("[data-agent-id=weekly-digest]");
        await Expect(row).ToContainTextAsync("Paused");
        await VisibleAction(page, "run").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(row.Locator(".ag-status")).ToHaveTextAsync("completed");
        await VisibleAction(page, "history").ClickAsync();
        await Expect(page.Locator(".ag-dialog pre")).ToContainTextAsync("Completed Weekly digest");
        await VisibleAction(page, "close").ClickAsync();
        await page.ReloadAsync();
        await Expect(row).ToContainTextAsync("Weekly digest");
        await BrowserLayout.CheckAsync(page, "saved agent");
        await row.Locator("[data-agent-action=delete]").ClickAsync();
        await page.Locator("dialog[open] [value=no]").ClickAsync();
        if (width > 400)
        {
            await VisibleAction(page, "edit").ClickAsync();
            await form.Locator("[data-agent-action=delete]").ClickAsync();
        }
        else await row.Locator("[data-agent-action=delete]").ClickAsync();
        await page.Locator("dialog[open] [name=confirmation]").FillAsync("Weekly digest");
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(row).ToHaveCountAsync(0);
    }

    private static async Task CheckOptimizationPromptAsync(IPage page, WorkflowWorkspace ws)
    {
        var form = page.Locator(".ag-form");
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
        await VisibleAction(page, "copy").ClickAsync();
        await VisibleAction(page, "close").ClickAsync();
        await Expect(page.Locator(".ag-dialog")).ToHaveCountAsync(0);
        await page.Locator("[data-optimize]").ClickAsync();
        await VisibleAction(page, "schedule").ClickAsync();
        await Expect(form.Locator("[name=method]")).ToHaveValueAsync("optimize");
        await Expect(form.Locator("[name=repository]")).ToBeHiddenAsync();
        await form.Locator("[name=method]").SelectOptionAsync("skillopt");
        await Expect(form.Locator("[name=source]")).ToHaveValueAsync("codex");
        Assert.Equal(Path.GetFileName(ws.Repo), Path.GetFileName(await form.Locator("[name=repository]").InputValueAsync()));
        await Expect(VisibleAction(page, "install")).ToBeVisibleAsync();
        await VisibleAction(page, "start").ClickAsync();
        await Expect(page.Locator(".ag-dialog .ag-error")).ToContainTextAsync("Install SkillOpt");
    }

    [Theory]
    [InlineData(1440, false)]
    [InlineData(390, true)]
    public async Task AnOptimizerSuggestionIsAppliedAndUndoneFromTheRunHistory(int width, bool existing)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-agents");
        var form = page.Locator(".ag-form");
        await VisibleAction(page, "new").ClickAsync();
        await form.Locator("[name=name]").FillAsync("Heron tuner");
        await form.Locator("[name=cli]").SelectOptionAsync("codex");
        await form.Locator("[name=markdown]").FillAsync("Report your findings.");
        await VisibleAction(page, "save").ClickAsync();
        var row = page.Locator("[data-agent-id=heron-tuner]");
        await VisibleAction(page, "run").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(row.Locator(".ag-status")).ToHaveTextAsync("completed");

        var (copy, shared, original) = RecordSuggestion(ws, existing);

        await LiveChecks.ClickDuringBoardLoadAsync(page, row.Locator("[data-agent-action=history]"), async () =>
        {
            await page.ReloadAsync();
            await Expect(row).ToContainTextAsync("Suggestion to review");
        }, page.Locator("#conn[title^=live]"));
        var suggestion = page.Locator(".ag-dialog .ag-proposal");
        await Expect(suggestion).ToContainTextAsync("Suggestion for workflow/intake");
        await Expect(suggestion.Locator(".ag-status")).ToHaveTextAsync("Not applied");
        await suggestion.Locator("summary").ClickAsync();
        await Expect(suggestion.Locator("pre")).ToContainTextAsync("Count the herons before asking.");
        await Expect(suggestion.Locator("pre")).ToContainTextAsync("+ - Count the herons before asking.");
        await BrowserLayout.CheckAsync(page, "suggestion to review");

        // Cancelling changes nothing.
        await VisibleAction(page, "apply").ClickAsync();
        await Expect(page.Locator("dialog.confirm")).ToContainTextAsync("own copy of workflow/intake");
        await page.Locator("dialog.confirm button[value=no]").ClickAsync();
        await Expect(suggestion.Locator(".ag-status")).ToHaveTextAsync("Not applied");
        Assert.Equal(original, File.ReadAllText(shared));
        if (existing) Assert.Equal(original, File.ReadAllText(copy));
        else Assert.False(File.Exists(copy));

        await VisibleAction(page, "apply").ClickAsync();
        await Expect(page.Locator("dialog.confirm")).ToContainTextAsync("keep your edited file");
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(suggestion.Locator(".ag-status")).ToHaveTextAsync("Applied");
        Assert.Contains("Count the herons before asking.", File.ReadAllText(copy));
        Assert.StartsWith("---", File.ReadAllText(copy));
        Assert.DoesNotContain("Count the herons", File.ReadAllText(shared));
        await BrowserLayout.CheckAsync(page, "applied suggestion");

        // An edit after applying is the owner's: undoing is refused and says why.
        var written = File.ReadAllText(copy);
        File.WriteAllText(copy, written + "\nOwner's rule.\n");
        await VisibleAction(page, "revert").ClickAsync();
        await LiveChecks.RefusedDialogAsync(page, "edited after");
        File.WriteAllText(copy, written);

        await VisibleAction(page, "revert").ClickAsync();
        await page.Locator("dialog.confirm button[value=no]").ClickAsync();
        Assert.Equal(written, File.ReadAllText(copy));
        await VisibleAction(page, "revert").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(suggestion.Locator(".ag-status")).ToHaveTextAsync("Not applied");
        Assert.Equal(original, File.ReadAllText(shared));
        if (existing) Assert.Equal(original, File.ReadAllText(copy));
        else Assert.False(File.Exists(copy));
        await Expect(VisibleAction(page, "apply")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await VisibleAction(page, "versions").ClickAsync();
        await Expect(page.Locator(".ag-dialog summary")).ToContainTextAsync("Undone");
        await page.Locator(".ag-dialog summary").ClickAsync();
        await Expect(page.Locator(".ag-dialog pre")).ToContainTextAsync("+ - Count the herons");
        await BrowserLayout.CheckAsync(page, "retained skill versions");
    }

    private static (string Copy, string Shared, string Original) RecordSuggestion(WorkflowWorkspace ws, bool existing)
    {
        // An optimizer run leaves the instructions it proposes on its run. Record one as it would.
        const string relative = "skills/workflow/intake/SKILL.md";
        var shared = Path.Combine(ws.Home, relative);
        var copy = Path.Combine(ws.Home, "workspaces", "demo-workspace", relative);
        Assert.False(File.Exists(copy));
        if (existing)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(shared, copy);
        }
        var original = File.ReadAllText(shared);
        var text = original.ReplaceLineEndings("\n");
        var body = text[(text.IndexOf("\n---\n", 4, StringComparison.Ordinal) + 5)..].TrimStart('\n');
        var stateFile = Assert.Single(Directory.EnumerateFiles(ws.Home, "state.json", SearchOption.AllDirectories),
            file => Path.GetFileName(Path.GetDirectoryName(file)) == "heron-tuner");
        var state = JsonNode.Parse(File.ReadAllText(stateFile))!;
        state["runs"]![0]!["proposal"] = new JsonObject { ["skill"] = "workflow/intake", ["base"] = body, ["body"] = body + "\n- Count the herons before asking.\n", ["status"] = "pending" };
        File.WriteAllText(stateFile, state.ToJsonString());
        return (copy, shared, original);
    }
}
