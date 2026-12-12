using System.Text;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class SkillsLibraryTests(BrowserFixture browser)
{
    [Fact]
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

            // Both Global and Workspace sections render with folder headings.
            await Expect(page.Locator(".skill-group h2").First).ToContainTextAsync("Global skills");
            await Expect(page.Locator(".skill-group .skill-folder code").Filter(new() { HasText = "experts/" }).First).ToBeVisibleAsync();
            await Expect(page.Locator(".skill-group .skill-folder code").Filter(new() { HasText = "workflow/" }).First).ToBeVisibleAsync();
            await Expect(page.Locator(".skill-group .skill-folder code").Filter(new() { HasText = "review/" }).First).ToBeVisibleAsync();
            await Expect(page.Locator(".skill-group .skill-folder code").Filter(new() { HasText = "guidelines/" }).First).ToBeVisibleAsync();
            // No Agents tab remains in Settings.
            await Expect(page.Locator("#settings-tabs [data-monitor=agents]")).ToHaveCountAsync(0);

            if (dark)
            {
                // 1. Create a workspace expert skill with subagent frontmatter.
                await page.Locator("[data-skill-new=workspace]").First.ClickAsync();
                var dialog = page.GetByRole(AriaRole.Dialog);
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
                var expertRow = page.Locator("details[data-skill-scope=workspace][data-skill-id='experts/java-architect']");
                await Expect(expertRow).ToBeVisibleAsync();
                await Expect(expertRow.Locator("summary")).ToContainTextAsync("tools: Read, Grep, Glob");
                await Expect(expertRow.Locator("summary")).ToContainTextAsync("models: sonnet");

                // 2. Upload a companion file into the new skill.
                await expertRow.GetByRole(AriaRole.Button, new() { Name = "Upload file" }).ClickAsync();
                var uploadDialog = page.GetByRole(AriaRole.Dialog);
                await uploadDialog.Locator("input[type=file]").SetInputFilesAsync(new FilePayload
                {
                    Name = "checklist.md",
                    MimeType = "text/markdown",
                    Buffer = Encoding.UTF8.GetBytes("# JVM Checklist\n- Check thread pools.\n")
                });
                await uploadDialog.GetByRole(AriaRole.Button, new() { Name = "Upload" }).ClickAsync();
                var chip = expertRow.Locator(".skill-files button").Filter(new() { HasText = "checklist.md" });
                await Expect(chip).ToBeVisibleAsync();
                await chip.ClickAsync();
                await Expect(expertRow.Locator("pre")).ToContainTextAsync("Check thread pools.");

                // 3. Upload a new skill file (.md) into a custom workspace folder.
                await page.Locator("[data-skill-upload=workspace]").First.ClickAsync();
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
                var uploadedRow = page.Locator("details[data-skill-scope=workspace][data-skill-id='team-java/spring-rules']");
                await Expect(uploadedRow).ToBeVisibleAsync();

                // 4. Leave Settings -> Skills and return: view must redraw cleanly.
                await page.GotoAsync(workspace.Url + "/#view-jobs");
                await Expect(page.Locator("[data-skill-new=global]")).ToHaveCountAsync(0);
                await page.GotoAsync(workspace.Url + "/#view-skills");
                await Expect(page.Locator("details[data-skill-scope=workspace][data-skill-id='experts/java-architect']")).ToBeVisibleAsync();
                await Expect(page.Locator("details[data-skill-scope=workspace][data-skill-id='team-java/spring-rules']")).ToBeVisibleAsync();

                // 5. Verify layout at 1440px and 390px in both system and wide fonts.
                await BrowserLayout.CheckAsync(page, "skills library (dark)", allSizes: true);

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
                var toDelete = page.Locator("details[data-skill-scope=workspace][data-skill-id='team-java/spring-rules']");
                await toDelete.Locator("summary").ClickAsync();
                await toDelete.GetByRole(AriaRole.Button, new() { Name = "Delete skill" }).ClickAsync();
                await LiveChecks.ConfirmDialogAsync(page);
                await Expect(toDelete).ToHaveCountAsync(0);
            }
            else
            {
                await BrowserLayout.CheckAsync(page, "skills library (light)", allSizes: true);
            }
        }
    }
}
