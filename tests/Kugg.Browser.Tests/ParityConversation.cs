using System.Text.Json;

namespace Kugg.Browser.Tests;

internal sealed partial class ParityChecks
{
    private async Task CheckConversationAsync()
    {
        var build = page.Locator(".card[data-job='004-given-when-then'] .c-path");
        await Assertions.Expect(build.Locator(".visit")).ToHaveCountAsync(6);
        Assert.Equal(new[] { "Tests & scans — not reached", "Verify conflict resolution — not reached",
                "Integration checks — not reached", "Mutation tests — not reached", "Acceptance — not reached" },
            await build.Locator(".visit.todo").EvaluateAllAsync<string[]>("nodes => nodes.map(n => n.title)"));
        var approval = page.Locator(".card[data-job='006-approve-preview'] .c-path");
        await Assertions.Expect(approval.Locator("small")).ToHaveTextAsync("Approval · 2/6");
        Assert.Equal(new[] { "Pull request — not reached", "Approval — running", "Refresh clean branch — not reached",
                "Refreshed branch health — not reached", "Update card branch — not reached", "Merge — not reached" },
            await approval.Locator(".visit").EvaluateAllAsync<string[]>("nodes => nodes.map(n => n.title)"));
        var conversing = "!document.querySelector('#drawer').hidden && document.querySelector('.d-tab[data-tab=conversation]')?.getAttribute('aria-selected') === 'true' && !!document.querySelector('#d-doc [data-reply-slot] #reply-form')";
        var question = "document.querySelector('#d-doc .cv-card.open > .md')";
        var closed = "!document.body.classList.contains('open')";
        var consulted = page.Locator(""".card[data-job="009-consult-running"] [data-reply]""").First;
        await consulted.ClickAsync();
        await WaitAsync($$$"""{{{conversing}}} && {{{question}}}.textContent.startsWith('May the builder implement this specification?') && {{{question}}}.textContent.includes('AC-3') && !document.querySelector('#d-waiting').hidden""", "the question, the reports behind it and the answer form while an agent is asked");
        await WaitAsync("/Asking/.test(document.querySelector('#reply-advice .asking')?.textContent) && !!document.querySelector('#reply-advice .asking [data-stop]') && document.querySelectorAll('#reply-actions button').length > 0 && [...document.querySelectorAll('#reply-actions button')].every(b => b.disabled)", "asking line with Stop asking, and locked answers");
        await page.Locator("#drawer [data-close]").First.ClickAsync();
        await page.EvaluateAsync("""
        (() => {
          const entry = data.repos[0].jobs.find(e => e.job.id === '009-consult-running')
          entry.live = false
          entry.job.running = {}
          entry.job.actions = entry.job.actions.filter(a => a.id !== 'stop')
          entry.job.events.push({at: new Date().toISOString(), text: 'Advice from Architect: consult-2-architect.md'})
          entry.job.updated = new Date().toISOString()
          entry.files.push({path: 'consult-2-architect.md', tone: 'info', written: new Date().toISOString()})
          render()
        })()
        """);
        await WaitAsync(closed, "card closed before the advice arrives");
        await consulted.ClickAsync();
        await WaitAsync($$$"""{{{conversing}}} && {{{question}}}.textContent.startsWith('May the builder') && /Inspection is enough/.test(document.querySelector('#reply-advice').textContent) && !!document.querySelector('#reply-advice [data-draft]') && !document.querySelector('#reply-advice .asking') && [...document.querySelectorAll('#reply-actions button')].every(b => !b.disabled) && !document.querySelector('#d-doc .cv-reply.advice')""", "advice and its draft in the form after reopening, with the answers open");
        await page.EvaluateAsync("document.querySelector('#reply-text').value = 'Half an answer'; openText = null; refreshDrawer()");
        await WaitAsync($$$"""{{{conversing}}} && document.querySelector('#d-doc #reply-text').value === 'Half an answer'""", "the text being written survives a redraw");
        await page.Locator("#drawer [data-close]").First.ClickAsync();
        await WaitAsync(closed, "card closed");
        await page.Locator(""".card[data-job="001-dashboard-status"] [data-reply]""").First.ClickAsync();
        await WaitAsync($$$"""{{{conversing}}} && /No advice from Architect: .*ran out of time/.test(document.querySelector('#reply-advice .ask-failed')?.textContent) && [...document.querySelectorAll('#reply-actions button')].every(b => !b.disabled)""", "a failed consultation in the conversation, with the answers open");
        await WaitAsync("[...document.querySelectorAll('#d-doc .cv-post')].some(p => /You.*resumed Implementation with instructions/.test(p.querySelector('.cv-who').textContent) && p.textContent.includes('Fix the two unit tests'))", "instructions the owner gave earlier, in the conversation");
        await page.Locator("#drawer [data-close]").First.ClickAsync();
        await WaitAsync(closed, "card closed");
        var card = page.Locator(""".card[data-job="008-acceptance-coverage"]""").First;
        await Assertions.Expect(card.Locator(".c-talk")).ToHaveTextAsync("2");
        await Assertions.Expect(card.Locator(".c-by .person-mark")).ToHaveCountAsync(3);
        await card.Locator(".c-by").ClickAsync();
        await Assertions.Expect(page.Locator("#d-doc .d-interactions")).ToContainTextAsync("Linnea Berg");
        await page.Keyboard.PressAsync("Escape");
        await card.Locator(".c-talk").ClickAsync();
        await Assertions.Expect(page.Locator("#d-waiting")).ToHaveTextAsync("2");
        await page.Locator("#d-size").ClickAsync();
        await WaitAsync("document.querySelector('#drawer').offsetWidth === innerWidth", "expand the card");
        await page.Locator("#d-size").ClickAsync();
        await WaitAsync("Math.abs(document.querySelector('#drawer').getBoundingClientRect().left * 2 + document.querySelector('#drawer').getBoundingClientRect().width - innerWidth) < 2", "centre the restored card");
        var history = await ReadWhenAsync("""
        (() => {
          const posts = [...document.querySelectorAll('#d-doc .cv-post')]
          if (posts.length < 2) return null
          const answered = posts[0]
          return {asked: answered.querySelector('h4').textContent + ' ' + (answered.querySelector('.cv-meta')?.textContent || ''), question: answered.querySelector('.cv-card').textContent.trim(),
            replies: [...answered.querySelectorAll('.cv-reply')].map(r => [r.classList.contains('advice'), r.querySelector('.cv-who b').textContent, r.textContent.includes('Inspection is enough')]),
            moved: answered.querySelector('.cv-event')?.textContent,
            waiting: posts.at(-1).querySelector('.cv-meta.ask')?.textContent, open: !!posts.at(-1).querySelector('.cv-card.open'), form: !!document.querySelector('#d-doc #reply-form')}
        })()
        """, "the history of a card that asked twice");
        Assert.Matches(@"^Specification\s*(· )?asked · visit 2.* answered$", Text(history, "asked"));
        Assert.StartsWith("May the builder implement this specification?", Text(history, "question"));
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(new object[][] { [true, "Advice · architect", true], [false, "Samira Ek", true] }), history.GetProperty("replies")), "advice, then owner answer");
        Assert.Contains("Moved to Implementation", Text(history, "moved"));
        Assert.Equal("waits for you", Text(history, "waiting"));
        Assert.True(Flag(history, "open"));
        Assert.False(Flag(history, "form"));
        await LayoutAsync("the conversation of a card");
        await page.Locator(".d-tab[data-tab=reports]").ClickAsync();
        await Assertions.Expect(page.Locator("#d-doc .cv-reply .cv-who b")).ToHaveTextAsync("Samira Ek");
        await page.Locator(".d-tab[data-tab=conversation]").ClickAsync();
        await page.EvaluateAsync("""
        (() => {
          const job = findOpen().job
          job.cardFields = [{id: 'intent', label: 'Intent', icon: 'story', text: 'Owner request'}]
          reportTexts.clear(); const read = readJobFile
          readJobFile = (r, j, path) => /question-2/.test(path) ? Promise.resolve('May the builder implement this specification?\n\n## Intent\nThe story told again.') : read(r, j, path)
          window.restoreRead = () => { readJobFile = read; delete job.cardFields; reportTexts.clear() }
          openText = null; refreshDrawer()
        })()
        """);
        await WaitAsync("(() => { const p = document.querySelector('#d-doc .cv-post'), fold = p?.querySelector('details.cv-repeat'); return !!fold && !fold.open && /as in Details/.test(fold.querySelector('summary').textContent) && fold.textContent.includes('The story told again') && !p.querySelector('.cv-card > .md, .cv-card .cv-text')?.textContent.split('as in Details')[0].includes('The story told again') })()", "a question folds the specification the card already shows");
        await page.EvaluateAsync("restoreRead(); openText = null; refreshDrawer()");
        await page.Locator("#drawer [data-close]").First.ClickAsync();
        await WaitAsync(closed, "card closed");
    }
}
