using System.Text.Json;

namespace Kugg.Browser.Tests;

internal sealed partial class ParityChecks
{
    private async Task CheckReportsAsync()
    {
        await page.EvaluateAsync("(() => { const e = data.repos.flatMap(r => r.jobs.map(j => ({...j, repo: r}))).find(e => e.job.id === '004-given-when-then'); openDrawer(e.repo.id, e.job.id, document.body) })()");
        await WaitAsync("document.querySelector('.d-tab[data-tab=details][aria-selected=true]') && !!document.querySelector('#d-doc .card-fields, #d-doc > .note') && !document.querySelector('#d-doc .cv')", "a card without typed fields opens on Details");
        await page.Locator(".d-tab[data-tab=reports]").First.ClickAsync();
        await WaitAsync("""document.querySelector('.d-tab[data-tab=reports]').getAttribute('aria-selected') === 'true' && document.querySelector('#d-doc .rp-entry[data-file="spec.md"]')?.open""", "the spec unfolded in the reports of a card with a missed criterion");
        await WaitAsync("document.querySelectorAll('#d-doc .ac-item.verified').length === 4 && document.querySelectorAll('#d-doc .ac-item.gap').length === 1 && document.querySelector('#d-doc .ac-item.gap').textContent.includes('AC-2') && document.querySelector('#d-doc .ac-item.gap .ac-reason').textContent.includes('original sentence')", "met criteria green and the missed one red, with why, on the spec page");
        var story = await ReadWhenAsync("""
        (() => {
          const heads = [...document.querySelectorAll('#d-doc .rp-visit > h4')].map(h => h.firstChild.textContent.trim())
          const review = [...document.querySelectorAll('#d-doc .rp-visit')].find(s => s.querySelector('h4').textContent.includes('visit 5'))
          const working = document.querySelector('#d-doc .rp-row')
          return heads.includes('Review') && working ? {first: heads[0], order: heads.filter(h => ['Intake', 'Confirm requirements', 'Tests & scans', 'Review'].includes(h)),
            reviewTone: review.className, back: review.querySelector('.rp-back')?.textContent.trim(), headline: review.querySelector('.rp-entry[data-file="visit-5/acceptance.md"] summary p')?.textContent,
            working: working.textContent.replace(/\s+/g, ' ').trim(), workingIn: working.closest('.rp-visit').querySelector('h4').textContent.includes('visit 6')} : null
        })()
        """, "the reports of a card sent back by its review");
        Assert.Equal("You asked", Text(story, "first"));
        Assert.Equal(["Intake", "Confirm requirements", "Tests & scans", "Review"], Strings(story.GetProperty("order")));
        Assert.Contains("warn", Text(story, "reviewTone"));
        Assert.Contains("acceptance, code sent the card back to Build & test", Text(story, "back"));
        Assert.Equal("4 of 5 verified.", Text(story, "headline"));
        Assert.True(Flag(story, "workingIn"));
        Assert.Contains("builder", Text(story, "working"));
        Assert.Contains("Writing its report", Text(story, "working"));
        var summary = page.Locator("""#d-doc .rp-entry[data-file="visit-5/acceptance.md"] > summary""");
        // A poll can finish during the click, before the browser delivers the deferred details toggle event.
        await page.EvaluateAsync("window.addEventListener('click', () => { openText = null; refreshDrawer() }, { once: true })");
        await summary.ClickAsync();
        await WaitAsync("""(() => { const e = document.querySelector('#d-doc .rp-entry[data-file="visit-5/acceptance.md"]'), f = e?.querySelector('.rp-facts'); return e.open && f?.textContent.includes('claude-sonnet-5.5') && /took/.test(f.textContent) && !!f.querySelector('[data-log="logs/visit-5-acceptance.log"]') })()""", "the model, the time and the log of an unfolded report");
        await page.EvaluateAsync("openText = null; refreshDrawer()");
        await WaitAsync("""document.querySelector('#d-doc .rp-entry[data-file="visit-5/acceptance.md"]')?.open === true""", "an unfolded report stays unfolded through a redraw");
        await LayoutAsync("the reports of a card, with reports unfolded");
        await page.Locator("#d-doc .rp-entry[open] [data-log]").First.ClickAsync();
        await WaitAsync("document.querySelector('dialog.run-log[open] h2')?.textContent === 'acceptance · log'", "the run log opens from its report");
        await page.EvaluateAsync("document.querySelector('dialog.run-log').close()");
        await page.EvaluateAsync("closeDrawer()");
        await page.EvaluateAsync("""
        (() => {
          const repo = data.repos.find(r => r.jobs.some(j => j.job.id === '004-given-when-then'))
          const job = repo.jobs.find(j => j.job.id === '004-given-when-then').job
          job.cardFieldsVisit = 2
          job.cardFields = [{id:'intent', label:'UserStory'.repeat(29), icon:'story', text:'Owner request'},
            {id:'acceptance', label:'Acceptance criteria', scenarios:['AC-1','AC-2','AC-9'].map(id => ({
              id, given:'a card', when:'reviewed', then:'state is visible', verify:'inspect the card'
            }))}]
          openDrawer(repo.id, job.id, document.body)
        })()
        """);
        var fieldStatuses = "[...document.querySelectorAll('.card-fields .cv-card .pill')].map(e => e.textContent).join(',')";
        await WaitAsync(fieldStatuses + " === 'Verified,Gap,Unverified' && !document.querySelector('#d-doc .cv') && document.querySelector('.card-fields h4 svg')", "type fields and statuses from the acceptance report in Details, without the conversation");
        await LayoutAsync("the details of a typed card with a long field label");
        await page.EvaluateAsync("findOpen().job.cardFieldsVisit = 6; refreshDrawer()");
        await WaitAsync(fieldStatuses + " === 'Unverified,Unverified,Unverified'", "a revised specification waits for new evidence");
        await page.EvaluateAsync("delete findOpen().job.cardFields; closeDrawer()");
        await page.EvaluateAsync("(() => { const e = data.repos.flatMap(r => r.jobs.map(j => ({...j, repo: r}))).find(e => e.job.id === '008-acceptance-coverage'); openDrawer(e.repo.id, e.job.id, document.body, null, 'timeline') })()");
        await page.Locator("""#d-doc .report-link[data-file="consult-2-architect.md"]""").First.ClickAsync();
        var answered = await ReadWhenAsync("""
        (() => {
          const entry = document.querySelector('#d-doc .rp-entry[data-file="consult-2-architect.md"]')
          if (!entry?.open || document.activeElement !== entry.querySelector('summary')) return null
          const visit = entry.closest('.rp-visit')
          return {head: visit.querySelector('h4').textContent, parts: [...visit.querySelectorAll('.rp-entry, .rp-row, .cv-reply')].map(e => e.dataset.file || (e.classList.contains('cv-reply') ? 'answer: ' + e.querySelector('.md').textContent.trim().slice(0, 18) : 'row'))}
        })()
        """, "the advice unfolded and focused in the reports");
        Assert.Contains("Confirm requirements", Text(answered, "head"));
        Assert.Contains("visit 2", Text(answered, "head"));
        Assert.Equal(["question-2.md", "consult-2-architect.md", "answer: Yes, implement it."], Strings(answered.GetProperty("parts")));
        await page.EvaluateAsync("closeDrawer()");
    }

    private async Task CheckInsightsAsync()
    {
        await page.EvaluateAsync("data.repos.flatMap(r => r.jobs).find(e => !e.job.ended).job.created = new Date(Date.now() - 10 * 86400000).toISOString(); location.hash = '#view-insights'");
        await page.Locator("[data-insights-tab=overview]").First.ClickAsync();
        var types = await ReadWhenAsync("""
        (() => {
          const chart = document.querySelector('.bars.area'), keys = [...document.querySelectorAll('.type-key')]
          if (!chart || !keys.length) return null
          const colour = value => { const p = document.createElement('i'); p.style.color = value; chart.append(p); const c = getComputedStyle(p).color; p.remove(); return c }
          const layers = [...chart.querySelectorAll('svg g')].map(g => getComputedStyle(g.querySelector('polyline')).stroke)
          const days = [...chart.querySelectorAll('.area-day')].map(d => Number(d.title.match(/· (\d+) open/)[1]))
          return {keys: keys.map(k => k.textContent.replace(/\s+\d+$/, '')), layers: layers.length, typed: layers[0] === colour('var(--t-' + {Stories:'story', Bugs:'bug', Issues:'issue', Tasks:'task'}[keys[0].textContent.replace(/\s+\d+$/, '')] + ')'),
            days: days.length, peak: chart.querySelector('.area-peak')?.textContent, highest: Math.max(...days), first: days[0]}
        })()
        """, "the cards by type chart");
        var keys = Strings(types.GetProperty("keys"));
        Assert.True(keys.Length > 1);
        Assert.Equal(keys.Length, Number(types, "layers"));
        Assert.True(Flag(types, "typed"));
        Assert.InRange(Number(types, "days"), 11, 29);
        Assert.True(Number(types, "first") > 0);
        Assert.StartsWith(Number(types, "highest") + " · ", Text(types, "peak"));
        await page.Locator("""[data-period="7"]""").First.ClickAsync();
        await WaitAsync("""document.querySelectorAll('.bars.area .area-day').length === 7 && Number(document.querySelector('.bars.area .area-day').title.match(/· (\d+) open/)[1]) > 0""", "a week of cards by type, the first day with the cards still open from before");
        await LayoutAsync("the cards by type chart");
        await page.EvaluateAsync("document.querySelector('[data-period=all]').click(); location.hash = '#view-jobs'");
    }

    private async Task CheckBoardAsync(bool reduced)
    {
        await page.EvaluateAsync("location.hash = '#view-boards'");
        await WaitAsync("(render(), document.querySelectorAll('#board .card').length > 2)", "the demo board");
        var board = await ReadWhenAsync("""
        (() => {
          const cards = [...document.querySelectorAll('#board .card')], word = c => c.querySelector('.c-state').textContent.trim()
          const running = cards.find(c => word(c) === 'running' && c.classList.contains('t-story')), waits = cards.find(c => ['needs you', 'asks you', 'read the spec'].includes(word(c)))
          const others = cards.filter(c => !['running', 'judging', 'needs you'].includes(word(c)))
          if (!running || !waits) return null
          const light = running.querySelector('.c-type .run-light'), probe = document.createElement('i')
          probe.style.color = 'var(--t-story)'; running.append(probe); const story = getComputedStyle(probe).color; probe.remove()
          return {light: light ? getComputedStyle(light, '::before').animationName : 'no light', typed: !!light && getComputedStyle(light).backgroundColor === story,
            topEdge: light && light.offsetTop < 30 && light.offsetHeight > 0 && light.offsetHeight <= 5 && light.offsetWidth >= 22 && light.offsetWidth < running.clientWidth / 3,
            dot: getComputedStyle(running.querySelector('.c-state i')).animationName,
            waitDot: getComputedStyle(waits.querySelector('.c-state svg')).animationName,
            waits: getComputedStyle(waits, '::after').animationName, waitsLight: !!waits.querySelector('.run-light'),
            stray: others.filter(c => c.querySelector('.run-light') || getComputedStyle(c, '::after').animationName !== 'none' ||
              getComputedStyle(c.querySelector('.c-state > :first-child')).animationName !== 'none').map(c => c.dataset.job)}
        })()
        """, "a running and a waiting card on the board");
        Assert.Equal(reduced ? "none" : "card-sweep", Text(board, "light"));
        Assert.True(Flag(board, "typed"));
        Assert.True(Flag(board, "topEdge"));
        Assert.Equal("none", Text(board, "dot"));
        Assert.Equal("none", Text(board, "waitDot"));
        Assert.Equal(reduced ? "none" : "beat", Text(board, "waits"));
        Assert.False(Flag(board, "waitsLight"));
        Assert.Empty(Strings(board.GetProperty("stray")));
        var continuity = await page.EvaluateAsync<JsonElement>("""
        (() => {
          const card=document.querySelector('#board article:has(.run-light)'),layer=card.querySelector('.run-light'),lane=card.parentElement
          const animation=()=>layer.getAnimations({subtree:true}).find(a=>a.animationName==='card-sweep')
          const original=animation(),started=original?.startTime
          const entries=visible(),current=entries.find(e=>e.repo.id===card.dataset.repo && e.job.id===card.dataset.job)
          const other=entries.find(e=>e.job!==current.job && document.querySelector('#board [data-job="'+e.job.id+'"]'))
          const stable=()=>card.isConnected && card.parentElement===lane && card.querySelector('.run-light')===layer && animation()===original && original?.startTime===started
          const a=current.job.title,b=other.job.title
          try {
            other.job.title+=' other change';render()
            const afterOther=stable()
            current.job.title+=' current change';render()
            return afterOther && stable() && card.querySelector('.open-btn').textContent.includes('current change')
          } finally {current.job.title=a;other.job.title=b;render()}
        })()
        """);
        Assert.True(continuity.GetBoolean(), "polling preserves the top line and animation clock");
        await page.EvaluateAsync("""
            const contractCard = visible().find(e => e.job.stage === 'build').job
            contractCard.title = 'Commerce.ReturnNotification /api/returnnotifications/{orderNumber} ' + 'ReturnNotificationDtoListEnvelope'.repeat(5)
            render()
            """);
        await LayoutAsync("the demo board with long card titles");
        await page.EvaluateAsync("[...document.querySelectorAll('#board .card')].sort((a, b) => b.querySelector('.open-btn').textContent.length - a.querySelector('.open-btn').textContent.length)[0].querySelector('.open-btn').click()");
        await WaitAsync("document.body.classList.contains('open') && !!document.querySelector('#d-top .type svg.i') && document.querySelector('#d-title').textContent.length > 40", "a card's detail view with its type tag");
        await LayoutAsync("a card's detail view");
        static string TypeGap(string selector) => $"parseFloat(getComputedStyle(document.querySelector('{selector}')).columnGap)";
        await WaitAsync(TypeGap("#board .c-type") + " >= 7", "the type bar at least 7px from its label on a card");
        await WaitAsync(TypeGap("#d-top .type") + " >= 7", "the type icon at least 7px from its label in the detail head");
        await WaitAsync(TypeGap("#board .c-type") + " === " + TypeGap("#d-top .type"), "the same icon-to-label space on a card and in the detail head");
        await page.EvaluateAsync("closeDrawer()");
        await WaitAsync("!document.body.classList.contains('open')", "the detail view closed");
        var picked = await page.EvaluateAsync<JsonElement>("(() => { const card = document.querySelectorAll('#board .card')[1]; card.click(); return card.dataset.job })()");
        var pickedCard = "document.querySelector('#board .card[data-job=" + picked.GetRawText() + "]')";
        await WaitAsync(pickedCard + "?.classList.contains('lit') && document.querySelectorAll('#board .card.dim').length === document.querySelectorAll('#board .card').length - 1", "a clicked card keeps its colour and the others turn grey");
        await WaitAsync("(() => { const c = " + pickedCard + ", s = getComputedStyle(c), p = document.createElement('i'); p.style.boxShadow = 'var(--shadow-pick)'; c.append(p); const pick = getComputedStyle(p).boxShadow; p.remove(); return s.boxShadow === pick && !s.boxShadow.includes('inset') && s.transform === 'none' })()", "the picked card is lifted by its shadow, in place and without a colour ring");
        await page.EvaluateAsync("closeDrawer(); document.querySelector('#board').click()");
        await WaitAsync("!document.querySelector('#board .card.dim') && !document.querySelector('#board .card.lit')", "a click beside the cards shows them all");
        await WaitAsync("!document.querySelector('#board-card') && !document.querySelector('#board-all')", "the board has no card picker");

        // Activity panel resizes like the board editor inspector, wraps long URLs without horizontal scrolling,
        // and cards queued for a runner explain what runner they wait for on the card and in Runs & cost.
        await page.EvaluateAsync("""
        (() => {
          const entry = visible().find(e => !e.job.ended && e.job.stage === 'build')
          const job = entry.job
          window.__waitBackup = { stage: job.stage, assignment: job.assignment, steps: job.steps, events: job.events, note: job.note }
          job.stage = 'spec'
          job.assignment = { id: 'wait-test', step: 'spec', visit: 1, attempt: 0 }
          job.steps = []
          job.note = ''
          job.events = [...(job.events || []), { at: new Date().toISOString(), text: "Step 'Confirm requirements' waits for a runner: Owner's own, with copilot and dev.azure.com/unsquared/commerce%20platform/_git/customer-notifications" }]
          window.__waitJobId = job.id
          window.__waitRepoId = entry.repo.id
          setActivity(true)
          render()
        })()
        """);
        var waitState = await ReadWhenAsync("""
        (() => {
          const card = document.querySelector('#board .card[data-job="' + window.__waitJobId + '"]')
          const now = card?.querySelector('.c-now')?.textContent.trim() || ''
          if (!card || !now.includes('waits for a runner')) return null
          return {
            state: card.querySelector('.c-state')?.textContent.trim(),
            light: !!card.querySelector('.run-light'),
            dot: getComputedStyle(card.querySelector('.c-state i')).animationName,
            now
          }
        })()
        """, "a card queued for a runner shows waiting state and why");
        Assert.Equal("waiting", Text(waitState, "state"));
        Assert.False(Flag(waitState, "light"));
        Assert.Equal("none", Text(waitState, "dot"));
        Assert.Contains("waits for a runner", Text(waitState, "now"));
        await LayoutAsync("the board with an activity feed containing a long runner URL");

        var split = page.Locator("#activity-split");
        var startWidth = await page.EvaluateAsync<double>("document.querySelector('#activity').getBoundingClientRect().width");
        await split.FocusAsync();
        await page.Keyboard.PressAsync("ArrowLeft");
        await page.Keyboard.PressAsync("ArrowLeft");
        var wider = await page.EvaluateAsync<double>("document.querySelector('#activity').getBoundingClientRect().width");
        Assert.True(wider > startWidth + 20, $"Expected activity panel to widen from {startWidth}px, got {wider}px");
        // The layout check just changed viewports. Wait for the splitter to be stable and
        // receiving pointer events before measuring it, then verify capture during the drag.
        await split.HoverAsync();
        var splitBox = await split.BoundingBoxAsync();
        Assert.NotNull(splitBox);
        await page.Mouse.DownAsync();
        try
        {
            await WaitAsync("document.body.classList.contains('be-resizing')", "activity splitter captured the pointer");
            await page.Mouse.MoveAsync(splitBox.X - 80, splitBox.Y + splitBox.Height / 2, new() { Steps = 5 });
        }
        finally { await page.Mouse.UpAsync(); }
        var dragged = await page.EvaluateAsync<double>("document.querySelector('#activity').getBoundingClientRect().width");
        Assert.True(dragged > wider + 40, $"Expected dragged activity panel to exceed {wider}px, got {dragged}px");
        Assert.Equal(Math.Round(dragged).ToString(), await page.EvaluateAsync<string>("localStorage.getItem('factory.activityWidth')"));
        await split.DblClickAsync();
        await WaitAsync("Math.round(document.querySelector('#activity').getBoundingClientRect().width) === 340", "double-clicking the activity splitter resets its width");
        await page.Locator("#activity-close").ClickAsync();
        await WaitAsync("document.querySelector('#activity').hidden && document.querySelector('#activity-split').hidden", "hiding activity also hides its splitter");
        await page.Locator("#activity-toggle").ClickAsync();
        await WaitAsync("!document.querySelector('#activity').hidden && !document.querySelector('#activity-split').hidden", "showing activity restores its splitter");

        await page.EvaluateAsync("openDrawer(window.__waitRepoId, window.__waitJobId, document.body, null, 'runs')");
        await WaitAsync("document.querySelector('#d-doc')?.textContent.includes('waits for a runner')", "Runs & cost explains why no agent has started yet");
        await page.Locator(".d-tab[data-tab=timeline]").First.ClickAsync();
        await WaitAsync("document.querySelector('#d-doc .tl')?.textContent.includes('waits for a runner')", "Timeline lists the runner wait event");
        await LayoutAsync("timeline with a long runner URL");
        await page.EvaluateAsync("""
        (() => {
          closeDrawer()
          const entry = visible().find(e => e.job.id === window.__waitJobId)
          if (entry && window.__waitBackup) Object.assign(entry.job, window.__waitBackup)
          delete window.__waitBackup; delete window.__waitJobId; delete window.__waitRepoId
          render()
        })()
        """);
    }
}
