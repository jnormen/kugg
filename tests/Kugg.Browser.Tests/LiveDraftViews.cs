using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

internal sealed partial class LiveChecks
{
    private async Task CheckDraftViewsAsync(string editedBoard, int editorLanes)
    {
        async Task LeaveAndReturn(string view)
        {
            await Click($"[data-monitor={view}]");
            if (view == "boards") await Expect(Find("#monitor-page")).ToBeHiddenAsync();
            else
            {
                await Expect(page).ToHaveURLAsync(new Regex("#view-" + view + @"(?:\?workspace=[^&]+)?$"));
                await Expect(Find("#be-root")).ToHaveCountAsync(0);
            }
            await Click("[data-settings]");
            await Expect(page).ToHaveURLAsync(new Regex("#view-workspaces$"));
            await Click($"[data-pick='board:{editedBoard.Split('/')[1]}']");
            await Click($"[data-edit-board='{editedBoard}']");
            await Expect(page).ToHaveURLAsync(new Regex(@"#view-editor\?board="));
            await Wait("document.querySelector('[data-view=board]').getAttribute('aria-pressed') !== 'true' || document.querySelectorAll('#be-canvas .lane').length === arg",
                "Editor redraws its board after visiting " + view, editorLanes);
            await Expect(Find("#be-form")).ToContainTextAsync(new Regex(@"\S"));
            await Expect(Find("#be-status")).ToContainTextAsync(new Regex(@"\S"));
            await Expect(Find("[data-open-board][aria-current=true]")).ToHaveAttributeAsync("data-open-board", editedBoard);
        }

        await Click("[data-view=yaml]");
        var boardFile = Find("#be-yaml .file").Filter(new() { HasText = "board.yaml" }).First;
        await Expect(boardFile).ToBeVisibleAsync();
        await Expect(Find("#be-yaml pre").First).Not.ToBeEmptyAsync();
        await Click("[data-file-view='./steps/spec.yaml']");
        var yaml = Find("#be-code-text");
        await Expect(yaml).ToHaveValueAsync(new Regex("name: Specification"));
        await yaml.FillAsync((await yaml.InputValueAsync()).Replace("name: Specification", "name: Spec from YAML", StringComparison.Ordinal));
        await Expect(Find("#be-yaml pre .token").First).ToBeAttachedAsync();
        await SavedDraft();
        await Click("[data-view=board]");
        var specTitle = Find("[data-sel='step:spec'] .c-title");
        await Expect(specTitle).ToHaveTextAsync("Spec from YAML");
        foreach (var view in new[] { "skills", "jobs", "boards" })
        {
            await LeaveAndReturn(view);
            await Expect(specTitle).ToHaveTextAsync("Spec from YAML");
            await SavedDraft();
            await EditorFills("after " + view);
        }
        await Click("[data-view=yaml]");
        await LeaveAndReturn("skills");
        await Expect(Find("[data-view=yaml]")).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(Find("#be-yaml")).ToBeVisibleAsync();
        await Expect(boardFile).ToBeVisibleAsync();
        await EditorFills("when returning to the YAML view");
        await Click("[data-view=board]");
        await Expect(Find("#be-canvas .lane")).ToHaveCountAsync(editorLanes);
        var split = Find("#be-split");
        var panel = int.Parse((await split.GetAttributeAsync("aria-valuenow"))!);
        await split.PressAsync("ArrowLeft");
        await Wait("Number(document.querySelector('#be-split').getAttribute('aria-valuenow')) > arg",
            "Keyboard widens the panel", panel);
        await Click("[data-view=routes]");
        var routes = page.FrameLocator("#be-routes");
        await Expect(routes.Locator("html")).ToHaveClassAsync(new Regex(@"\bembedded\b"));
        await routes.GetByRole(AriaRole.Button, new() { Name = "Intake", Exact = true }).PressAsync("Enter");
        foreach (var (outcome, destination) in new[] { ("DIRECT_BUILD", "Implementation"), ("ACCEPT", "Spec from YAML"), ("REJECT", "rejected") })
        {
            await Expect(routes.Locator("#flow-details").GetByRole(AriaRole.Button, new() { Name = $"{outcome} → {destination}", Exact = true })).ToBeVisibleAsync();
            var label = routes.Locator(".wires text.route-label").Filter(new() { HasTextRegex = new Regex($"^{outcome}$") });
            await Expect(label).ToBeVisibleAsync();
            Assert.True(await label.EvaluateAsync<bool>("""
                (label, destination) => {
                    const path = label.parentElement.querySelector('path.wire');
                    const node = [...document.querySelectorAll('#flow-graph .vertex')].find(n => n.ariaLabel === destination);
                    const start = path.getPointAtLength(0), end = path.getPointAtLength(path.getTotalLength());
                    const intake = document.querySelector('#flow-graph .vertex[aria-label="Intake"]');
                    return path.hasAttribute('marker-end') && Math.abs(start.x - intake.offsetLeft - intake.offsetWidth) < 1
                        && Math.abs(start.y - intake.offsetTop - intake.offsetHeight / 2) < 1
                        && Math.abs(end.x - node.offsetLeft) <= 5 && Math.abs(end.y - node.offsetTop - node.offsetHeight / 2) < 1;
                }
                """, destination), $"{outcome} should point from Intake to {destination}");
        }
        await routes.Locator("#flow-details").GetByRole(AriaRole.Button, new() { Name = "DIRECT_BUILD → Implementation" }).ClickAsync();
        await Expect(routes.Locator("#flow-details")).ToContainTextAsync("Use the shared build checklist.");
    }

    private async Task CheckBoardInstructionsAndDragAsync(string editedBoard)
    {
        await Click("[data-view=board]");
        await Click("#be-form [data-sel=board]");
        await Expect(EditorField("Board instructions")).ToBeAttachedAsync();
        await EditorField("Text of ./instructions.md").FillAsync("Bugs in the order service only.");
        await Click("[data-view=yaml]");
        await SavedDraft();
        await Expect(Find("#be-code-text")).ToHaveAttributeAsync("data-path", "./board.yaml");
        await Expect(Find("#be-code-text")).ToHaveValueAsync(new Regex("instructions: ./instructions.md"));
        await Click("[data-view=board]");
        await Click("[data-be=new]");
        var dialog = Find("dialog[open]");
        await Expect(dialog.Locator("textarea[name=instructions]")).ToBeVisibleAsync();
        await dialog.Locator("footer [type=button]").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Click("[data-view=board]");

        // Synthetic drag events carry one data transfer through all four events, exactly as a browser drag does.
        Task Drag(string source, string target, double fraction) => page.EvaluateAsync("""
            ({source, target, fraction}) => {
                const from = document.querySelector(source), to = document.querySelector(target), box = to.getBoundingClientRect();
                const at = {clientX: box.left + box.width * fraction, clientY: box.top + box.height * fraction,
                    bubbles:true, cancelable:true, dataTransfer: new DataTransfer()};
                from.dispatchEvent(new DragEvent('dragstart', at)); to.dispatchEvent(new DragEvent('dragover', at));
                to.dispatchEvent(new DragEvent('drop', at)); from.dispatchEvent(new DragEvent('dragend', at));
            }
            """, new { source, target, fraction });
        await Drag("#be-canvas [data-sel='step:spec']", "#be-canvas .lane[aria-label=Intake] .be-add", 0.5);
        await Expect(Find(".lane[aria-label=Intake] [data-sel='step:spec']")).ToHaveCountAsync(1);
        await Drag("#be-canvas [data-sel='step:gate']", "#be-canvas .lane[aria-label=Spec] .be-add", 0.5);
        await Expect(Find(".lane[aria-label=Spec] [data-sel='step:gate']")).ToHaveCountAsync(1);
        await Drag("#be-canvas .lane[aria-label=Review] .lane-head", "#be-canvas .lane[aria-label=Intake]", 0.1);
        await Expect(Find("#be-canvas .lane[aria-label=Review] + .lane")).ToHaveAttributeAsync("aria-label", "Intake");
        await Expect(Find("#be-status")).ToContainTextAsync("ready to publish");
        await Click("[data-view=routes]");
        var routes = page.FrameLocator("#be-routes");
        await routes.Locator("#flow-graph button[aria-label='Spec from YAML']").PressAsync("Enter");
        await Expect(routes.Locator("#flow-details")).ToContainTextAsync("Column: Intake · ./columns/intake.yaml");
        var draftMap = await http.GetStringAsync("/guide/map?id=" + Uri.EscapeDataString(editedBoard) + "&draft=1&format=readme");
        var intake = Regex.Match(draftMap, """subgraph col\d+\["Intake"\]([\s\S]*?)\r?\n  end""").Groups[1].Value;
        Assert.Contains("[\"Intake\"]", intake);
        Assert.Contains("[\"Spec from YAML\"]", intake);
        await Click("[data-view=board]");
        await Click("[data-be=add-column]");
        await SavedDraft();
        await Expect(Find("#be-form textarea").First).ToBeAttachedAsync();
        await OpenColumnYaml();
        await Expect(Find("#be-code-text")).ToHaveAttributeAsync("data-path", "./columns/column.yaml");
        await Expect(Find("#be-code-text")).ToHaveValueAsync(new Regex("instructions: ./instructions/column.md"));
        await Click("[data-view=board]");
        await Find("#be-canvas .lane.be-sel .be-add").ClickAsync();
        await Click("[data-view=yaml]");
        await Expect(Find("#be-code-text")).ToHaveAttributeAsync("data-path", "./steps/step.yaml");
        await Expect(Find("#be-code-text")).ToHaveValueAsync(new Regex("name: New step"));
        await CheckInlineColumnYamlAsync();
        await Click("[data-be=discard]:not([hidden])");
        await ConfirmDialogAsync(page);
        await Expect(Find("[data-be=discard]")).ToBeHiddenAsync();
        await Click("[data-monitor=boards]");
        await Wait("getComputedStyle(document.querySelector('#monitor-page')).display === 'none' && document.querySelector('#board').getBoundingClientRect().height > 0",
            "Board fills its space after leaving settings");
    }

    private async Task CheckInlineColumnYamlAsync()
    {
        await Click("[data-file-view='./board.yaml']");
        var yaml = Find("#be-code-text");
        var manifest = await yaml.InputValueAsync();
        await yaml.FillAsync(manifest.Replace("file: ./columns/column.yaml",
            "name: Inline column\n    steps: [./steps/step.yaml]", StringComparison.Ordinal));
        await SavedDraft();
        await Click("[data-view=board]");
        var size = page.ViewportSize!;
        await page.SetViewportSizeAsync(390, 800);
        await Click("#be-canvas [aria-label='Inline column'] .lane-head");
        await Click("[data-view=yaml]");
        await Expect(yaml).ToHaveAttributeAsync("data-path", "./board.yaml");
        Assert.True(await yaml.EvaluateAsync<bool>("""
            text => {
                const pre = text.previousElementSibling, marker = getComputedStyle(pre, '::before')
                const top = parseFloat(marker.top) - pre.scrollTop
                const line = Number(pre.style.getPropertyValue('--column-line'))
                return text.clientWidth > 200 && top >= 0 && top + parseFloat(marker.height) <= text.clientHeight
                    && text.value.split('\n')[line - 1]?.includes('name: Inline column')
            }
            """), "The editor should show and mark the selected inline column on a narrow screen.");
        await page.SetViewportSizeAsync(size.Width, size.Height);
    }

    private async Task CheckComposerAsync()
    {
        await Click("#new-card:not([hidden])");
        await Expect(page).ToHaveURLAsync(new Regex("#view-overview$"));
        await Expect(Find("#composer [name=request]")).ToBeFocusedAsync();
        await Wait("!!document.querySelector('#composer').elements.board.value", "The composer selects a board");
        var advertised = await page.EvaluateAsync<string[]>("""
            async () => {
                const id = document.querySelector('#composer').elements.board.value;
                const {teamId} = data.repos.find(r => r.id === id);
                const response = await fetch('/api/agents?workspace=' + encodeURIComponent(teamId) + '&setup=false');
                const {personal} = await response.json();
                return [...new Set(personal.flatMap(machine => machine.clis))].sort();
            }
            """);
        var tools = Find("#composer [data-clis] .chip");
        await Expect(tools).ToHaveCountAsync(advertised.Length);
        Assert.Equal(advertised, (await tools.EvaluateAllAsync<string[]>("chips => chips.map(c => c.dataset.value)")).Order());
        await Expect(Find("#composer [name=tool]")).ToHaveValueAsync("");
        await Expect(Find("#composer [data-model]")).ToBeHiddenAsync();
        var eligibility = await page.EvaluateAsync<JsonElement>("""
            () => {
                const form = document.querySelector('#composer'), options = () => form.elements.board.options.length;
                const before = options(), saved = data.repos;
                try {
                    data.repos = saved.map(r => ({...r, columns:(r.columns || []).map(c =>
                        ({...c, triggers:(c.triggers || []).filter(t => t.source !== 'dashboard')}))}));
                    offerBoards();
                    return {before, empty:options(), status:form.querySelector('[role=status]').textContent,
                        disabled:document.querySelector('#new-card') && form.querySelector('[type=submit]').disabled};
                } finally { data.repos = saved; offerBoards(); }
            }
            """);
        var before = eligibility.GetProperty("before").GetInt32();
        Assert.True(before > 0);
        Assert.Equal(0, eligibility.GetProperty("empty").GetInt32());
        Assert.True(eligibility.GetProperty("disabled").GetBoolean());
        Assert.Equal("No board here takes jobs from the dashboard. In Settings › Boards, select a column, check Dashboard under Triggers and publish.",
            eligibility.GetProperty("status").GetString());
        await Expect(Find("#composer [name=board] option")).ToHaveCountAsync(before);
    }
}

