using System.Text.Json;

namespace Kugg.Browser.Tests;

// The same-origin iframe keeps the synthetic board data independent of the dashboard's globals.
internal sealed class ParityFixture(IPage page, bool reduced)
{
    public async Task RunAsync(string url)
    {
        const string route = "**/dashboard-test-fixture";
        await page.RouteAsync(route, handler => handler.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = """<!doctype html><meta charset="utf-8"><iframe title="Dashboard under test" style="width:100%;height:70vh" src="/demo#view-boards"></iframe>"""
        }));
        try
        {
            await page.GotoAsync(url.TrimEnd('/') + "/dashboard-test-fixture");
            await WaitAsync("document.querySelector('iframe').contentWindow.eval('typeof firstPoll') !== 'undefined'", "demo first poll");
            await page.EvaluateAsync("document.querySelector('iframe').contentWindow.eval('firstPoll.then(() => clearTimeout(pollTimer))')");
            await DefineAsync("""
            const page = document.querySelector("iframe").contentWindow, doc = page.document
            const board = page.eval('data'), repo = {...board.repos[0]}
            board.repos = [repo]
            const entry = repo.jobs.find(e => e.job.stage === 'review')
            // Exercise a custom parallel panel using the archived five-member review.
            const archived = repo.jobs.find(e => e.job.id === '008-acceptance-coverage').job
            entry.job.steps = structuredClone(archived.steps)
            entry.job.workflow = {...archived.workflow, pausedAt:null, activities:{acceptance:'PASS',security:'PASS',code:'pending',test:'PASS',observability:'PASS'}}
            entry.job.running = {code:entry.job.updated}
            for (const run of entry.job.steps.filter(s => s.workspaceRun.stepId === 'review')) {
              const running = run.step === 'code'
              Object.assign(run, {status:running?'running':'done', outcome:running?null:'PASS', ended:running?null:run.ended})
            }
            const fresh = JSON.parse(JSON.stringify(entry)), building = JSON.parse(JSON.stringify(repo.jobs.find(e => e.job.stage === 'build')))
            building.job.workflow.activities.commit = 'pending'
            repo.jobs = [entry]
            const job = entry.job, flow = job.workflow
            job.running = {code:job.updated}
            entry.live = true
            const [claude, copilot, codex, ...others] = job.steps.filter(s => s.tool !== 'tool')
            for (const s of others) Object.assign(s, {costUsd:null, credits:null})
            Object.assign(claude, {tool:'claude', costUsd:0.42})
            Object.assign(copilot, {tool:'copilot', costUsd:null, credits:8, knownCostUsd:0.08})
            Object.assign(codex, {tool:'codex', costUsd:null, costNote:'codex reports tokens only'})
            const columns = [
                ['Intake', ['intake']], ['Spec', ['spec']], ['Build & test', ['build', 'gate']],
                ['Review', ['review']], ['Approve', ['approve', 'merge']],
                ['Needs you', [], ['needs-human', 'failed', 'stopped']], ['Done', [], ['merged', 'rejected', 'done']]
              ]
            repo.columns = columns.map(([name, steps, states = []]) => ({
                name, steps, states, compact:name === 'Intake', description:'Defined in YAML: ' + name, emptyText:'Empty ' + name,
                color:name === 'Needs you' ? 'var(--attn)' : 'var(--accent)', highlight:name === 'Needs you'
              }))
            repo.stepDefinitions = Object.fromEntries(repo.columns.flatMap(c => c.steps).map(id =>
                [id, {name:id, agents:[]}]))
            repo.start = 'intake'
            job.events = ['spec', 'build', 'gate', 'review'].map(id => ({at:job.updated, text:'Entered ' + id}))
            const transition = doc.startViewTransition.bind(doc)
            let active
            doc.startViewTransition = cb => (active = transition(cb))
            async function draw() {
                active = null
                page.render()
                if (active) await active.finished
              }
            """);
            await BoardAppearanceAsync();
            await CheckCardProgressAsync();
            await CheckVisitHistoryAndOrderAsync();
            await CheckBoardAndRepositoryFiltersAsync();
            await CheckCustomBoardAndTraceAsync();
            await CheckOwnerDecisionAsync();
        }
        finally
        {
            await page.UnrouteAsync(route);
        }
    }

    private Task DefineAsync(string script) => page.AddScriptTagAsync(new() { Content = script });

    private Task WaitAsync(string expression, string label) => ParityChecks.WaitAsync(page, expression, label);

    private async Task CheckAsync(string expression, object? expected, string label)
    {
        var actual = await page.EvaluateAsync<JsonElement>(expression);
        var wanted = JsonSerializer.SerializeToElement(expected);
        Assert.True(JsonElement.DeepEquals(wanted, actual), $"{label}. Expected {wanted.GetRawText()}, got {actual.GetRawText()}.");
    }

    private async Task CheckHeightAsync(bool empty)
    {
        await CheckAsync("doc.querySelector('#alert').hidden", empty, "attention banner visibility");
        var height = await page.EvaluateAsync<int>("doc.documentElement.clientHeight");
        await CheckAsync("doc.querySelector('.board-foot') === null", true, "actions belong to cards");
        await CheckAsync("Math.round(doc.getElementById('board').getBoundingClientRect().bottom)", height,
            "columns reach the viewport bottom without a gap");
        if (await page.EvaluateAsync<bool>("page.getComputedStyle(doc.getElementById('activity')).display !== 'none'"))
            await CheckAsync("Math.round(doc.getElementById('activity').getBoundingClientRect().bottom)", height, "activity reaches the viewport bottom");
    }

    private async Task BoardAppearanceAsync()
    {
        await DefineAsync("repo.jobs = []");
        await page.EvaluateAsync("draw()");
        await CheckHeightAsync(true);
        await DefineAsync("""
        const closedEntry = decision => ({live:false, job:{...job, id:decision, decision, stage:'rejected',
          workflow:{...flow, stepName:null}, ended:job.updated, actions:[]}})
        const checking = {...entry, job:{...job, id:'checking', stage:'gate',
          steps:job.steps.filter(s => ['build','gate'].includes(s.workspaceRun?.stepId) && s.workspaceRun.visit <= 4)}}
        repo.jobs = [entry, checking, {...fresh, job:{...fresh.job, id:'reviewing'}}, closedEntry('rejected'), closedEntry('cancelled')]
        job.stage = 'needs-human'
        job.workflow = {...flow, pausedAt:'review'}
        """);
        await page.EvaluateAsync("draw()");
        await CheckHeightAsync(false);
        await CheckAsync("""doc.querySelector('.lane[aria-label="Needs you"] .card.asks')?.dataset.job""", await page.EvaluateAsync<JsonElement>("job.id"), "a question appears in the configured waiting column");
        await CheckAsync("doc.querySelector('.card.asks .c-path')", null, "a state-only column has no step icons");
        await DefineAsync("""
        const rejectedCard = doc.querySelector('.card[data-job="rejected"]'), cancelledCard = doc.querySelector('.card[data-job="cancelled"]')
        const styleOf = el => page.getComputedStyle(el)
        """);
        await CheckAsync("cancelledCard.querySelector('.c-end').textContent.includes('cancelled')", true, "missing step name keeps the cancellation label");
        const string amber = "rgb(240, 179, 74)", red = "rgb(255, 144, 144)", sage = "rgb(142, 185, 163)";
        const string lane = "doc.querySelector('.lane.emphasis.attention')";
        await CheckAsync($"page.getComputedStyle({lane}.querySelector('h2')).color", amber, "Needs you heading");
        await CheckAsync($"page.getComputedStyle({lane}.querySelector('.count')).color", amber, "attention count");
        await CheckAsync("styleOf(doc.querySelector('.card.asks .c-state')).color", amber, "question uses the one warning colour");
        await CheckAsync("styleOf(doc.querySelector('.card.asks .person-mark')).backgroundColor === styleOf(doc.querySelector('.card:not(.asks) .person-mark')).backgroundColor",
            true, "initials stay neutral on a card that asks");
        await CheckAsync("styleOf(rejectedCard.querySelector('.c-state')).color", red, "rejected status");
        await CheckAsync("styleOf(rejectedCard).backgroundColor !== styleOf(cancelledCard).backgroundColor", true, "rejection has a distinct fill");
        await CheckAsync("styleOf(cancelledCard.querySelector('.c-state')).color === styleOf(cancelledCard.querySelector('.c-id')).color", true, "cancellation stays neutral");
        await CheckAsync("styleOf(doc.querySelector('.c-path .visit.ok')).color", sage, "completed step");
        await CheckAsync("styleOf(doc.querySelector('.c-crew .member.ok')).color", sage, "completed agent");
        await DefineAsync("""
        repo.jobs = [entry]
        job.stage = 'review'
        job.workflow = flow
        """);
        await page.EvaluateAsync("draw()");
        await DefineAsync("""
        const card = doc.querySelector('.lane[aria-label="Review"] .card')
        const anim = (selector, pseudo) => page.getComputedStyle(card.querySelector(selector), pseudo).animationName
        const animations = [anim('.c-path .visit.run'), anim('.c-crew .member.run')]
        """);
        await CheckAsync("animations", new[] { "none", "none" }, "running step and agent icons stay still");
        await DefineAsync("const cost = card.querySelector('.cost').textContent");
        await CheckAsync("cost", "$0.50", "card cost");
        await CheckAsync("doc.querySelector('#kpis .kpi:last-child b').textContent", await page.EvaluateAsync<JsonElement>("cost"), "board spend");
        await DefineAsync("""
        const runs = doc.createElement('div')
        runs.innerHTML = page.runsTable(job, 900)
        """);
        await CheckAsync("runs.querySelector('.total td:nth-last-child(2)').textContent", "$0.5000 + unknown", "Runs total includes only the two priced attempts");
        await DefineAsync("const prices = [...runs.querySelectorAll('tbody tr')].map(tr => tr.cells[tr.cells.length-2].textContent)");
        await CheckAsync("prices.slice(0, 3)", new object?[] { "$0.4200 reported", "$0.0800 calculated", "codex reports tokens only" }, "per-agent prices");
        await DefineAsync("""
        const name = page.getComputedStyle(card).viewTransitionName
        // Capture the short-lived counter highlights when the move reaches the DOM.
        // The 220 ms animation can finish before the transition's ready promise resolves.
        let highlightedCounts
        const counterObserver = new MutationObserver(() => {
          if (!doc.querySelector('.lane[aria-label="Approve"] .card.moved')) return
          highlightedCounts = [...doc.querySelectorAll('.lane .count.bump')].map(count =>
            count.closest('.lane').getAttribute('aria-label') + ': ' + count.textContent)
          counterObserver.disconnect()
        })
        counterObserver.observe(doc.getElementById('board'), {subtree:true, childList:true, attributes:true})
        job.stage = 'approve'
        active = null
        page.render()
        """);
        await CheckAsync("!!active", !reduced, "browser transition on a column change");
        await page.EvaluateAsync("active?.ready");
        await DefineAsync("""const moved = doc.querySelector('.lane[aria-label="Approve"] .card.moved')""");
        await CheckAsync("page.getComputedStyle(moved).viewTransitionName", await page.EvaluateAsync<JsonElement>("name"), "identity across lanes");
        await CheckAsync("page.getComputedStyle(moved).animationName", (reduced ? "none" : "arrived"), "arrival glow");
        await WaitAsync("highlightedCounts !== undefined", "counter highlights captured on the move");
        await CheckAsync("highlightedCounts", new[] { "Review: 0", "Approve: 1" }, "only the source and destination counters highlighted with their new values");
        await page.EvaluateAsync("active?.finished");
        await DefineAsync("""
        active = null
        job.title += '.'
        page.render()
        """);
        await CheckAsync("!!active", false, "ordinary polling update");
        await CheckAsync("""doc.querySelector('.lane[aria-label="Approve"] .card') === moved""", true, "the same card stays on the board after a report");
        await DefineAsync("""
        const intake = { ...entry, job:{...job, id:'009-new-request', stage:'intake', steps:[], workflow:{...flow, visit:1, stepName:'Intake', activities:{}}} }
        repo.jobs.push(intake)
        page.render()
        const intakeCard = () => doc.querySelector('.lane[aria-label="Intake"] .card')
        let addedName
        const effect = side => page.getComputedStyle(doc.documentElement, '::view-transition-' + side + '(' + addedName + ')').animationName
        const entryEffect = active?.ready.then(() => {
          addedName = page.getComputedStyle(intakeCard()).viewTransitionName
          return effect('new')
        })
        """);
        await CheckAsync("!!active", !reduced, "new card transition");
        await page.EvaluateAsync("active?.ready");
        await DefineAsync("const added = intakeCard()");
        await CheckAsync("added.querySelector('.c-path')", null, "compact intake card");
        await CheckAsync("added.querySelector('.cost')", null, "unreported cost");
        if (!reduced)
        {
            await CheckAsync("entryEffect", "card-in", "entry animation");
            await page.EvaluateAsync("active.finished");
        }
        await DefineAsync("""
        active = null
        repo.jobs.pop()
        page.render()
        const exitEffect = active?.ready.then(() => effect('old'))
        """);
        await CheckAsync("!!active", !reduced, "removed card transition");
        if (!reduced)
        {
            await CheckAsync("exitEffect", "card-out", "exit animation");
            await page.EvaluateAsync("active.finished");
        }
    }

    private async Task CheckCardProgressAsync()
    {
        await DefineAsync("repo.jobs = [fresh, building]");
        await page.EvaluateAsync("draw()");
        await DefineAsync("""
        const entrance = page.eval(`(() => {
          entering = true
          playEntrance()
          return $('board').getAnimations({subtree:true}).filter(a => a.id === 'enter')
            .map(a => ({end:a.effect.getComputedTiming().endTime, opacity:Number(a.effect.getKeyframes()[0].opacity)}))
        })()`)
        """);
        await CheckAsync("entrance.length > 0", !reduced, "board entrance respects reduced motion");
        await CheckAsync("entrance.every(a => a.end <= 200 && a.opacity >= .8)", true, "the whole board is readable immediately and settles within 200 ms");
        await DefineAsync("""
        const drawn = Object.fromEntries([...doc.querySelectorAll('.card')].map(el => [el.dataset.job, el]))
        const reviewing = drawn[fresh.job.id], implementing = drawn[building.job.id]
        """);
        await CheckAsync("reviewing.closest('.lane').getAttribute('aria-label')", "Review", "a card sits in the column of its step");
        await CheckAsync("implementing.closest('.lane').getAttribute('aria-label')", "Build & test", "a card in a step with a tool member");
        await CheckAsync("[...reviewing.querySelectorAll('.c-crew .member')].map(el => el.title)", new object?[] { "acceptance — done", "security — done", "code — running", "test — done", "observability — done" }, "the members of the step the card is in show how each ended");
        await CheckAsync("[...reviewing.querySelectorAll('.c-crew .member')].map(el => el.classList[1])", new object?[] { "ok", "ok", "run", "ok", "ok" }, "an outcome name carries no colour of its own");
        await CheckAsync("[...implementing.querySelectorAll('.c-crew .member')].map(el => el.title)", new object?[] { "builder — running", "commit — not started" }, "a tool is a member of its step");
        await CheckAsync("[...implementing.querySelectorAll('.c-path .visit')].map(el => el.classList[1])",
            new[] { "run", "todo" }, "returning to Build resets its checks without repeating previous rounds");
        await CheckAsync("reviewing.querySelectorAll('.c-path .visit').length", 1, "only this column's steps appear");
        await CheckAsync("implementing.querySelector('.c-now').textContent.replace(/ · active [^—]*ago/, '')", "builder · claude-sonnet-5.5 — Add the assertion missing for AC-2", "what the running member does now, with its model");
        await CheckAsync("/ · active [^—]*ago — /.test(implementing.querySelector('.c-now').textContent)", true, "how long ago the running member was last heard from");
        await CheckAsync("!!implementing.querySelector('.c-end .agent')", true, "the card names the CLI and the model");
        await CheckAsync("/undefined|NaN/.test(reviewing.textContent + implementing.textContent)", false, "nothing unset is printed on the cards");
    }

    private async Task CheckVisitHistoryAndOrderAsync()
    {
        await DefineAsync("""
        const toolRuns = doc.createElement('div')
        toolRuns.innerHTML = page.runsTable(building.job, 900)
        """);
        await DefineAsync("const toolRow = [...toolRuns.querySelectorAll('tbody tr')].find(tr => tr.cells[0].textContent.startsWith('commit'))");
        await CheckAsync("[toolRow.cells[1].textContent, toolRow.cells[2].textContent, toolRow.cells[2].colSpan, toolRow.cells[3].textContent]", new object?[] { "tool", "a tool: runs without a model", 5, "—" }, "a tool run reads as a tool");
        await CheckAsync("page.journey(building.job).filter(p => p.steps).slice(0, 4).map(p => p.label)", new object?[] { "Intake", "Confirm requirements", "Implementation · builder", "Implementation · commit" }, "members of a sequential step are told apart");
        await CheckAsync("/undefined|NaN/.test(toolRuns.textContent + page.timelineHtml(building.job, building.files, repo))", false, "nothing unset is printed in the runs and the timeline");
        await DefineAsync("""
        const placed = (id, stage, created, updated) => {
          const e = JSON.parse(JSON.stringify(building))
          Object.assign(e.job, {id, stage, created:`2026-01-0${created}T08:00:00Z`, updated:`2026-01-0${updated}T08:00:00Z`})
          return e
        }
        const ordered = [placed('101-first', 'build', 1, 6), placed('102-second', 'review', 2, 9), placed('103-third', 'build', 3, 9),
          placed('104-fourth', 'review', 4, 5), placed('105-fifth', 'review', 4, 7)]
        repo.jobs = [...ordered].reverse()
        """);
        await page.EvaluateAsync("draw()");
        await DefineAsync("""const order = name => [...doc.querySelectorAll(`.lane[aria-label="${name}"] .card`)].map(el => el.dataset.job)""");
        await CheckAsync("[order('Build & test'), order('Review')]", new object?[] { new object?[] { "101-first", "103-third" }, new object?[] { "102-second", "104-fourth", "105-fifth" } }, "a column lists its cards oldest first, then by job id, not by last update");
        await DefineAsync("Object.assign(ordered[4].job, {updated:new Date().toISOString(), note:'Working on it'})");
        await page.EvaluateAsync("draw()");
        await CheckAsync("order('Review')", new object?[] { "102-second", "104-fourth", "105-fifth" }, "a card that was just updated keeps its place");
        await DefineAsync("ordered[2].job.stage = 'review'");
        await page.EvaluateAsync("draw()");
        await CheckAsync("[order('Build & test'), order('Review')]", new object?[] { new object?[] { "101-first" }, new object?[] { "102-second", "103-third", "104-fourth", "105-fifth" } }, "a card that changes column takes the place its creation time gives it");
        await DefineAsync("""
        const undated = ['107-undated', '106-undated'].map(id => { const e = placed(id, 'review', 1, 9); delete e.job.created; return e })
        repo.jobs = [...undated, ...ordered]
        """);
        await page.EvaluateAsync("draw()");
        await CheckAsync("order('Review')", new object?[] { "102-second", "103-third", "104-fourth", "105-fifth", "106-undated", "107-undated" }, "cards without a creation time go after those that have one, by job id");
    }

    private async Task CheckBoardAndRepositoryFiltersAsync()
    {
        await DefineAsync("""
        repo.jobs = [entry]
        Object.assign(repo, {repositoryId:'alpha', name:'Alpha', workspaceId:'shared', workspaceName:'Shared', id:'alpha/shared'})
        const beta = {...repo, color:'#6f93c4', repositoryId:'beta', name:'Beta', id:'beta/shared', columns:[...repo.columns].reverse().map(c =>
          c.name === 'Build & test' ? {...c, description:'Build it, then run the checks.'}
          : c.name === 'Review' ? {...c, description:'Criteria verified · reviewers check the change', steps:[...c.steps,'acceptance']} : c)}
        const custom = {...repo, workspaceId:'other', workspaceName:'Another process', id:'alpha/other',
          columns:[{name:'Kalle Anka', description:'My description', icon:'🦆', color:'#125abc', background:'#6fae8f', triggers:[{source:'mcp', settings:null}, {source:'jira', settings:null}], emptyText:'My empty text', steps:['approve'], states:[]}]}
        board.repos = [repo, beta, custom]
        """);
        await page.EvaluateAsync("draw()");
        await DefineAsync("""
        const menu = doc.querySelector('#repo'), processes = doc.querySelector('#workspace')
        const headings = () => [...doc.querySelectorAll('#board .lane')].map(l => l.getAttribute('aria-label'))
        const rowHeadings = () => [...doc.querySelectorAll('#board .board-row')].map(row => [...row.querySelectorAll('.lane')].map(l => l.getAttribute('aria-label')))
        """);
        await CheckAsync("rowHeadings()", new object?[] { await page.EvaluateAsync<JsonElement>("repo.columns.map(c => c.name)"), await page.EvaluateAsync<JsonElement>("beta.columns.map(c => c.name)"), new object?[] { "Kalle Anka" } }, "All boards shows a row per board with that board’s own columns in its own order");
        await CheckAsync("headings().length", await page.EvaluateAsync<JsonElement>("repo.columns.length + beta.columns.length + 1"), "every column of every board is drawn");
        await DefineAsync("const laneHeights = [...doc.querySelectorAll('#board .board-row')].map(row => new Set([...row.querySelectorAll('.lane')].map(l => Math.round(l.getBoundingClientRect().height))).size)");
        await CheckAsync("laneHeights", new object?[] { 1, 1, 1 }, "the columns of one board are equally tall");
        await DefineAsync("const boardRows = () => [...doc.querySelectorAll('#board .board-row')]");
        await CheckAsync("[...doc.querySelectorAll('#board .lane-trigger')].map(m => [m.closest('.lane').getAttribute('aria-label'), m.getAttribute('aria-label'), [...m.querySelectorAll('.lane-tip-row')].map(r => [r.textContent, !!r.querySelector('svg')])])", new object?[] { new object?[] { "Kalle Anka", "New cards come in here from: CLI / MCP, jira", new object?[] { new object?[] { "CLI / MCP", true }, new object?[] { "jira", true } } } }, "only a column with triggers has the mark, and it names where its new cards come from");
        await CheckAsync("boardRows().every(row => row.querySelector('.board-row-lanes').clientHeight >= 300)", true, "open boards have room for a card even when their columns are empty");
        await DefineAsync("""
        const initialJobs = board.repos.map(r => r.jobs)
        const extraBoards = Array.from({length:7}, (_,i) => ({...custom, workspaceId:'extra'+i, id:'alpha/extra'+i, jobs:[]}))
        board.repos.push(...extraBoards)
        for(const r of board.repos) r.jobs = []
        """);
        await page.EvaluateAsync("draw()");
        await DefineAsync("const emptyHeights = boardRows().map(r => r.offsetHeight); repo.jobs = [entry]");
        await page.EvaluateAsync("draw()");
        await CheckAsync("boardRows().length === 10 && boardRows().slice(1).every((r,i) => r.offsetHeight === emptyHeights[i+1])", true, "the first card leaves the other nine empty boards at their original height");
        await DefineAsync("board.repos.splice(3); board.repos.forEach((r,i) => r.jobs = initialJobs[i])");
        await page.EvaluateAsync("draw()");
        await DefineAsync("const tintsOf = row => [...new Set([...row.querySelectorAll('.lane')].map(l => l.style.getPropertyValue('--tint')))]");
        await CheckAsync("boardRows().map(tintsOf)", new object?[] { new object?[] { "" }, new object?[] { "#6f93c4" }, new object?[] { "#6fae8f" } }, "a column takes the board’s colour unless it has a background of its own, and a board without a colour is not tinted");
        await DefineAsync("""
        const fold = async row => { active = null; row.querySelector('[data-fold]').click(); if (active) await active.finished }
        localStorage.removeItem('factory.boards.closed')
        const scrollArea = doc.querySelector('#board')
        const firstHeight = boardRows()[0].offsetHeight
        beta.jobs = Array.from({length:8}, (_,i) => ({...placed('30'+i+'-busy', 'review', 1, 2), live:true}))
        beta.jobs.push(placed('310-wait', 'needs-human', 1, 2), placed('311-done', 'done', 1, 2))
        """);
        await page.EvaluateAsync("draw()");
        await CheckAsync("boardRows()[0].offsetHeight === firstHeight && boardRows()[1].offsetHeight > scrollArea.clientHeight", true, "only the board with overflowing cards grows");
        await CheckAsync("Array.from(boardRows()[1].querySelectorAll('.lane-body')).every(el => el.scrollHeight <= el.clientHeight + 1)", true, "all cards fit without nested vertical scrollbars");
        await page.EvaluateAsync("scrollArea.scrollTop += boardRows()[1].getBoundingClientRect().top - scrollArea.getBoundingClientRect().top + 350");
        await DefineAsync("const headingOffset = () => boardRows()[1].querySelector('.board-row-head').getBoundingClientRect().top - scrollArea.getBoundingClientRect().top");
        await CheckAsync("Math.abs(headingOffset()) <= 1", true, "a long board keeps its heading in reach");
        await page.EvaluateAsync("fold(boardRows()[1])");
        await CheckAsync("""
            Math.abs(headingOffset()) <= 1 || (scrollArea.scrollTop + scrollArea.clientHeight >= scrollArea.scrollHeight - 1
                && headingOffset() >= 0 && headingOffset() + boardRows()[1].offsetHeight <= scrollArea.clientHeight)
            """, true, "a folded heading stays pinned or fully visible at the end of the scroll range");
        await CheckAsync("[...boardRows()[1].querySelectorAll('.board-summary span')].map(el=>el.textContent)", new[] { "10 jobs", "8 running", "1 needs you", "1 finished" }, "the collapsed heading summarizes the board");
        await CheckAsync("""[boardRows()[1].querySelectorAll('.lane').length, boardRows()[1].querySelector('h2').textContent, /^\d+ running$/.test(boardRows()[1].querySelector('.c-state').textContent), boardRows()[1].querySelector('[data-fold]').getAttribute('aria-expanded')]""", new object?[] { 0, await page.EvaluateAsync<JsonElement>("beta.workspaceName || beta.name"), true, "false" }, "a folded board keeps its heading with the number of running cards, and hides its columns");
        await CheckAsync("boardRows()[1].getBoundingClientRect().height < 60", true, "a folded board is one row tall");
        await page.EvaluateAsync("fold(boardRows()[1])");
        await page.EvaluateAsync("scrollArea.scrollTop = 0");
        await DefineAsync("localStorage.removeItem('factory.boards.closed')");
        await CheckAsync("boardRows()[1].querySelectorAll('.lane').length", await page.EvaluateAsync<JsonElement>("beta.columns.length"), "unfolding a board shows its columns again");
        await DefineAsync("beta.jobs = [placed('205-check', 'acceptance', 5, 5)]");
        await page.EvaluateAsync("draw()");
        await CheckAsync("""doc.querySelector('.lane[aria-label="Review"] .lane-sub').textContent""", await page.EvaluateAsync<JsonElement>("repo.columns.find(c => c.name === 'Review').description"), "a board’s column keeps its own description");
        await CheckAsync("""doc.querySelector('[data-job="205-check"].card')?.closest('.lane').getAttribute('aria-label')""", "Review", "a card uses the step mapping from its own YAML");
        await DefineAsync("beta.jobs = [entry]");
        await page.EvaluateAsync("draw()");
        await CheckAsync("[...menu.options].map(o => o.text)", new object?[] { "All workspaces (2)", "Alpha", "Beta" }, "one option per workspace");
        await CheckAsync("""doc.querySelectorAll('.lane[aria-label="Approve"] .card').length""", 2, "same job ID across both repositories");
        await CheckAsync("""doc.querySelector('[aria-label="Kalle Anka"] .card').dataset.repo""", "alpha/other", "custom board places its own card");
        await CheckAsync("new Set([...doc.querySelectorAll('.card')].map(el => el.style.viewTransitionName)).size", 3, "separate transition identities");
        await DefineAsync("""
        repo.jobs = [placed('203-alpha', 'review', 3, 1), placed('201-alpha', 'review', 1, 2)]
        beta.jobs = [placed('204-beta', 'review', 4, 3), placed('202-beta', 'review', 2, 4)]
        """);
        await page.EvaluateAsync("draw()");
        await CheckAsync("order('Review')", new object?[] { "201-alpha", "203-alpha", "202-beta", "204-beta" }, "each board lists its column oldest first");
        await DefineAsync("repo.jobs = beta.jobs = [entry]");
        await page.EvaluateAsync("draw()");
        await DefineAsync("""
        menu.value = 'alpha';
        menu.onchange({target:menu})
        """);
        await CheckAsync("doc.querySelectorAll('.card').length", 2, "repository filter");
        await CheckAsync("[page.eventTone({text:'Stopped by the owner in build'}), page.eventIcon({text:'Stopped by the owner in build'}, repo), page.eventTone({text:'Stopped in build'})]", new object?[] { "stop", "stopped", "warn" }, "a run the owner stopped is red with a cross; another stop stays a warning");
        await DefineAsync("const stoppedAt = new Date().toISOString()");
        await CheckAsync("[page.stoppedByOwner({events:[{at:stoppedAt, text:'Stopped by the owner in build'}]}, {status:'stopped', ended:stoppedAt}), page.stoppedByOwner({events:[]}, {status:'stopped', ended:stoppedAt})]", new object?[] { true, false }, "the run that ended at the owner’s stop is the one marked");
        await DefineAsync("""
        processes.value = 'other';
        processes.onchange({target:processes})
        """);
        await CheckAsync("[...doc.querySelectorAll('.lane')].map(l => l.getAttribute('aria-label'))", new object?[] { "Kalle Anka" }, "selected board follows YAML");
    }

    private async Task CheckCustomBoardAndTraceAsync()
    {
        await DefineAsync("const duck = doc.querySelector('.lane')");
        await CheckAsync("duck.querySelector('.lane-sub').textContent", "My description", "literal YAML description");
        await CheckAsync("duck.querySelector('.ico').textContent", "🦆", "literal YAML icon");
        await CheckAsync("page.getComputedStyle(duck.querySelector('.ico')).color", "rgb(18, 90, 188)", "literal YAML color");
        await DefineAsync("custom.jobs = []");
        await page.EvaluateAsync("draw()");
        await CheckAsync("doc.querySelector('.lane-empty').textContent", "My empty text", "literal YAML empty text");
        await DefineAsync("""
        custom.columns = [{name:'Spec', steps:['approve'], states:[]}]
        board.repos = board.repos.map(r => r === custom ? {...r} : r)
        """);
        await page.EvaluateAsync("draw()");
        await CheckAsync("doc.querySelector('.lane-sub, .lane-head .ico, .lane-body .lane-empty')", null, "Spec without presentation fields inherits nothing");
        await DefineAsync("""
        menu.value = 'beta';
        menu.onchange({target:menu})
        """);
        await CheckAsync("headings()", await page.EvaluateAsync<JsonElement>("beta.columns.map(c => c.name)"), "one repository keeps its own YAML order");
        await CheckAsync("""doc.querySelector('.lane[aria-label="Review"] .lane-sub').textContent""", "Criteria verified · reviewers check the change", "one repository keeps its own description");
        await CheckAsync("processes.parentElement.hidden", false, "board selector remains available with one configured board");
        await CheckAsync("[...processes.options].map(o=>o.value)", new object?[] { "", "shared" }, "board selector is scoped to the selected repository");
        await CheckAsync("doc.querySelectorAll('.card').length", 1, "switching repositories clears the board filter");
        await DefineAsync("board.repos.push({id:'empty', name:'Empty repository', jobs:[]})");
        await page.EvaluateAsync("draw()");
        await DefineAsync("""
        menu.value = 'empty';
        menu.onchange({target:menu})
        """);
        await CheckAsync("doc.querySelectorAll('.lane, .card').length", 0, "repository with no YAML supplies no columns or cards");
        await DefineAsync("""
        const swim = {...claude, step:'builder', status:'done', workspaceRun:{visit:1, stepId:'swim', stepName:'Visit the pond', icon:'🦆', parallel:false}}
        const watch = {...claude, step:'watcher', status:'running', workspaceRun:{visit:2, stepId:'float', stepName:'Go downstream', icon:'🔭', parallel:true}}
        const pondJob = {...job, stage:'float',
          decision:null, steps:[swim, watch], events:[], workflow:{activities:{watcher:'pending', pilot:'pending'}, icons:{watcher:'🔭', pilot:'🧭'}}}
        const pond = {...repo, id:'pond', repositoryId:'pond', workspaceId:'pond',
          columns:[{name:'The pond', icon:'🦆', steps:['swim'], states:[]}, {name:'The river', icon:'🛶', steps:['float'], states:[]}],
          stepDefinitions:{swim:{name:'Visit the pond', agents:['builder']}, float:{name:'Go downstream', agents:['watcher', 'pilot'], icons:{watcher:'🔭', pilot:'🧭'}}},
          jobs:[{...entry, job:pondJob}]}
        board.repos = [pond]
        """);
        await page.EvaluateAsync("draw()");
        await CheckAsync("[...doc.querySelectorAll('.lane h2')].map(el => el.textContent)", new object?[] { "The pond", "The river" }, "custom process owns every lane");
        await CheckAsync("[...doc.querySelectorAll('.c-path .visit')].map(el => el.title)", new object?[] { "Go downstream — running" }, "only the active custom column appears");
        await CheckAsync("[...doc.querySelectorAll('.c-path .visit')].map(el => el.textContent)", new object?[] { "🛶" }, "a step with different member icons uses its own column icon");
        await CheckAsync("[...doc.querySelectorAll('.c-crew .member')].map(el => [el.textContent, el.title])", new object?[] { new object?[] { "🔭watcher", "watcher — running" }, new object?[] { "🧭pilot", "pilot — not started" } }, "custom agent icons and names in the step the card is in");
        await DefineAsync("""
        const river = {...pond, id:'river', workspaceId:'river',
          columns:[{name:'The delta', icon:'🌊', steps:['drift'], states:[]}],
          stepDefinitions:{drift:{name:'Drift along', agents:['watcher']}}, jobs:[]}
        board.repos = [pond, river]
        """);
        await page.EvaluateAsync("draw()");
        await DefineAsync("""
        const pondName = page.getComputedStyle(doc.querySelector('.lane[aria-label="The river"] .card')).viewTransitionName
        const handed = () => doc.querySelector('.lane[aria-label="The delta"] .card')
        pond.jobs = []
        river.jobs = [{...entry, job:{...pondJob, id:pondJob.id + '~pond', stage:'drift'}}]
        active = null
        page.render()
        const handoffEffects = active?.ready.then(() => ['old', 'new'].map(side =>
          page.getComputedStyle(doc.documentElement, '::view-transition-' + side + '(' + pondName + ')').animationName))
        """);
        await CheckAsync("!!active", !reduced, "browser transition on a handoff to another board");
        await page.EvaluateAsync("active?.ready");
        await CheckAsync("page.getComputedStyle(handed()).viewTransitionName === pondName", true, "a card keeps its identity on the board it is handed to");
        await CheckAsync("handed().classList.contains('moved')", true, "a handed-over card is marked as arrived");
        if (!reduced)
        {
            await CheckAsync("handoffEffects.then(names => names.length === 2 && !names.includes('card-out') && !names.includes('card-in') && !names.includes('none'))", true, "the card glides between boards instead of fading out and in");
            await page.EvaluateAsync("active.finished");
        }
        await DefineAsync("""
        pond.jobs = [{...entry, job:pondJob}]
        """);
        await page.EvaluateAsync("draw()");
        await CheckAsync("[...doc.querySelectorAll('#board .card')].map(card => page.getComputedStyle(card).viewTransitionName === pondName)", new object?[] { true, false }, "a card listed on both boards of a handoff shares its transition name with no other card");
        await DefineAsync("""
        river.jobs = []
        pond.jobs = [{...entry, job:pondJob}]
        board.repos = [pond]
        """);
        await page.EvaluateAsync("draw()");
        await DefineAsync("pondJob.actions = [{id:'stop', label:'Stop run'}]");
        await page.EvaluateAsync("draw()");
        await DefineAsync("const stop = doc.querySelector('.card .c-end [data-stop]')");
        await CheckAsync("[stop?.dataset.repo, stop?.dataset.job, stop?.querySelector('span')?.textContent, doc.querySelector('.card [data-reply]')]", new object?[] { "pond", await page.EvaluateAsync<JsonElement>("pondJob.id"), "Stop run", null }, "stop is the small button in the footer and keeps what stopCard reads");
        await DefineAsync("delete pondJob.actions");
        await CheckAsync("page.journey(pondJob).find(p => p.steps)?.label", "Visit the pond", "timeline follows recorded visit even for agent named builder");
        await DefineAsync("""
        const trace = doc.createElement('div')
        const simultaneous = [swim, {...swim, step:'duck-review'}].map(s => ({...s, models:['pond-model']}))
        trace.innerHTML = page.ganttHtml({...pondJob, steps:simultaneous})
        const traceRows = [...trace.querySelectorAll('.g-row:has(.agent)')]
        """);
        await CheckAsync("traceRows.map(r => r.querySelector('.lbl b').textContent)", new object?[] { "builder", "duck-review" }, "parallel agents have separate trace rows");
        await CheckAsync("traceRows[0].querySelector('.g-bar').style.left", await page.EvaluateAsync<JsonElement>("traceRows[1].querySelector('.g-bar').style.left"), "simultaneous starts align");
        await CheckAsync("traceRows[0].querySelector('.lbl small').textContent", "pond-model", "trace reads the recorded model");
        await CheckAsync("traceRows[0].querySelector('.lbl i').textContent", "🦆", "trace reads the recorded icon");
        await CheckAsync("traceRows[0].querySelector('.g-bar span').textContent", "✓ Visit the pond", "bar names the configured step");
        await DefineAsync("const started = '2026-01-10T08:00:00Z', ended = '2026-01-10T08:01:00Z'");
        await DefineAsync("const parallelJob = {created:started,ended,steps:[{started,ended},{started,ended}],events:[]}");
        await CheckAsync("page.activeMillis({job:parallelJob,live:false})", 60000, "overlapping agent intervals count once per card");
        await CheckAsync("page.activeMillis({job:{...parallelJob,steps:[],events:[]},live:false})", null, "missing activity is unknown");
        await CheckAsync("page.stepReturns({workflow:{workspace:'pond'},steps:[],events:['Entered swim','Transferred from pond to river','Entered swim','Entered swim'].map(text=>({text}))})", 1, "same step ID in another board is a distinct visit");
        await DefineAsync("pondJob.stage = 'swim'");
        await page.EvaluateAsync("draw()");
        await CheckAsync("""doc.querySelector('.lane[aria-label="The pond"] .card')?.dataset.job""", await page.EvaluateAsync<JsonElement>("pondJob.id"), "transition between arbitrary steps");
    }

    private async Task CheckOwnerDecisionAsync()
    {
        await DefineAsync("""
        pondJob.stage = 'needs-human'
        pondJob.workflow.pausedAt = 'swim'
        pondJob.actions = [{id:'answer',label:'Send answer'},{id:'cancel',label:'Cancel job'}]
        pondJob.note = 'AC-4 has **warnings**.\n- See `old-path.cs`\n\n**Decision needed.** Choose one:\n- (a) Keep the scope\n- (b) Fix the warnings'
        """);
        await page.EvaluateAsync("draw()");
        await CheckAsync("doc.querySelector('.card').textContent.includes('old-path.cs')", false, "card keeps the full question in the decision view");
        await CheckAsync("doc.querySelector('.card .c-now').textContent", "AC-4 has warnings.", "the card shows the first line of the question");
        await CheckAsync("doc.querySelector('#alert').textContent.includes('old-path.cs')", false, "banner stays concise");
        await page.FrameLocator("iframe").Locator(".card .open-btn").ClickAsync();
        await WaitAsync("doc.querySelector('.d-tab[data-tab=conversation]').getAttribute('aria-selected') === 'true' && doc.querySelector('#d-doc [data-reply-slot] #reply-form')", "a click on a waiting card opens its conversation, at the question");
        await CheckAsync("[doc.querySelector('#drawer').hidden, doc.querySelector('#d-waiting').hidden]", new object?[] { false, false }, "the conversation tab says a question waits");
        await page.FrameLocator("iframe").Locator("#drawer [data-close]").ClickAsync();
        await page.FrameLocator("iframe").Locator(".card [data-reply]").ClickAsync();
        await WaitAsync("doc.activeElement === doc.querySelector('#d-doc [data-reply-slot] #reply-text')", "the button on a waiting card opens its question, ready to write");
        await CheckAsync("[...doc.querySelectorAll('#reply-actions .danger')].map(b => b.value)", new object?[] { "cancel" }, "only cancel is marked as ending the job");
        await page.FrameLocator("iframe").Locator("#reply-form [value=answer]").ClickAsync();
        await CheckAsync("[!!doc.querySelector('#d-doc #reply-form'), doc.querySelector('#reply-error').textContent]", new object?[] { true, "Write your answer first." }, "an empty answer is refused with a message");
        await DefineAsync("const question = () => doc.querySelector('#d-doc .cv-card.open > .md')");
        await CheckAsync("[...question().querySelectorAll(':scope > ul > li')].map(el => el.textContent)", new object?[] { "(a) Keep the scope", "(b) Fix the warnings" }, "decision options are visible list items");
        await CheckAsync("question().querySelector('details code').textContent", "old-path.cs", "original evidence remains readable");
        await CheckAsync("question().querySelector('details strong').textContent", "warnings", "render Markdown in the evidence");
        await CheckAsync("!doc.querySelector('#reply-form [value=rework]')", true, "no rework action unless this route supports it");
        await page.FrameLocator("iframe").Locator("#drawer [data-close]").ClickAsync();
        await DefineAsync("""pondJob.note = 'Vilken version vill du ha?\n\n1. Version A\n2. Version B'""");
        await page.EvaluateAsync("draw()");
        await page.FrameLocator("iframe").Locator("#alert").ClickAsync();
        await WaitAsync("question()?.querySelector('p')?.textContent === 'Vilken version vill du ha?'", "plain question can use any language or wording");
        await CheckAsync("question().querySelectorAll('ol li').length", 2, "numbered choices");
        await page.FrameLocator("iframe").Locator(".d-tab[data-tab=reports]").ClickAsync();
        await WaitAsync("!!doc.querySelector('#d-doc .rp') && !doc.querySelector('#reply-form')", "the reports tab shows the job without the answer form");
        await CheckAsync("doc.querySelector('#drawer').hidden", false, "the files are in the same card view");
        await page.FrameLocator("iframe").Locator("#drawer [data-close]").ClickAsync();
    }
}

