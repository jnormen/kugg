using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Boards;

public sealed class StepAgentTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task EditStep_AddsSharedSkillsAndIndependentAgentsWithoutYaml(int width)
    {
        // Arrange
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true);
        await using var context = await browser.NewContextAsync(width: width);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?board=demo-workspace%2Fdark-factory#view-editor");
        var sut = page.Locator("#be-form");
        var panel = sut.Locator(".be-agents");
        var agents = panel.Locator(".agentrow");
        ILocator Button(string name) => panel.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Field(string name) => panel.GetByLabel(name, new() { Exact = true });
        async Task Skill(string id)
        {
            await Button("Add skill").ClickAsync();
            await Field("Search skills").FillAsync(id);
            await panel.Locator(".opt").Filter(new() { HasText = id }).First.ClickAsync();
        }
        await page.Locator("[data-sel='step:review']").ClickAsync();
        await Expect(Field("Model")).ToHaveValueAsync("automatic");
        await agents.ClickAsync();
        await Expect(Field("Harness")).ToHaveValueAsync("");
        await Expect(Field("Model")).ToHaveValueAsync("automatic");
        await Expect(Field("Reasoning")).ToHaveValueAsync("");
        await Button("Cancel").ClickAsync();
        await page.ReloadAsync();
        await page.Locator("[data-sel='step:specialists']").ClickAsync();

        // Act
        await Expect(agents).ToHaveCountAsync(5);
        await Expect(Field("Run in parallel")).ToBeCheckedAsync();
        await Expect(Field("Harness")).ToHaveValueAsync("");
        await Expect(Field("Model")).ToHaveValueAsync("automatic");
        await Expect(Field("Reasoning")).ToHaveValueAsync("");
        foreach (var name in new[] { "Code reviewer", "Security reviewer", "Test reviewer", "Observability reviewer", "Code Health" })
        {
            await agents.Filter(new() { HasText = name }).ClickAsync();
            await Expect(Field("Harness")).ToHaveValueAsync("");
            await Expect(Field("Model")).ToHaveValueAsync("automatic");
            await Expect(Field("Reasoning")).ToHaveValueAsync(name == "Security reviewer" ? "high" : "");
            await Button("Cancel").ClickAsync();
        }
        await agents.Filter(new() { HasText = "Security reviewer" }).ClickAsync();
        await Expect(Field("Reasoning")).ToHaveValueAsync("high");
        await Field("Reasoning").SelectOptionAsync("low");
        await Button("Cancel").ClickAsync();
        await agents.Filter(new() { HasText = "Security reviewer" }).ClickAsync();
        await Expect(Field("Reasoning")).ToHaveValueAsync("high");
        await Button("Cancel").ClickAsync();
        await Field("Reasoning").SelectOptionAsync("medium");
        await Field("Harness").SelectOptionAsync("codex");
        await Expect(Field("Model").Locator("option[value='fixture-code']")).ToHaveCountAsync(1);
        await Field("Model").SelectOptionAsync("fixture-code");
        await Skill("docs/to-adr");
        await Button("Add agent").ClickAsync();
        await Field("Agent name").FillAsync("Discard me");
        await Button("Cancel").ClickAsync();
        await Expect(agents).ToHaveCountAsync(5);
        await Button("Add agent").ClickAsync();
        await Field("Agent name").FillAsync("UI reviewer");
        await Field("Reasoning").SelectOptionAsync("low");
        await Field("Primary skill").SelectOptionAsync("review/ui-review");
        await Button("Choose icon").ClickAsync();
        await panel.Locator("[data-icon-value=ui]").ClickAsync();
        await Expect(Field("Model")).ToHaveValueAsync("");
        await Field("Harness").SelectOptionAsync("copilot");
        await Expect(Field("Model").Locator("option[value='fixture-code']")).ToHaveCountAsync(0);
        await Field("Model").SelectOptionAsync("automatic");
        await Skill("review/ux-review");
        await Button("Add agent").ClickAsync();
        await Expect(agents).ToHaveCountAsync(6);
        await Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
        await page.ReloadAsync();
        await page.Locator("[data-sel='step:specialists']").ClickAsync();

        // Assert
        await Expect(Field("Model")).ToHaveValueAsync("fixture-code");
        await Expect(agents.Last).ToContainTextAsync("UI reviewer");
        await page.Locator("[data-view=yaml]").ClickAsync();
        var yaml = page.Locator("#be-code-text");
        await Expect(yaml).ToHaveAttributeAsync("data-path", "./steps/specialists.yaml");
        var source = await yaml.InputValueAsync();
        Assert.Contains("harness: codex", source);
        Assert.Contains("fixture-code", source);
        Assert.Contains("docs/to-adr", source);
        Assert.Contains("harness: copilot", source);
        Assert.Contains("automatic", source);
        Assert.Contains("review/ux-review", source);
        await page.Locator("[data-view=board]").ClickAsync();
        await Expect(Field("Reasoning")).ToHaveValueAsync("medium");
        await agents.Last.ClickAsync();
        await Expect(Field("Reasoning")).ToHaveValueAsync("low");
        await Field("Reasoning").SelectOptionAsync("");
        await Expect(Field("Model")).ToHaveValueAsync("automatic");
        await Expect(Field("Harness")).ToHaveValueAsync("copilot");
        await Expect(panel).ToContainTextAsync("User experience review");
        await Expect(panel).ToContainTextAsync("Acceptance");
        await Expect(Button("Choose icon")).ToHaveAttributeAsync("data-icon", "ui");
        await Field("Agent name").FillAsync("Interface reviewer");
        await Field("Harness").SelectOptionAsync("");
        await Expect(Field("Model").Locator("option[value='fixture-code']")).ToHaveCountAsync(1);
        await Field("Model").SelectOptionAsync("");
        await Button("Save changes").ClickAsync();
        await Expect(agents.Last).ToContainTextAsync("Interface reviewer");
        await Expect(agents.Last).ToContainTextAsync("Uses step defaults");
        await agents.Last.ClickAsync();
        await Button("Remove agent").ClickAsync();
        await page.Locator("dialog[open] [value=no]").ClickAsync();
        await Expect(Field("Agent name")).ToHaveValueAsync("Interface reviewer");
        await Button("Remove agent").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(agents).ToHaveCountAsync(5);
        await Expect(sut).Not.ToContainTextAsync("Discard me");
    }
}
