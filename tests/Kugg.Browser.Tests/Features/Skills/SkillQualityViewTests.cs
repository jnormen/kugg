using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Skills;

public sealed class SkillQualityViewTests(BrowserFixture browser)
{
    [Fact]
    public async Task ExternalRunnerServerRequiresAnExplicitScannerAndCannotOptimizeLocally()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(runners: true);
        var folder = Path.Combine(ws.Home, "tools", "skillspector", "2.13.0");
        var executable = Path.Combine(folder, "env", OperatingSystem.IsWindows() ? @"Scripts\skillspector.exe" : "bin/skillspector");
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "");
        File.WriteAllText(Path.Combine(folder, ".ready"), "test");
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/#view-skills");
        await page.Locator("[data-section=Quality]").ClickAsync();
        await Expect(page.Locator(".lib-content")).ToContainTextAsync("server administrator");
        await Expect(page.Locator(".lib-content")).Not.ToContainTextAsync("skillspector install");
        // A shared server can have several remote checkouts and a Windows checkout without an origin.
        File.WriteAllText(Path.Combine(ws.Home, "workspaces", "demo-workspace", "repos.json"), """
            [{"identity":"github.com/team/a","name":"a","path":""},
             {"identity":"github.com/team/b","name":"b","path":""},
             {"identity":"C:/private/repo","name":"repo","path":""}]
            """);
        await page.Locator("[data-optimize-skill]").ClickAsync();
        var form = page.Locator(".ag-form");
        var execution = form.Locator("[name=execution]");
        await Expect(execution.Locator("option")).ToHaveTextAsync(["Personal runner", "Team runner"]);
        await Expect(execution).ToHaveValueAsync("personal");
        await Expect(form.Locator("[name=runner]")).ToBeVisibleAsync();
        await Expect(form.Locator("[name=method]")).ToHaveValueAsync("optimize");
        await Expect(form.Locator("[name=repository]")).ToBeHiddenAsync();
        await form.Locator("[name=method]").SelectOptionAsync("skillopt");
        await Expect(form.Locator("[name=source]")).ToBeDisabledAsync(new() { Timeout = 1200 });
        await Expect(form.Locator("[name=source]")).Not.ToContainTextAsync("Codex");
        await Expect(form).ToContainTextAsync("Check Health");
        await Expect(form).ToContainTextAsync("KUGG_RUNNER_SKILLOPT=1");
        var repository = form.Locator("[name=repository]");
        await Expect(repository.Locator("option")).ToHaveCountAsync(2);
        await repository.SelectOptionAsync("github.com/team/b");
        await execution.SelectOptionAsync("team");
        await Expect(repository).ToHaveValueAsync("github.com/team/b");
        await Expect(form.Locator("[name=runner]")).ToBeHiddenAsync();
        await Expect(form.Locator("[data-local-install]")).ToHaveCountAsync(0);
        var denied = await ws.PostAsync("/api/agents/save", new
        {
            workspace = "demo-workspace", id = "unavailable",
            definition = new { kind = "Agent", id = "unavailable", spec = new
            {
                name = "Unavailable", task = "skillopt", execution = "local", cli = "codex", model = "automatic",
                source = "codex", skill = "review/observability-review", repository = ws.Repo
            } }
        });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, denied.Status);
        Assert.Contains("Choose a remote runner", denied.Text);
        var reply = await ws.PostAsync("/api/skills/scan", new { scope = "global", workspace = ws.Source.Id.Split('/')[0],
            id = "review/observability-review", run = true });
        Assert.Contains("unavailable", reply.Text);
    }

    [Fact]
    public async Task QualityKeepsTheChosenScopeAndNeverStartsOptimizationOnOpen()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        const string id = "review/observability-review";
        var original = File.ReadAllText(Path.Combine(ws.Home, "skills", id, "SKILL.md"));
        var copy = await ws.PostAsync("/api/skills/save", new
        {
            scope = "workspace", workspace = "demo-workspace", id, original,
            copyFrom = "global", content = original + "\nTeam guidance."
        });
        Assert.Equal(System.Net.HttpStatusCode.OK, copy.Status);
        await using var context = await browser.NewContextAsync(390, false);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/#view-skills");
        await page.Locator("[data-skill-id='review/observability-review']").ClickAsync();
        await page.Locator("[data-section=Quality]").ClickAsync();
        await Expect(page.Locator(".lib-check").First).ToContainTextAsync("tokens");
        await Expect(page.Locator(".lib-content")).ToContainTextAsync("Scanner not installed");
        await BrowserLayout.CheckAsync(page, "Quality without scanner");
        await page.Locator("[data-optimize-skill]").ClickAsync();
        var form = page.Locator(".ag-form");
        await Expect(form.Locator("[name=skill]")).ToHaveValueAsync("review/observability-review");
        await Expect(form.Locator("[name=skill] option")).ToHaveCountAsync(1);
        await Expect(form).ToContainTextAsync("incur charges");
        await form.GetByText("Cancel").ClickAsync();
        await page.GetByLabel("Skill version").SelectOptionAsync("global");
        await Expect(page.Locator("[data-optimize-skill]")).ToBeDisabledAsync();
        await Expect(page.Locator(".lib-content")).ToContainTextAsync("Select the workspace copy");
        await page.Locator("[data-monitor=agents]").ClickAsync();
        await Expect(page.Locator(".ag-empty")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task UploadScansTheWholeFolderAndSavingACompanionInvalidatesItsResult()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        // Only accept the fixed static invocation in an isolated folder. Simulate an advisory exit.
        const string report = """
            {"execution_successful":true,"metadata":{"skillspector_version":"2.13.0","llm_requested":false},
            "analysis_completeness":{"is_complete":true},"issues":[{"severity":"MEDIUM","id":"CHECK","finding":"Check the example","location":{"file":"notes.md","start_line":3}}]}
            """;
        File.WriteAllText(ws.ScannerPath, OperatingSystem.IsWindows()
            ? $"""
              @echo off
              if defined ANTHROPIC_API_KEY exit /b 3
              if "%1"=="--version" (echo SkillSpector v2.13.0& exit /b 0)
              if not "%*"=="scan skill --no-llm --format json --output report.json" exit /b 2
              if not exist skill\SKILL.md exit /b 2
              if not exist skill\notes.md exit /b 2
              echo {report.ReplaceLineEndings("")}>report.json
              exit /b 1
              """
            : $"""
              #!/bin/sh
              test -z "$ANTHROPIC_API_KEY" || exit 3
              if [ "$1" = "--version" ]; then echo 'SkillSpector v2.13.0'; exit 0; fi
              test "$*" = "scan skill --no-llm --format json --output report.json" || exit 2
              test -f skill/SKILL.md && test -f skill/notes.md || exit 2
              echo '{report}' > report.json
              exit 1
              """);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(ws.ScannerPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await using var context = await browser.NewContextAsync(1440, true);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/#view-skills");
        await page.Locator("[data-skill-new]").ClickAsync();
        var form = page.Locator(".lib-editor");
        await form.Locator("[name=scope][value=board]").CheckAsync();
        await form.Locator("[name=name]").FillAsync("herbs");
        await form.Locator("textarea[name=body]").FillAsync("---\nname: Herbs\ndescription: Check herbs\n---\n[Read](notes.md)");
        await form.GetByText("Save skill").ClickAsync();
        await Expect(page.Locator(".lib-success")).ToHaveTextAsync("Saved");
        var quality = page.Locator("[data-section=Quality]");
        await Expect(quality).ToContainTextAsync("(1)");
        await quality.ClickAsync();
        await Expect(page.Locator(".lib-content")).ToContainTextAsync("line 5");
        await Expect(page.Locator("[data-optimize-skill]")).ToBeDisabledAsync();
        await Expect(page.Locator("[data-report]")).ToContainTextAsync("No scan yet");
        await page.Locator("[data-section=Files]").ClickAsync();
        await page.Locator("[data-upload]").ClickAsync();
        var upload = page.GetByRole(AriaRole.Dialog);
        await upload.Locator("[type=file]").SetInputFilesAsync(new FilePayload { Name = "notes.md", Buffer = "First."u8.ToArray(), MimeType = "text/markdown" });
        await upload.GetByRole(AriaRole.Button, new() { Name = "Upload" }).ClickAsync();
        await Expect(page.Locator(".lib-activity")).ToContainTextAsync("1 finding");
        await quality.ClickAsync();
        await Expect(page.Locator(".lib-finding")).ToContainTextAsync("notes.md · line 3");
        await Expect(quality).ToHaveTextAsync("Quality");
        await BrowserLayout.CheckAsync(page, "Quality with results", allSizes: true);
        await page.Locator("[data-section=Files]").ClickAsync();
        await page.Locator("[data-file='notes.md']").ClickAsync();
        await Expect(page.Locator(".lib-code")).ToContainTextAsync("First.");
        await page.Locator("[data-edit]").ClickAsync();
        await form.Locator("textarea[name=body]").FillAsync("Other.");
        await form.GetByText("Save file").ClickAsync();
        await Expect(page.Locator(".lib-code")).ToContainTextAsync("Other.");
        await quality.ClickAsync();
        await Expect(page.Locator("[data-report]")).ToContainTextAsync("Scan again");
        await page.Locator("[data-source=board]").ClickAsync();
        await page.Locator("[data-scan-all]").ClickAsync();
        await Expect(page.Locator(".lib-finding")).ToContainTextAsync("Check the example");
        await page.Locator("[data-scan]").ClickAsync();
        await Expect(page.Locator(".lib-activity")).ToContainTextAsync("1 of 1 processed");
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.RouteAsync("**/api/skills/scan", async route =>
        {
            await pending.Task;
            await route.AbortAsync();
        }, new() { Times = 1 });
        try
        {
            await page.Locator("[data-scan]").ClickAsync();
            await page.GetByText("Cancel scan").ClickAsync();
            await Expect(page.Locator(".lib-activity")).ToContainTextAsync("Scan cancelled");
        }
        finally { pending.TrySetResult(); }
    }
}
