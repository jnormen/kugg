using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

internal sealed partial class LiveChecks
{
    private ILocator EditorField(string label, string root = "#be-form") =>
        Find($"{root} .be-field > span").And(page.GetByText(label, new() { Exact = true })).First
            .Locator("..").Locator("input,select,textarea").First;

    private Task EditorFills(string visit) => Wait("""
        (() => {
            const root = document.querySelector('#be-root'), main = root?.querySelector('.be-main');
            return !!main && root.getBoundingClientRect().height > 0 &&
                Math.abs(main.getBoundingClientRect().bottom - root.getBoundingClientRect().bottom) <= 1;
        })()
        """, "The editor fills its space " + visit);

    private Task SavedDraft() => Expect(Find("#be-status")).ToHaveTextAsync(new Regex("^Draft saved"), new() { Timeout = 30_000 });
    private Task OpenColumnYaml() => Find("#be-form button").Filter(new() { HasTextRegex = new Regex(@"^\s*columns/") }).First.ClickAsync();

    private async Task CheckBoardEditorAsync()
    {
        await Go("/#view-editor");
        var boardOption = Find("[data-open-board$='/dark-factory']").First;
        await Expect(boardOption).ToBeAttachedAsync();
        await Expect(Find("[data-settings]")).ToHaveAttributeAsync("aria-current", "page");
        await Expect(Find("#settings-tabs")).ToBeVisibleAsync();
        await Expect(Find("#factory-links [href='#view-editor']")).ToHaveCountAsync(0);
        var boardId = await boardOption.GetAttributeAsync("data-open-board") ?? await boardOption.InnerTextAsync();
        await Expect(boardOption).ToHaveAttributeAsync("aria-current", "true");
        await Expect(Find("[data-sel='step:spec']").First).ToBeAttachedAsync();
        await Expect(Find("[data-be=test]")).ToBeEnabledAsync();
        await Expect(Find("#be-canvas .lane .lane-head .lane-title").First).ToBeVisibleAsync();
        await Expect(Find("#be-canvas .card.be-step .c-head .c-type").First).ToBeVisibleAsync();
        var lanes = await Find("#be-canvas .lane").CountAsync();
        await EditorFills("on the first visit");
        var budget = Find("#be-form .be-check").Filter(new() { HasText = "Enable cost limit" }).Locator("input");
        await Expect(budget).Not.ToBeCheckedAsync();
        await budget.CheckAsync();
        await EditorField("Cost limit (USD)").FillAsync("7.50");
        await SavedDraft();
        await budget.UncheckAsync();
        await Expect(EditorField("Cost limit (USD)")).ToHaveCountAsync(0);
        await CheckColumnAndReviewAsync();
        await CheckCardFieldEditorAsync();
        await CheckDraftSimulationAsync();
        await CheckDraftViewsAsync(boardId, lanes);
        await CheckBoardInstructionsAndDragAsync(boardId);
        await CheckComposerAsync();
    }

    private async Task CheckColumnAndReviewAsync()
    {
        var canvas = Find("#be-canvas");
        await Expect(canvas).ToHaveCSSAsync("outline-width", "2px");
        await page.GetByLabel("Pick colour", new() { Exact = true }).FillAsync("#224466");
        await Click("[data-sel='column:1']");
        await Expect(canvas).ToHaveCSSAsync("outline-style", "none");
        var columnColour = await Find("#be-canvas .lane.be-sel").EvaluateAsync<string>("el => getComputedStyle(el).outlineColor");
        await Expect(Find("#be-form .be-h").Filter(new() { HasTextRegex = new Regex("^Triggers") })).ToBeVisibleAsync();
        // Loading the workspace catalog replaces the initial built-in checkboxes.
        await Expect(Find("#be-form [data-new-trigger]")).ToBeEnabledAsync();
        var source = page.GetByRole(AriaRole.Checkbox, new() { Name = "Dashboard", Exact = true });
        await Expect(page.GetByRole(AriaRole.Checkbox, new() { Name = "CLI / MCP" })).ToBeCheckedAsync();
        await Expect(source).ToBeCheckedAsync();
        await source.ClickAsync();
        await ConfirmDialogAsync(page);
        await Expect(source).Not.ToBeCheckedAsync();
        await source.CheckAsync();
        await Expect(source).ToBeCheckedAsync();
        await Click("#be-form .be-appearance > summary");
        var iconColour = page.GetByLabel("Icon colour", new() { Exact = true });
        var iconSwatch = page.GetByLabel("Pick icon colour", new() { Exact = true });
        await Expect(iconColour).ToHaveValueAsync("var(--muted)");
        await Expect(iconColour.Locator("option:checked")).ToHaveTextAsync("Grey");
        await iconColour.SelectOptionAsync("var(--good)");
        await Expect(iconColour.Locator("option:checked")).ToHaveTextAsync("Green");
        await iconSwatch.FillAsync("#3366cc");
        await Expect(iconColour).ToHaveValueAsync("#3366cc");
        await Expect(iconColour.Locator("option:checked")).ToHaveTextAsync("Custom (#3366cc)");
        await iconColour.SelectOptionAsync(new SelectOptionValue { Label = "Inherit" });
        await Expect(iconColour).ToHaveValueAsync("");
        var background = page.GetByLabel("Pick background", new() { Exact = true });
        await Expect(background).ToHaveValueAsync("#224466");
        await background.FillAsync("#884422");
        await Click("[data-view=yaml]");
        var yaml = Find("#be-code-text");
        await Expect(yaml).ToHaveAttributeAsync("data-path", "./columns/intake.yaml");
        await Expect(yaml).ToHaveValueAsync(new Regex("background: .*#884422"));
        await Expect(yaml).Not.ToHaveValueAsync(new Regex("(?m)^color:"));
        await Click("[data-view=board]");
        if (!await background.IsVisibleAsync()) await Click("#be-form .be-appearance > summary");
        await Find("#be-form").GetByRole(AriaRole.Button, new() { Name = "Inherit the board’s colour" }).ClickAsync();
        await Expect(background).ToHaveValueAsync("#224466");
        var backgroundText = page.GetByLabel("Background", new() { Exact = true });
        await Expect(backgroundText).ToHaveValueAsync("");
        await backgroundText.FillAsync("#884422");
        await backgroundText.FillAsync("inherit");
        await Expect(background).ToHaveValueAsync("#224466");
        await Click("[data-view=yaml]");
        await Expect(yaml).Not.ToHaveValueAsync(new Regex("(?m)^background:"));
        await Click("[data-view=board]");
        if (!await iconColour.IsVisibleAsync()) await Click("#be-form .be-appearance > summary");
        await iconColour.SelectOptionAsync("var(--muted)");
        await Layout("the column that receives new cards");
        await canvas.ClickAsync(new() { Position = new() { X = 6, Y = 6 } });
        await Expect(Find("#be-form h2 small")).ToHaveTextAsync("board");
        await Expect(canvas).ToHaveCSSAsync("outline-color", columnColour);
        await Expect(canvas).ToHaveCSSAsync("outline-offset", "-2px");
        await Expect(Find("#be-canvas .be-sel")).ToHaveCountAsync(0);
        await Layout("the selected board in the editor");
        await Click("[data-view=yaml]");
        await Expect(yaml).ToHaveAttributeAsync("data-path", "./board.yaml");
        await Expect(yaml).ToHaveValueAsync(new Regex("color: .*#224466"));
        await Click("[data-view=board]");
        await page.GetByLabel("Pick colour", new() { Exact = true }).FillAsync("#446688");
        await Click("[data-sel='column:1']");
        await Expect(background).ToHaveValueAsync("#446688");
        await Expect(backgroundText).ToHaveValueAsync("");
        await Find("[data-sel='step:build']").EvaluateAsync("el => el.closest('.lane-body').click()");
        await Expect(Find("#be-form h2")).ToContainTextAsync("Build & test");
        var field = EditorField("Column instructions");
        await Expect(field).ToHaveValueAsync("./instructions/build-and-test.md");
        await OpenColumnYaml();
        await Expect(Find("#be-code-text")).ToHaveAttributeAsync("data-path", "./columns/build-and-test.yaml");
        await Expect(Find("#be-code-text")).ToHaveValueAsync(new Regex("instructions: ./instructions/build-and-test.md"));
        await Click("[data-view=board]");
        await field.SelectOptionAsync("+new");
        await Expect(field).ToHaveValueAsync(new Regex(@"\.md$"));
        await Find("#be-form textarea").First.FillAsync("Use the shared build checklist.");
        await Layout("the column instruction file editor");
        await Click("[data-sel='step:review']");
        await Expect(canvas).ToHaveCSSAsync("outline-style", "none");
        await Expect(Find("#be-canvas .be-step.be-sel")).ToHaveAttributeAsync("data-sel", "step:review");
        await Click("#be-form .be-agent-options > summary");
        const string member = "#be-form .be-card";
        await Expect(EditorField("Access", member)).ToHaveValueAsync("read-only");
        await Find("#be-form .agentrow").First.ClickAsync();
        var agent = Find("#be-form .be-agents");
        await Expect(agent.GetByLabel("Primary skill")).ToHaveValueAsync("review/security-review");
        await Expect(agent.GetByLabel("Agent name")).ToHaveValueAsync("Security reviewer");
        await Expect(agent).Not.ToContainTextAsync("Effort");
        var models = agent.GetByLabel("Model", new() { Exact = true });
        await Expect(models).ToHaveValueAsync("automatic");
        await Expect(agent.GetByLabel("Reasoning", new() { Exact = true })).ToHaveValueAsync("high");
        await Expect(agent.GetByLabel("Harness", new() { Exact = true })).ToHaveValueAsync("");
        await models.SelectOptionAsync("");
        await Expect(models).ToHaveValueAsync("");
        await models.SelectOptionAsync("automatic");
        await Click("#be-form [data-do=save]");
        await Expect(Find("#be-status")).ToContainTextAsync("ready to publish", new() { Timeout = 30_000 });
        await Layout("the Review editor with five skill assignments");
        await Click("[data-view=yaml]");
        await Expect(yaml).ToHaveAttributeAsync("data-path", "./steps/review.yaml");
        await Expect(Find("#be-code-text")).ToHaveValueAsync(new Regex("models: .*automatic"));
        await Click("[data-view=board]");
    }

    private async Task CheckCardFieldEditorAsync()
    {
        await Click("[data-monitor=cards]");
        await Expect(Find("#be-cards [data-card-type]")).ToHaveCountAsync(4);
        await Expect(Find("#be-cards")).ToBeVisibleAsync();
        await Click("#be-cards [data-card-type=bug]");
        await Expect(EditorField("Aliases")).ToHaveValueAsync("fix, defect");
        await EditorField("Aliases").FillAsync("repair, amend");
        await Click("[data-card-field=reproduction]");
        var stage = EditorField("Fill this field at step");
        var writer = EditorField("Agent to fill this field");
        await Expect(stage).ToHaveValueAsync("spec");
        await Expect(stage.Locator("option[value=approve]")).ToHaveCountAsync(1);
        await stage.SelectOptionAsync("");
        await Expect(stage).ToHaveValueAsync("");
        await Expect(writer).ToHaveCountAsync(0);
        await stage.SelectOptionAsync("merge");
        await Expect(stage).ToHaveValueAsync("merge");
        await Expect(writer).ToHaveCountAsync(0);
        await stage.SelectOptionAsync("review");
        await Expect(writer.Locator("option[value=security]")).ToHaveCountAsync(1);
        await Expect(writer.Locator("option[value=accessibility]")).ToHaveCountAsync(1);
        await Expect(writer.Locator("option[value=approver]")).ToHaveCountAsync(0);
        await writer.SelectOptionAsync("security");
        await Expect(writer).ToHaveValueAsync("security");
        var longField = string.Concat(Enumerable.Repeat("Reproduction", 20));
        await EditorField("Label").FillAsync(longField);
        var bug = Find("#be-cards [data-card-type=bug]");
        await Expect(bug).ToContainTextAsync(longField);
        await SavedDraft();
        await Layout("the Cards editor with a long field name");
        await Click("[data-monitor=editor]");
        await Click("[data-view=yaml]");
        await Click("[data-file-view='./card-types/bug.yaml']");
        var yaml = Find("#be-code-text");
        foreach (var expected in new[] { longField, "fillAt: review", "writer: security", "aliases: [repair, amend]" })
            await Expect(yaml).ToHaveValueAsync(new Regex(Regex.Escape(expected)));
        // Switch in the same event turn as the edit, before its debounced save.
        await yaml.EvaluateAsync("""
            (text, before) => {
                text.focus();
                text.value = text.value.replace(before, 'Reproduce the failure');
                text.dispatchEvent(new Event('input', {bubbles:true}));
                document.querySelector('[data-monitor=cards]').click();
            }
            """, longField);
        await Expect(bug).ToContainTextAsync("Reproduce the failure");
        await Wait("!document.querySelector('#be-form').inert", "Cards editor is interactive after switching from YAML");
        await Click("[data-monitor=editor]");
        await Click("[data-view=board]");
    }

    private async Task CheckDraftSimulationAsync()
    {
        await Click("[data-sel='step:spec']");
        await Expect(Find("#be-inspector h2 small")).ToHaveTextAsync("Step");
        await Expect(Find("#drawer")).ToHaveJSPropertyAsync("hidden", true);
        var testCardLane = Find("#be-canvas .lane").Filter(new() { Has = Find(".be-test-card") });
        Task Act(string label) => Find("#be-test").GetByRole(AriaRole.Button, new() { Name = label, Exact = true }).ClickAsync();
        await Click("[data-be=test]");
        await Expect(testCardLane).ToHaveAttributeAsync("aria-label", "Intake");
        await EditorFills("under the test bar");
        await Act("ASK");
        await Expect(testCardLane).ToHaveAttributeAsync("aria-label", "Needs you");
        await Find("#be-answer").FillAsync("Proceed with intake");
        await Act("Send answer");
        await Expect(testCardLane).ToHaveAttributeAsync("aria-label", "Intake");
        await Click("[data-sel='step:intake']");
        await Click("#be-form .be-agent-options > summary");
        await Expect(Find("#be-form")).ToContainTextAsync("Your reply goes back to this step");
        await Expect(EditorField("Resume after a question")).ToHaveCountAsync(0);
        await Act("ASK");
        await Expect(testCardLane).ToHaveAttributeAsync("aria-label", "Needs you");
        await Find("#be-answer").FillAsync("Continue with intake");
        await Act("Send answer");
        await Expect(testCardLane).ToHaveAttributeAsync("aria-label", "Intake");
        foreach (var outcome in new[] { "ACCEPT", "READY_TO_BUILD", "PASS", "completed", "PASS", "PASS", "TEXT", "PASS" })
            await Act(outcome);
        await Expect(Find("#be-test")).ToContainTextAsync("in Approval");
        await Act("ASK");
        await Expect(testCardLane).ToHaveAttributeAsync("aria-label", "Needs you");
        await Find("#be-answer").FillAsync("Continue with the decision");
        await Act("Send answer");
        await Expect(testCardLane).ToHaveAttributeAsync("aria-label", "Approve");
        await Act("UPDATE_REQUIRED");
        await Expect(Find("#be-test")).ToContainTextAsync("in Refresh clean branch");
        await Act("REFRESHED");
        await Expect(Find("#be-test")).ToContainTextAsync("in Refreshed branch health");
        await Act("PASS");
        await Expect(Find("#be-test")).ToContainTextAsync("in Approval");
        await Act("APPROVED");
        await Click("[data-sel='step:merge']");
        await Expect(Find("#be-form .be-check").Filter(new() { HasText = "Queue by target branch" }).Locator("input")).ToHaveCountAsync(0);
        await Act("UPDATE_REQUIRED");
        await Expect(Find("#be-test")).ToContainTextAsync("in Refresh clean branch");
        await Act("REFRESHED");
        await Expect(Find("#be-test")).ToContainTextAsync("in Refreshed branch health");
        await Act("PASS");
        await Expect(Find("#be-test")).ToContainTextAsync("in Approval");
        await Act("APPROVED");
        await Act("CONFLICT");
        await Expect(Find("#be-test")).ToContainTextAsync("in Update card branch");
        await Act("RESOLVED");
        await Expect(testCardLane).ToHaveAttributeAsync("aria-label", "Build & test");
        await Act("Restart");
        await Act("ACCEPT");
        await Expect(testCardLane).ToHaveAttributeAsync("aria-label", "Spec");
        await Act("OWNER_APPROVAL_REQUIRED");
        await Expect(testCardLane).ToHaveAttributeAsync("aria-label", "Needs you");
        await Expect(Find("#be-test")).ToContainTextAsync("May the builder implement this specification?");
        await Act("Send answer");
        Assert.NotEmpty(await Find("#be-answer").EvaluateAsync<string>("el => el.validationMessage"));
        await Find("#be-answer").FillAsync("Revise the scope");
        await Act("Request changes");
        await Expect(Find("#be-test")).ToContainTextAsync("in Specification");
        await Act("READY_TO_BUILD");
        await Expect(testCardLane).ToHaveAttributeAsync("aria-label", "Prepare");
        await Act("PASS");
        await Expect(testCardLane).ToHaveAttributeAsync("aria-label", "Build & test");
        await Act("completed");
        await Expect(Find("#be-test")).ToContainTextAsync("in Tests & scans");
        await Act("FAIL");
        var progress = Find("#be-canvas .be-test-card .c-path");
        await Expect(progress.Locator(".visit.run")).ToHaveAttributeAsync("title", "Implementation — running");
        var buildSteps = await testCardLane.Locator(".be-step").CountAsync();
        await Expect(progress.Locator(".visit.todo")).ToHaveCountAsync(buildSteps - 1);
        // Only a high-risk result takes the mutation route.
        await Act("completed");
        await Expect(Find("#be-test")).ToContainTextAsync("in Tests & scans");
        await Act("PASS");
        await Expect(Find("#be-test")).ToContainTextAsync("in Acceptance");
        var off = new Regex(@"\bbe-off\b");
        var mutation = Find("#be-canvas [data-sel='step:mutation']");
        var runs = Find("#be-form .be-check").Filter(new() { HasText = "Run this step" }).Locator("input");
        var retain = Find("#be-form .be-check").Filter(new() { HasText = "Keep published branch" }).Locator("input");
        await mutation.ClickAsync();
        await Expect(retain).ToHaveCountAsync(0);
        await Expect(runs).ToBeCheckedAsync();
        await runs.UncheckAsync();
        await Expect(mutation).ToHaveClassAsync(off);
        await Expect(mutation.Locator(".c-state")).ToHaveTextAsync("off");
        await Expect(mutation.Locator(".be-routes")).ToContainTextAsync("followed while off");
        await Expect(runs).Not.ToBeCheckedAsync();
        await Expect(EditorField("While off, cards follow")).ToHaveValueAsync("UNMEASURED");
        await Expect(retain).ToHaveCountAsync(0);
        await Layout("a step that is switched off");
        await runs.CheckAsync();
        await Expect(mutation).Not.ToHaveClassAsync(off);
        await Expect(EditorField("While off, cards follow")).ToHaveCountAsync(0);
        await runs.UncheckAsync();
        await Expect(mutation).ToHaveClassAsync(off);
        await Expect(EditorField("While off, cards follow")).ToHaveValueAsync("UNMEASURED");
        await Act("End test");
        await Expect(Find("#be-test")).ToBeHiddenAsync();
        await Expect(Find("#be-canvas .be-test-card")).ToHaveCountAsync(0);
    }
}

