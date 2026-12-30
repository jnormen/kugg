// ---- A job's journey ------------------------------------------------------------------------
// What a human did, and how a job ended, as the timeline's events say it: label, icon, tone, and
// whether the time before it was spent waiting for that human.
const ASKED = [null, 'Needs you', 'human', 'warn', false]
const MOMENTS = [
  [/^Human answered:/, 'You answered', 'human', 'good', true],
  [/^Human requested changes:/, 'You: rework', 'human', 'warn', true],
  [/^Entered (merged|done)$/, 'Done', 'done', 'done', false],
  [/^Entered rejected$/, 'Rejected', 'failed', 'stop', false],
  [/^Failed in/, 'Failed', 'failed', 'stop', false],
  [/^Stopped by the owner in/, 'Stopped manually', 'stopped', 'stop', false],
  [/^Stopped in/, 'Stopped', 'stopped', 'warn', false],
  [/^Resumed with instructions:/, 'Resumed', 'job', '', true],
  [/^Resumed in /, 'Resumed', 'job', '', true],
]
const stepTone = (s) => s.status === 'running' ? 'now' : s.status === 'done' ? 'good' : s.status === 'stopped' ? 'warn' : 'stop'
const stepLine = (s) => [s.step, ...(s.models || []), s.turns != null ? `${s.turns} turns` : '', s.tokensReported ? `${compact(s.outputTokens || 0)} tokens out` : '',
  usdOf(s) !== null ? `$${usdOf(s).toFixed(2)}` : s.costNote || '', s.status === 'done' ? '' : s.status].filter(Boolean).join(' · ')

// The points on a job's line, in the order they were reached: every agent or tool run (the members
// of a parallel step are one point, since they run at once), and what a human did. Each point knows how long it took, and how long nothing ran before it started.
function journey(job) {
  const points = [{ label: 'Added', icon: 'job', tone: 'good', start: ms(job.created), end: ms(job.created), text: 'the request was put on the board' }]
  const reviews = new Map()
  // A visit's tone: where its outcome led, read from the event logged when it ended.
  const routed = (meta, end) => {
    const index = meta && end !== null ? (job.events || []).findIndex((ev) => ev.outcome && ev.stepId === meta.stepId && ms(ev.at) >= end - 1000) : -1
    return index < 0 ? null : routeTone(job, index) === 'PASS' ? 'good' : 'warn'
  }
  for (const s of job.steps || []) {
    const start = ms(s.started), end = s.ended ? ms(s.ended) : null
    const meta = s.workspaceRun
    if (!meta?.parallel) {
      // A step that runs several members in turn (an agent, then a tool) names each of them.
      const shared = meta && (job.steps || []).some((o) => o.workspaceRun?.visit === meta.visit && o.workspaceRun.stepId === meta.stepId && o.step !== s.step)
      const label = shared ? `${meta.stepName} · ${s.step}` : meta?.stepName || s.step
      points.push({ label, icon: meta?.icon || 'job', tone: s.status === 'done' && routed(meta, end) || stepTone(s), start, end, steps: [s], text: stepLine(s) })
    } else {
      if (!reviews.has(meta.visit)) reviews.set(meta.visit, { label: meta.stepName || 'Parallel agents', icon: meta.icon || 'job', steps: [] })
      reviews.get(meta.visit).steps.push(s)
    }
  }
  for (const p of reviews.values()) {
    const running = p.steps.some((s) => s.status === 'running')
    p.start = Math.min(...p.steps.map((s) => ms(s.started)))
    p.end = running ? null : Math.max(...p.steps.map((s) => s.ended ? ms(s.ended) : ms(s.started)))
    const results = p.steps.map(s => s.status)
    p.tone = running ? 'now' : results.some(v => ['error','timeout','stalled'].includes(v)) ? 'stop'
      : routed(p.steps[0].workspaceRun, p.end) || (results.includes('stopped') ? 'warn' : 'good')
    p.text = `${new Set(p.steps.map(s => s.step)).size} agents in parallel — ` + p.steps.map((s) => `${s.step} ${s.status}${s.ended ? ` ${span(ms(s.ended) - ms(s.started))}` : ''}${s.costUsd != null ? ` $${Number(s.costUsd).toFixed(2)}` : ''}`).join(' · ')
    points.push(p)
  }
  let waitStart = null
  for (const ev of job.events || []) {
    const at = ms(ev.at), moment = ev.asksOwner ? ASKED : MOMENTS.find(([pattern]) => pattern.test(ev.text))
    if (moment) {
      points.push({ label: moment[1], icon: moment[2], tone: moment[3], start: at, end: at, text: ev.text, human: moment[4],
        waitStart: moment[4] ? waitStart : null })
      if (moment[1] === 'Needs you') waitStart = at
      else if (moment[4]) waitStart = null
    }
  }
  if (waitStart !== null && job.stage === 'needs-human')
    points.push({label:'Waiting for you', icon:'human', tone:'warn', start:waitStart, end:null, activeWait:true, text:job.note || 'Waiting for your answer'})
  points.sort((a, b) => (a.end ?? Infinity) - (b.end ?? Infinity) || a.start - b.start)
  points.forEach((p, i) => {
    const before = i ? points[i - 1].end ?? points[i - 1].start : p.start
    const idle = Math.max(0, p.start - before)
    // A moment has no length of its own: what it took is the time since the point before it.
    p.took = p.end === null ? null : p.steps ? p.end - p.start : idle
    p.waited = p.human ? (p.waitStart != null ? p.start - p.waitStart : idle) : p.steps ? (idle > 60000 ? idle : 0) : 0
  })
  return points
}

let journeyDetails = []
let journeyReadSeq = 0
function matchMomentFile(files, kind, at, occurrence) {
  const re = new RegExp(`^${kind}-(\\d+)\\.md$`)
  const list = (files || []).filter((f) => re.test(f.path)).sort((a, b) => Number(re.exec(a.path)[1]) - Number(re.exec(b.path)[1]))
  if (!list.length) return null
  const timed = list.filter((f) => f.written).map((f) => ({ f, diff: Math.abs(ms(f.written) - at) })).sort((a, b) => a.diff - b.diff)
  if (timed[0] && timed[0].diff <= 120000) return timed[0].f
  return list[occurrence] || list.at(-1)
}
function stripLogTail(text, hasLog) {
  return hasLog ? (text || '').replace(/,\s*or see\s+[^\r\n]+$/, '.') : (text || '')
}
function journeyDetail(job, p, files, counts, repo) {
  const timing = `${clock(p.start)}${p.end !== null && p.end !== p.start ? ` → ${clock(p.end)}` : ''}${
    p.activeWait ? ', waiting for your response' : p.took === null ? ', running' : (p.steps || p.took >= 1000) ? `, took ${span(p.took)}` : ''}${
    p.waited ? ` after ${span(p.waited)} of waiting` : ''}`
  const text = `${timing} — ${p.text}`
  const events = job.events || []
  const fileList = files || []
  const findReport = (s) => {
    const visit = s.workspaceRun?.visit
    if (visit) {
      const exact = fileList.find((f) => f.path === `visit-${visit}/${s.step}.md`)
      if (exact) return exact
    }
    const end = s.ended ? ms(s.ended) : ms(s.started)
    const ev = events.find((e) => Math.abs(ms(e.at) - end) <= 15000 && /(?:visit-\d+\/)?[\w-]+\.md\b/.test(e.text))
    const mentioned = ev?.text.match(/(?:visit-\d+\/)?[\w-]+\.md\b/)?.[0]
    if (mentioned) {
      const hit = fileList.find((f) => f.path === mentioned || f.path.endsWith(`/${mentioned}`))
      if (hit) return hit
    }
    if (visit) {
      const inVisit = fileList.filter((f) => f.path.startsWith(`visit-${visit}/`) && f.path.endsWith('.md'))
      if (inVisit.length === 1) return inVisit[0]
    }
    return null
  }
  const routeNote = (meta, end) => {
    if (!meta || end === null) return ''
    const ev = events.find((e) => e.outcome && e.stepId === meta.stepId && ms(e.at) >= end - 1000 && ms(e.at) <= end + 15000)
    if (!ev) return ''
    const id = ev.destination
    const destName = !id ? '' : id === 'needs-human' ? 'Needs you'
      : repo?.stepDefinitions?.[id]?.name || (repo && stepColumn(repo, id)?.name) || id
    return `${ev.outcome}${destName ? ` → ${destName}` : ''}`
  }
  if (p.steps?.length === 1) {
    const s = p.steps[0]
    const file = findReport(s)
    const end = p.end ?? p.start
    const outcome = routeNote(s.workspaceRun, p.end) || (s.outcome && s.outcome !== 'completed' ? s.outcome : '')
    const problemEvent = s.status !== 'done'
      ? events.find((e) => /^(?:Failed in|Stopped)/.test(e.text) && Math.abs(ms(e.at) - end) <= 15000)
        || events.find((e) => /(?:failed|timed out|stalled|stopped)/i.test(e.text) && Math.abs(ms(e.at) - end) <= 15000)
      : null
    const latestInterrupted = s.status !== 'done' && (job.steps || []).filter((step) => step.status !== 'done').at(-1) === s
    const rawNote = problemEvent ? problemEvent.text : latestInterrupted && job.note ? job.note : ''
    const note = rawNote ? stripLogTail(rawNote.replace(STOPPED_BY_OWNER, 'Stopped manually'), Boolean(s.log)) : ''
    const recent = (s.recent || []).slice(-3)
    return {
      title: p.label, timing, sub: p.text, text, outcome, tone: p.tone,
      file, fileLabel: 'Open report', log: s.log || null, logTitle: s.step,
      note, recent, status: s.status, rejected: !!s.reportRejected,
    }
  }
  if (p.steps?.length > 1) {
    const outcome = routeNote(p.steps[0].workspaceRun, p.end)
    const members = p.steps.map((s) => ({
      name: s.step, status: s.status, outcome: s.outcome || '',
      file: findReport(s), log: s.log || null, recent: (s.recent || []).slice(-1),
    }))
    return { title: p.label, timing, sub: p.text, text, outcome, tone: p.tone, members }
  }
  let file = null, fileLabel = 'Open report', note = p.text, log = null, logTitle = ''
  if (p.label === 'Added') {
    file = fileList.find((f) => f.path === 'feature.md') || null
    fileLabel = 'Open request'
    note = ''
  } else if (p.label === 'Needs you' || p.label === 'Waiting for you') {
    const k = counts.question++; file = matchMomentFile(fileList, 'question', p.start, k)
    fileLabel = 'Open question'
    note = p.text.replace(/^Waiting for a response:\s*/i, '')
  } else if (p.label === 'You answered' || p.label === 'You: rework') {
    const k = counts.response++; file = matchMomentFile(fileList, 'response', p.start, k)
    fileLabel = 'Open answer'
    note = p.text.replace(/^Human (?:answered|requested changes):\s*/i, '')
  } else if (p.label === 'Resumed') {
    const k = counts.instructions++
    if (/^Resumed with instructions:/i.test(p.text)) {
      file = matchMomentFile(fileList, 'instructions', p.start, k)
      fileLabel = 'Open instructions'
      note = p.text.replace(/^Resumed with instructions:\s*/i, '')
    }
  } else if (p.label === 'Failed' || p.label === 'Stopped' || p.label === 'Stopped manually') {
    const interrupted = [...(job.steps || [])].reverse().find((s) => s.status !== 'done' && s.log && (!s.ended || ms(s.ended) <= p.start + 5000))
    if (interrupted) { log = interrupted.log; logTitle = interrupted.step }
    note = stripLogTail(p.text.replace(STOPPED_BY_OWNER, 'Stopped manually'), Boolean(log))
  } else if (p.label === 'Merged' || p.label === 'Done') {
    file = fileList.find((f) => f.path === 'summary.md') || fileList.find((f) => f.path === 'pr.md') || null
    fileLabel = file?.path === 'pr.md' ? 'Open pull request note' : 'Open summary'
    note = ''
  }
  return { title: p.label, timing, sub: '', text, tone: p.tone, file, fileLabel, log, logTitle, note }
}
// The job as a line with stations. The line runs left to right, turns down into the next row and runs back, so it is one line
// from the request to the merge. The time on each stretch is what it took to reach the point
// after it. width is the room there is: it decides how many points fit in a row.
function journeyHtml(job, points, width, files = [], repo = null) {
  if (points.length < 2) return ''
  const counts = { question: 0, response: 0, instructions: 0 }
  journeyDetails = points.map((p) => journeyDetail(job, p, files, counts, repo))
  const PITCH = 156, SIDE = 92, ROW = 152, TOP = 50, STATION = 13, TURN = 26, NAME_WIDTH = 17
  const cols = Math.max(3, Math.min(7, Math.floor(((width || 900) - 2 * SIDE) / PITCH) + 1))
  const rows = []
  for (let k = 0; k < points.length; k += cols) rows.push(points.slice(k, k + cols).map((_, c) => k + c))
  const W = 2 * SIDE + (cols - 1) * PITCH, H = TOP + (rows.length - 1) * ROW + 90
  const at = []
  rows.forEach((row, r) => row.forEach((i, c) => { at[i] = { x: r % 2 ? SIDE + (cols - 1 - c) * PITCH : SIDE + c * PITCH, y: TOP + r * ROW, r } }))
  // A name too long for the room between two stations goes on in a second line.
  const lines = (name) => name.split(' ').reduce((out, word) => {
    const joined = (out.at(-1) + ' ' + word).trim()
    if (joined.length > NAME_WIDTH && out.at(-1) && out.length < 2) out.push(word); else out[out.length - 1] = joined
    return out
  }, [''])
  let rail = '', labels = ''
  for (let i = 1; i < points.length; i++) {
    const a = at[i - 1], b = at[i], p = points[i]
    const running = p.took === null && !p.activeWait
    // Inside SVG an HTML <span> (what since() returns) ends the SVG for the parser: every point
    // after it would render as loose text, so the running stretch ticks in a <tspan>.
    const startedAt = new Date(p.start).toISOString()
    const shown = p.took === null ? ago(startedAt) : span(p.took)
    const time = p.took === null ? `<tspan data-since="${esc(startedAt)}">${esc(shown)}</tspan>` : esc(shown)
    let d, x, y
    if (a.r === b.r) {
      d = `M ${a.x} ${a.y} L ${b.x} ${b.y}`
      x = (a.x + b.x) / 2; y = a.y
      if (p.waited && !p.human) labels += `<text class="w" x="${x}" y="${y - 17}" text-anchor="middle">waited ${esc(span(p.waited))}</text>`
    } else {
      // The turn: out to the side, a rounded corner down, and a rounded corner back in.
      const out = a.r % 2 === 0 ? 1 : -1, edge = out > 0 ? W - 28 : 28
      d = `M ${a.x} ${a.y} L ${edge - out * TURN} ${a.y} Q ${edge} ${a.y} ${edge} ${a.y + TURN} L ${edge} ${b.y - TURN} Q ${edge} ${b.y} ${edge - out * TURN} ${b.y} L ${b.x} ${b.y}`
      x = edge; y = (a.y + b.y) / 2
    }
    rail += `<path class="rail ${running ? 'now' : p.tone}" d="${d}"/>`
    const room = Math.max(shown.length, 4) * 6.6 + 18
    labels += `<g class="took" transform="translate(${x} ${y})"><rect x="${-room / 2}" y="-10" width="${room}" height="20" rx="10"/><text y="4" text-anchor="middle">${time}</text></g>`
  }
  const stations = points.map((p, i) => {
    const { x, y } = at[i], cost = p.steps ? money(p.steps) : null, name = lines(p.label)
    return `<g class="jpt ${p.tone}" data-j="${i}" tabindex="0" role="button" aria-pressed="false" aria-label="${esc(`${journeyDetails[i].title}: ${journeyDetails[i].text}`)}" transform="translate(${x} ${y})">
      <rect class="hit" x="-52" y="-22" width="104" height="${64 + name.length * 14}" rx="8"/>
      <circle class="ring" r="${STATION + 5}"/><circle class="dot" r="${STATION}"/>
      ${Object.hasOwn(ICON, p.icon) ? `<svg class="i" x="-7" y="-7" width="14" height="14" viewBox="0 0 24 24" aria-hidden="true">${iconPath(p.icon)}</svg>` : `<text text-anchor="middle" y="4">${esc(p.icon)}</text>`}
      ${name.map((line, n) => `<text class="name" y="${36 + n * 14}" text-anchor="middle">${esc(line)}</text>`).join('')}
      <text class="when" y="${38 + name.length * 14}" text-anchor="middle">${esc(clock(p.end ?? p.start))}${cost === null ? '' : ` · $${cost.toFixed(2)}`}</text></g>`
  }).join('')
  return `<div class="journey"><svg class="route" width="${W}" height="${H}" viewBox="0 0 ${W} ${H}" role="group" aria-label="The job's journey, step by step">${rail}${labels}${stations}</svg></div>
    <div class="jread" id="j-read">Select a step for its report and log.</div>`
}

// ---- The trace: when each step ran, on one time axis ---------------------------------------
let ganttDetails = []
const TICK_STEPS = [1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 14400].map((sec) => sec * 1000)
function ganttHtml(job, entry) {
  const bars = []
  for (const s of job.steps || [])
    bars.push({ run: s, label: s.step, start: ms(s.started), end: s.ended ? ms(s.ended) : null,
      icon:s.workspaceRun?.icon || (Object.hasOwn(ICON,s.step) ? s.step : 'reviewer'), model:(s.models || []).join(' → ') || s.tool,
      activity:s.workspaceRun?.stepName || s.step, status:s.status, visit:s.workspaceRun?.visit,
      kind: !['done', 'running'].includes(s.status) ? 'bad' : isToolRun(s) ? 'tool' : 'agent', text: stepLine(s) })
  const points = journey(job)
  for (const p of points) {
    if (p.activeWait) bars.push({ label:'Waiting for you', start:p.start, end:null, kind:'wait', text:p.text })
    if (p.waited && p.human) bars.push({ label: 'Waiting for you', start: p.start - p.waited, end: p.start, kind: 'wait', text: `${p.label} — ${p.text}` })
    // A pause between steps belongs to the run that ended it, so it shares that run's row.
    else if (p.waited) bars.find((b) => b.run && p.steps.includes(b.run) && b.start === p.start).pause = p.waited
  }
  if (!bars.length) return ''
  const t0 = ms(job.created)
  const t1 = Math.max(job.ended ? ms(job.ended) : now(), ...bars.map((b) => b.end ?? now()))
  const total = Math.max(t1 - t0, 1000)
  const pct = (t) => `${(((t - t0) / total) * 100).toFixed(3)}%`
  const step = TICK_STEPS.find(v => total / v <= 7) || Math.ceil(total / (6 * 86400000)) * 86400000
  const ticks = []
  for (let t = 0; t <= total; t += step) ticks.push(t)
  bars.sort((a, b) => a.start - b.start)
  ganttDetails = bars.map((b) => ({ title: b.label,
    text: `${clock(new Date(b.start).toISOString())} → ${b.end ? clock(new Date(b.end).toISOString()) : (b.kind === 'wait' ? 'waiting' : 'running')}, ${span((b.end ?? now()) - b.start)}${b.pause ? `, after a pause of ${span(b.pause)}` : ''} — ${b.text}` }))
  const rows = bars.map((b, i) => {
    const width = `max(3px, ${(((b.end ?? now()) - b.start) / total * 100).toFixed(3)}%)`
    const tone = {agent:'--accent',tool:'--t-task',wait:'--warn',bad:'--stop'}[b.kind]
    const glyph = b.icon || (b.kind === 'wait' ? 'human' : 'job')
    const subtitle = b.model || ''
    const pause = !b.pause ? '' : `<i class="g-pause" style="left:${pct(b.start - b.pause)};width:${(b.pause / total * 100).toFixed(3)}%">${b.pause / total > .09 ? `<span>${span(b.pause)}</span>` : ''}</i>`
    const state = b.status || (b.kind === 'wait' ? 'waiting' : b.kind === 'bad' ? 'failed' : b.end ? 'done' : 'running')
    const mark = state === 'done' ? '✓' : state === 'running' ? '●' : state === 'waiting' ? '◷' : '×'
    const evaluate = Evaluations.visitButton(entry, b.visit)
    return `<div class="g-row${b.kind === 'wait' ? ' wait' : ''}" style="--tone:var(${tone})" data-g="${i}" tabindex="0" role="${evaluate ? 'group' : 'img'}" aria-label="${esc(`${ganttDetails[i].title}: ${state}, ${ganttDetails[i].text}`)}">
      <span class="lbl"><i aria-hidden="true">${configuredIcon(glyph)}</i><span><b>${esc(b.label)}</b>${subtitle ? `<small title="${esc(subtitle)}">${esc(subtitle)}</small>` : ''}</span></span>
      <span class="g-track">${pause}<i class="g-bar ${b.kind} ${!b.end && b.kind !== 'wait' ? 'running' : ''}" style="left:${pct(b.start)};width:${width}"><span>${mark} ${esc(b.activity || b.label)}</span></i></span>
      <span class="dur">${b.end ? esc(span(b.end - b.start)) : since(new Date(b.start).toISOString())}${evaluate}</span></div>`
  }).join('')
  const legend = [['agent', 'Agent run'], ['tool', 'Tool run'], ['bad', 'Failed or stopped run'], ['wait', 'Waiting for you'], ['pause', 'Pause between steps']]
    .filter(([kind]) => bars.some((b) => b.kind === kind || b[kind]))
    .map(([kind, label]) => `<span><i class="${kind}"></i>${label}</span>`).join('')
  return `<h4 class="runs-h">Trace</h4><div class="g-legend">${legend}</div>
    <div class="gantt"><div class="g-axis"><span>Activity</span><span class="scale">${ticks.map((t) => `<span style="left:${(t / total * 100).toFixed(3)}%${t / total > .88 ? ';transform:translateX(-100%)' : ''}">${span(t).replace(/ 00[ms]$/,'')}</span>`).join('')}</span><span>Elapsed</span></div>
      <div class="g-ticks" aria-hidden="true">${ticks.map((t) => `<i style="left:${(t / total * 100).toFixed(3)}%"></i>`).join('')}</div>${rows}</div>
    <div class="jread" id="g-read">Each bar is when a step ran, from the request (0) to ${job.ended ? 'the end' : 'now'}. Point at a row, or tab to it, for its details.</div>`
}

// The read-out under the line. Clicking a station pins its summary and report/log actions so moving
// the pointer into the box does not replace it; pointing previews while nothing is pinned.
function journeyHeadHtml(detail) {
  const tone = detail.tone === 'good' ? 'ok' : detail.tone === 'stop' ? 'stop' : detail.tone === 'warn' ? 'warn' : ''
  const meta = [detail.timing, detail.sub].filter(Boolean).join(' — ')
  return `<div class="jread-head"><b>${esc(detail.title)}</b>${detail.outcome ? `<span class="tag ${tone}">${esc(detail.outcome)}</span>` : ''}<span class="jread-meta">${esc(meta)}</span></div>`
}
function journeyActionsHtml(detail) {
  const buttons = []
  if (detail.file) buttons.push(`<button type="button" class="btn" data-file="${esc(detail.file.path)}">${actionIcon('details')}${esc(detail.fileLabel || 'Open report')}</button>`)
  if (detail.log) buttons.push(`<button type="button" class="btn" data-log="${esc(detail.log)}" data-title="${esc(detail.logTitle || detail.title)}">${actionIcon('details')}Open log</button>`)
  return buttons.length ? `<div class="jread-actions">${buttons.join('')}</div>` : ''
}
function journeyFallbackBody(detail) {
  const parts = []
  if (detail.note) parts.push(`<p class="jread-note">${esc(detail.note)}</p>`)
  if (detail.recent?.length) parts.push(`<ul class="jread-recent">${detail.recent.map((line) => `<li>${esc(line)}</li>`).join('')}</ul>`)
  if (!parts.length && detail.status && detail.status !== 'done')
    parts.push(`<p class="jread-note">${detail.status === 'running' ? 'Still running — no report written yet.' : detail.rejected ? 'Kugg could not accept the report. Open the log for details.' : 'No report written — open the log for details.'}</p>`)
  return parts.length ? `<div class="jread-body">${parts.join('')}</div>` : ''
}
function showJourneyDetail(index, pinned = false) {
  const out = $('j-read'), detail = journeyDetails[index]
  const point = document.querySelector(`.jpt[data-j="${index}"]`)
  if (!detail || !out || !point) return
  document.querySelectorAll('.jpt.on, .jpt.pinned').forEach((el) => {
    el.classList.remove('on', 'pinned')
    el.setAttribute('aria-pressed', 'false')
  })
  point.classList.add('on')
  if (pinned) {
    point.classList.add('pinned')
    point.setAttribute('aria-pressed', 'true')
  }
  const seq = ++journeyReadSeq
  const head = journeyHeadHtml(detail)
  if (detail.members?.length) {
    const renderMembers = (texts) => {
      if (seq !== journeyReadSeq || !$('j-read')) return
      const rows = detail.members.map((m, i) => {
        const summary = texts[i] ? reportHeadline(texts[i]) : m.recent?.[0] || (m.status === 'running' ? 'Working…' : m.status === 'done' ? 'No report.' : m.status)
        const links = [
          m.file ? `<button type="button" class="btn" data-file="${esc(m.file.path)}">Report</button>` : '',
          m.log ? `<button type="button" class="btn" data-log="${esc(m.log)}" data-title="${esc(m.name)}">Log</button>` : '',
        ].filter(Boolean).join('')
        return `<li><b>${esc(m.name)}</b>${m.outcome ? `<span class="tag">${esc(m.outcome)}</span>` : ''}<span>${headlineHtml(summary)}</span>${links ? `<span class="jread-links">${links}</span>` : ''}</li>`
      }).join('')
      out.innerHTML = `${head}<ul class="jread-list">${rows}</ul>`
    }
    renderMembers(detail.members.map(() => null))
    if (open && detail.members.some((m) => m.file)) {
      const repoId = open.repo, jobId = open.job
      Promise.all(detail.members.map((m) => m.file ? reportText(repoId, jobId, m.file) : Promise.resolve(null))).then(renderMembers)
    }
    return
  }
  const actions = journeyActionsHtml(detail)
  if (detail.file && open) {
    const repoId = open.repo, jobId = open.job
    const fallback = journeyFallbackBody(detail)
    out.innerHTML = `${head}${fallback || '<div class="jread-body"><p class="jread-note">Loading summary…</p></div>'}${actions}`
    reportText(repoId, jobId, detail.file).then((text) => {
      if (seq !== journeyReadSeq || !$('j-read')) return
      const excerpt = reportExcerpt(text)
      const body = excerpt ? `<div class="jread-body md">${markdown(excerpt, true)}</div>` : fallback
      out.innerHTML = `${head}${body}${actions}`
    })
    return
  }
  out.innerHTML = `${head}${journeyFallbackBody(detail)}${actions}`
}
function readJourney(target, fromHover = false) {
  const point = target?.closest?.('.jpt, .g-row')
  if (!point) return
  if (point.classList.contains('g-row')) {
    const out = $('g-read'), detail = ganttDetails[Number(point.dataset.g)]
    if (!detail || !out) return
    document.querySelectorAll('.g-row.on').forEach((el) => el.classList.remove('on'))
    point.classList.add('on')
    const title = document.createElement('b')
    title.textContent = detail.title
    out.replaceChildren(title, document.createTextNode(` — ${detail.text}`))
    return
  }
  if (fromHover && open?.journeyIndex != null) return
  showJourneyDetail(Number(point.dataset.j), open?.journeyIndex === Number(point.dataset.j))
}
function toggleJourneyPin(point) {
  if (!point) return
  const index = Number(point.dataset.j)
  if (open) open.journeyIndex = open.journeyIndex === index ? null : index
  showJourneyDetail(index, open?.journeyIndex === index)
}
document.addEventListener('pointerover', (e) => readJourney(e.target, true))
document.addEventListener('focusin', (e) => readJourney(e.target, false))
document.addEventListener('keydown', (e) => {
  if (e.key !== 'Enter' && e.key !== ' ') return
  const point = e.target?.closest?.('.jpt')
  if (!point) return
  e.preventDefault()
  toggleJourneyPin(point)
})

function tiles(job, points) {
  const steps = job.steps || [], reported = steps.filter((s) => s.tokensReported)
  const tokens = reported.reduce((t,s)=>t+tokensOf(s),0)
  const worked = steps.reduce((t, s) => t + (s.ended ? ms(s.ended) - ms(s.started) : 0), 0)
  const waited = points.reduce((t, p) => t + (p.activeWait ? now() - p.start : p.waited || 0), 0)
  const tile = (label, value, note) => `<div class="tile"><div class="tile-label">${label}</div><div class="tile-value">${value}</div><div class="tile-note">${esc(note)}</div></div>`
  return `<div class="tiles">${[
    tile('Total time', job.ended ? span(ms(job.ended) - ms(job.created)) : since(job.created), job.ended ? `${clock(job.created)} → ${clock(job.ended)}` : `since ${clock(job.created)}, not finished`),
    tile('Agents worked', span(worked), [`${steps.length} runs`, job.workflow?.visit ? `${job.workflow.visit} step ${job.workflow.visit === 1 ? 'visit' : 'visits'}` : ''].filter(Boolean).join(' · ')),
    tile('Waited', waited ? span(waited) : '—', waited ? 'for you, or stopped, between steps' : 'no stop between steps'),
    tile('Cost', esc(costOf(job) || '—'), reported.length ? `${compact(tokens)} tokens, cache included` : 'Not reported'),
  ].join('')}</div>`
}

function timelineHtml(job, files, repo, live) {
  const events = job.events || []
  const interactions = (job.interactions || []).slice().reverse()
  const activity = interactions.length ? `<h4 class="runs-h">People</h4><ol class="d-interactions">${interactions.map(a =>
    `<li>${a.actor ? personMark(a.actor) : icon('human')}<span><b>${esc(a.actor || 'Unknown')}</b> · ${activityLabels[a.action] || 'Participated'}${a.visit != null ? ' · visit ' + esc(a.visit) : ''}</span><time>${esc(new Date(a.at).toLocaleString())}</time></li>`).join('')}</ol>` : ''
  if (!events.length) return activity || '<p class="note">No events yet.</p>'
  const rows = events.map((ev, i) => {
    const took = i ? ms(ev.at) - ms(events[i - 1].at) : null
    const path = ev.text.match(/\b[\w-]+\.md\b/)?.[0]
    const report = path && files.some((f) => f.path === path)
      ? `<button class="report-link" data-file="${esc(path)}">Read ${esc(path)}</button>` : ''
    return `<li class="${eventTone(ev)}"><span class="d ${took === null ? 'none' : ''}" title="${took === null ? 'the first event' : 'time since the event before'}">${took === null ? 'start' : `+${span(took)}`}</span>
      <span class="dot">${configuredIcon(eventIcon(ev, repo))}</span>
      <div><div class="a-text">${esc(ev.text.replace(STOPPED_BY_OWNER, 'Stopped manually'))}</div><div class="a-meta">${esc(new Date(ev.at).toLocaleString())} · ${span(ms(ev.at) - ms(job.created))} in</div>${report}</div></li>`
  })
  return `${activity}${ganttHtml(job, {job, repo, live})}<h4 class="runs-h">Events</h4><ol class="tl">${rows.reverse().join('')}</ol>`
}

function runModelDetails(s) {
  if (isToolRun(s)) return 'tool'
  const automatic = /^(auto|automatic)$/i.test(s.requestedModel || '')
  const source = automatic && ['step','member','card'].includes(s.modelSource)
    ? 'Automatic from ' + ({step:'step', member:'agent', card:'job'})[s.modelSource]
    : [modelReason(s), automatic ? null : s.requestedModel].filter(Boolean).join(' · ')
  const configured = [s.tool,source].filter(Boolean).join(' · ')
  const reported = (s.models || []).join(', ') || (automatic ? 'Model not reported' : modelOf(s))
  const level = v => v.charAt(0).toUpperCase()+v.slice(1)
  const effort = s.reportedEffort ? level(s.reportedEffort) : 'not reported'
  const detail = !s.requestedEffort ? 'inherited' : s.requestedEffort === s.reportedEffort ? 'confirmed' : 'requested ' + level(s.requestedEffort)
  const reasoning = automatic || s.requestedEffort || s.reportedEffort ? 'Reasoning ' + effort + ' · ' + detail : ''
  return esc(reported) + [configured,reasoning].filter(Boolean).map(line => '<br><small>'+esc(line)+'</small>').join('')
}

function runsTable(job, width, files = [], repo = null) {
  const steps = job.steps || []
  const waitBanner = waitingForRunner(job) ? `<p class="note">${esc(runnerWaitText(job))}</p>` : ''
  if (!steps.length) return waitBanner ? `<p class="note">${esc(runnerWaitText(job))} No agent has started yet.</p>` : '<p class="note">No agent has run yet.</p>'
  const points = journey(job)
  const n = (v) => Number(v || 0).toLocaleString()
  const na = s => isToolRun(s) ? '<td class="na" colspan="5">a tool: runs without a model</td>'
    : '<td class="na" colspan="4">Tokens unavailable</td><td>'+esc(s.turns ?? '—')+'</td>'
  const time = (s) => s.durationMs != null ? `${Math.round(s.durationMs / 1000)}s` : s.status === 'running' ? since(s.started) : '—'
  // A running row's time counts from its start; the last real agent event is the tooltip, kept current by tick().
  const timeCell = (s) => s.status !== 'running' || s.durationMs != null ? `<td>${time(s)}</td>`
    : s.lastEventAt ? `<td data-title-since="${esc(s.lastEventAt)}" data-before="active " data-after=" ago">${time(s)}</td>`
    : `<td title="No agent activity yet">${time(s)}</td>`
  const cost = s => isToolRun(s) ? '—'
    : usdOf(s) != null ? '$'+usdOf(s).toFixed(4)+' '+knownPriceSource(s)
    : s.estimatedCostUsd != null ? '$'+Number(s.estimatedCostUsd).toFixed(4)+' estimated'
    : s.costNote ? esc(s.costNote) : 'Unknown'
  const detail = (s,k,field) => detailKnown(s,k) ? n(s[field]) : '—'
  const rows = steps.map((s) => `<tr${stoppedByOwner(job, s) ? ' class="by-owner"' : ''}><td><span class="st ${esc(s.status)}"></span>${esc(s.step)}${
      stoppedByOwner(job, s) ? `<span class="run-stopped" title="You stopped this run">${icon('stopped')}Stopped manually</span>` : ''}${
      s.log ? `<button type="button" class="log-link" data-log="${esc(s.log)}" data-title="${esc(s.step)}">log</button>` : ''}</td>
    <td>${s.phases?.length?'<small>'+esc(phaseSummary(s))+'</small><br>':''}${runModelDetails(s)}</td>
    ${s.tokensReported ? `<td>${n(s.inputTokens)}</td><td>${n(s.outputTokens)}</td><td>${detail(s,'cacheRead','cacheReadTokens')} / ${detail(s,'cacheWrite','cacheWriteTokens')}</td><td>${detail(s,'reasoning','thinkingTokens')}</td><td>${esc(s.turns ?? '—')}</td>` : na(s)}
    <td>${cost(s)}</td>${timeCell(s)}</tr>`).join('')
  const reported = steps.filter((s) => s.tokensReported)
  const sum = (k) => reported.reduce((t, s) => t + Number(s[k] || 0), 0)
  const agents = steps.filter(s=>!isToolRun(s))
  const usd = money(agents)
  const partial=agents.some(s=>usdOf(s)==null)
  const totalOf = (field,key) => reported.length && reported.every(s=>!key || detailKnown(s,key)) ? n(sum(field)) : '—'
  const totalMs = steps.reduce((t, s) => t + Number(s.durationMs || 0), 0)
  const total = `<tr class="total"><td>Total</td><td>${steps.length} runs</td><td>${totalOf('inputTokens')}</td><td>${totalOf('outputTokens')}</td>
    <td>${totalOf('cacheReadTokens', 'cacheRead')} / ${totalOf('cacheWriteTokens', 'cacheWrite')}</td><td>${totalOf('thinkingTokens', 'reasoning')}</td><td>${agents.length && agents.every(s=>s.turns!=null) ? agents.reduce((t,s)=>t+s.turns,0) : '—'}</td>
    <td>${usd === null ? '—' : `$${usd.toFixed(4)}${partial?' + unknown':''}`}</td><td>${steps.every(s=>s.durationMs!=null) ? Math.round(totalMs / 1000)+'s' : '—'}</td></tr>`
  const live = steps.filter((s) => s.status === 'running' && (s.recent || []).length)
  return `${waitBanner}${tiles(job, points)}${journeyHtml(job, points, width, files, repo)}<h4 class="runs-h">Every agent and tool run ${handbookHelp('metrics')}</h4><table class="runs"><thead><tr><th>Step</th><th>Model</th><th>In</th><th>Out</th><th>Cache read / write</th><th>Thinking</th><th>Turns</th><th>Cost</th><th>Time</th></tr></thead>
    <tbody>${rows}${total}</tbody></table>
    <p class="runs-note" data-spend>${esc(spendBreakdown(agents))}</p>
    <p class="runs-note">Tokens reported for ${reported.length} of ${agents.length} agent runs · Prices known for ${agents.filter(s=>usdOf(s)!=null).length} of ${agents.length}. Totals include available values only. Reasoning is included in output. Estimates are excluded.</p>
    ${live.map((s) => `<div class="now-box"><h4>${esc(s.step)} — now</h4><ol>${s.recent.map((r) => `<li>${esc(r)}</li>`).join('')}</ol></div>`).join('')}`
}
