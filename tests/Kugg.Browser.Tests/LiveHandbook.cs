using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Kugg.Domain.Cards;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

internal sealed partial class LiveChecks
{
    private async Task CheckHandbookAsync()
    {
        await CheckSkillExplorerAsync();
        await CheckRouteMapAsync();
        await CheckMobileMapAsync();
        await CheckHandbookPagesAsync();
        await CheckWorkspaceInheritanceAsync();
        await CheckSandboxWorkspaceAsync();
        await CheckRepoWorkspaceAsync();
    }

    private async Task CheckSkillExplorerAsync()
    {
        await Go("/guide");
        await Expect(Find("#flow-readme")).ToBeEnabledAsync();
        await Expect(Find("#flow-graph button").First).ToBeVisibleAsync();
        await Wait("document.querySelector('.skill-board [data-kind=board]') && [...document.querySelectorAll('#flow-outline button')].every(b => b.dataset.board)",
            "Board overview and board selectors");
        // The same skill is reachable inside a group and directly on another member.
        await Find(".skill-board [data-kind=agent][aria-label^='Systems review · design · ']").PressAsync("Enter");
        var grouped = Find("#flow-details details").Filter(new() { HasText = "review/observability-review" });
        await grouped.Locator("summary").ClickAsync();
        await Expect(grouped.Locator("pre")).ToContainTextAsync("name:");
        await Find(".skill-board [data-kind=skill][aria-label^='review/observability-review · Review · observability · ']").PressAsync("Enter");
        await Expect(Find("#flow-details pre").First).ToContainTextAsync("name:");
        await Expect(Find("#skill-explorer[open]")).ToBeVisibleAsync();
        await Find("#explorer-links button").Filter(new() { HasText = "signal-bars.md" }).ClickAsync();
        await Expect(Find("#explorer-status")).ToHaveTextAsync("review/observability-review/signal-bars.md");
        await Expect(Find("#explorer-source")).Not.ToBeEmptyAsync();
        await Click("#explorer-trail button");
        await Expect(Find("#explorer-title")).ToHaveTextAsync("review/observability-review");
        await Expect(Find("#explorer-links button").First).ToBeVisibleAsync();
        await Click("#explorer-close");
    }

    private async Task CheckRouteMapAsync()
    {
        await Click("#flow-view");
        await Wait("document.querySelector('#flow-viewport').clientHeight > innerHeight * .55 && document.querySelectorAll('.wires path.wire').length > 4 && !!document.querySelector('animateMotion')",
            "The route map fills its viewport and draws animated wires");
        Assert.True(await page.EvaluateAsync<bool>("""
            () => [...document.querySelectorAll('.wires path.wire')].every(wire => {
                const head = document.querySelector(wire.getAttribute('marker-end').slice(4, -1))?.firstElementChild
                return head && getComputedStyle(head).stroke === getComputedStyle(wire).stroke
            })
            """), "Every arrowhead has the colour of its line.");
        await BrowserLayout.ShotAsync(page, "route-map");
        await Click("#zoom-fit");
        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.NoPreference });
        var packet = Find(".wires circle").First;
        var start = await packet.EvaluateAsync<double[]>("el => { const r = el.getBoundingClientRect(); return [r.x, r.y] }");
        await Wait("Math.hypot(document.querySelector('.wires circle').getBoundingClientRect().x - arg[0], document.querySelector('.wires circle').getBoundingClientRect().y - arg[1]) > 2",
            "Visible route motion", start);
        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        await Wait("document.querySelector('.wires').animationsPaused()", "Reduced motion pauses the wires");
        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.NoPreference });
        var fitted = await Find("#zoom-level").InnerTextAsync();
        await Click("#zoom-in");
        await Expect(Find("#zoom-level")).Not.ToHaveTextAsync(fitted);
        await Click("#zoom-fit");
        await Expect(Find("#zoom-level")).ToHaveTextAsync(fitted);
        await Find("#flow-graph button[aria-label=Review]").PressAsync("Enter");
        await Click("#flow-details .drill");
        await Find("#flow-graph button[aria-label=accessibility]").First.PressAsync("Enter");
        await Expect(Find("#flow-details")).ToContainTextAsync("accessibility");
        await Click("#flow-back");
        await Expect(Find("#flow-details")).ToContainTextAsync("accessibility");
        var board = Uri.EscapeDataString((await Find("#flow-outline [aria-pressed=true]").GetAttributeAsync("data-board"))!);
        var readme = await http.GetStringAsync("/guide/map?id=" + board + "&format=readme");
        foreach (var label in new[] { "```mermaid", "accessibility", "security-review", "CHANGES", "subgraph col3[\"Prepare\"]", "subgraph col4[\"Build #38; test\"]", "Column YAML: ./columns/build-and-test.yaml" })
            Assert.Contains(label, readme);
        using var missing = await http.GetAsync("/guide/map?id=" + board + "&skill=" + Uri.EscapeDataString("../board.yaml"));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await Click("#flow-details li details summary");
        await Expect(Find("#flow-details li details[open] pre").First).ToContainTextAsync("name:");
        await Find("#flow-details button").Filter(new() { HasTextRegex = new Regex("^CHANGES") }).First.ClickAsync();
        await Expect(Find("#flow-graph [aria-pressed=true]")).ToHaveAttributeAsync("aria-label", "Review decision");
        await Find("#flow-details button").Filter(new() { HasTextRegex = new Regex("^CHANGES") }).First.ClickAsync();
        await Expect(Find("#flow-graph [aria-pressed=true]")).ToHaveAttributeAsync("aria-label", "Implementation");
    }

    private async Task CheckMobileMapAsync()
    {
        // The fit control reads the layout viewport. Exercise the same width on both engines.
        var desktop = page.ViewportSize!;
        try
        {
            await page.SetViewportSizeAsync(390, 760);
            await Wait("innerWidth === 390", "Phone layout viewport");
            await Click("#close-inspector");
            await Click("#rail-toggle");
            await Click("#flow-reload");
            await Wait("!document.querySelector('#flow-readme').disabled && parseInt(document.querySelector('#zoom-level').textContent) >= 90",
                "Readable mobile start");
            Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
            if (!await Find("#flow-outline").IsVisibleAsync()) await Click("#rail-toggle");
            await Wait("document.querySelector('#flow-outline').checkVisibility()", "Board list on a phone");
            await Click("#flow-outline button");
            await Wait("document.querySelector('#inspector').hidden && !document.querySelector('#flow-outline').checkVisibility()",
                "Choosing a board on a phone closes the rail");
        }
        finally
        {
            await page.SetViewportSizeAsync(desktop.Width, desktop.Height);
        }
    }

    private async Task CheckHandbookPagesAsync()
    {
        await Click(".guide-tabs a[href^='/guide/wiki/intro']");
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await Wait("getComputedStyle(document.documentElement).colorScheme === 'light'", "Guide follows the computer's theme");
        await Expect(Find("#playground")).ToHaveCountAsync(0);
        await Expect(Find(".guide-tabs a")).ToHaveTextAsync(["Flow map", "Handbook"]);
        await Expect(Find("h1#intro")).ToBeVisibleAsync();
        await Go("/guide/wiki/trigger-yaml");
        await Expect(Find("#handbook code.language-yaml .token.key").First).ToBeAttachedAsync();
        const string yamlUrl = "/guide/source/steps/spec.yaml";
        using var yamlPage = new HttpRequestMessage(HttpMethod.Get, yamlUrl);
        yamlPage.Headers.Add("Accept", "text/html");
        using var response = await http.SendAsync(yamlPage);
        Assert.Contains("<code class=\"language-yaml\">", await response.Content.ReadAsStringAsync());
        Assert.Matches(@"(?m)^id: spec\b", await http.GetStringAsync(yamlUrl));
        await Go("/guide/wiki/route-and-approval-fields");
        await Click("article a[href='/guide/wiki/one-entry-under-routes']");
        await Expect(Find("article table")).ToContainTextAsync("approval.onRework");
    }

    private async Task CheckWorkspaceInheritanceAsync()
    {
        await Go("/");
        await Expect(Find("[data-ws-new]")).ToBeVisibleAsync();
        await Click(".ws-open");
        await Click("[data-settings]");
        const string drawn = "#monitor-body .wp-item";
        await Expect(Find(drawn).Last).ToBeVisibleAsync();
        await Expect(Find(".wp-item svg").Last).ToBeVisibleAsync();
        await Expect(Find("[data-repo-add]")).ToBeVisibleAsync();
        await Click("[data-monitor=jobs]");
        await Expect(Find("[data-repo-add]")).ToHaveCountAsync(0);
        await Click("[data-settings]");
        await Expect(Find(drawn).Last).ToBeVisibleAsync();
        var edit = Find("[data-ws-rename]").First;
        await edit.ClickAsync();
        var dialog = Find("dialog[aria-labelledby=rename-dialog-title]");
        await Expect(dialog.Locator(".handbook-help")).ToHaveAttributeAsync("href", new System.Text.RegularExpressions.Regex("#templates-and-updates$"));
        var inherit = dialog.Locator("[name=inherit]");
        await Expect(inherit).ToBeCheckedAsync();
        await inherit.UncheckAsync();
        await BrowserLayout.CheckAsync(page, "workspace settings", allSizes: true);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Save workspace" }).ClickAsync();
        await Expect(Find(".wp-top .wp-note").First).ToContainTextAsync("Independent");
        await edit.ClickAsync();
        await Expect(inherit).Not.ToBeCheckedAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Click(".workspace-path a");
    }

    private async Task CheckSandboxWorkspaceAsync()
    {
        await Click("[data-ws-new]");
        var createWorkspace = Find("dialog[open]");
        await createWorkspace.Locator("input[name=name]").FillAsync("Local sandbox");
        await createWorkspace.Locator("select[name=from]").SelectOptionAsync("#empty");
        await createWorkspace.GetByRole(AriaRole.Button, new() { Name = "Create workspace" }).ClickAsync();
        var sandbox = Find("#monitor-body [data-workspace]").Filter(new() { HasText = "Local sandbox" });
        await Expect(sandbox.Locator("h2")).ToContainTextAsync("0 boards");
        await sandbox.Locator(".ws-open").ClickAsync();
        await Click("[data-settings]");
        await Expect(Find("[data-pick^='board:']")).ToHaveCountAsync(0);
        await Expect(Find("[data-ws-board]")).ToBeVisibleAsync();
        await Click("[data-ws-rename]");
        await Find("dialog[open] [name=importBoard]").SelectOptionAsync("dark-factory");
        var saved = await page.RunAndWaitForResponseAsync(
            () => Find("dialog[open]").GetByRole(AriaRole.Button, new() { Name = "Save workspace" }).ClickAsync(),
            response => response.Request.Method == "POST" && new Uri(response.Url).AbsolutePath == "/api/workspaces/rename");
        Assert.True(saved.Ok, $"Import returned {saved.Status}");
        await Expect(Find("[data-pick^='board:']")).ToHaveCountAsync(1);
        await Click(".workspace-path a");
        await Expect(sandbox.Locator("h2")).ToContainTextAsync("1 board");
        await CheckWorkspaceOrderAsync(sandbox);
        await sandbox.GetByRole(AriaRole.Link, new() { Name = "Boards" }).ClickAsync();
        await Expect(Find("#workspace option")).ToHaveCountAsync(2);
        await Expect(Find("#board .lane").First).ToBeVisibleAsync();
        await Expect(Find("#workspace-name")).ToHaveTextAsync("Local sandbox");
        await Click("[data-settings]");
        await Expect(Find("[data-workspace]").First).ToHaveAttributeAsync("data-workspace", "local-sandbox");
        await BrowserLayout.CheckAsync(page, "workspaces and their repositories", allSizes: true);
        await Click("[data-pick^='board:']");
        await Click("[data-edit-board]");
        await Expect(Find("[data-open-board]")).ToHaveCountAsync(1);
        await Expect(Find("[data-open-board]")).ToHaveAttributeAsync("data-open-board", "local-sandbox/dark-factory");
        await Click("[data-be=new]");
        await Expect(Find("dialog[open] [name=repository]")).ToHaveCountAsync(0);
        await Find("dialog[open]").GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Click("[data-monitor=workspaces]");
        await sandbox.Locator("[data-ws-delete]").ClickAsync();
        await Find("dialog[open]").Locator("[value=no]").ClickAsync();
        await Expect(sandbox).ToBeVisibleAsync();
        await sandbox.Locator("[data-ws-delete]").ClickAsync();
        await Find("dialog[open] [name=confirmation]").FillAsync("Local sandbox");
        await Find("dialog[open]").GetByText("Delete workspace", new() { Exact = true }).ClickAsync();
        await Expect(Find("[data-ws-new]")).ToBeVisibleAsync();
        await Expect(sandbox).ToHaveCountAsync(0);
    }

    private async Task CheckWorkspaceOrderAsync(ILocator sandbox)
    {
        // The neighbour has a new layout position before release. Cancelling restores the old order.
        Assert.True(await sandbox.EvaluateAsync<bool>("""
            source => {
                const first = source.parentNode.querySelector('[data-workspace]'), before = first.offsetTop;
                const dt = new DataTransfer();
                function send(el, type) {
                    const box = el.getBoundingClientRect();
                    el.dispatchEvent(new DragEvent(type, {bubbles:true, cancelable:true, dataTransfer:dt,
                        clientX:box.left+20, clientY:box.top+10}));
                }
                send(source, 'dragstart');
                send(first, 'dragover');
                const preview = first.offsetTop > before && getComputedStyle(source).outlineStyle === 'solid';
                send(source, 'dragend');
                return preview && first.offsetTop === before && !document.querySelector('.sort-space');
            }
            """));
        await BrowserFixture.DragBeforeAsync(sandbox.Locator("h2"), Find("[data-workspace]").First.Locator("h2"));
        await Expect(Find("[data-workspace]").First).ToHaveAttributeAsync("data-workspace", "local-sandbox");
    }

    private async Task CheckRepoWorkspaceAsync()
    {
        var folder = Directory.CreateTempSubdirectory("kugg-browser-repo-");
        try
        {
            var git = new Kugg.Infrastructure.Git.GitCli(new Kugg.Infrastructure.Processes.ProcessRunner());
            var token = TestContext.Current.CancellationToken;
            Assert.True((await git.RunAsync(folder.FullName, "init -q -b main", token)).Succeeded);
            var root = (await git.RunAsync(folder.FullName, "rev-parse --show-toplevel", token)).Output.Trim();
            var workspace = Path.GetFullPath(Path.Combine(root, ".kugg", "workspaces", "orbit"));
            var row = Find("[data-workspace=orbit]");
            await Expect(Find(".ws-origin").First).ToHaveTextAsync("GLOBAL");
            foreach (var existing in new[] { false, true })
            {
                await Click("[data-ws-new]");
                var dialog = Find("dialog[open]");
                await dialog.Locator("[name=storage]").SelectOptionAsync(existing ? "open" : "repo");
                var path = dialog.Locator("[name=repositoryFolder]");
                await Expect(path).ToBeVisibleAsync();
                Assert.True(await path.EvaluateAsync<bool>("el => el.required"));
                if (!existing)
                {
                    await dialog.Locator("[name=name]").FillAsync("Orbit");
                    await dialog.Locator("[name=from]").SelectOptionAsync("dark-factory");
                }
                await path.FillAsync(existing ? workspace : root);
                var result = await page.RunAndWaitForResponseAsync(
                    () => dialog.Locator("button[type=submit]").ClickAsync(),
                    response => new Uri(response.Url).AbsolutePath == "/api/workspaces/create");
                Assert.True(result.Ok, await result.TextAsync());
                await Expect(row.Locator(".ws-origin")).ToHaveTextAsync("REPO");
                await row.Locator(".ws-open").ClickAsync();
                await Click("[data-settings]");
                await Expect(Find(".ws-path")).ToHaveTextAsync(workspace);
                await Expect(Find("[data-repo-add]")).ToBeHiddenAsync();
                await Expect(Find("[data-repo-remove]")).ToBeHiddenAsync();
                await Expect(Find("[data-pick^='board:']")).ToHaveCountAsync(1);
                await BrowserLayout.CheckAsync(page, "repository workspace", allSizes: true);
                await Click("[data-ws-delete]");
                await Expect(Find("dialog[open] [value=yes]")).ToBeDisabledAsync();
                await Find("dialog[open] [name=confirmation]").FillAsync("Orbit");
                await Find("dialog[open] [value=yes]").ClickAsync();
                await Expect(Find("[data-ws-new]")).ToBeVisibleAsync();
                await Expect(row).ToHaveCountAsync(0);
                Assert.True(File.Exists(Path.Combine(workspace, "workspace.yaml")));
            }
        }
        finally { folder.Delete(true); }
    }
}

