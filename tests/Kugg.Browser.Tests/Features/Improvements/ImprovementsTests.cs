using System.Text.Json;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Improvements;

public sealed class ImprovementsTests(BrowserFixture browser){
    private const string Skill = "skills/workflow/intake/SKILL.md";

    private static object Suggestion(string id, string title, string cause, string? find = null, string? replace = null, string? advice = null) => new
    {
        id, found = DateTimeOffset.UtcNow, title, why = "Two jobs came back because nobody asked.", cause, skill = find == null ? null : "workflow/intake",
        seen = new[] { new { board = "demo", job = "004-herons", number = "004" }, new { board = "demo", job = "006-otters", number = "006" } }, of = 6,
        types = new[] { "story" }, edits = find == null ? [] : new[] { new { find, replace } }, advice, status = "pending"
    };

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task ImprovementsAreFoundChosenAppliedAndUndone(int width)
    {
        // Arrange
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-insights");
        var sut = page.Locator("#monitor-body");
        await Expect(page.Locator("#conn[title^=live]")).ToBeVisibleAsync();
        await sut.Locator("[data-insights-tab=improvements]").ClickAsync();

        // Act and assert: looking asks first, and costs nothing while no problem came back
        await sut.Locator("[data-improve=look]").ClickAsync();
        await Expect(page.Locator("#monitor-controls")).ToBeHiddenAsync();
        await Expect(page.Locator("dialog.confirm")).ToContainTextAsync("You decide what to apply");
        await Expect(page.Locator("dialog.confirm [name=period]")).ToHaveValueAsync("last-30-days");
        await page.Locator("dialog.confirm [name=period]").SelectOptionAsync("last-7-days");
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(sut).ToContainTextAsync("No model call was made");
        Assert.Contains("last-7-days", await ws.GetTextAsync("/api/agents", ("workspace", "demo-workspace"), ("setup", "false")));

        var shared = File.ReadAllText(Path.Combine(ws.Home, Skill));
        var lines = shared.ReplaceLineEndings("\n").Split('\n').Where(l => l.Trim().Length > 30 && !l.Contains("{{") && !l.Contains(": ") && shared.Split(l).Length == 2).TakeLast(2).ToArray();
        var folder = Directory.GetDirectories(Path.Combine(ws.Home, "workspaces", ".agents"), "demo-workspace-*").Single();
        File.WriteAllText(Path.Combine(folder, ".improvements.json"), JsonSerializer.Serialize(new[] {
            Suggestion("one", "Ask how to test before the build starts", "instruction", lines[0], lines[0] + " Ask how to test."),
            Suggestion("two", "Name the owner in the summary", "instruction", lines[1], lines[1] + " Name the owner."),
            Suggestion("three", "Reports are rejected without a reason", "kugg", advice: "Show the reason.") }));
        await page.ReloadAsync();
        await Expect(sut.Locator("[data-improve-pick]")).ToHaveCountAsync(2);
        await Expect(sut.Locator("[data-improve-pick]:checked")).ToHaveCountAsync(0);
        await Expect(sut.Locator("[data-improve=apply]")).ToHaveCountAsync(0);
        await sut.Locator("[data-improve=change]").First.ClickAsync();
        await Expect(sut.Locator(".im-diff")).ToContainTextAsync("Ask how to test.");
        await sut.Locator("[data-improve-pick=one]").CheckAsync();
        await sut.Locator("[data-improve-pick=two]").CheckAsync();
        await Expect(sut).ToContainTextAsync("2 selected");
        await BrowserLayout.CheckAsync(page, "improvements to choose from");

        // A list that cannot be read says so and can be read again.
        await page.RouteAsync("**/api/improvements?*", route => route.FulfillAsync(new() { Status = 400, Body = "The herons are asleep." }));
        await page.ReloadAsync();
        await Expect(sut.Locator("[role=alert]")).ToHaveTextAsync("The herons are asleep.");
        await page.UnrouteAsync("**/api/improvements?*");
        await sut.Locator("[data-improve=retry]").ClickAsync();
        await sut.Locator("[data-improve-pick=one]").CheckAsync();
        await sut.Locator("[data-improve-pick=two]").CheckAsync();

        // Two changes to one skill are pointed out. Cancelling changes nothing.
        var copy = Path.Combine(ws.Home, "workspaces", "demo-workspace", Skill);
        await sut.Locator("[data-improve=apply]").ClickAsync();
        await Expect(page.Locator("dialog.confirm")).ToContainTextAsync("Several changes touch Intake");
        await page.Locator("dialog.confirm button[value=no]").ClickAsync();
        Assert.False(File.Exists(copy));
        await sut.Locator("[data-improve=apply]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(sut.Locator(".im-res")).ToHaveTextAsync(["Too early to tell", "Too early to tell"]);
        Assert.Contains("Ask how to test.", File.ReadAllText(copy));
        Assert.Contains("Name the owner.", File.ReadAllText(copy));
        await BrowserLayout.CheckAsync(page, "applied improvements");

        // A change edited away in the skill is not shown as applied and can only leave the list.
        var written = File.ReadAllText(copy);
        File.WriteAllText(copy, written.Replace("Name the owner.", "Name nobody."));
        await page.ReloadAsync();
        await Expect(sut.Locator(".im-res")).ToContainTextAsync(["Too early to tell", "Changed since"]);
        await Expect(sut.Locator("[data-improve=undo]")).ToHaveCountAsync(1);
        await sut.Locator("[data-improve=forget]").ClickAsync();
        await page.Locator("dialog.confirm button[value=no]").ClickAsync();
        File.WriteAllText(copy, written);
        await page.ReloadAsync();
        await Expect(sut.Locator("[data-improve=undo]")).ToHaveCountAsync(2);

        // The first change is undone and the second stays. A fault in Kugg can only be dismissed.
        await sut.Locator("[data-improve=undo][data-improve-id=one]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(sut.Locator(".im-res")).ToHaveCountAsync(1);
        Assert.DoesNotContain("Ask how to test.", File.ReadAllText(copy));
        Assert.Contains("Name the owner.", File.ReadAllText(copy));
        await sut.Locator("[data-improve=dismiss-one]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(sut.Locator("[data-improve=dismiss-one]")).ToHaveCountAsync(0);
        Assert.Equal(shared, File.ReadAllText(Path.Combine(ws.Home, Skill)));

        // Other tabs keep their period.
        await sut.Locator("[data-insights-tab=overview]").ClickAsync();
        await Expect(page.Locator("#monitor-controls [data-period]").First).ToBeVisibleAsync();

        // The search is an agent whose schedule is set in Agents.
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-agents");
        await page.Locator("[data-agent-id=find-improvements] [data-agent-action=edit]").ClickAsync();
        var form = page.Locator(".ag-form");
        await Expect(form.Locator("[name=markdown]")).ToHaveCountAsync(0);
        await form.Locator("[name=scheduled]").CheckAsync();
        await form.Locator("[data-agent-action=save]").ClickAsync();
        await Expect(page.Locator(".ag-dialog")).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-agent-id=find-improvements]")).ToContainTextAsync("Improvements in finished jobs");
    }

    [Fact]
    public async Task AppliedChangesSayWhetherTheyHelped()
    {
        // Arrange
        await using var ws = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync(1440);
        var page = await context.NewPageAsync();
        object Applied(string id, string title, string verdict, int troubleBefore, int before, int troubleAfter, int after) => new { id, title, skill = "review/repository-health", decided = DateTimeOffset.UtcNow,
            edits = Array.Empty<object>(), effect = new { troubleBefore, before, troubleAfter, after, verdict }, fewest = 5 };
        var answer = JsonSerializer.Serialize(new { run = (object?)null, warning = (string?)null,
            pending = new[] { new { id = "weak", title = "Check less in small changes", why = "Two reviews took longer than the change.", cause = "instruction", skill = "review/repository-health",
                seen = new[] { new { board = "demo", job = "007-x", number = "007" } }, of = 6, edits = new[] { new { find = "Run every test.", replace = "Continue." } }, advice = (string?)null, weakens = true } },
            applied = new[] { Applied("a", "Ask how to test", "better", 6, 8, 2, 9), Applied("b", "Shorter security review", "worse", 0, 8, 4, 7), Applied("c", "Name the owner", "same", 5, 12, 5, 12), Applied("d", "Read the plan first", "early", 2, 8, 1, 2) } });
        await page.RouteAsync("**/api/improvements?*", route => route.FulfillAsync(new() { ContentType = "application/json", Body = answer }));

        // Act
        await page.GotoAsync(ws.Url + "/?workspace=demo-workspace#view-insights");
        await Expect(page.Locator("#conn[title^=live]")).ToBeVisibleAsync();
        await page.Locator("[data-insights-tab=improvements]").ClickAsync();

        // Assert
        var sut = page.Locator("#monitor-body");
        await Expect(sut.Locator(".im-res")).ToHaveTextAsync(["Better", "Worse", "No clear difference", "Too early to tell"]);
        await Expect(sut).ToContainTextAsync("Problems in 6 of 8 similar jobs before, 2 of 9 after.");
        await Expect(sut).ToContainTextAsync("4 of 7 after. Consider undoing it.");
        await Expect(sut).ToContainTextAsync("No proven benefit. Consider undoing it.");
        await Expect(sut).ToContainTextAsync("2 of 5 similar jobs have finished since.");
        await Expect(sut).ToContainTextAsync("takes away text about tests, security or review");
        await BrowserLayout.CheckAsync(page, "effects of applied changes");

        // A refused report is not described as a missing one, in Reports or on the timeline.
        var told = await page.EvaluateAsync<string>("""
            () => { const run = {step: 'health', status: 'error', started: new Date().toISOString(), reportRejected: true};
              return reportItem({}, null, run, null, {}) + journeyFallbackBody({status: 'error', rejected: true}) }
            """);
        Assert.Equal(3, told.Split("Kugg could not accept").Length);
        Assert.DoesNotContain("no report", told, StringComparison.OrdinalIgnoreCase);
    }
}
