using System.Text;
using Microsoft.Playwright;
using Kugg.Domain.Cards;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Skills;

public sealed class SkillsLibraryTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task InheritedSkillGuideExplainsTheDecisionAndFollowsTheSelectedSkill(int width)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/#view-skills?skill=workflow/pr-approve");
        await page.GetByRole(AriaRole.Button, new() { Name = "Guide", Exact = true }).ClickAsync();
        var guide = page.Locator(".skill-guide");
        await Expect(guide.Locator("pre")).ToContainTextAsync("APPROVED");
        await Expect(guide).ToContainTextAsync("database migration");
        await BrowserLayout.CheckAsync(page, "inherited reader guide");
        if (width == 390) await page.Locator(".lib-back").ClickAsync();
        await page.Locator(".lib-item[data-id='workflow/pr-merge']").ClickAsync();
        await Expect(guide.Locator("pre")).ToContainTextAsync("BLOCKED");
        await Expect(page.Locator(".lib-path")).ToContainTextAsync("workflow/pr-merge/GUIDE.md");
        await page.Locator("[data-section=Overview]").ClickAsync();
        await Expect(page.Locator(".lib-path")).ToContainTextAsync("workflow/pr-merge/SKILL.md");
    }

    [Fact]
    public async Task GlobalSkillDefaultsToWorkspaceCopyOnSharedServer()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(runners: true);
        var global = Directory.CreateDirectory(Path.Combine(ws.Home, "skills", "garden")).FullName;
        var main = Path.Combine(global, "SKILL.md");
        File.WriteAllText(main, "Shared instructions");
        File.WriteAllText(Path.Combine(global, "tools.md"), "Use a spade.");
        await using var context = await browser.NewContextAsync(390, true);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/#view-skills?skill=garden");
        var path = page.Locator(".lib-detail .lib-path");
        await Expect(path).ToHaveTextAsync("Kugg home/skills/garden/SKILL.md");
        await page.Locator("[data-edit]").ClickAsync();
        var form = page.Locator(".lib-editor");
        await Expect(form.Locator("[name=scope]:checked")).ToHaveValueAsync("workspace");
        await Expect(path).ToHaveTextAsync("Kugg home/workspaces/demo-workspace/skills/garden/SKILL.md");
        await form.Locator("textarea[name=body]").FillAsync("Team instructions");
        await form.GetByText("Save copy").ClickAsync();
        await Expect(page.GetByLabel("Skill version")).ToHaveValueAsync("workspace");
        await Expect(page.Locator(".lib-content .md")).ToContainTextAsync("Team instructions");
        Assert.Equal("Shared instructions", File.ReadAllText(main));
        await page.Locator("[data-section=Files]").ClickAsync();
        await page.Locator("[data-file='tools.md']").ClickAsync();
        await Expect(page.Locator(".lib-code")).ToContainTextAsync("Use a spade.");
        await page.Locator("[data-section=Overview]").ClickAsync();
        await page.Locator("[data-remove]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(path).ToHaveTextAsync("Kugg home/skills/garden/SKILL.md");
        await Expect(page.Locator(".lib-content .md")).ToContainTextAsync("Shared instructions");
    }

    [Fact]
    public async Task EditShowsTheRealFileAndCanSaveAnIndependentBoardCopy()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync();
        const string id = "review/observability-review";
        const string file = "signal-bars.md";
        var workspace = Path.Combine(ws.Home, "workspaces", "demo-workspace");
        var original = Path.Combine(workspace, "skills", id, file);
        var board = Path.Combine(workspace, ".boards", "dark-factory", "skills", id);
        await using var context = await browser.NewContextAsync(1440, false);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/#view-skills?skill=" + id);
        var path = page.Locator(".lib-detail .lib-path");
        await Expect(page.Locator(".lib-side .lib-meta")).ToContainTextAsync("Global · All workspaces");
        await Expect(page.Locator(".lib-item[aria-current=true] small")).ToHaveCountAsync(0);
        Assert.False(File.Exists(original));
        var editor = page.Locator(".lib-editor");
        await page.Locator("[data-edit]").ClickAsync();
        await Expect(editor.Locator("[name=scope]:checked")).ToHaveValueAsync("workspace");
        await editor.GetByRole(AriaRole.Button, new() { Name = "Cancel", Exact = true }).ClickAsync();
        Assert.False(Directory.Exists(Path.GetDirectoryName(original)));
        await page.Locator("[data-edit]").ClickAsync();
        var instructions = editor.Locator("textarea[name=body]");
        await instructions.FillAsync(await instructions.InputValueAsync() + "\nTeam guidance.");
        await editor.GetByText("Save copy").ClickAsync();
        await Expect(page.Locator(".lib-item[aria-current=true] small")).ToHaveTextAsync("Workspace");
        Assert.Equal(File.ReadAllBytes(Path.Combine(ws.Home, "skills", id, file)), File.ReadAllBytes(original));
        await page.ReloadAsync();
        await Expect(page.Locator(".lib-meta option:checked")).ToContainTextAsync("Demo Workspace");
        await Expect(page.Locator(".lib-impact")).ToContainTextAsync("Template updates");
        await page.Locator("[data-section=Files]").ClickAsync();
        await page.Locator($"[data-file='{file}']").ClickAsync();
        await Expect(path).ToHaveTextAsync(original.Replace(Path.DirectorySeparatorChar, '/'));
        var version = page.GetByLabel("Skill version");
        await version.SelectOptionAsync("global");
        await Expect(path).ToHaveTextAsync(Path.Combine(ws.Home, "skills", id, file).Replace(Path.DirectorySeparatorChar, '/'));
        await version.SelectOptionAsync("workspace");
        await Expect(path).ToHaveTextAsync(original.Replace(Path.DirectorySeparatorChar, '/'));
        await page.SetViewportSizeAsync(390, 844);
        async Task EditCopy()
        {
            await page.Locator("[data-edit]").ClickAsync();
            await Expect(editor.Locator("[name=scope]:checked")).ToHaveValueAsync("workspace");
            await editor.Locator("[name=scope][value=board]").CheckAsync();
            await Expect(path).ToHaveTextAsync(Path.Combine(board, file).Replace(Path.DirectorySeparatorChar, '/'));
            await editor.Locator("textarea[name=body]").FillAsync("Only on this board.");
        }
        await EditCopy();
        await BrowserLayout.CheckAsync(page, "board copy destination");
        await editor.GetByRole(AriaRole.Button, new() { Name = "Cancel", Exact = true }).ClickAsync();
        Assert.False(Directory.Exists(board));
        await EditCopy();
        File.WriteAllText(original, "Changed elsewhere.");
        await editor.GetByText("Save copy").ClickAsync();
        await Expect(editor.GetByRole(AriaRole.Alert)).ToContainTextAsync("has changed");
        Assert.False(Directory.Exists(board));
        await editor.GetByRole(AriaRole.Button, new() { Name = "Cancel", Exact = true }).ClickAsync();
        await Expect(page.Locator(".lib-code")).ToContainTextAsync("Changed elsewhere.");
        await EditCopy();
        await editor.GetByText("Save copy").ClickAsync();
        await Expect(version).ToHaveValueAsync("board");
        await Expect(page.Locator(".lib-code")).ToContainTextAsync("Only on this board.");
        Assert.Equal("Changed elsewhere.", File.ReadAllText(original));
        Assert.Equal(File.ReadAllText(Path.Combine(workspace, "skills", id, "SKILL.md")), File.ReadAllText(Path.Combine(board, "SKILL.md")));
        var duplicate = await ws.PostAsync("/api/skills/save", new { scope = "board", board = ws.Source.Id, copyFrom = "workspace",
            id, file, content = "Overwrite", original = "Changed elsewhere." });
        Assert.Equal(System.Net.HttpStatusCode.Conflict, duplicate.Status);
        Assert.Equal("Only on this board.", File.ReadAllText(Path.Combine(board, file)));
        await page.Locator("[data-section=Overview]").ClickAsync();
        await page.Locator("[data-remove]").ClickAsync();
        await Expect(page.Locator("dialog[open]")).ToContainTextAsync("This board will use Workspace · Demo Workspace");
        await page.Locator("dialog[open] [value=no]").ClickAsync();
        Assert.True(Directory.Exists(board));
        await page.Locator("[data-remove]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(version).ToHaveValueAsync("workspace");
        Assert.False(Directory.Exists(board));
        Assert.Equal("Changed elsewhere.", File.ReadAllText(original));
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task SkillsLibrarySupportsFoldersSubagentFrontmatterUploadsAndExpertsOnlyConsultation()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        // Create a card that pauses at spec so we can verify the Needs you -> Get advice dropdown too.
        var paused = await workspace.RunAsync(workspace.Source.Id, "Risky greeting");
        Assert.Equal("needs-human", paused.Stage);

        foreach (var dark in new[] { true, false })
        {
            await using var context = await browser.NewContextAsync(1440, dark);
            var page = await context.NewPageAsync();
            await page.GotoAsync(workspace.Url + "/#view-skills");

            foreach (var folder in new[] { "experts", "workflow", "review", "guidelines" })
                await Expect(page.Locator(".lib-folder").Filter(new() { HasText = folder })).ToBeVisibleAsync();
            await Expect(page.Locator("#settings-tabs :is([data-monitor=agents],[data-monitor=skills],[data-monitor=memory])")).ToHaveCountAsync(0);
            await Expect(page.Locator(".factory-rail [data-monitor=skills]")).ToHaveAttributeAsync("aria-current", "page");
            await Expect(page.Locator(".factory-rail [data-monitor=memory]")).ToHaveCountAsync(1);

            if (dark)
            {
                // 1. Create a workspace expert skill with subagent frontmatter.
                await page.Locator("[data-skill-new]").First.ClickAsync();
                var dialog = page.Locator(".lib-editor");
                await dialog.Locator("select[name=folder]").SelectOptionAsync("experts");
                await dialog.Locator("input[name=name]").FillAsync("java-architect");
                await dialog.Locator("textarea[name=body]").FillAsync("""
                    ---
                    name: Java Architect
                    description: Advises on JVM architecture and Spring services.
                    model: sonnet
                    tools: Read, Grep, Glob
                    skills:
                      - review/security-review
                    ---

                    Review JVM design decisions without editing files.
                    """);
                await dialog.GetByRole(AriaRole.Button, new() { Name = "Save skill" }).ClickAsync();
                var expertRow = page.Locator("[data-skill-scope=workspace][data-skill-id='experts/java-architect']");
                await Expect(expertRow).ToBeVisibleAsync();
                await Expect(page.Locator(".lib-content dl")).ToContainTextAsync("Read, Grep, Glob");
                await Expect(page.Locator(".lib-content dl")).Not.ToContainTextAsync("sonnet");

                // 2. Upload a companion file into the new skill.
                await page.Locator("[data-section=Files]").ClickAsync();
                await page.Locator("[data-upload]").ClickAsync();
                var uploadDialog = page.GetByRole(AriaRole.Dialog);
                await uploadDialog.Locator("input[type=file]").SetInputFilesAsync(new FilePayload
                {
                    Name = "checklist.md",
                    MimeType = "text/markdown",
                    Buffer = Encoding.UTF8.GetBytes("# JVM Checklist\n- Check thread pools.\n")
                });
                await uploadDialog.GetByRole(AriaRole.Button, new() { Name = "Upload" }).ClickAsync();
                var chip = page.Locator(".skill-files button").Filter(new() { HasText = "checklist.md" });
                await Expect(chip).ToBeVisibleAsync();
                await chip.ClickAsync();
                await Expect(page.Locator(".lib-code")).ToContainTextAsync("Check thread pools.");
                await page.Locator("[data-edit]").ClickAsync();
                await dialog.Locator("textarea[name=body]").FillAsync("Check pool sizes.");
                await dialog.GetByText("Save file").ClickAsync();
                await Expect(page.Locator(".lib-code")).ToContainTextAsync("Check pool sizes.");
                await page.Locator("[data-remove]").ClickAsync();
                await page.Locator("dialog[open] [value=no]").ClickAsync();
                await Expect(chip).ToBeVisibleAsync();
                await page.Locator("[data-remove]").ClickAsync();
                await LiveChecks.ConfirmDialogAsync(page);
                await Expect(page.Locator(".lib-code")).ToContainTextAsync("Java Architect");
                await Expect(chip).ToHaveCountAsync(0);

                // 3. Upload a new skill file (.md) into a custom workspace folder.
                await page.Locator("[data-skill-upload]").First.ClickAsync();
                var folderUpload = page.GetByRole(AriaRole.Dialog);
                await folderUpload.Locator("select[name=folder]").SelectOptionAsync("+custom");
                await folderUpload.Locator("input[name=customFolder]").FillAsync("team-java");
                await folderUpload.Locator("input[type=file]").SetInputFilesAsync(new FilePayload
                {
                    Name = "spring-rules.md",
                    MimeType = "text/markdown",
                    Buffer = Encoding.UTF8.GetBytes("---\nname: Spring Rules\ndescription: Spring Boot guidelines.\n---\nUse constructor injection.\n")
                });
                await folderUpload.GetByRole(AriaRole.Button, new() { Name = "Upload" }).ClickAsync();
                var uploadedRow = page.Locator("[data-skill-scope=workspace][data-skill-id='team-java/spring-rules']");
                await Expect(uploadedRow).ToBeVisibleAsync();

                // 4. Leave Skills and return: view must redraw cleanly.
                await page.GotoAsync(workspace.Url + "/#view-jobs");
                await Expect(page.Locator("[data-skill-new]")).ToHaveCountAsync(0);
                await page.GotoAsync(workspace.Url + "/#view-skills");
                await Expect(page.Locator("[data-skill-scope=workspace][data-skill-id='experts/java-architect']")).ToBeVisibleAsync();
                await Expect(page.Locator("[data-skill-scope=workspace][data-skill-id='team-java/spring-rules']")).ToBeVisibleAsync();

                // 5. Verify layout at 1440px and 390px in both system and wide fonts.
                await BrowserLayout.CheckAsync(page, "skills library (dark system preference)", allSizes: true);

                // 6. Verify Needs you -> Get advice lists ONLY experts/ skills (global + workspace).
                await page.GotoAsync(workspace.Url + "/#view-boards");
                await page.Locator($".card[data-job='{paused.Id}'] [data-reply]").ClickAsync();
                await page.Locator("#reply-ask summary").ClickAsync();
                var consultSelect = page.Locator("#reply-agent");
                await Expect(consultSelect).ToBeVisibleAsync();
                var values = await consultSelect.Locator("option").EvaluateAllAsync<string[]>("opts => opts.map(o => o.value).filter(Boolean)");
                Assert.Contains("experts/architect", values);
                Assert.Contains("experts/java-architect", values);
                Assert.All(values, v => Assert.StartsWith("experts/", v, StringComparison.Ordinal));

                // 7. Delete the uploaded custom skill and verify removal.
                await page.GotoAsync(workspace.Url + "/#view-skills");
                var toDelete = page.Locator("[data-skill-scope=workspace][data-skill-id='team-java/spring-rules']");
                await page.SetViewportSizeAsync(390, 800);
                await toDelete.ClickAsync();
                await Expect(page.Locator(".lib-title")).ToContainTextAsync("Spring Rules");
                await page.Locator("[data-remove]").ClickAsync();
                await page.Locator("dialog[open] [value=no]").ClickAsync();
                await Expect(toDelete).ToHaveCountAsync(1);
                await page.RouteAsync("**/api/skills/delete", route => route.FulfillAsync(new() { Status = 403, Body = "Delete denied" }), new() { Times = 1 });
                await page.Locator("[data-remove]").ClickAsync();
                await LiveChecks.RefusedDialogAsync(page, "Delete denied");
                await Expect(toDelete).ToHaveCountAsync(1);
                await page.Locator("[data-remove]").ClickAsync();
                await LiveChecks.ConfirmDialogAsync(page);
                await Expect(expertRow).ToBeVisibleAsync();
                await Expect(toDelete).ToHaveCountAsync(0);
            }
            else
            {
                await BrowserLayout.CheckAsync(page, "skills library (light system preference)", allSizes: true);
            }
        }
    }

    [Fact]
    public async Task StepOpensActiveVersionAndShowsOnlyItsOwnAssignments()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        const string id = "review/observability-review";
        await using var context = await browser.NewContextAsync(390, true);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/#view-skills");
        await page.Locator("[data-skill-new]").ClickAsync();
        var form = page.Locator(".lib-editor");
        await form.Locator("[name=scope][value=board]").CheckAsync();
        await form.Locator("[name=folder]").SelectOptionAsync("review");
        await form.Locator("[name=name]").FillAsync("observability-review");
        await form.Locator("textarea[name=body]").FillAsync("---\nname: Board observer\ndescription: Check metrics.\n---\nBoard instructions");
        await BrowserLayout.CheckAsync(page, "new board skill");
        await form.GetByText("Save skill").ClickAsync();
        await Expect(page.Locator(".lib-title")).ToContainTextAsync("Board observer");
        await page.SetViewportSizeAsync(1440, 900);
        await page.GotoAsync(workspace.Url + "/#view-editor");
        await page.Locator("[data-sel='step:review']").ClickAsync();
        await page.Locator("#be-form .be-agent-options > summary").ClickAsync();
        await page.Locator($".be-skill-link[aria-label='Open skill {id}']").ClickAsync();
        await Expect(page.Locator(".lib-title")).ToContainTextAsync("Board observer");
        await Expect(page.Locator(".lib-content .md")).ToContainTextAsync("Board instructions");
        var version = page.GetByLabel("Skill version");
        await Expect(version).ToHaveValueAsync("board");
        await page.Locator("[data-section='Used in']").ClickAsync();
        await Expect(page.Locator(".lib-use")).ToHaveCountAsync(4);
        await Expect(page.Locator(".lib-use[href$='&step=review']")).ToContainTextAsync("Primary");
        foreach (var step in new[] { "build", "review-change", "review-systems" })
            await Expect(page.Locator($".lib-use[href$='&step={step}']")).ToContainTextAsync("Supporting");
        await version.SelectOptionAsync("global");
        await Expect(page.Locator(".lib-item[aria-current=true]")).ToHaveAttributeAsync("data-skill-scope", "global");
        await page.Locator("[data-section='Used in']").ClickAsync();
        await Expect(page.Locator(".lib-content")).ToContainTextAsync("No matching assignments");
        await version.SelectOptionAsync("board");
        await Expect(page.Locator(".lib-title")).ToContainTextAsync("Board observer");
        await page.Locator("[data-remove]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(page.Locator(".lib-success")).ToContainTextAsync("Board version");
        await Expect(page.Locator(".lib-item[aria-current=true]")).ToHaveAttributeAsync("data-skill-id", id);
        await Expect(version).ToHaveCountAsync(0);
        var search = page.GetByLabel("Search skills");
        await search.FillAsync(id);
        await Expect(page.Locator(".lib-item")).ToHaveCountAsync(1);
        await Expect(page.Locator(".lib-item")).ToHaveAttributeAsync("data-skill-scope", "global");
        await page.GetByText("Back to step").ClickAsync();
        await Expect(page.Locator(".be-step.be-sel")).ToHaveAttributeAsync("data-sel", "step:review");
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task EditingFieldsChangesOnlyTheirOwnHeaderLines(int width)
    {
        // Arrange
        await using var ws = await WorkflowWorkspace.CreateAsync();
        var path = Path.Combine(ws.Home, "skills", "garden", "SKILL.md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string saved = "---\n# Owned by the plant team\nname: Garden\ncolour: green\ndescription: >\n  Water the\n  beds.\ntools: [Read, Grep]\n---\n\nUse {{job_dir}}.\n";
        File.WriteAllText(path, saved);
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/#view-skills?skill=garden");
        var sut = page.Locator(".lib-editor");

        // Act
        await page.Locator("[data-edit]").ClickAsync();
        await Expect(sut.Locator("[name=purpose]")).ToHaveValueAsync("Water the beds.");
        await Expect(sut.Locator("[name=body]")).ToHaveValueAsync("Use {{job_dir}}.\n");
        await BrowserLayout.CheckAsync(page, "skill editor");
        await sut.Locator("[name=scope][value=global]").CheckAsync();
        await sut.Locator("[name=purpose]").FillAsync("Water: every day");
        await sut.Locator("[data-access=read-only]").ClickAsync();
        await sut.Locator("[data-tool=Grep]").ClickAsync();
        await sut.Locator("#lib-tool").FillAsync("Glob");
        await sut.Locator("#lib-tool").PressAsync("Enter");
        await sut.Locator("[data-mode=source]").ClickAsync();
        const string expected = "---\n# Owned by the plant team\nname: Garden\ncolour: green\ndescription: \"Water: every day\"\ntools: Read, Glob\naccess: read-only\n---\n\nUse {{job_dir}}.\n";
        await Expect(sut.Locator("[name=body]")).ToHaveValueAsync(expected);
        await sut.Locator("[data-mode=form]").ClickAsync();
        await sut.GetByText("Save global skill").ClickAsync();

        // Assert
        await Expect(page.Locator(".lib-success")).ToHaveTextAsync("Saved");
        Assert.Equal(expected, File.ReadAllText(path));
        await Expect(page.Locator(".lib-title")).ToContainTextAsync("Water: every day");
        await Expect(page.Locator(".lib-side dl")).ToContainTextAsync("Read, Glob");
    }

    [Fact]
    public async Task PhoneShowsTheListFirstAndReturnsToItFromASkill()
    {
        // Arrange
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/#view-skills");
        var sut = page.Locator(".lib-browser");
        await Expect(sut).ToBeVisibleAsync();
        await Expect(page.Locator(".lib-detail")).ToBeHiddenAsync();

        // Act
        await sut.Locator(".lib-item").First.ClickAsync();
        await Expect(page.Locator(".lib-title h2")).ToBeVisibleAsync();
        await Expect(sut).ToBeHiddenAsync();
        await page.Locator(".lib-back").ClickAsync();

        // Assert
        await Expect(sut).ToBeVisibleAsync();
        await Expect(sut.Locator(".lib-item[aria-current=true]")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task NarrowMemoryViewValidatesSearchesAndManagesDecisions()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(390, false);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/#view-memory");
        await page.Locator("[data-create]").ClickAsync();
        var form = page.Locator(".lib-editor");
        await form.Locator("input[name=name]").FillAsync("sorting");
        await form.Locator("textarea").FillAsync("---\ndate: [\n---\nBroken");
        await form.GetByText("Save decision").ClickAsync();
        await Expect(form.Locator("[role=alert]")).ToContainTextAsync("Invalid memory header");
        await form.Locator("textarea").FillAsync("---\ndate: 2026-01-02\ncard: alpha\nstep: order\n---\n## Sorting\nNewest first.");
        await form.GetByText("Save decision").ClickAsync();
        await Expect(page.Locator(".lib-item")).ToContainTextAsync("2026-01-02");
        await page.Locator(".lib-back").ClickAsync();
        var search = page.GetByLabel("Search decisions");
        await search.FillAsync("missing");
        await Expect(page.Locator(".lib-list")).ToContainTextAsync("No matches");
        await search.FillAsync("alpha");
        await Expect(page.Locator(".lib-content")).ToContainTextAsync("order");
        await page.Locator(".lib-item").ClickAsync();
        await BrowserLayout.CheckAsync(page, "remembered decision");
        await page.Locator("[data-edit]").ClickAsync();
        await form.Locator("textarea").FillAsync("## Sorting\nOldest first.");
        await form.GetByRole(AriaRole.Button, new() { Name = "Cancel", Exact = true }).ClickAsync();
        await Expect(page.Locator(".lib-content")).ToContainTextAsync("Newest first.");
        await page.Locator("[data-edit]").ClickAsync();
        await form.Locator("textarea").FillAsync("## Sorting\nOldest first.");
        await form.GetByText("Save decision").ClickAsync();
        await Expect(page.Locator(".lib-content")).ToContainTextAsync("Oldest first.");
        await page.Locator("[data-remove]").ClickAsync();
        await page.Locator("dialog[open] [value=no]").ClickAsync();
        await Expect(page.Locator(".lib-item")).ToHaveCountAsync(1);
        // A stale delete must leave the other writer's version intact.
        var update = await workspace.PostAsync("/api/workspace/memory", new
        {
            workspace = workspace.Source.Id, name = "sorting",
            original = "## Sorting\nOldest first.", content = "## Sorting\nBy priority."
        });
        Assert.Equal(System.Net.HttpStatusCode.OK, update.Status);
        await page.Locator("[data-remove]").ClickAsync();
        await LiveChecks.RefusedDialogAsync(page, "has changed");
        await page.ReloadAsync();
        await page.Locator(".lib-item").ClickAsync();
        await Expect(page.Locator(".lib-content")).ToContainTextAsync("By priority.");
        await page.Locator("[data-remove]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(page.Locator(".lib-empty")).ToContainTextAsync("No decisions yet");
    }
}
