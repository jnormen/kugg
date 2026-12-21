using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

internal sealed partial class LiveChecks
{
    private async Task CheckSignalsAsync()
    {
        // Delay the configuration response so the graph's first actual render is observable.
        await page.AddInitScriptAsync("""
            const load = window.fetch;
            window.fetch = (url,...rest) => String(url).includes('view=signals')
                ? new Promise(resolve => setTimeout(resolve,800)).then(() => load(url,...rest)) : load(url,...rest);
            window.firstSignalNetwork = {};
            new MutationObserver(() => {
                for (const list of document.querySelectorAll('.signal-stage ul'))
                    firstSignalNetwork[list.ariaLabel] ??= [...list.children].map(node => node.textContent);
            }).observe(document, {childList:true, subtree:true});
            """);
        await Go("/#view-signals");
        const string eastern = "Object.entries(firstSignalNetwork).find(([name]) => name.endsWith('/ signal-east'))";
        await Wait(eastern + "?.[1].some(label => label.includes('signal-used/evidence.md'))",
            "The first eastern graph contains the board's configured evidence file");
        await Wait("monitorView === 'insights' && document.querySelector('[data-insights-tab=signals]')?.getAttribute('aria-selected') === 'true'",
            "Old Signals bookmarks open Insights");
        await Expect(Find(".signal-controls [role=status]")).ToHaveTextAsync("3 cards running");
        var roster = Find(".signal-roster button");
        await Expect(roster.Filter(new() { HasText = "feature.md" })).ToHaveCountAsync(3);
        await Wait("""
            (() => {
                const group = [...document.querySelectorAll('.signal-stage ul')].find(g => g.ariaLabel.endsWith('/ signal-east'));
                const labels = [...(group?.children || [])].map(o => o.textContent);
                const unique = fragment => labels.filter(s => s.includes(fragment)).length === 1;
                return ['steps/act.yaml','Agent · signal-reader','code/SKILL.md','signal-used/SKILL.md','signal-used/evidence.md'].every(unique)
                    && !labels.some(s => s.includes('signal-spare'))
                    && [...document.querySelectorAll('.signal-stage li')].filter(o => o.textContent.includes('feature.md')).length === 1
                    && new Set([...document.querySelectorAll('.signal-roster button')].map(b => b.style.getPropertyValue('--signal-tone'))).size === 3;
            })()
            """, "Shared eastern resources appear once and each card has its own colour");
        await page.EvaluateAsync("""
            () => {
                const ctx = document.querySelector('#monitor-body canvas').getContext('2d'), fill = ctx.fill, stroke = ctx.stroke;
                const seen = window.signalPulseColours = new Set();
                ctx.fill = function(...args) {
                    if (this.shadowBlur > 0) seen.add(this.fillStyle);
                    return fill.apply(this,args);
                };
                ctx.stroke = function(...args) {
                    if (matchMedia('(prefers-reduced-motion: reduce)').matches && this.lineWidth === 2) seen.add(this.strokeStyle);
                    return stroke.apply(this,args);
                };
            }
            """);
        await Wait("signalPulseColours.size >= 3", "Canvas draws three distinct card pulse colours");
        var events = Find("#monitor-body .signal-events");
        var firstEvents = await events.TextContentAsync();
        await Expect(events).Not.ToHaveTextAsync(firstEvents!);
        await Layout("the global signal graph with simultaneous cards");

        var picker = Find("#workspace");
        await Expect(picker).ToBeVisibleAsync();
        await Expect(Find("#monitor-body select")).ToHaveCountAsync(0);
        await picker.SelectOptionAsync("signal-west");
        await Expect(roster).ToHaveCountAsync(1);
        await Expect(Find(".signal-stage ul[aria-label$='/ signal-east']")).ToHaveCountAsync(0);
        await Expect(Find(".signal-stage ul[aria-label$='/ signal-west']")).ToHaveCountAsync(1);
        await picker.SelectOptionAsync("");
        await Expect(roster).ToHaveCountAsync(3);
        await Expect(Find(".signal-stage ul[aria-label$='/ signal-east']")).ToHaveCountAsync(1);
        await Expect(Find(".signal-stage ul[aria-label$='/ signal-west']")).ToHaveCountAsync(1);
        await picker.SelectOptionAsync("signal-west");
        var westBoard = new System.Text.RegularExpressions.Regex("/signal-west$");
        await Click("#factory-rail [data-monitor=jobs]");
        await Expect(Find(".job-row .monitor-open-job")).ToHaveAttributeAsync("data-repo", westBoard);
        await Click("#factory-rail [data-monitor=boards]");
        await Expect(picker).ToHaveValueAsync("");
        await Expect(Find("#board .card")).ToHaveCountAsync(3);
        await picker.SelectOptionAsync("signal-west");
        await Expect(Find("#board .card")).ToHaveAttributeAsync("data-repo", westBoard);
        await Click("#factory-rail [data-monitor=insights]");
        await Expect(picker).ToHaveValueAsync("signal-west");
        await Expect(Find(".signal-stage ul[aria-label$='/ signal-west']")).ToHaveCountAsync(1);
        await Expect(roster).ToHaveCountAsync(1);
        await Expect(roster).ToContainTextAsync("signal-west");
        var canvas = Find(".signal-stage");
        var center = await canvas.EvaluateAsync<float[]>("el => { const r = el.getBoundingClientRect(); return [r.x + r.width/2, r.y + r.height/2] }");
        // Node labels clamp to the canvas edge. Capture where the renderer paints them for pointer hit testing.
        await canvas.EvaluateAsync("""
            canvas => {
                const ctx = canvas.getContext('2d'), arc = ctx.arc, fillText = ctx.fillText;
                let point;
                window.signalFilePoints = {};
                window.liveFileSizes = new Set();
                ctx.arc = function(x,y,...args) { point = {x,y}; return arc.call(this,x,y,...args) };
                ctx.fillText = function(label,...args) {
                    if (point && (label === 'feature.md' || label === 'Work')) signalFilePoints[label] = point;
                    if (label === 'feature.md' && this.shadowBlur > 0) liveFileSizes.add(Number(this.font.match(/([\d.]+)px/)[1]));
                    return fillText.call(this,label,...args);
                };
                document.querySelector('[data-zoom=fit]').click();
            }
            """);
        await Wait("matchMedia('(prefers-reduced-motion: reduce)').matches ? liveFileSizes.has(12) : Math.max(...liveFileSizes) > 14",
            "Reported file access lights up the filename");

        // Keep the nodes still and clear of the controls at the edges during pointer checks.
        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        await Find("[data-zoom=out]").ClickAsync();
        await canvas.EvaluateAsync("() => { window.signalFilePoints = {}; }");
        foreach (var (label, source) in new[] { ("Work", "Referenced by"), ("feature.md", "Activity from") })
        {
            await Wait("!!signalFilePoints[arg]", "Canvas paints " + label, label);
            var position = await canvas.EvaluateAsync<float[]>("(el, label) => {const p = signalFilePoints[label]; return [p.x, p.y]}", label);
            await canvas.ClickAsync(new() { Position = new() { X = position[0], Y = position[1] } });
            await Expect(Find("#signal-selected-name")).ToHaveTextAsync(label);
            await Find("#signal-selected-name").ClickAsync();
            await Expect(Find("#drawer")).ToBeHiddenAsync();
            await Wait("[...document.querySelectorAll('.signal-refs')].some(row => row.ariaLabel === arg.source && row.textContent.endsWith('→ ' + arg.label))",
                label + " identifies its source", new { source, label });
            // The open details panel can cover the next node, depending on the repository's layout.
            await canvas.PressAsync("Escape");
            await Expect(Find(".signal-selection")).ToBeHiddenAsync();
        }
        await page.Mouse.MoveAsync(center[0], center[1]);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(center[0] + 70, center[1] - 40);
        await page.Mouse.UpAsync();
        await page.Mouse.ClickAsync(center[0] + 70, center[1] - 40);
        await Expect(Find("#signal-selected-name")).ToHaveTextAsync("signal-west");
        await roster.ClickAsync();
        await Wait("open?.repo.endsWith('/signal-west') && ['details','conversation'].includes(open.tab) && !document.querySelector('#drawer [data-tab=signals]')",
            "The graph opens the western card when its local ID exists on both boards");
    }

    private async Task CheckHandoffAsync(string senderId)
    {
        await Go("/#view-signals");
        await Wait("""
            [...document.querySelectorAll('.signal-stage li')].some(n => n.textContent.includes('steps/act.yaml'))
            && visible().some(e => e.repo.workspaceId === 'receiver' && e.job.events.some(v => v.text === 'Transferred from sender to receiver'))
            """, "Recorded transfer and board network available");
        await page.EvaluateAsync("""
            () => {
                clearTimeout(pollTimer);
                const entry = visible().find(e => e.repo.workspaceId === 'receiver' && e.job.events.some(v => v.text === 'Transferred from sender to receiver'));
                const at = new Date(now()).toISOString(), event = entry.job.events.find(v => v.text === 'Transferred from sender to receiver');
                // The receiving card still waits for an answer. Completed cards must stay quiet.
                entry.job.events.push({...event,at});
                const ctx = document.querySelector('.signal-stage').getContext('2d'), draw = ctx.fillText;
                window.movingCard = false;
                ctx.fillText = function(text,...args) {
                    if (text === '#' + entry.job.id.split('-')[0]) window.movingCard = true;
                    return draw.call(this,text,...args);
                };
                render();
            }
            """);
        await Wait("window.movingCard", "A recent transfer draws the moving card number");
        var sender = "/guide?board=" + Uri.EscapeDataString(senderId);
        await Go(sender);
        var boards = Find(".skill-board [data-kind=board]");
        await Expect(boards).ToHaveCountAsync(2);
        var tops = await boards.EvaluateAllAsync<float[]>("els => els.map(el => parseFloat(el.style.top))");
        Assert.True(tops[1] > tops[0]);
        await Click(".skill-board [data-kind=handoff]");
        var details = Find("#flow-details");
        Task Choose(string name) => details.GetByRole(AriaRole.Button, new() { Name = name, Exact = true }).ClickAsync();
        await Choose("Follow to receiver");
        var selected = Find("#flow-graph [aria-pressed=true]");
        await Expect(selected).ToHaveAttributeAsync("aria-label", "receiver action");
        await Click("#flow-view");
        var routeButton = details.Locator("li button").First;
        await Expect(routeButton).ToContainTextAsync("workspace/receiver");
        await selected.ClickAsync();
        await routeButton.ClickAsync();
        await Expect(Find("#flow-details > button")).ToContainTextAsync("Open receiver");
        await Click("#flow-details > button");
        var step = Find(".skill-board [data-kind=step]").First;
        await Expect(step).ToHaveAttributeAsync("aria-label", "receiver action");
        await step.ClickAsync();
        await Wait("[...document.querySelectorAll('#flow-details details')].some(d => d.querySelector('summary').textContent === 'What this board is for · ./instructions.md' && d.querySelector('pre').textContent === 'Finish what the sender hands over.')",
            "Receiver instructions appear on its step");
        await Go(sender);
        await Expect(Find(".skill-board .vertex").First).ToBeVisibleAsync();
        await Click("#flow-test");
        foreach (var action in new[] { "completed", "Request changes", "completed", "Continue" }) await Choose(action);
        await Expect(Find("#flow-title")).ToHaveTextAsync("receiver");
        await Choose("completed");
        await Choose("Continue");
        await Expect(details).ToContainTextAsync("Demo card finished at done");
        await Click("#flow-test");
        await Wait("document.querySelector('#flow-job')?.options.length > 1 && !document.querySelector('#flow-source').hidden",
            "Recorded job selector");
        await Find("#flow-job").SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await Expect(details).ToContainTextAsync("Saved board configuration");
        await Expect(Find(".trace-visit").First).ToContainTextAsync("handoff-agent");
        await Expect(Find(".trace-visit a").First).ToHaveAttributeAsync("href", new System.Text.RegularExpressions.Regex("visit-1"));
    }
}

