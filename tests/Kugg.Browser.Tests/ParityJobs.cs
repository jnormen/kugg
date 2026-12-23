using System.Text.Json;

namespace Kugg.Browser.Tests;

internal sealed partial class ParityChecks
{
    private static readonly string[] ActiveKinds = ["needs", "running", "failed"];
    private static readonly string[] AllKinds = ["needs", "running", "failed", "rejected", "cancelled", "done"];

    private static string ShowJobs(string[] kinds) => $$$"""
        (() => {
          document.querySelector('[data-jobs-all]')?.click()
          if ({{{kinds.Length}}} < {{{AllKinds.Length}}}) for (const kind of {{{JsonSerializer.Serialize(kinds)}}})
            document.querySelector('[data-jobs-filter=' + kind + ']')?.click()
        })()
        """;

    private static string Shows(string[] kinds) => kinds.Length == AllKinds.Length
        ? "document.querySelector('[data-jobs-all]')?.getAttribute('aria-pressed') === 'true'"
        : $$$"""
          {{{JsonSerializer.Serialize(AllKinds)}}}.every(kind =>
            (document.querySelector('[data-jobs-filter=' + kind + ']')?.getAttribute('aria-pressed') === 'true') ===
             {{{JsonSerializer.Serialize(kinds)}}}.includes(kind))
          """;

    private Task<JsonElement> PrepareJobsAsync() => page.EvaluateAsync<JsonElement>($$$"""
        (() => {
          const jobs = data.repos.flatMap(r => r.jobs)
          const building = jobs.find(e => e.job.stage === 'build').job, merged = jobs.find(e => e.job.stage === 'merged').job
          const step = building.steps.find(s => s.status === 'running')
          step.recent.push('Rewrite ' + 'the very long last action of the builder '.repeat(8))
          merged.title = 'A finished job ' + 'with a title far too long for one line '.repeat(8)
          // Exercise the relative start time of a multi-day job.
          for (const e of jobs.filter(e => !e.job.ended)) e.job.created = new Date(Date.now() - 141 * 3600000 - 7 * 60000).toISOString()
          ;{{{ShowJobs(ActiveKinds)}}}
          return {id:building.id, model:step.models[0]}
        })()
        """);

    private async Task CheckJobsAsync(JsonElement running, bool reduced)
    {
        // A row grows with its question: a title keeps to one line and the text below it to two.
        var fits = """
        (() => {
          const rows = [...document.querySelectorAll('.job-row')]
          const lines = el => Math.round(el.clientHeight / parseFloat(getComputedStyle(el).lineHeight))
          return rows.length > 0 && rows.every(r => { const box = r.getBoundingClientRect()
            return lines(r.querySelector('.monitor-open-job')) === 1 && [...r.querySelectorAll('.jr-now')].every(el => lines(el) <= 2) &&
              [...r.querySelectorAll('.jr-main > *, .jr-track > *, .jr-side > *, .jr-time > *')].every(el => { const b = el.getBoundingClientRect()
                return b.top >= box.top - 0.5 && b.bottom <= box.bottom + 0.5 && b.left >= box.left - 0.5 && b.right <= box.right + 0.5 }) })
        })()
        """;
        await WaitAsync("[...document.querySelectorAll('.job-row.running .jr-now')].some(line => line.title.includes('very long last action')) && " + fits, "job rows with their text inside");
        var status = await ReadWhenAsync($$$"""
        (() => {
          const row = document.querySelector('.monitor-open-job[data-job={{{JsonSerializer.Serialize(Text(running, "id"))}}}]')?.closest('.job-row'), line = row?.querySelector('.jr-now')
          if (!line) return null
          return {title:line.title, text:line.textContent, card:!!row.querySelector('.c-now'), light:!!row.querySelector('.wk'), group:row.closest('.job-group').querySelector('.job-group-head').textContent}
        })()
        """, "the running job row");
        Assert.Matches(@"^Running \d+$", Text(status, "group"));
        static string Still(string[] ids) => $$$"""
        (() => {
          const rows = {{{JsonSerializer.Serialize(ids)}}}.map(id => document.querySelector('.monitor-open-job[data-job="' + id + '"]')?.closest('.job-row'))
          if (rows.some(r => !r)) return null
          return Object.fromEntries(rows.map((r, i) => { const line = r.querySelector('.jr-now')
            return [{{{JsonSerializer.Serialize(ids)}}}[i], {running:r.classList.contains('running'), group:r.closest('.job-group').querySelector('.job-group-head').firstChild.nextSibling.textContent.trim(),
              // The rise-in after a filter change plays once: it is not a pulse.
              animation:getComputedStyle(r).animationName.replace('row-in', 'none') + ' ' + getComputedStyle(r, '::after').animationName,
              now:line?.textContent || '', title:line?.title || '', light:!!r.querySelector('.wk')}] }))
        })()
        """;
        var quiet = await ReadWhenAsync(Still(["002-update-package-versions", "008-acceptance-coverage", "001-dashboard-status"]), "the rows of jobs that wait or are not live");
        foreach (var entry in quiet.EnumerateObject())
        {
            var row = entry.Value;
            Assert.False(Flag(row, "running"), entry.Name + " is not running");
            Assert.Equal("Needs you", Text(row, "group"));
            // The frame of a job that waits for you breathes, unless the system asks for less motion.
            Assert.Equal(reduced ? "none none" : "none job-pulse", Text(row, "animation"));
            Assert.False(Flag(row, "light"));
        }
        Assert.Matches(@"stopped .* ago — last: ", Text(quiet.GetProperty("002-update-package-versions"), "now"));
        foreach (var (id, question) in new[]
        {
            ("008-acceptance-coverage", "AC-2 has no test that checks the original wording."),
            ("001-dashboard-status", "Tests & scans failed three times: 857 unit tests pass, but 2 live-service E2E tests cannot run without the service.")
        })
        {
            var row = quiet.GetProperty(id);
            Assert.Equal(question, Text(row, "now"));
            Assert.Equal(question, Text(row, "title"));
        }
        Assert.False(Flag(status, "card"));
        var model = Text(running, "model");
        Assert.Contains(model, Text(status, "title"));
        Assert.Contains(" · active ", Text(status, "title"));
        Assert.DoesNotContain(model, Text(status, "text"));
        Assert.DoesNotMatch("active .* ago", Text(status, "text"));
        Assert.True(Flag(status, "light"));
        await page.EvaluateAsync($$$"""
        (() => {
          const building = data.repos.flatMap(r => r.jobs).find(e => e.job.id === {{{JsonSerializer.Serialize(Text(running, "id"))}}}).job
          const step = building.steps.find(s => s.status === 'running'), silent = new Date(Date.now() - 10 * 60000).toISOString()
          step.started = step.lastEventAt = silent
          ;{{{ShowJobs(ActiveKinds)}}}
        })()
        """);
        var stalled = await ReadWhenAsync($$$"""
        (() => {
          const row = document.querySelector('.monitor-open-job[data-job={{{JsonSerializer.Serialize(Text(running, "id"))}}}]')?.closest('.job-row'), line = row?.querySelector('.jr-now.stall')
          if (!line || !line.title.includes('no output for')) return null
          return {text:line.textContent, title:line.title}
        })()
        """, "the stalled running row");
        Assert.Matches(@"— no output for \d+m: ", Text(stalled, "text"));
        Assert.DoesNotContain(model, Text(stalled, "text"));
        Assert.StartsWith("builder · " + model + " — no output for ", Text(stalled, "title"));
        await page.EvaluateAsync(ShowJobs(["done"]));
        await WaitAsync(Shows(["done"]) + " && [...document.querySelectorAll('.job-row')].every(r => !r.classList.contains('running')) && document.body.textContent.includes('far too long for one line') && " + fits, "completed rows keep a long title on one line");
        var finished = (await ReadWhenAsync(Still(["007-factory-merged"]), "finished job")).GetProperty("007-factory-merged");
        Assert.False(Flag(finished, "running"));
        Assert.Equal("none none", Text(finished, "animation"));
        Assert.False(Flag(finished, "light"));
        await page.SetViewportSizeAsync(390, 760);
        await page.EvaluateAsync(ShowJobs(ActiveKinds));
        // Phone rows grow for questions. Keep the two-line limit and the row's hit area intact.
        await WaitAsync("innerWidth <= 650 && " + Shows(ActiveKinds) + " && " + """
        (() => {
          const rows = [...document.querySelectorAll('.job-row')]
          const within = (el, lines) => el.clientHeight > 0 && el.clientHeight <= lines * parseFloat(getComputedStyle(el).lineHeight) + 1
          return rows.some(row => row.querySelector('.jr-now')?.clientHeight > 42) &&
            rows.every(row => {
              const box = row.getBoundingClientRect()
              const parts = row.querySelectorAll('.jr-main,.jr-side > *, .jr-time')
              return within(row.querySelector('.monitor-open-job'), 2) && [...row.querySelectorAll('.jr-now')].every(el => within(el, 4)) &&
                [...parts].every(el => {
                  const b = el.getBoundingClientRect()
                  return b.top >= box.top && b.bottom <= box.bottom && b.left >= box.left && b.right <= box.right
                })
            })
        })()
        """, "long job titles and questions stay short on a phone");
        await page.SetViewportSizeAsync(1440, 1000);
        await page.EvaluateAsync(ShowJobs(AllKinds));
        await LayoutAsync("the demo jobs with long titles and days-old starts");
        await WaitAsync("[...document.querySelectorAll('.job-row')].every(r => r.querySelector('.jr-type[role=img]')?.getAttribute('aria-label')) && [...document.querySelectorAll('.job-group')].every(g => Number(g.querySelector('.job-group-head b').textContent) === g.querySelectorAll('.job-row').length)", "each row names its type and each heading counts its rows");
        await WaitAsync("(() => { const r = document.querySelector('.job-row'), b = r.querySelector('.jr-type').getBoundingClientRect(), t = r.querySelector('.jr-main').getBoundingClientRect(); return t.left - b.right >= 16 })()", "room between the type and the text");
        await WaitAsync("""[...document.querySelectorAll('.jr-when')].some(w => w.textContent === 'started 5d 21h ago') && ![...document.querySelectorAll('.jr-time')].some(t => /(^|\D)(\d{3,}|2[4-9]|[3-9]\d)h/.test(t.textContent))""", "a job started days ago shows days and hours, not 141 hours");
        await WaitAsync("""
        (() => {
          const created = Object.fromEntries(data.repos.flatMap(r => r.jobs).map(e => [e.job.id, Date.parse(e.job.created)]))
          const rows = [...document.querySelectorAll('.job-row')]
          const times = rows.map(r => created[r.querySelector('.monitor-open-job').dataset.job])
          const groups = [...document.querySelectorAll('.job-group')].map(g => g.className.split('is-')[1]), order = ['needs', 'failed', 'running', 'finished']
          const of = rows.map(r => order.indexOf(r.closest('.job-group').className.split('is-')[1]))
          return times.length > 3 && groups.length > 2 && times.every((t, i) => i === 0 || of[i-1] < of[i] || (of[i-1] === of[i] && times[i - 1] >= t))
        })()
        """, "waiting jobs first, newest first within each group");
        var stoppable = await page.EvaluateAsync<JsonElement>("(() => { const e = data.repos.flatMap(r => r.jobs.map(j => ({...j, repo: r}))).find(e => e.job.stage === 'build'); e.job.actions = [{id: 'stop', label: 'Stop run'}]; openDrawer(e.repo.id, e.job.id, document.body); return e.job.id })()");
        Assert.False(string.IsNullOrEmpty(stoppable.GetString()));
        foreach (var tab in new[] { "reports", "changes", "runs", "timeline" })
        {
            await page.Locator($".d-tab[data-tab={tab}]").ClickAsync();
            await WaitAsync($$$"""document.querySelector('.d-tab[data-tab={{{tab}}}]').getAttribute('aria-selected') === 'true' && !!document.querySelector('#d-head .d-actions [data-stop]') && !document.querySelector('#d-doc [data-stop]') && document.querySelector('#d-doc').textContent.trim().length > 0""", "Stop run in the head of the job page on " + tab);
        }
        await page.EvaluateAsync("closeDrawer()");
    }
}
