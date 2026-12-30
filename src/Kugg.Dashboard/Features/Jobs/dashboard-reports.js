// ---- Reports: what each step's agents and tools wrote ---------------------------------------
// The engine asks every member of a step for a report in visit-N/<member>.md; a tool's report is
// what it printed. They read as the card's story: what was asked, each visit to a step with the
// reports its members wrote and the owner's answers, then what came out. A folded report shows its
// first summary line; unfolded, the whole report with the model that wrote it and the run's log.
const reportTexts = new Map()
let reportRepo, reportJob
function reportText(repoId, jobId, file) {
  if (repoId !== reportRepo || jobId !== reportJob) {
    reportTexts.clear()
    reportRepo = repoId
    reportJob = jobId
  }
  const cached = reportTexts.get(file.path)
  if (cached && cached.written === file.written) return cached.text
  const text = readJobFile(repoId, jobId, file.path).catch(() => null)
  const entry = {written: file.written, text}
  reportTexts.set(file.path, entry)
  text.then(result => {
    if (result === null && reportTexts.get(file.path) === entry) reportTexts.delete(file.path)
  })
  return text
}
// What a report says in one line: the first line under its Summary, past a verdict line (GATE: PASS),
// or for a tool the first line it printed.
function reportHeadline(text) {
  const lines = (text || '').replace(/\r/g, '').split('\n').map((l) => l.trim()).filter(Boolean)
  if (/^`[^`]+` exited with -?\d+\.$/.test(lines[0] || '')) return lines.find((l, i) => i > 0 && !l.startsWith('```')) || lines[0]
  const at = lines.findIndex((l) => /^#+\s+Summary\b/i.test(l))
  const line = (at >= 0 ? lines.slice(at + 1) : lines).find((l) => !/^#|^```|^\||^[A-Z][A-Z_ ]*:\s*\S+$/.test(l)) || ''
  return line.replace(/^[-*]\s+|^\d+\.\s+/, '').replace(/\*\*|`/g, '')
}
// A reviewer may lead its Summary with a rating. Keep its label and colour in the report.
function headlineHtml(line) {
  const match = /^(🟢|🟡|🔴) (.{1,60}? (?:10(?:\.0)?|[0-9](?:\.\d)?)\/10)(?=\s|$)/u.exec(line)
  if (!match) return esc(line)
  return `<strong class="report-rating">${esc(match[0])}</strong>${esc(line.slice(match[0].length))}`
}
// A short summary excerpt of a report or note (its Summary section when present, otherwise its opening lines).
function reportExcerpt(text, limit = 420) {
  const raw = (text || '').replace(/\r/g, '').split('\n')
  const trimmed = raw.map((l) => l.trim())
  const first = trimmed.find(Boolean) || ''
  if (/^`[^`]+` exited with -?\d+\.$/.test(first)) {
    const out = trimmed.filter((l) => l && !l.startsWith('```')).slice(0, 4).join('\n')
    return out.length > limit ? `${out.slice(0, limit - 1).trimEnd()}…` : out
  }
  const summaryAt = trimmed.findIndex((l) => /^#{1,6}\s+Summary\b/i.test(l))
  const slice = summaryAt >= 0 ? raw.slice(summaryAt + 1) : raw
  const picked = []
  let chars = 0, started = false, fenced = false
  for (const line of slice) {
    const t = line.trim()
    if (t.startsWith('```')) {
      if (!started) continue
      fenced = !fenced
      picked.push(line)
      continue
    }
    if (!started) {
      if (!t || /^#{1,6}\s+/.test(t) || /^[A-Z][A-Z_ ]*:\s*\S+$/.test(t)) continue
      started = true
    } else if (!fenced && /^#{1,6}\s+/.test(t)) {
      break
    }
    if (!t && !picked.at(-1)?.trim()) continue
    if (chars + t.length > limit && picked.length) {
      const room = Math.max(0, limit - chars - 1)
      if (room > 24 && !fenced) picked.push(`${line.slice(0, room).trimEnd()}…`)
      else if (picked.at(-1) && !picked.at(-1).endsWith('…')) picked[picked.length - 1] = `${picked.at(-1).trimEnd()}…`
      break
    }
    picked.push(line)
    chars += t.length + 1
  }
  if (fenced) picked.push('```')
  return picked.join('\n').trim()
}
const REPORT_TONES = { ok: 'ok', back: 'warn', run: 'run', ask: 'ask', stop: 'stop', halt: '' }
const FILE_TONES = { good: ['ok', 'pass'], warn: ['warn', 'changes'], stop: ['stop', 'fail'] }
const CARD_DOCUMENTS = { 'feature.md': ['Request', 'user_story'], 'spec.md': ['Specification', 'spec'], 'pr.md': ['Pull request', 'merge'], 'summary.md': ['Current summary', 'spec'] }
const svgLine = (d) => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}"/></svg>`
// The engine's own files about a visit, numbered by it: the owner's instructions, the question, advice and the answer.
const VISIT_FILE = /^(instructions|question|consult|response)-(\d+)(?:-.+)?\.md$/
function reportsHtml(job, repo, files, live, texts) {
  const runs = (job.steps || []).filter((s) => !isConsultation(s))
  const path = cardVisits(job, repo, live)
  const sections = new Map(), asked = [], result = [], summary = []
  const section = (key, make) => sections.get(key) || sections.set(key, { key, files: [], ...make() }).get(key)
  const visitSection = (n) => section('visit-' + n, () => {
    const known = path.find((v) => v.number === n), first = runs.find((r) => r.workspaceRun?.visit === n)
    return { rank: 400 + n, number: n, visit: known, name: known?.name || first?.workspaceRun.stepName || first?.workspaceRun.stepId || `Visit ${n}`,
      icon: known?.icon || first?.workspaceRun.icon || 'job', at: first?.started }
  })
  for (const n of new Set(runs.map((r) => r.workspaceRun?.visit).filter(Boolean))) visitSection(n)
  for (const f of files) {
    const [folder, name] = f.path.includes('/') ? f.path.split('/') : [null, f.path], numbered = !folder && VISIT_FILE.exec(name)
    if (!folder && (name === 'feature.md' || name === 'spec.md')) asked.push(f)
    else if (!folder && name === 'summary.md') summary.push(f)
    else if (!folder && name === 'pr.md') result.push(f)
    else if (folder?.startsWith('visit-') || numbered) visitSection(Number(folder ? folder.slice(6) : numbered[2])).files.push(f)
    else {
      const base = name.replace(/\.md$/, '')
      section(f.path, () => ({ rank: 800, name: base[0].toUpperCase() + base.slice(1).replace(/-/g, ' '),
        icon: Object.hasOwn(ICON, base) ? base : 'job', at: f.written })).files.push(f)
    }
  }
  const runOf = (f) => {
    const [folder, name] = f.path.split('/')
    if (!name) return null
    const member = name.replace(/\.md$/, ''), n = Number(folder.slice(folder.indexOf('-') + 1))
    return runs.filter((r) => folder.startsWith('visit-') && r.workspaceRun?.visit === n && r.step === member).at(-1) || null
  }
  const owner = (f) => VISIT_FILE.exec(f.path)?.[1]
  const order = { instructions: 0, question: 2, consult: 3, response: 4 }
  const entries = []
  for (const s of [...sections.values()].sort((a, b) => a.rank - b.rank)) {
    const reported = new Set(s.files.filter((f) => f.path.includes('/')).map((f) => f.path.split('/')[1].replace(/\.md$/, '')))
    // A member that has run in the visit but left no report yet: working on it, or failed without one.
    const pending = s.number ? [...new Map(runs.filter((r) => r.workspaceRun?.visit === s.number && !reported.has(r.step)).map((r) => [r.step, r])).values()]
      .filter((r) => r.status === 'running' || FAILED_RUN.includes(r.status)) : []
    const items = [...s.files.map((f) => ({ f, run: runOf(f) })), ...pending.map((run) => ({ run }))]
      .sort((a, b) => (order[a.f && owner(a.f)] ?? 1) - (order[b.f && owner(b.f)] ?? 1) || (a.run && b.run ? ms(a.run.started) - ms(b.run.started) : 0))
    const v = s.visit, tone = v ? REPORT_TONES[v.tone] : ''
    const next = v?.back && path[path.indexOf(v) + 1]
    const senders = v?.back ? v.members.filter((m) => m.tone === 'back').map((m) => m.id) : []
    entries.push(`<section class="rp-visit ${tone}"><span class="rp-mark">${configuredIcon(s.icon)}</span>
      <h4>${esc(s.name)} <small>${s.number ? `visit ${s.number}` : ''}${s.number && s.at ? ' · ' : ''}${s.at ? esc(clock(s.at)) : ''}</small>${v ? `<span class="tag ${tone}">${esc(TONE_WORDS[v.tone])}</span>` : ''}</h4>
      ${items.map(({ f, run }) => reportItem(job, f, run, v, texts)).join('')}${next ? `<p class="rp-back">${actionIcon('rework')}${
        senders.length ? `${esc(senders.join(', '))} sent` : 'Sent'} the job back to ${esc(next.name)}.</p>` : ''}</section>`)
  }
  const ended = completedCard(job) ? 'ok' : job.stage === 'failed' ? 'stop' : ''
  const head = (title, symbol, tone, when, list) => !list.length ? '' : `<section class="rp-visit ${tone}"><span class="rp-mark">${icon(symbol)}</span>
    <h4>${title} <small>${when ? esc(clock(when)) : ''}</small></h4>${list.map((f) => reportItem(job, f, null, null, texts)).join('')}</section>`
  const story = head('Current summary', 'spec', '', job.updated, summary) + head('You asked', 'user_story', '', job.created, asked) + entries.join('')
    + head(job.mergeCommit ? 'Result <span class="tag ok">merged</span>' : 'Result', 'done', ended, job.ended, result)
  return story ? `<div class="cv rp">${pullRequestLink(job.pullRequest?.url)}${story}</div>` : '<p class="note">No reports yet. Each step writes one when its agents or tools have run.</p>'
}
// One report in the story: folded to its headline, unfolded to the whole of it. The owner's own words
// (an answer, instructions) read as in the conversation. A member without a report yet is a plain row.
function reportItem(job, f, run, visit, texts) {
  const [, kind, number] = (f && VISIT_FILE.exec(f.path)) || []
  const text = f ? texts[f.path] : null
  if (kind === 'response' || kind === 'instructions')
    return `<div class="cv-reply"><div class="cv-who"><span class="dot sm you">${icon('human')}</span><b>${kind === 'response' ? esc(answerAuthor(job, Number(number))) : 'You'}</b><span>${kind === 'response' ? 'answered' : 'resumed it with instructions'}</span>${
      f.written ? `<time>${esc(clock(f.written))}</time>` : ''}</div><div class="md">${text === null ? '<p class="note">Could not read it.</p>' : markdown(text, true)}</div></div>`
  const member = run?.step || (f.path.includes('/') ? f.path.split('/')[1].replace(/\.md$/, '') : null)
  const documentName = f && !f.path.includes('/') && (CARD_DOCUMENTS[f.path] || (kind === 'question' ? ['Question', 'human'] : kind === 'consult' ? ['Advice · ' + consultantName(f.path.replace(/^consult-\d+-|\.md$/g, '')), 'advice'] : null))
  const name = documentName?.[0] || member || f.path.replace(/\.md$/, '')
  const symbol = documentName?.[1] || run?.workspaceRun?.icon || job.workflow?.icons?.[member] || (Object.hasOwn(ICON, member) ? member : visit?.icon || 'reviewer')
  const mark = visit?.members.find((m) => m.id === member)?.tone
  const [tone, word] = run ? [REPORT_TONES[mark] ?? (FAILED_RUN.includes(run.status) ? 'stop' : run.status === 'running' ? 'run' : ''),
      run.status === 'running' ? 'working' : FAILED_RUN.includes(run.status) ? run.status : run.outcome === 'completed' ? 'done' : run.outcome || '']
    : FILE_TONES[f?.tone] || ['', '']
  const took = run && (run.durationMs ?? (run.ended ? ms(run.ended) - ms(run.started) : null))
  const side = run ? `${ownerMark(ownerOf(run))}${took != null ? `<span>${span(took)}</span>` : ''}` : ''
  const who = `<span class="rp-who">${esc(name)}${word ? `<span class="tag ${tone}">${esc(word)}</span>` : ''}</span>`
  const symbolHtml = symbol === 'advice' ? actionIcon('advice') : configuredIcon(symbol)
  if (!f) return `<div class="rp-row">${symbolHtml}${who}<span class="rp-side">${side}</span>
    <span>${run.status === 'running' ? 'Writing its report.' : run.reportRejected ? 'Kugg could not accept its report.' : 'Left no report.'}${run.log ? ` <button type="button" class="btn" data-log="${esc(run.log)}" data-title="${esc(member)}">Log</button>` : ''}</span></div>`
  const facts = run ? `<div class="rp-facts">${isToolRun(run) ? `<span>${ownerMark('tool')}A tool, no model</span>`
      : `<span>${ownerMark(ownerOf(run))}<code>${esc((run.models || []).join(' → ') || 'the CLI\'s default model')}</code>${run.tool ? ' · ' + esc(run.tool) : ''}</span>`}${
      took != null ? `<span>took ${span(took)}</span>` : ''}<span>${esc(new Date(run.started).toLocaleString())}</span>${
      run.log ? `<button type="button" class="btn" data-log="${esc(run.log)}" data-title="${esc(member)}">${actionIcon('details')}Log</button>` : ''}</div>` : ''
  const body = text === null ? `<p class="note">Could not read ${esc(f.path)}.</p>`
    : f.path === 'spec.md' ? specView(text, job)
    : `<div class="md">${markdown(text)}</div>`
  return `<details class="rp-entry" ${f.path === 'summary.md' ? 'open' : ''} data-file="${esc(f.path)}"><summary>${symbolHtml}${who}<span class="rp-side">${side}<span class="rp-chev">${svgLine('m9 18 6-6-6-6')}</span></span>
    <p>${headlineHtml(reportHeadline(text))}</p></summary><div class="rp-body">${facts}${body}</div></details>`
}
