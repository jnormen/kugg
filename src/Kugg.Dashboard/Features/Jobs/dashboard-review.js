// ---- Changes: what a job does to the code --------------------------------------------------
// A job has a change once a write step has finished, its branch was published, or it was merged.
const hasChange = (job) => Boolean(job.mergeCommit) || Boolean(job.publishedHead) || Boolean(job.pullRequest?.url)
  || (Boolean(job.branch) && job.stage !== 'rejected'
    && (job.steps || []).some((s) => isToolRun(s) || (s.access === 'write' && s.status === 'done')))
const reviewable = job => hasChange(job) && !job.ended && job.stage === 'needs-human'
let diffMode = localStorage.getItem('factory.diff') === 'split' ? 'split' : 'unified'
// repo|job|merge commit|stage|visit → the parsed diff. job.updated moves with every agent
// event, so it is not in the key; only the jobs in the drawer and the review are kept.
const DIFF_RETRY_MS = 10000
const diffs = new Map()
function pullRequestLink(url) {
  return typeof url === 'string' && /^https:\/\//.test(url)
    ? '<p><a class="pill code" href="' + esc(url) + '" target="_blank" rel="noopener noreferrer">' + (url.includes('/pullrequest/') ? 'Open pull request' : 'Open in Git') + ' ' + actionIcon('external') + '</a></p>' : ''
}
// Every pull request of a job, named by its repository: a job can change several.
const pullRequestPills = entry => (entry.pullRequests || []).map(({url}) => {
  const [, repository, number] = /\/([^/]+)\/(?:-\/)?(?:pull|pullrequest|merge_requests)\/(\d+)/.exec(url) || []
  return '<a class="pill code" data-pull-request href="' + esc(url) + '" target="_blank" rel="noopener noreferrer" title="Open pull request">'
    + esc(repository ? decodeURIComponent(repository) + ' #' + number : 'Pull request') + ' ' + actionIcon('external') + '</a>'
}).join('')
function jobDiff(repoId, job) {
  const scope = `${repoId}|${job.id}|`
  const key = scope + [job.mergeCommit || '', job.publishedHead || '', job.pullRequest?.status || '', job.stage, job.workflow?.visit ?? ''].join('|')
  if (!diffs.has(key)) {
    const keep = [open, reviewing].filter(Boolean).map((o) => `${o.repo}|${o.job}|`)
    for (const old of [...diffs.keys()]) if (old.startsWith(scope) || !keep.some((k) => old.startsWith(k))) diffs.delete(old)
    if (DEMO_MODE) {
      diffs.set(key, Promise.resolve({ files: parseDiff(demo.patch), truncated: false }))
    } else
    diffs.set(key, fetch(`/api/diff?repo=${encodeURIComponent(repoId)}&job=${encodeURIComponent(job.id)}`, { cache: 'no-store' })
      .then(async (res) => {
        if (!res.ok) return { files: [], error: await res.text() }
        const body = await res.json()
        return { files: parseDiff(body.patch || ''), truncated: body.truncated, url: body.url, range: body.range }
      })
      .catch(() => ({ files: [], error: 'Could not reach the dashboard.' })))
    const pending = diffs.get(key)
    pending.then((diff) => { if (diff.error) setTimeout(() => { if (diffs.get(key) === pending) diffs.delete(key) }, DIFF_RETRY_MS) })
  }
  return diffs.get(key)
}

// ---- Review: what a human approves, in one window ------------------------------------------
let reviewing = null
async function readJobFile(repoId, jobId, path) {
  if (DEMO_MODE) return demo.demoFile(path)
  const res = await fetch(`/api/file?repo=${encodeURIComponent(repoId)}&path=${encodeURIComponent(`${jobId}/${path}`)}`, { cache: 'no-store' })
  return res.ok ? res.text() : null
}
// The text under a "## heading" of a markdown file, up to the next heading of that level or higher.
function section(md, heading) {
  if (!md) return null
  const lines = md.replace(/\r/g, '').split('\n')
  const start = lines.findIndex((l) => l.replace(/^##\s+/, '').trim().toLowerCase() === heading.toLowerCase() && /^##\s/.test(l))
  if (start < 0) return null
  let end = start + 1
  while (end < lines.length && !/^#{1,2}\s/.test(lines[end])) end++
  const text = lines.slice(start + 1, end).join('\n').trim()
  return text && !/^none\.?$/i.test(text) ? text : null
}
// What the acceptance step found, per criterion, read from its latest report (visit-N/acceptance.md):
// its table (| AC-1 | verified | evidence |) or a list (**AC-1 · Verified** — …). The spec page
// colours its criteria from this.
// Which criteria the acceptance report verified. The result is read from the column the table's
// heading names (Result, Status or Verdict), wherever the report puts it: a table may describe how a
// criterion was verified before it says whether it holds.
function acceptanceCoverage(text) {
  const criteria = {}
  let resultAt = 1
  for (const line of (text || '').replace(/\r/g, '').split('\n')) {
    // A pipe inside a code span belongs to a command, not to the table.
    const cells = /^\s*\|/.test(line) && line.trim().replace(/`[^`]*`/g, code => code.replace(/\|/g, '\u0001'))
      .replace(/^\||\|$/g, '').split('|').map(cell => cell.replace(/\u0001/g, '|').trim())
    if (cells && /^\**AC\**$/i.test(cells[0])) {
      const named = cells.findIndex(cell => /^\**(result|status|verdict)\**$/i.test(cell))
      resultAt = named > 0 ? named : 1
      continue
    }
    const id = cells && cells[0].match(/^\**(AC-\d+)\**$/i)
    const item = !id && line.match(/^\s*[-*]?\s*\*\*(AC-\d+)\s*·\s*(Verified|Not covered)\*\*\s*[—-]\s*(.*)$/i)
    const found = id && cells.length > 1 ? [id[1], cells[resultAt] || '', cells.filter((_, i) => i > 0 && i !== resultAt && cells[i]).join(' — ')]
      : item ? [item[1], item[2], item[3]] : null
    if (found) {
      const key = found[0].toUpperCase()
      criteria[key] = criteria[key] ? {covered:false,evidence:'Duplicate result'} :
        {covered:!!found[2].trim() && /^\**(verified|pass(ed)?|met|yes)\**$/i.test(found[1].trim()), evidence:found[2].trim()}
    }
  }
  const items = Object.values(criteria)
  return items.length ? { criteria, complete: items.every(c => c.covered) } : null
}
function latestAcceptance(paths) {
  return paths.filter(p => /^visit-\d+\/acceptance\.md$/.test(p)).sort((a, b) => Number(a.split('/')[0].slice(6)) - Number(b.split('/')[0].slice(6))).at(-1) || null
}
function namedReports(job) {
  const members = new Map(), latest = new Map()
  for (const run of job.steps || []) {
    const place = run.workspaceRun
    if (!place?.resultName || isToolRun(run)) continue
    const name = JSON.stringify([place.workspace,place.resultName])
    members.set('visit-'+place.visit+'/'+run.step+'.md',name)
    latest.set(name,Math.max(latest.get(name)||0,place.visit))
  }
  return {members,latest}
}
function reportCoverage(job, texts) {
  const {members,latest} = namedReports(job)
  const visit = p => Number(p.split('/')[0].slice(6))
  const paths = Object.keys(texts).filter(p => /^visit-\d+\/[^/]+\.md$/.test(p)).sort((a,b) => visit(a)-visit(b))
  let build, review
  for (const path of paths) {
    const header = /^## (Build|Review) evidence ([0-9a-f]{40})\s*$/m.exec(texts[path])
    if (!header) continue
    const values = acceptanceCoverage(texts[path].slice(header.index).split(/\n## /)[0])?.criteria || {}
    const next = latest.get(members.get(path))
    const entry = {visit:next || visit(path), sha:header[2], values:next > visit(path) ? {} : values}
    if (header[1] === 'Build') { build = entry; review = null }
    else review = entry
  }
  if (!build && !review) {
    const legacy = latestAcceptance(paths)
    const old = legacy && acceptanceCoverage(texts[legacy])
    return old && {...old,visit:visit(legacy)}
  }
  const agreed = (job.cardFields || []).flatMap(f => (f.scenarios || []).map(ac => ({id:ac.id,visit:f.visit ?? job.cardFieldsVisit ?? 0})))
  const ids = agreed.length ? agreed : [...new Set([...Object.keys(build?.values || {}),...Object.keys(review?.values || {})])].map(id=>({id,visit:0}))
  const sha = job.publishedHead || build?.sha || review?.sha
  const current = (entry,ac) => entry?.sha === sha && entry.visit > ac.visit ? entry.values[ac.id] : null
  if (review && build && review.visit <= build.visit) review = null
  const criteria = {}, builds = {}
  for (const ac of ids) {
    builds[ac.id] = current(build, ac)
    criteria[ac.id] = current(review, ac)
  }
  return {criteria, builds, visit:review?.visit || 0, sha, complete:ids.length > 0 && ids.every(ac=>criteria[ac.id]?.covered)}
}
function evidenceLines(coverage,id) {
  const line = (role,item) => '<p><b>'+role+'</b> '+(!item?'Unverified':(item.covered?'Pass':'Gap')+' · '+esc(item.evidence))+'</p>'
  return line('Build',coverage.builds[id])+line('Review',coverage.criteria[id])
}
function coverageSummary(coverage) {
  if (coverage.builds) return Object.values(coverage.criteria).filter(i=>i?.covered).length + ' of ' + Object.keys(coverage.criteria).length + ' verified by Review · ' + coverage.sha.slice(0,8)
  const items = Object.values(coverage.criteria)
  return `${items.filter(i => i.covered).length} of ${items.length} verified by the acceptance step`
}
function specView(src, job) {
  if (!src.trim()) return '<p class="note">The spec is not available yet.</p>'
  return `<article class="md spec-prose"><span class="doc-ref">Specification</span>${job.coverage ? `<p class="note">${esc(coverageSummary(job.coverage))}</p>` : ''}${markdown(src.replace(/^(\s*# )Spec:\s*/i, '$1'), true, { specJob: job })}</article>`
}
function checkChips(job, repo) {
  const chips = []
  const board = job.workflow?.currentWorkspace || job.workflow?.workspace, latest = new Map()
  for (const [i, ev] of (job.events || []).entries()) if (ev.outcome && ev.stepId && (!board || !ev.workspace || ev.workspace === board)) latest.set(ev.stepId, i)
  for (const [id, index] of latest) {
    const step = repo?.stepDefinitions?.[id], name = step?.name || id, outcome = job.events[index].outcome
    chips.push(`<span class="chk">${avatar(step?.marker?.icon || stepColumn(repo, id)?.icon || 'job', outcome, false, name, routeTone(job, index))}<span>${esc(name)} <b>${esc(outcome)}</b></span></span>`)
  }
  return chips.length ? `<div class="checks">${chips.join('')}</div>` : '<p class="note">No checks have run yet.</p>'
}
// The summary column: why it waits, what was checked, and what the change is — the approver's
// pr.md when there is one, else what the spec says.
async function reviewSummary(repo, { job, files }) {
  const has = new Set(files.map((f) => f.path))
  const wanted = ['pr.md', 'spec.md'].filter((p) => has.has(p))
  const text = Object.fromEntries(await Promise.all(wanted.map(async (p) => [p, await readJobFile(repo.id, job.id, p)])))
  const md = (src, inCriteria = false, specJob = null) => `<div class="md">${markdown(src, true, { inCriteria, specJob })}</div>`
  let html = ''
  if (job.stage === 'needs-human' || prNeedsHuman(job))
    html += `<div class="actions"><h4>Why it waits for you</h4>${job.note ? md(job.note) : ''}</div>`
  html += `<h4 class="rv-h">Checks</h4>${checkChips(job, repo)}`
  if (job.cardFields?.some(f=>f.scenarios)) html += await cardDetailsHtml(repo,job,files)
  if (text['pr.md']) return html + `<h4 class="rv-h">The change</h4>${md(text['pr.md'])}`
  const asked = section(text['spec.md'], 'Summary'), stories = section(text['spec.md'], 'User stories'),
    acceptance = section(text['spec.md'], 'Acceptance criteria')
  if (asked) html += `<h4 class="rv-h">What was asked</h4>${md(asked)}`
  if (stories) html += `<h4 class="rv-h">User stories</h4>${md(stories, false, job)}`
  if (acceptance && !job.cardFields?.some(f=>f.scenarios)) html += `<h4 class="rv-h">Acceptance criteria</h4>${md(acceptance, true, job)}`
  return html
}
function reviewFooter(job, repo, live) {
  if (prNeedsHuman(job)) return pullRequestLink(job.pullRequest.url)
  if (job.mergeCommit) return `<p class="note">Merged into ${esc(job.base)} as ${esc(job.mergeCommit.slice(0, 9))}.</p>`
  if (completedCard(job)) return '<p class="note">Completed.</p>'
  if (decisionLabel(job, repo, live) && !stopOnly(job)) return actionButton(job, repo, live)
  if (job.stage === 'needs-human') return DEMO_MODE
    ? '<p class="note">This example is read-only. Choose Respond on another job in Jobs to try answering a question.</p>'
    : '<p class="note">A decision is pending. No response action is available here. Open the card to check its latest instructions.</p>'
  return `<p class="note">Current stage: ${esc(job.stage)}.</p>`
}
function openReview(repoId, jobId, returnFocus) {
  reviewing = { repo: repoId, job: jobId, returnFocus, drawn: null }
  $('rv-sum').innerHTML = '<p class="note">Reading the job…</p>'
  $('rv-chg').innerHTML = '<p class="note">Reading the diff…</p>'
  $('review').hidden = false; $('rv-scrim').hidden = false
  document.body.classList.add('reviewing')
  $('review').querySelector('.close').focus()
  return renderReview()
}
function closeReview() {
  if (!reviewing) return
  const back = reviewing.returnFocus
  reviewing = null
  $('review').hidden = true; $('rv-scrim').hidden = true
  document.body.classList.remove('reviewing')
  back?.focus?.()
  if(open?.tab==='changes') { openText=null; refreshDrawer() }
}
// Drawn once per state of the job, so a poll never moves what someone is reading.
async function renderReview() {
  const entry = locate(reviewing)
  if (!entry) {
    if (reviewing && reviewing.drawn !== GONE) { reviewing.drawn = GONE; setHtml($('rv-foot'), GONE) }
    return
  }
  const { job, live, repo } = entry
  $('rv-head').className = `rv-head t-${job.type || 'none'}`
  setHtml($('rv-top'), `${typeTag(job)}<span class="meta">#${esc(job.id.split('-')[0])} · ${esc(repo.name)}</span>`)
  $('rv-title').textContent = job.title
  const stageCls = job.stage === 'needs-human' ? 'warn' : completedCard(job) ? 'done' : ''
  setHtml($('rv-meta'), [`<span class="pill ${stageCls}">${esc(job.stage)}</span>`,
    `<span class="pill code">${esc(job.branch)} → ${esc(job.base)}</span>`,
    costOf(job) ? `<span class="pill">${esc(costOf(job))}</span>` : '', `<span class="pill">${ago(job.created, job.ended)}</span>`].join(''))
  setHtml($('rv-foot'), reviewFooter(job, repo, live))
  // What the two columns are drawn from. job.updated is not part of it: it moves with every agent event.
  const state = JSON.stringify([repo.id, job.id, job.stage, job.decision, job.note, job.publishedHead, job.mergeCommit, job.workflow?.visit, entry.files])
  if (reviewing.drawn === state) return
  reviewing.drawn = state
  const [summary, diff] = await Promise.all([reviewSummary(repo, entry), jobDiff(repo.id, job)])
  if (reviewing?.drawn !== state) return
  const changes = changesHtml(diff, 'rv',reviewKey(repo,job))
  if (reviewing.sum !== summary) { reviewing.sum = summary; $('rv-sum').innerHTML = summary }
  if (reviewing.chg !== changes) { reviewing.chg = changes; $('rv-chg').innerHTML = changes }
}
