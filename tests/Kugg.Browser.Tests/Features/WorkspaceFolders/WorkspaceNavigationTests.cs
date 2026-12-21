using System.Net;
using System.Text.RegularExpressions;
using Kugg.Domain.Cards;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.WorkspaceFolders;

public sealed class WorkspaceNavigationTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(390)]
    [InlineData(1360)]
    public async Task QuickAccessOpensInboxHealthAndDestinations(int width)
    {
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-list").First).ToBeVisibleAsync();
        var rail = page.Locator("#factory-rail");
        var home = rail.GetByRole(AriaRole.Link, new() { Name = "Home", Exact = true });
        var inbox = rail.GetByRole(AriaRole.Link, new() { Name = "Inbox", Exact = true });
        Assert.True(await home.IsVisibleAsync(), "Home must be reachable inside a workspace");
        await home.ClickAsync();
        await Expect(page.Locator("#monitor-title")).ToHaveTextAsync("Home");
        Assert.Equal("none", await page.Locator("#monitor-title").EvaluateAsync<string>("el => getComputedStyle(el).outlineStyle"));
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Needs you" })).ToBeVisibleAsync();
        await Expect(page.Locator("#monitor-body .job-row").First).ToBeVisibleAsync();
        await Expect(page.Locator("#job-request")).ToBeVisibleAsync();
        await Expect(page.Locator("#composer select[name=board]")).ToBeVisibleAsync();
        await Expect(page.Locator("#composer button[type=submit]")).ToBeDisabledAsync();
        await inbox.ClickAsync();
        await Expect(page.Locator("#monitor-title")).ToHaveTextAsync("Inbox");
        await Expect(page.Locator("#monitor-body .job-row").First).ToBeVisibleAsync();
        Assert.Equal(0, await page.Locator("#monitor-body .job-row.tone-done").CountAsync());
        Assert.Equal(1, await page.Locator("#quick-open").CountAsync());
        await page.Locator("#quick-open").ClickAsync();
        var search = page.Locator("#quick-query");
        await Expect(search).ToBeFocusedAsync();
        await search.FillAsync("no match xyzzy");
        await Expect(page.Locator("#quick-access")).ToContainTextAsync("No matches");
        await page.EvaluateAsync("""
            () => {
              const {job}=allJobs()[0]
              job.events.push({at:new Date(now()).toISOString(),text:'Taken over by reviewer with sample-cli'})
            }
            """);
        await search.FillAsync("activity");
        await search.PressAsync("Enter");
        await Expect(page.Locator("#quick-title")).ToHaveTextAsync("Activity");
        await Expect(page.Locator("#quick-list time").First).ToBeVisibleAsync();
        Assert.True(await page.Locator("#quick-list").EvaluateAsync<bool>("el => el.scrollWidth <= el.clientWidth"));
        await search.FillAsync("decision reviewer");
        await Expect(page.Locator("#quick-list")).ToContainTextAsync("Taken over by reviewer", new() { Timeout=1200 });
        await page.GetByRole(AriaRole.Button, new() { Name = "Back to search" }).ClickAsync();
        await Expect(search).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Escape");
        await page.Keyboard.PressAsync("Control+k");
        await search.FillAsync("inbox");
        await search.PressAsync("Enter");
        await Expect(page.Locator("#quick-access")).ToContainTextAsync("Inbox");
        await page.Keyboard.PressAsync("Escape");
        await page.Keyboard.PressAsync("Control+k");
        await search.FillAsync("health");
        await search.PressAsync("Enter");
        await Expect(page.Locator("#quick-access")).ToContainTextAsync("Health");
        Assert.True(await page.Locator("#quick-access").EvaluateAsync<bool>("el => el.scrollWidth <= el.clientWidth && el.getBoundingClientRect().right <= innerWidth"));
        await page.Keyboard.PressAsync("Escape");
        await page.Keyboard.PressAsync("Meta+k");
        await search.FillAsync("boards settings");
        await Expect(page.Locator("#quick-list [aria-selected=true]")).ToContainTextAsync("Settings / Boards", new() { Timeout = 1000 });
        await search.FillAsync("settings / boards");
        await Expect(page.Locator("#quick-list [aria-selected=true]")).ToContainTextAsync("Settings / Boards");
        await search.FillAsync("boards");
        await Expect(page.Locator("#quick-list .quick-group").First).ToHaveTextAsync("Pages", new() { Timeout = 1200 });
        await search.PressAsync("Enter");
        await Expect(page).ToHaveURLAsync(new Regex("#view-boards$"));
        await Expect(page.Locator("#quick-access")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task FileReviewNotesArePrivateAndBoundToTheDisplayedDiff()
    {
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-row").First).ToBeVisibleAsync();
        await page.EvaluateAsync("""
            () => {
              const host = document.createElement('div')
              document.body.prepend(host)
              host.id='sample'
              window.drawSample = key => host.innerHTML = changesHtml({files:parseDiff(demo.patch)}, 'test', key)
              drawSample('job-A')
            }
            """);
        var viewed = page.Locator("#sample [data-viewed]").First;
        var note = page.Locator("#sample [data-review-note]").First;
        Assert.True(await viewed.CountAsync() > 0);
        await viewed.EvaluateAsync("el=>el.click()");
        var lines = page.Locator("#sample [data-review-line]");
        Assert.True(await lines.CountAsync() > 0);
        await lines.First.EvaluateAsync("el=>el.click()");
        var draft = page.Locator("#sample [data-line-draft]").First;
        Assert.True(await draft.CountAsync() > 0, "A line note should open beside the selected line");
        await draft.FillAsync("Check <script>unsafe</script>");
        await Expect(note).ToHaveValueAsync("");
        await page.Locator("#sample .file-review summary").First.EvaluateAsync("el=>el.click()");
        await note.FillAsync("Check <b>condition</b>");
        await page.EvaluateAsync("drawSample('job-A')");
        await Expect(viewed).ToBeCheckedAsync();
        await Expect(note).ToHaveValueAsync("Check <b>condition</b>");
        await Expect(draft).ToHaveValueAsync("Check <script>unsafe</script>");
        await Expect(page.Locator("#sample script")).ToHaveCountAsync(0);
        await page.EvaluateAsync("drawSample('other-revision')");
        await Expect(viewed).Not.ToBeCheckedAsync();
        await Expect(page.Locator("#sample [data-line-draft]")).ToHaveCountAsync(0);
        await Expect(note).ToHaveValueAsync("");
        Assert.True(await page.EvaluateAsync<bool>("""
            () => {
              const repo={id:'a'}, job={id:'x',publishedHead:'1',base:'main'}
              if(reviewKey(repo,job)===reviewKey(repo,{...job,base:'other'})) return false
              const host=document.createElement('div')
              const patch='diff --git a/a.png b/a.png\nBinary files a/a.png and b/a.png differ\ndiff --git a/foo b/foo\n@@ -0,0 +1,601 @@\n'+'+value\n'.repeat(601)
              host.innerHTML=changesHtml({files:parseDiff(patch),truncated:true},'test','new')
              sessionUnavailable({status:403})
              return !fileNotes.size && !sessionStorage.getItem(draftStore) && host.textContent.includes('Binary file')
                && !host.querySelectorAll('.dfile')[1].open && host.textContent.includes('truncated')
            }
            """));
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task DiffSupportsReviewNavigation(int width)
    {
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo?example=coverage#view-jobs");
        await page.ClickAsync("[data-tab=changes]");
        if (width > 650) await page.ClickAsync("#d-size");
        await Expect(page.Locator("#drawer .dfile").First).ToBeVisibleAsync();
        var diff = page.Locator("#drawer .changes");
        Assert.True(await diff.CountAsync() > 0, "Expected a review workspace with file navigation");
        await Expect(diff.Locator("[data-progress]")).ToHaveTextAsync("0 of 2 viewed");
        if (width == 390) await diff.Locator("[data-files-toggle]").ClickAsync();
        await Expect(diff.Locator(".chg-files")).ToContainTextAsync("src/Kugg.Dashboard");
        await diff.Locator("[data-jump]").Last.ClickAsync();
        var last = diff.Locator(".dfile").Last;
        await Expect(last.Locator(":scope > summary")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("v");
        await Expect(diff.Locator("[data-progress]")).ToHaveTextAsync("1 of 2 viewed");
        await Expect(diff.Locator("[data-next-unviewed]")).ToBeEnabledAsync(new() { Timeout = 1000 });
        await diff.Locator("[data-next-unviewed]").ClickAsync();
        await Expect(diff.Locator(".dfile summary").First).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("v");
        await Expect(diff.Locator("[data-next-unviewed]")).ToBeDisabledAsync();
        await page.Keyboard.PressAsync("j");
        await page.Keyboard.PressAsync("k");
        await Expect(diff.Locator(".dfile summary").First).ToBeFocusedAsync();
        await diff.Locator("[data-review-line]").First.ClickAsync();
        var draft = diff.Locator("[data-line-draft]").First;
        await draft.FillAsync("Verify the change");
        await diff.Locator("[data-diff-mode=split]").ClickAsync();
        await Expect(draft).ToHaveValueAsync("Verify the change");
        await Expect(diff.Locator(".diff.split").First).ToBeVisibleAsync();
        await diff.Locator(".dfile").First.Locator("[data-review-line]").Last.ClickAsync();
        var second = diff.Locator("[data-line-draft]").Last;
        await second.FillAsync("Check this separately");
        await Expect(diff.Locator("[data-line-draft]")).ToHaveCountAsync(2);
        await diff.Locator("[data-note-delete]").First.FocusAsync();
        await page.Keyboard.PressAsync("n");
        await Expect(second).ToBeFocusedAsync(new() { Timeout = 1200 });
        await diff.Locator("[data-drafts]").ClickAsync();
        var preview = diff.Locator("[data-review-preview]");
        await Expect(preview).ToContainTextAsync("Check this separately");
        await Expect(preview).ToContainTextAsync("Verify the change");
        await Expect(preview).ToContainTextAsync("line ");
        await Expect(preview).ToContainTextAsync("Nothing is sent");
        Assert.True(await preview.EvaluateAsync<bool>("el=>el.querySelector('strong').getBoundingClientRect().top>=el.closest('.changes').querySelector('.chg-bar').getBoundingClientRect().bottom"));
        await diff.Locator("[data-drafts]").ClickAsync();
        Assert.True(await diff.EvaluateAsync<bool>("el=>el.scrollWidth <= el.clientWidth+1"));
        Assert.True(await page.EvaluateAsync<bool>("""
            () => {
              const host = document.createElement('div')
              const patch = 'diff --git a/a.cs b/a.cs\n@@ -1 +1 @@\n-return 1;\n+return 2; // <img src=x>'
              host.innerHTML = changesHtml({files:parseDiff(patch)}, 'x', 'safe')
              return !!host.querySelector('mark') && !!host.querySelector('.token') && !host.querySelector('img')
            }
            """));
    }

    [Fact]
    public async Task ChangesCallOutPossibleVerificationEditsIncludingRemovedAndRenamedFiles()
    {
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo?example=coverage#view-jobs");
        await page.ClickAsync("[data-tab=changes]");
        await Expect(page.Locator("#drawer .dfile").First).ToBeVisibleAsync();
        await page.EvaluateAsync("""
            () => {
              const patch = ['diff --git a/.github/workflows/build.yml b/docs/readme.md',
                'rename from .github/workflows/build.yml','rename to docs/readme.md',
                'diff --git a/src/OrderTests.cs b/src/OrderTests.cs','deleted file mode 100644',
                'diff --git a/src/Contest.cs b/src/Contest.cs'].join('\n')
              document.querySelector('#drawer .changes').outerHTML=changesHtml({files:parseDiff(patch)},'sample','scope')
            }
            """);
        var affected = page.Locator("#drawer [data-verification]");
        await Expect(affected).ToHaveCountAsync(2,new() {Timeout=1200});
        await affected.Last.ClickAsync();
        await Expect(page.Locator("#drawer .dfile").Nth(1).Locator(":scope > summary")).ToBeFocusedAsync();
        await BrowserLayout.CheckAsync(page, "Verification files");
    }

    [Fact]
    public async Task RecoveryComparesOnlyTheSameAssignmentAndVisit()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-row").First).ToBeVisibleAsync();
        var comparison = await page.EvaluateAsync<string>("""
          () => {
            const previous={step:'alpha',workspaceRun:{stepId:'count',visit:2,workspace:'local'},tool:'sample',models:['tiny'],status:'timeout'}
            const latest={...previous,models:['large'],status:'error'}
            const steps=[previous,{...previous,step:'beta',models:['other']},
              {...previous,workspaceRun:{...previous.workspaceRun,visit:1},models:['stale']},latest]
            return interruptedNoteHtml({steps},latest)
          }
          """);
        Assert.Contains("tiny", comparison);
        Assert.DoesNotContain("Previous attempt", await page.EvaluateAsync<string>("""
            () => interruptedNoteHtml({steps:[{step:'a',workspaceRun:{stepId:'x',visit:4,workspace:'y'}},{step:'b'}]},
              {step:'a',workspaceRun:{stepId:'x',visit:4,workspace:'y'}})
            """));
        Assert.Contains("large", comparison);
        Assert.Contains("timeout", comparison);
        Assert.DoesNotContain("stale", comparison);
        Assert.DoesNotContain("other", comparison);
    }

    [Fact]
    public async Task InboxAndDetailsExplainContactLossAndRespectEndedWork()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo?example=coverage#view-jobs");
        await Expect(page.Locator("#drawer")).ToBeVisibleAsync();
        await page.ClickAsync("#drawer [data-tab=details]");
        await Expect(page.Locator("#drawer [data-job-state]")).ToContainTextAsync("Next", new() { Timeout = 1200 });
        Assert.True(await page.EvaluateAsync<bool>("""
            () => {
              const e={job:{stage:'custom',assignment:{leaseId:'x',expires:new Date(now()-5000)}},repo:{},live:true}
              const delayed={job:{stage:'custom',workflow:{notBefore:new Date(now()+300000)}},repo:{},live:true}
              const done={job:{stage:'closed',ended:'2026-01-02',note:'Verified delivery',events:[{text:'Cleanup finished'}]},repo:{},live:false}
              return cardStatus(delayed.job,true)[0]==='waiting' && !inInbox(delayed) &&
                  nextAction(delayed).startsWith('Scheduled') && jobState(done).includes('Verified delivery') &&
                  inInbox(e) && !inInbox({...e,job:{...e.job,ended:new Date()}}) &&
                  !inInbox({...e,job:{stage:'custom',assignment:{runnerId:'pending'}}}) &&
                  attentionRank({job:{stage:'needs-human'}})<attentionRank(e)
            }
            """));
    }

    [Fact]
    public async Task MixedSpendKeepsZeroCreditsEstimatesAndUnknownSeparate()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-list").First).ToBeVisibleAsync();
        var text = await page.EvaluateAsync<string>("""
            () => spendBreakdown([{costUsd:0},{credits:30,knownCostUsd:0.3},{estimatedCostUsd:1.75},
              {tokensReported:true,inputTokens:77},{},{tool:'tool',costUsd:0}])
            """);
        Assert.Contains("$0.0000 reported", text);
        Assert.Contains("$0.3000 calculated", text);
        Assert.Contains("$1.7500 estimated", text);
        Assert.Contains("77 unpriced tokens", text);
        Assert.Contains("1 unmetered", text);
        var usage = await page.EvaluateAsync<string>("""
            () => { const runs=[{models:['tiny'],tokensReported:true,inputTokens:10,cacheReadTokens:15,cacheWriteTokens:0,reportedDetails:{cacheRead:true,cacheWrite:true},costUsd:0},{models:['a','b'],tokensReported:true,cacheReadTokens:99,reportedDetails:{cacheRead:false}}]
              return spendingDetail([{repo:{},job:{steps:runs}}],runs) }
            """);
        Assert.Contains("tiny", await page.EvaluateAsync<string>("() => modelsTable([{models:['tiny']}])"));
        var grouped = await page.EvaluateAsync<string>("() => modelsTable([{tool:'custom',models:['a','b'],costUsd:1}])");
        Assert.Contains("Multiple models", grouped);
        Assert.Contains("15 cache read", usage);
        Assert.Contains("60% of prompt tokens read from cache (1/2 attempts)", usage);
        Assert.DoesNotContain("NaN", usage);
        var overview = await page.EvaluateAsync<string>("""
            () => {
              const e=allJobs()[0]
              const incomplete={tokensReported:true,inputTokens:10,cacheReadTokens:10,cacheWriteTokens:0,
                reportedDetails:{cacheRead:true,cacheWrite:false}}
              return insightsPage([{...e,job:{...e.job,steps:[incomplete]}}])
            }
            """);
        Assert.Contains("Cache share unknown", overview);
        Assert.Equal("Read (5s) → Decide", await page.EvaluateAsync<string>("""
            () => phaseSummary({phases:['Read','Decide'],phaseStartedMs:[120,5120]})
            """));
        Assert.Equal("Read → Decide", await page.EvaluateAsync<string>("""
            () => phaseSummary({phases:['Read','Decide'],phaseStartedMs:[5120,120]})
            """));
        var prices = await page.EvaluateAsync<string[]>("""
          () => {
            const job=allJobs().find(e=>e.job.steps?.length).job
            const host=document.createElement('div')
            const base={...job.steps[0],tool:'any'}
            host.innerHTML=runsTable({...job,steps:[
              {...base,costUsd:0,knownCostUsd:0},{...base,costUsd:null,credits:12,knownCostUsd:0.12},
              {...base,costUsd:null,knownCostUsd:null,credits:null,estimatedCostUsd:2},
              {...base,costUsd:null,knownCostUsd:null,credits:null,estimatedCostUsd:null,costNote:null}
            ]},900)
            return [...host.querySelectorAll('tr:not(.total) td:nth-last-child(2)')].map(e=>e.textContent)
          }
          """);
        Assert.Contains("$0.0000 reported",prices);
        Assert.Contains("$0.1200 calculated",prices);
        Assert.Contains("$2.0000 estimated",prices);
        Assert.Contains("Unknown",prices);
    }

    [Fact]
    public async Task HomeOnlyStartsOnExplicitChoiceAndActivityIncludesBoardConfiguration()
    {
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/agents?*", r => r.FulfillAsync(new() { Json = new {
            personal = new[] { new { name = "My laptop", clis = new[] { "local-tool" } } }, clis = new[] { "unavailable" } } }));
        await page.RouteAsync("**/api/workspaces", r => r.FulfillAsync(new() { Json = new[] {
            new { id = "demo-workspace", name = "Demo", activity = new[] { new { action = "Board published", target = "Visible", at = "2026-01-02" } } },
            new { id = "elsewhere", name = "Outside", activity = new[] { new { action = "Board published", target = "Hidden", at = "2026-01-02" } } }
        } }));
        string? submitted = null;
        await page.RouteAsync("**/api/workspace/run", r => {
            submitted = r.Request.PostData;
            return r.FulfillAsync(new() { Status = 202, Body = "042-sample" });
        });
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        var form = page.Locator("#composer");
        await Expect(form).ToBeVisibleAsync();
        await Expect(form.Locator("select[name=board]")).ToBeEnabledAsync();
        if (await form.Locator("select[name=board]").InputValueAsync() == "")
            await form.Locator("select[name=board]").SelectOptionAsync(new SelectOptionValue { Index = 1 });
        var cli = form.Locator("[name=tool]");
        await Expect(cli).ToBeVisibleAsync(new() { Timeout = 1800 });
        await Expect(cli).ToHaveValueAsync("");
        await Expect(cli).Not.ToContainTextAsync("unavailable");
        await cli.SelectOptionAsync("local-tool");
        await Expect(form.Locator("[data-start-help]")).ToContainTextAsync("My laptop", new() { Timeout = 1200 });
        await form.Locator("textarea").FillAsync("Assisted start");
        await form.Locator("[type=submit]").ClickAsync();
        await Expect(form).ToContainTextAsync("Start requested");
        await Expect(form.Locator("[data-start-help]")).Not.ToContainTextAsync("My laptop");
        Assert.Contains("\"tool\":\"local-tool\"", submitted);
        await Expect(cli).ToHaveValueAsync("");
        await page.Keyboard.PressAsync("Control+k");
        var query = page.Locator("#quick-query");
        await query.FillAsync("activity");
        await query.PressAsync("Enter");
        await query.FillAsync("configuration");
        await Expect(page.Locator("#quick-list")).ToContainTextAsync("Board configuration");
        await Expect(page.Locator("#quick-list")).ToContainTextAsync("Visible");
        await Expect(page.Locator("#quick-list")).Not.ToContainTextAsync("Hidden");
        await BrowserLayout.CheckAsync(page, "Direct start");
    }

    [Fact]
    public async Task HomeExplainsMissingToolsAndIgnoresSupersededDiscovery()
    {
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/agents?*", r => r.FulfillAsync(new() { Json = new { personal = Array.Empty<object>() } }));
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        var form = page.Locator("#composer");
        var board = form.Locator("[name=board]");
        await Expect(board).ToBeEnabledAsync();
        if (await board.InputValueAsync() == "")
            await board.SelectOptionAsync(new SelectOptionValue { Index = 1 });
        var hint = form.Locator("[data-start-help]");
        await Expect(hint).ToContainTextAsync("No personal CLI", new() { Timeout = 1500 });
        await Expect(form.Locator("[type=submit]")).ToBeEnabledAsync();
        await Expect(hint.Locator("a")).ToHaveAttributeAsync("href", "/?workspace=demo-workspace#view-health", new() { Timeout = 1200 });
        await BrowserLayout.CheckAsync(page, "Manual takeover");
        var actual = await page.EvaluateAsync<string[]>("""
          async () => {
            const original=window.fetch, source={id:'a',teamId:'same'}
            try {
              let finish
              window.fetch=()=>new Promise(resolve=>finish=resolve)
              const stale=startChoices(source), late=finish
              const latest=startChoices(source)
              finish(Response.json({personal:[{clis:['current']}]}))
              await latest
              late(Response.json({personal:[{clis:['old']}]}))
              await stale
              return [...document.querySelector('#composer').elements.tool.options].map(o=>o.value)
            } finally {window.fetch=original}
          }
          """);
        Assert.Equal(["", "current"], actual);
        await page.UnrouteAsync("**/api/agents?*");
        await page.RouteAsync("**/api/agents?*", r => r.FulfillAsync(new() { Status = 403 }));
        await page.EvaluateAsync("() => startChoices({id:'a',teamId:'same'})");
        await Expect(hint).ToContainTextAsync("Could not check");
        await Expect(form.Locator("[name=tool]")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task HealthComparesStartsByToolWithoutAssumingCacheHits()
    {
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/runners?workspace=*", r => r.FulfillAsync(new() { Json = new {
            runners = new[] { new { name = "studio", online = true, active = 0, capacity = 1, clis = new[] { "sample-cli" } } }
        } }));
        await page.GotoAsync("/?workspace=demo-workspace#view-health");
        await Expect(page.Locator(".factory-health")).ToBeVisibleAsync();
        await page.EvaluateAsync("""
          () => {
            const sample = {id:'timing',stage:'done',ended:'2026-01-03'}
            repoSources()[0].jobs.push({job:sample})
            sample.steps = [
              {tool:'tool',firstActivityMs:1},{tool:'sample-cli',firstActivityMs:2800},
              {tool:'another-cli',firstActivityMs:77777},{tool:'sample-cli',firstActivityMs:200},
              {tool:'sample-cli',firstActivityMs:-1},{tool:'sample-cli',started:'2026-01-02',connectionFailed:true,requestedModel:'test-model',modelSource:'member'} ]
            document.querySelector('#monitor-body').replaceChildren()
            FactoryRunners.render(true)
          }
          """);
        var tools = page.Locator(".factory-health article");
        await Expect(tools).ToHaveCountAsync(1);
        await tools.Locator("summary").ClickAsync();
        var report = await tools.InnerTextAsync();
        Assert.Contains("2800 ms", report);
        Assert.Contains("200 ms", report);
        Assert.DoesNotContain("77777", report);
        Assert.Contains("Latest attempt failed to connect", report);
        Assert.Contains("Requested test-model", report);
        Assert.DoesNotContain("another-cli", report);
        Assert.Contains("member", report);
        await BrowserLayout.CheckAsync(page, "Health timings");
    }

    [Fact]
    public async Task ArchiveWindowNeverHidesActiveOrReopenedCards()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-row").First).ToBeVisibleAsync();
        Assert.True(await page.EvaluateAsync<bool>("""
            () => {
              const old=new Date(now()-100*86400000).toISOString()
              localStorage.setItem(historyKey(),'90')
              const entry=allJobs().find(e=>e.job.ended)
              const html=jobsPage([{...entry,job:{...entry.job,stage:'done',ended:old,title:'An old result'}}])
              const stored=document.createElement('div')
              stored.innerHTML=html
              if(!stored.querySelector('[data-archive]')?.textContent.includes('An old result')) return false
              return archived({ended:old,stage:'done'},90) && !archived({ended:old,stage:'failed'},90)
                && !archived({stage:'count',created:old},90) && !archived({ended:old,stage:'done'},0)
            }
            """));
    }

    [Fact]
    public async Task EmptyWorkspaceOffersBoardSetupAndExecutionChecks()
    {
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/workspaces", r => r.FulfillAsync(new() { Json = new[] {
            new {id="empty-space",name="Empty space",boards=Array.Empty<string>(),repositories=Array.Empty<string>()}
        } }));
        await page.GotoAsync("/");
        var row = page.Locator("[data-workspace=empty-space]");
        await Expect(row).ToBeVisibleAsync();
        await Expect(row.Locator(".ws-shortcuts a[href$='#view-workspaces']")).ToContainTextAsync("Set up",new() { Timeout=1200 });
        await Expect(row.Locator("a[href$='#view-health']")).ToHaveAttributeAsync("href","/?workspace=empty-space#view-health");
        await Expect(row.Locator(".ws-remove")).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page,"First board");
    }

    [Fact]
    public async Task WorkspaceHomeOffersSharedInboxAndActivity()
    {
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/");
        await Expect(page.Locator(".ws-shortcuts").First).ToBeVisibleAsync();
        await Expect(page.Locator("#monitor-title")).ToHaveTextAsync("Workspaces", new() { Timeout = 1500 });
        await Expect(page.Locator("#composer")).ToBeHiddenAsync();
        await Expect(page.Locator("[data-ws-new]")).ToBeVisibleAsync();
        await page.Locator("[data-workspace=demo-workspace] .ws-open").ClickAsync();
        await Expect(page.Locator("#monitor-title")).ToHaveTextAsync("Home");
        await Expect(page.Locator("#job-request")).ToBeVisibleAsync();
        await Expect(page.Locator("#composer select[name=board]")).ToBeVisibleAsync();
        await Expect(page.Locator("#composer select[name=board]")).ToBeEnabledAsync();
        var options = page.Locator("#job-options");
        await Expect(page.Locator("#job-auto")).ToBeHiddenAsync();
        await options.ClickAsync();
        await Expect(page.Locator("#job-auto")).ToBeVisibleAsync();
        await options.ClickAsync();
        await page.GotoAsync("/");
        await page.Locator("[data-home-inbox]").ClickAsync(new() { Timeout = 2500 });
        await Expect(page.Locator("#quick-title")).ToHaveTextAsync("Inbox");
        await page.Keyboard.PressAsync("Escape");
        await page.Keyboard.PressAsync("Meta+k");
        await Expect(page.Locator("#quick-list")).ToContainTextAsync("Activity");
        var board = await page.EvaluateAsync<string[]>("""
            () => {const b=data.repos.find(r=>r.workspaceId && r.teamId)
              return [b.workspaceName,b.workspaceId,b.teamId]}
            """);
        var query=page.Locator("#quick-query");
        await query.FillAsync(board[0]);
        await Expect(page.Locator("#quick-list .quick-group")).ToContainTextAsync(["Boards"], new() {Timeout=1200});
        await query.PressAsync("Enter");
        await Expect(page).ToHaveURLAsync(new Regex("workspace="+Regex.Escape(board[2])+"#view-boards"),new() { Timeout=2500 });
        await Expect(page.Locator("#workspace")).ToHaveValueAsync(board[1]);
        await page.Locator("#factory-rail [data-monitor=boards]").EvaluateAsync("el=>el.click()");
        await Expect(page.Locator("#workspace")).ToHaveValueAsync("");
    }

    [Fact]
    public async Task TimeToFirstAgentOmitsReversedClocksAndDoesNotCountToolSteps()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-list").First).ToBeVisibleAsync();
        var metric = await page.EvaluateAsync<string>("""
            () => {
              const row = allJobs().find(r=>r.job.ended)
              const sample = seconds => ({...row,job:{...row.job,created:'2026-01-01T00:00:10Z',
                steps:[{tool:'tool',started:'2026-01-01T00:00:11Z'},
                  {tool:'one',started:'2026-01-01T00:00:'+seconds+'Z'}]}})
              const el=document.createElement('div')
              el.innerHTML = Quality.page([sample('41'),sample('04')])
              return [...el.querySelectorAll('.metric')].find(t=>t.textContent.includes('Time to first agent'))?.textContent || ''
            }
            """);
        Assert.Contains("31s", metric);
    }

    [Fact]
    public async Task PriceSimulationOnlyUsesCompleteUnpricedSingleModelAttempts()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-list").First).ToBeVisibleAsync();
        var text = await page.EvaluateAsync<string>("""
            () => {
              const run = {tool:'one',models:['x'],tokensReported:true,inputTokens:1000000,outputTokens:500000,
                cacheReadTokens:200000,cacheWriteTokens:100000,durationMs:1800000}
              const runs = [run,...[{tool:'two'},{models:['x','y']},{costUsd:0},{tokensReported:false},{estimatedCostUsd:5}]
                .map(p=>({...run,...p}))]
              return priceScenario(runs,'one','x',[2,10,1,3],4)
            }
            """);
        Assert.Contains("$7.5000", text);
        Assert.Contains("1 of 4", text);
        Assert.Contains("$8.0000", text);
        var extra = await page.EvaluateAsync<string>("""
            () => priceScenario([{tool:'one',models:['x'],tokensReported:false,durationMs:null}],
                'one','x',[2,10,1,3],4,{hours:2,rate:3,searches:10,perThousand:5})
            """);
        Assert.Contains("$6.0000 reserved infrastructure", extra);
        Assert.Contains("$0.0500 searches", extra);
        Assert.Contains("0 of 1", extra);
        await page.EvaluateAsync("""
            () => document.body.insertAdjacentHTML('beforeend',spendingDetail([],[
              {tool:'one',models:['x'],tokensReported:true,inputTokens:1000000,outputTokens:500000,
               cacheReadTokens:200000,cacheWriteTokens:100000,durationMs:1800000}]))
            """);
        await page.Locator("[data-scenario]").Last.ClickAsync();
        var dialog = page.Locator("dialog.price-scenario");
        var fields = await dialog.Locator("input").AllAsync();
        int n = 0;
        foreach (var value in new[] { "2", "10", "1", "3", "4" }) await fields[n++].FillAsync(value);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Estimate" }).ClickAsync();
        await Expect(dialog.Locator("output")).ToContainTextAsync("$7.5000");
        await dialog.Locator("summary").ClickAsync();
        await dialog.Locator("[name=hours]").FillAsync("2");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Estimate" }).ClickAsync();
        await Expect(dialog.Locator("output")).ToContainTextAsync("both quantity and rate");
        await dialog.Locator("[name=rate]").FillAsync("0");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Estimate" }).ClickAsync();
        await Expect(dialog.Locator("output")).ToContainTextAsync("$0.0000 reserved infrastructure");
        await fields[0].FillAsync("0");
        await Expect(dialog.Locator("output")).ToBeEmptyAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToHaveCountAsync(0);
    }

    [Theory]
    [InlineData(390, "Jobs")]
    [InlineData(1440, "Boards")]
    public async Task WorkspaceShortcutsUseTheLabelColourAndOpenTheirDestination(int width, string destination)
    {
        await using var context = await browser.NewContextAsync(width, dark: width > 400);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/");
        var shortcut = page.Locator(".ws-shortcuts").GetByRole(AriaRole.Link, new() { Name = destination, Exact = true }).First;
        var icon = shortcut.Locator("svg[aria-hidden=true]");
        await Expect(icon).ToBeInViewportAsync();
        Assert.True(await shortcut.EvaluateAsync<bool>("""
            link => {
                const color = getComputedStyle(link).color
                const shapes = [...link.querySelectorAll('svg *')].filter(s => s instanceof SVGGeometryElement)
                return shapes.length > 0 && shapes.every(shape => {
                    const {fill, stroke} = getComputedStyle(shape)
                    return [fill, stroke].includes(color) && [fill, stroke].every(p => p === 'none' || p === color)
                })
            }
            """));
        await icon.ClickAsync();
        var menu = page.Locator("#factory-rail").GetByRole(AriaRole.Link, new() { Name = destination, Exact = true });
        await Expect(menu.Locator("svg")).ToBeVisibleAsync();
        await Expect(page).ToHaveURLAsync(new Regex("#view-" + destination.ToLowerInvariant() + "$"));
    }

    [Theory]
    [InlineData("[data-edit-board]", "#be-canvas .lane")]
    [InlineData("[data-monitor=skills]", ".lib-item")]
    [InlineData("[data-monitor=memory]", ".lib-browser")]
    public async Task LateSettingsResponseCannotReplaceTheNextView(string destination, string expected)
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");
        await Expect(page.Locator("[data-edit-board]")).ToBeVisibleAsync();

        // Hold a real settings refresh across navigation, regardless of board polling cadence.
        await page.EvaluateAsync("""
            async () => {
                const read = workspaceList, list = await read()
                const gate = Promise.withResolvers()
                workspaceList = () => gate.promise
                const refresh = renderWorkspaces()
                window.finishRefresh = async () => {
                    workspaceList = read
                    gate.resolve(list)
                    await refresh
                }
            }
            """);
        await page.Locator(destination).ClickAsync();
        await Expect(page.Locator(expected).First).ToBeVisibleAsync();
        Assert.True(await page.EvaluateAsync<bool>("async selector => { await finishRefresh(); return !!document.querySelector(selector) }", expected));
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task EditorCanRemoveAnInstructionFromADraftAndDiscardTheRemoval()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-editor?board=dark-factory");
        var file = page.Locator("#be-form label").Filter(new() { HasText = "Board instructions" }).Locator("select");
        var remove = page.GetByRole(AriaRole.Button, new() { Name = "Delete instruction file" });
        await Expect(file).ToHaveValueAsync("./instructions.md");
        await file.SelectOptionAsync("+new");
        await remove.ClickAsync();
        await page.GetByRole(AriaRole.Alertdialog).GetByText("Keep file").ClickAsync();
        await Expect(file).ToHaveValueAsync("./instructions/board-instructions.md");
        await Expect(page.Locator("#be-status")).ToContainTextAsync("Draft saved");
        var discard = page.Locator("[data-be=discard]");
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.RouteAsync("**/api/board-editor/save", async route =>
        {
            var response = await route.FetchAsync();
            saving.SetResult();
            await release.Task;
            await route.FulfillAsync(new() { Response = response });
        });
        try
        {
            await remove.ClickAsync();
            await LiveChecks.ConfirmDialogAsync(page);
            await Expect(file).ToHaveValueAsync("");
            await Expect(remove).ToHaveCountAsync(0);
            await saving.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            await Expect(discard).ToBeVisibleAsync();
            await Expect(discard).ToBeDisabledAsync();
        }
        finally { release.SetResult(); }
        await discard.ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(file).ToHaveValueAsync("./instructions.md");
    }

    [Fact]
    public async Task CardDeletionRejectsStaleConfirmationAndPreservesItsFilesAndNumber()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var id = workspace.Source.Id;
        var created = await workspace.StartAsync(id, "Pick pears", tool: null, model: null);
        Assert.Equal(HttpStatusCode.Accepted, created.Status);
        var card = Assert.Single((await workspace.BoardAsync(workspace.Source.WorkspaceId)).Jobs).Job;
        var stale = await workspace.PostAsync("/api/workspace/delete-card",
            new { workspace = id, job = card.Id, name = card.Id, updated = card.Updated.AddMinutes(-1) });
        Assert.Equal(HttpStatusCode.Conflict, stale.Status);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-jobs");
        await page.Locator(".job-row .monitor-open-job").ClickAsync();
        await page.Locator("#board .card .open-btn").ClickAsync();
        var button = page.Locator("[data-delete-card]");
        await button.ClickAsync();
        var dialog = page.GetByRole(AriaRole.Alertdialog);
        await dialog.GetByText("Keep card").ClickAsync();
        await button.ClickAsync();
        await dialog.GetByRole(AriaRole.Textbox).FillAsync(card.Id);
        await dialog.GetByText("Delete card", new() { Exact = true }).ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(page.Locator("#board .card")).ToHaveCountAsync(0);
        Assert.Empty((await workspace.BoardAsync(workspace.Source.WorkspaceId)).Jobs);
        Assert.Contains(Directory.EnumerateFiles(Path.Combine(workspace.Home, "cards"), "feature.md", SearchOption.AllDirectories),
            path => File.ReadAllText(path) == "Pick pears");
        var next = await workspace.StartAsync(id, "Pick pears", tool: null, model: null);
        Assert.Equal(HttpStatusCode.Accepted, next.Status);
        Assert.NotEqual(created.Text, next.Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("bug-factory")]
    [InlineData("ux-factory")]
    [InlineData("github-factory")]
    public async Task BoardDeletionRequiresThePublishedNameAndPreservesTheNeighbour(string? templateId)
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        const string id = "demo-workspace/orchard";
        const string name = "Spring harvest";
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        if (templateId == null)
        {
            var creation = await workspace.PostAsync("/api/board-editor/create", new
            {
                repository = workspace.Source.RepositoryId, id = "orchard", name, template = false
            });
            Assert.Equal(HttpStatusCode.OK, creation.Status);
        }
        else
        {
            await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-editor");
            await page.Locator("[data-be=new]").ClickAsync();
            var form = page.Locator("dialog[open]");
            await form.Locator("[name=name]").FillAsync(name);
            await form.Locator("[name=id]").FillAsync("orchard");
            if (templateId == "github-factory")
            {
                await page.SetViewportSizeAsync(390, 844);
                Assert.Contains("GitHub Factory", await form.InnerTextAsync());
                Assert.Contains("personal runner", await form.InnerTextAsync());
                Assert.True(await form.EvaluateAsync<bool>("el => el.scrollWidth <= el.clientWidth"));
            }
            await form.Locator($"[name=from][value='{templateId}']").CheckAsync();
            await form.Locator("[type=submit]").ClickAsync();
            await Expect(page.Locator("#be-form h2")).ToContainTextAsync(name);
            var expected = templateId switch
            {
                "bug-factory" => "diagnose",
                "github-factory" => "pr",
                _ => "present"
            };
            await Expect(page.Locator($"#be-canvas [data-sel='step:{expected}']").First).ToBeAttachedAsync();
        }
        var folder = workspace.Folder("orchard");
        Assert.Equal(HttpStatusCode.Conflict, (await workspace.PostAsync("/api/board-editor/delete", new { id, name = "orchard" })).Status);
        Assert.True(File.Exists(Path.Combine(folder, "board.yaml")));
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");
        await page.Locator($"[data-edit-board='{id}']").ClickAsync();
        await page.Locator("[data-be=delete]").ClickAsync();
        var dialog = page.GetByRole(AriaRole.Alertdialog);
        await Expect(dialog).ToContainTextAsync(name);
        await dialog.GetByText("Keep board").ClickAsync();
        await page.Locator("[data-monitor=workspaces]").ClickAsync();
        await page.SetViewportSizeAsync(390, 844);
        await page.Locator($"[data-delete-board='{id}']").ClickAsync();
        var input = dialog.GetByRole(AriaRole.Textbox);
        var confirm = dialog.GetByRole(AriaRole.Button, new() { Name = "Delete board" });
        await input.FillAsync("orchard");
        await Expect(confirm).ToBeDisabledAsync();
        await input.FillAsync(name);
        await confirm.ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-edit-board]")).ToHaveCountAsync(1);
        await Expect(page.Locator("[data-edit-board]")).ToHaveAttributeAsync("data-edit-board", workspace.Source.Id);
        Assert.False(Directory.Exists(folder));
        await page.ReloadAsync();
        await Expect(page.Locator("[data-edit-board]")).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task WorkspaceCanRemoveABrokenBoardByItsDisplayedKey()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        const string id = "demo-workspace/orchard";
        const string name = "Spring harvest";
        var creation = await workspace.PostAsync("/api/board-editor/create", new
        {
            repository = workspace.Source.RepositoryId, id = "orchard", name, template = false
        });
        Assert.Equal(HttpStatusCode.OK, creation.Status);
        var folder = workspace.Folder("orchard");
        File.WriteAllText(Path.Combine(folder, "board.yaml"), "[");
        Assert.Equal(HttpStatusCode.Conflict, (await workspace.PostAsync("/api/board-editor/delete", new { id, name })).Status);
        await using var context = await browser.NewContextAsync(width: 390);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-workspaces");
        var remove = page.GetByRole(AriaRole.Button, new() { Name = "Delete board orchard", Exact = true });
        await remove.ClickAsync();
        var dialog = page.GetByRole(AriaRole.Alertdialog);
        await dialog.GetByText("Keep board").ClickAsync();
        Assert.True(Directory.Exists(folder));
        await remove.ClickAsync();
        var input = dialog.GetByRole(AriaRole.Textbox);
        var confirm = dialog.GetByRole(AriaRole.Button, new() { Name = "Delete board" });
        await input.FillAsync(name);
        await Expect(confirm).ToBeDisabledAsync();
        await input.FillAsync("orchard");
        await confirm.ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-edit-board]")).ToHaveCountAsync(1);
        await Expect(page.Locator("[data-edit-board]")).ToHaveAttributeAsync("data-edit-board", workspace.Source.Id);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task WorkspaceListRequiresTheCurrentExactNameBeforeDeletingOnlyThatWorkspace()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        const string name = "Tea & Coffee";
        var creation = await workspace.PostAsync("/api/workspaces/create", new { name, empty = true });
        Assert.Equal(HttpStatusCode.OK, creation.Status);
        using var created = System.Text.Json.JsonDocument.Parse(creation.Text);
        var id = created.RootElement.GetProperty("id").GetString();
        var delete = $"/api/workspaces/{id}/delete";
        Assert.Equal(HttpStatusCode.BadRequest, (await workspace.PostAsync(delete, new { })).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await workspace.PostAsync(delete, new { name = "tea & coffee" })).Status);

        await using var context = await browser.NewContextAsync(width: 390);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/");
        var row = page.Locator($"[data-workspace='{id}']");
        var button = row.GetByRole(AriaRole.Button, new() { Name = "Delete workspace " + name });
        await button.ClickAsync();
        var dialog = page.GetByRole(AriaRole.Alertdialog);
        var input = dialog.GetByRole(AriaRole.Textbox);
        var confirm = dialog.GetByRole(AriaRole.Button, new() { Name = "Delete workspace" });
        await Expect(input).ToBeFocusedAsync();
        await Expect(confirm).ToBeDisabledAsync();
        await input.FillAsync(name);
        await Expect(confirm).ToBeEnabledAsync();
        await input.FillAsync(name + " ");
        await Expect(confirm).ToBeDisabledAsync();
        await input.PressAsync("Enter");
        await Expect(dialog).ToBeVisibleAsync();
        await input.PressAsync("Escape");
        await Expect(row).ToBeVisibleAsync();
        await button.ClickAsync();
        await Expect(input).ToHaveValueAsync("");
        await input.FillAsync(name);
        var rename = await workspace.PostAsync("/api/workspaces/rename", new { workspace = id, name = "Bakery" });
        Assert.Equal(HttpStatusCode.OK, rename.Status);
        await confirm.ClickAsync();
        await Expect(dialog.GetByRole(AriaRole.Alert)).ToContainTextAsync("does not match");
        await dialog.GetByText("Keep workspace").ClickAsync();
        await page.ReloadAsync();
        await row.Locator("[data-ws-delete]").ClickAsync();
        await input.FillAsync("Bakery");
        await confirm.ClickAsync();
        await Expect(row).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-workspace=demo-workspace]")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task SameBoardKeyInTwoWorkspacesKeepsJobsAndSettingsSeparate()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var created = await workspace.PostAsync("/api/workspaces/create", new { name = "Review team" });
        Assert.Equal(HttpStatusCode.OK, created.Status);
        const string reviewBoard = "review-team/dark-factory";
        foreach (var (board, request) in new[] { (workspace.Source.Id, "Original task"), (reviewBoard, "Review task") })
        {
            var result = await workspace.PostAsync("/api/workspace/run", new { workspace = board, request });
            Assert.Equal(HttpStatusCode.Accepted, result.Status);
        }

        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.AddInitScriptAsync("localStorage.setItem('factory.repo','team:demo-workspace')");
        await page.GotoAsync(workspace.Url + "/");
        await Expect(page.Locator(".ws-summary")).ToHaveCountAsync(2);
        await Expect(page.Locator("[data-workspace=review-team] .ws-counts")).ToContainTextAsync("1 needs you");
        await BrowserLayout.CheckAsync(page, "workspace index", allSizes: true);
        await page.RouteAsync("**/api/workspaces/move", route => route.FulfillAsync(new() { Status = 409, Body = "Order changed" }));
        var first = page.Locator(".ws-summary").First;
        var workspaceId = await first.GetAttributeAsync("data-workspace");
        await first.Locator(".ws-open").PressAsync("Alt+ArrowDown");
        await Expect(first.Locator("[role=status]")).ToContainTextAsync("Order changed");
        Assert.Equal(workspaceId, await first.GetAttributeAsync("data-workspace"));
        await Expect(first.Locator(".ws-open")).ToBeFocusedAsync();
        await page.Locator("[data-workspace=review-team] .ws-open").ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex(@"\?workspace=review-team#view-overview$"));
        await page.Locator("#factory-rail [data-monitor=jobs]").ClickAsync();
        await Expect(page.Locator("#repo")).ToHaveCountAsync(0);
        await Expect(page.Locator(".job-row")).ToHaveCountAsync(1);
        await Expect(page.Locator(".job-row")).ToContainTextAsync("Review task");
        await Expect(page.Locator("#composer select[name=board]")).ToHaveValueAsync(reviewBoard);
        await Expect(page.Locator("#job-destination")).ToContainTextAsync("Review team");
        await Expect(page.Locator("#job-destination")).ToContainTextAsync("Intake");
        await Expect(page.Locator("#composer [name=repository]")).ToContainTextAsync("Chosen in your CLI");
        await Expect(page.Locator("#rail-slide")).ToHaveAttributeAsync("aria-expanded", "true");
        await page.Locator("#rail-slide").ClickAsync();
        await Expect(page.Locator("#rail-slide")).ToHaveAttributeAsync("aria-expanded", "false");
        await page.Locator("#rail-slide").ClickAsync();
        await Expect(page.Locator("#rail-slide")).ToHaveAttributeAsync("aria-expanded", "true");
        await page.Locator("[data-monitor=boards]").ClickAsync();
        await Expect(page.Locator("#board .card")).ToHaveCountAsync(1);
        await Expect(page.Locator("#board .card")).ToHaveAttributeAsync("data-repo", reviewBoard);
        await page.Locator("[data-monitor=insights]").ClickAsync();
        var map = await page.RunAndWaitForResponseAsync(
            () => page.Locator("[data-insights-tab=signals]").ClickAsync(),
            response => new Uri(response.Url).AbsolutePath == "/guide/map");
        Assert.True(map.Ok);
        Assert.Equal(reviewBoard, System.Web.HttpUtility.ParseQueryString(new Uri(map.Url).Query)["id"]);
        await Expect(page.Locator("#workspace")).ToBeHiddenAsync();
        await Expect(page.Locator("#monitor-body select")).ToHaveCountAsync(0);
        await Expect(page.Locator(".signal-stage ul")).ToHaveCountAsync(1);
        await page.Locator(".rail-foot [data-settings]").ClickAsync();
        await Expect(page.Locator("[data-edit-board]")).ToHaveAttributeAsync("data-edit-board", reviewBoard);
        await Expect(page.Locator("#monitor-body")).Not.ToContainTextAsync("Smoke repository");
        await page.Locator("[data-edit-board]").ClickAsync();
        await Expect(page.Locator("#be-canvas .lane").First).ToBeVisibleAsync();
        await Expect(page.Locator(".be-board-list")).ToBeHiddenAsync();
        await Expect(page.Locator("[data-open-board]")).ToHaveAttributeAsync("data-open-board", reviewBoard);
        await page.Locator(".rail-foot .guide-link").ClickAsync();
        await Expect(page.Locator("button[data-board='review-team/dark-factory']")).ToHaveCountAsync(1);
        await Expect(page.Locator("button[data-board='demo-workspace/dark-factory']")).ToHaveCountAsync(0);
        await page.Locator(".dashboard-link").ClickAsync();
        await Expect(page.Locator("#workspace-name")).ToHaveTextAsync("Review team");
        await page.Locator(".workspace-path a").ClickAsync();
        await page.Locator("[data-workspace=demo-workspace] .ws-open").ClickAsync();
        await page.ReloadAsync();
        await Expect(page.Locator("#monitor-title")).ToHaveTextAsync("Home");
        await page.Locator("#factory-rail [data-monitor=jobs]").ClickAsync();
        await Expect(page.Locator(".job-row")).ToHaveCountAsync(1);
        await Expect(page.Locator(".job-row")).ToContainTextAsync("Original task");
        await Expect(page.Locator("#composer select[name=board]")).ToHaveValueAsync(workspace.Source.Id);
        await Expect(page.Locator("#rail-slide")).ToHaveAttributeAsync("aria-expanded", "true");
        await page.Locator("#rail-slide").ClickAsync();
        await Expect(page.Locator("#rail-slide")).ToHaveAttributeAsync("aria-expanded", "false");
        await page.GotoAsync(workspace.Url + "/?workspace=missing#view-jobs");
        await Expect(page.Locator(".ws-summary")).ToHaveCountAsync(2);
        await Expect(page.Locator(".job-row")).ToHaveCountAsync(0);
    }
}
