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
        var sameRows = """
        (() => {
          const rows = [...document.querySelectorAll('.job-row')]
          const wrapped = rows.flatMap(r => [...r.querySelectorAll('.jr-main > *')])
            .filter(el => el.getBoundingClientRect().height >= 2 * parseFloat(getComputedStyle(el).lineHeight))
          const outside = rows.flatMap(r => { const box = r.getBoundingClientRect()
            return [...r.querySelectorAll('.jr-main > *, .jr-side > *')].filter(el => { const b = el.getBoundingClientRect()
              return b.top < box.top - 0.5 || b.bottom > box.bottom + 0.5 || b.left < box.left - 0.5 || b.right > box.right + 0.5 }) })
          return rows.length > 0 && !wrapped.length && !outside.length && new Set(rows.map(r => r.getBoundingClientRect().height)).size === 1 && rows[0].getBoundingClientRect().height
        })()
        """;
        var rowHeight = (await ReadWhenAsync("[...document.querySelectorAll('.job-row.running .jr-now')].some(line => line.title.includes('very long last action')) && " + sameRows, "job rows of one height without wrapped text")).GetDouble();
        var status = await ReadWhenAsync($$$"""
        (() => {
          const row = document.querySelector('.monitor-open-job[data-job={{{JsonSerializer.Serialize(Text(running, "id"))}}}]')?.closest('.job-row'), line = row?.querySelector('.jr-now')
          if (!line) return null
          const style = getComputedStyle(line), frame = getComputedStyle(row, '::after'), probe = document.createElement('i')
          probe.style.color = 'var(--run)'; row.append(probe)
          const accent = getComputedStyle(probe).color; probe.remove()
          return {nowrap:style.whiteSpace, ellipsis:style.textOverflow, oneLine:Math.round(line.getBoundingClientRect().height) === parseFloat(style.lineHeight),
            title:line.title, text:line.textContent, card:!!row.querySelector('.c-now'), animation:frame.animationName, dot:getComputedStyle(row.querySelector('.c-state i')).animationName, frame:frame.borderTopColor === accent, light:!!row.querySelector('.run-light'),
            spinner:getComputedStyle(row.querySelector('.jr-badge')).color === accent, typed:/--t-/.test(row.style.getPropertyValue('--run'))}
        })()
        """, "the running job row");
        var badge = await page.EvaluateAsync<JsonElement>($$$"""
        (() => { const b = document.querySelector('.job-row.running .jr-badge'), r = b.getBoundingClientRect(), ring = getComputedStyle(b, '::before')
        return {size: Math.round(r.width) + 'x' + Math.round(r.height), turns: getComputedStyle(b).animationName, ring: ring.animationName === 'none' && {{{JsonSerializer.Serialize(reduced)}}} ? 'still' : ring.animationName,
          centred: ring.transformOrigin === ((r.width - 2 * parseFloat(ring.top)) / 2) + 'px ' + ((r.height - 2 * parseFloat(ring.left)) / 2) + 'px'} })()
        """);
        Assert.Equal("28x28", Text(badge, "size"));
        Assert.Equal("none", Text(badge, "turns"));
        Assert.Equal(reduced ? "still" : "jr-spin", Text(badge, "ring"));
        Assert.True(Flag(badge, "centred"));
        static string Still(string[] ids) => $$$"""
        (() => {
          const rows = {{{JsonSerializer.Serialize(ids)}}}.map(id => document.querySelector('.monitor-open-job[data-job="' + id + '"]')?.closest('.job-row'))
          if (rows.some(r => !r)) return null
          return Object.fromEntries(rows.map((r, i) => { const line = r.querySelector('.jr-now')
            return [{{{JsonSerializer.Serialize(ids)}}}[i], {running:r.classList.contains('running'),
              // The rise-in after a filter change plays once: it is not a pulse.
              animation:getComputedStyle(r).animationName.replace('row-in', 'none') + ' ' + getComputedStyle(r, '::after').animationName, dot:getComputedStyle(r.querySelector('.c-state i')).animationName, now:line?.textContent || '', title:line?.title || '',
              waits:r.matches('.asks'), light:!!r.querySelector('.run-light'), stopped:r.querySelector('.jr-badge')?.getAttribute('aria-label') === 'stopped', frame:getComputedStyle(r, '::after').borderTopColor === (() => { const p = document.createElement('i'); p.style.color = 'var(--row-tone)'; r.append(p); const c = getComputedStyle(p).color; p.remove(); return c })(),
              oneLine:!!line && Math.round(line.getBoundingClientRect().height) === parseFloat(getComputedStyle(line).lineHeight)}] }))
        })()
        """;
        var quiet = await ReadWhenAsync(Still(["002-update-package-versions", "008-acceptance-coverage", "001-dashboard-status"]), "the rows of jobs that wait or are not live");
        foreach (var entry in quiet.EnumerateObject())
        {
            var row = entry.Value;
            Assert.False(Flag(row, "running"), entry.Name + " is not running");
            Assert.Equal(Flag(row, "waits") && !reduced ? "none beat" : "none none", Text(row, "animation"));
            Assert.Equal("none", Text(row, "dot"));
            if (Flag(row, "waits")) Assert.True(Flag(row, "frame"));
            Assert.False(Flag(row, "light"));
        }
        Assert.Contains(quiet.EnumerateObject(), entry => Flag(entry.Value, "waits"));
        var stopped = quiet.GetProperty("002-update-package-versions");
        Assert.True(Flag(stopped, "stopped"));
        Assert.False(Flag(stopped, "waits"));
        Assert.Equal("none none", Text(stopped, "animation"));
        Assert.Matches(@"stopped .* ago — last: ", Text(stopped, "now"));
        foreach (var (id, question) in new[]
        {
            ("008-acceptance-coverage", "AC-2 has no test that checks the original wording."),
            ("001-dashboard-status", "Tests & scans failed three times: 857 unit tests pass, but 2 live-service E2E tests cannot run without the service.")
        })
        {
            var row = quiet.GetProperty(id);
            Assert.Equal(question, Text(row, "now"));
            Assert.Equal(question, Text(row, "title"));
            Assert.True(Flag(row, "oneLine"));
        }
        Assert.Equal("nowrap", Text(status, "nowrap"));
        Assert.Equal("ellipsis", Text(status, "ellipsis"));
        Assert.True(Flag(status, "oneLine"));
        Assert.False(Flag(status, "card"));
        var model = Text(running, "model");
        Assert.Contains(model, Text(status, "title"));
        Assert.Contains(" · active ", Text(status, "title"));
        Assert.DoesNotContain(model, Text(status, "text"));
        Assert.DoesNotMatch("active .* ago", Text(status, "text"));
        Assert.Equal(reduced ? "none" : "beat", Text(status, "animation"));
        Assert.Equal(reduced ? "none" : "dot-pulse", Text(status, "dot"));
        Assert.True(Flag(status, "frame"));
        Assert.False(Flag(status, "light"));
        Assert.True(Flag(status, "spinner") && Flag(status, "typed"));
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
          return {text:line.textContent, title:line.title, animation:getComputedStyle(row, '::after').animationName}
        })()
        """, "the stalled running row");
        Assert.Matches(@"— no output for \d+m: ", Text(stalled, "text"));
        Assert.DoesNotContain(model, Text(stalled, "text"));
        Assert.StartsWith("builder · " + model + " — no output for ", Text(stalled, "title"));
        Assert.Equal(reduced ? "none" : "beat", Text(stalled, "animation"));
        await page.EvaluateAsync(ShowJobs(["done"]));
        await WaitAsync(Shows(["done"]) + " && [...document.querySelectorAll('.job-row')].every(r => !r.classList.contains('running')) && document.body.textContent.includes('far too long for one line') && (" + sameRows + ") === " + JsonSerializer.Serialize(rowHeight), "completed rows as high as active rows");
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
          const twoLines = el => el.clientHeight > 0 && el.clientHeight <= 2 * parseFloat(getComputedStyle(el).lineHeight) + 1
          return rows.some(row => row.querySelector('.jr-now')?.clientHeight > 22) &&
            rows.every(row => {
              const box = row.getBoundingClientRect()
              const parts = row.querySelectorAll('.jr-main,.jr-side > *, .jr-time')
              return [...row.querySelectorAll('.monitor-open-job,.jr-now')].every(twoLines) &&
                [...parts].every(el => {
                  const b = el.getBoundingClientRect()
                  return b.top >= box.top && b.bottom <= box.bottom && b.left >= box.left && b.right <= box.right
                })
            })
        })()
        """, "long job titles and questions fit in two lines on a phone");
        await page.SetViewportSizeAsync(1440, 1000);
        await page.EvaluateAsync(ShowJobs(AllKinds));
        await LayoutAsync("the demo jobs with long titles and days-old starts");
        await WaitAsync("[...document.querySelectorAll('.job-row')].every(r => r.querySelector('.jr-status .c-state')?.textContent && r.querySelector('.jr-by')?.textContent === 'Ada Lovelace-Montgomery' && r.querySelector('.jr-badge[role=img]')?.getAttribute('aria-label'))", "each row shows who started it and names its status");
        await WaitAsync("(() => { const r = document.querySelector('.job-row'), b = r.querySelector('.jr-badge').getBoundingClientRect(), t = r.querySelector('.jr-main').getBoundingClientRect(); return t.left - b.right >= 16 })()", "room between the badge and the text");
        await WaitAsync("""[...document.querySelectorAll('.jr-when')].some(w => w.textContent === 'started 5d 21h ago') && ![...document.querySelectorAll('.jr-time')].some(t => /(^|\D)(\d{3,}|2[4-9]|[3-9]\d)h/.test(t.textContent))""", "a job started days ago shows days and hours, not 141 hours");
        await WaitAsync("""
        (() => {
          const created = Object.fromEntries(data.repos.flatMap(r => r.jobs).map(e => [e.job.id, Date.parse(e.job.created)]))
          const rows = [...document.querySelectorAll('.job-row')]
          const times = rows.map(r => created[r.querySelector('.monitor-open-job').dataset.job])
          const needs = rows.map(r => Number(r.classList.contains('tone-warn')))
          const kinds = new Set([...document.querySelectorAll('.job-row')].map(r => [...r.classList].find(c => c.startsWith('tone-'))))
          return times.length > 3 && kinds.size > 2 && times.every((t, i) => i === 0 || needs[i-1] > needs[i] || (needs[i-1] === needs[i] && times[i - 1] >= t))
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
