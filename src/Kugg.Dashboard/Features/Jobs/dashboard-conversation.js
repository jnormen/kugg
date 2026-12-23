// ---- Conversation --------------------------------------------------------------------------
// Each question a card asked, the answer it got and the advice an agent gave, read from the job's
// question-<visit>.md, response-<visit>.md, consult-<visit>-<agent>.md and instructions-<visit>.md.
// Their times come from the files: a card keeps only its latest events.
const CONVERSATION_FILE = /^(?:(question|response|instructions)-(\d+)|consult-(\d+)-(.+))\.md$/
function stepAt(job, visit) {
  const run = (job.steps || []).find(s => s.workspaceRun?.visit === visit && !isConsultation(s))?.workspaceRun
  return run && {id: run.stepId, name: run.stepName || run.stepId}
}
// How the owner's answer was logged: the event of that kind nearest to when the answer was written.
function answerEvent(job, at) {
  let best = -1
  ;(job.events || []).forEach((ev, i) => {
    if (/^Human (answered|requested changes):/.test(ev.text) && Math.abs(ms(ev.at) - at) <= 120000
      && (best < 0 || Math.abs(ms(ev.at) - at) < Math.abs(ms(job.events[best].at) - at))) best = i
  })
  return best
}
// Where the card went after an answer: the first move the runner logged after it.
function movedAfter(job, index, at) {
  const events = job.events || []
  const from = index >= 0 ? index + 1 : events.findIndex(ev => ms(ev.at) >= at - 1000)
  return from < 0 ? null : events.slice(from).find(ev => /^(Entered |Transferred|Cancelled)/.test(ev.text))
}
function movedText(text, repo) {
  if (!text.startsWith('Entered ')) return esc(text)
  const id = text.slice(8)
  return `Moved to <b>${esc(repo.stepDefinitions?.[id]?.name || stepColumn(repo, id)?.name || id)}</b>`
}
const dayLabel = d => d.toDateString() === new Date().toDateString() ? 'Today' : d.toLocaleDateString(undefined, {weekday: 'short', month: 'short', day: 'numeric'})
// A long question or answer that is already dealt with shows its start, and all of it on request.
function cvText(key, html, long) {
  if (!long || open?.expanded?.has(key)) return `<div class="md">${html}</div>`
  return `<div class="md cv-clamp">${html}</div><button type="button" class="btn tab cv-more" data-more="${esc(key)}">Show all</button>`
}
const cvTime = at => `<time datetime="${esc(new Date(at).toISOString())}" title="${esc(new Date(at).toLocaleString())}">${esc((dayLabel(new Date(at)) === 'Today' ? '' : dayLabel(new Date(at)) + ' ') + clock(at))}</time>`
async function cardDetailsHtml(repo, job, files) {
  return await requestHtml(repo, job, files) + Attachments.shown(repo.id, job.id, locate({repo: repo.id, job: job.id})?.attachments)
}
async function requestHtml(repo, job, files) {
  if (!job.cardFields?.length) {
    const request = files.find(f => f.path === 'feature.md')
    const text = request && await reportText(repo.id, job.id, request)
    return text ? '<h4 class="rv-h">Request</h4><div class="md">' + markdown(text, true) + '</div>' : ''
  }
  const {members} = namedReports(job)
  const reports = files.filter(f => members.has(f.path) || /^visit-\d+\/acceptance\.md$/.test(f.path))
  const coverage = job.cardFields.some(f=>f.scenarios) && reportCoverage(job,
    Object.fromEntries(await Promise.all(reports.map(async f=>[f.path,await reportText(repo.id,job.id,f)]))))
  const visit = coverage?.visit || 0
  return job.cardFields.map(field => {
    const heading = '<h4 class="rv-h">' + configuredIcon(field.icon) + ' ' + esc(field.label) + '</h4>'
    if (!field.scenarios) return heading + '<div class="md">' + markdown(field.text || '', true) + '</div>'
    return heading + field.scenarios.map(ac => {
      const finding = visit > (field.visit ?? job.cardFieldsVisit ?? 0) ? coverage?.criteria[ac.id] : null
      const status = !finding ? 'Unverified' : finding.covered ? 'Verified' : 'Gap'
      const tone = !finding ? '' : finding.covered ? 'good' : 'warn'
      return `<div class="cv-card"><b>${esc(ac.id)}</b> <span class="pill ${tone}">${status}</span>
        <p><b>Given</b> ${esc(ac.given)}<br><b>When</b> ${esc(ac.when)}<br><b>Then</b> ${esc(ac.then)}</p>
        <p><b>Verify</b> ${esc(ac.verify)}</p>${coverage?.builds ? evidenceLines(coverage, ac.id) : finding?.evidence ? '<p>' + esc(finding.evidence) + '</p>' : ''}</div>`
    }).join('')
  }).join('')
}
async function conversationHtml(repo, job, files, live) {
  const visits = new Map()
  const at = n => visits.get(n) || visits.set(n, {visit: n, advice: []}).get(n)
  for (const file of files) {
    const m = CONVERSATION_FILE.exec(file.path)
    if (!m) continue
    if (m[1]) at(Number(m[2]))[m[1]] = file
    else at(Number(m[3])).advice.push({agent: m[4], file})
  }
  const visit = job.workflow.visit, form = answerable(job, repo, live)
  const sent = replySent && replySent.job === job.id && replySent.visit === visit && replySent.updated === job.updated
  if (!sent && replySent?.job === job.id) replySent = null
  const asking = job.stage === 'needs-human' && !!job.note
  if (asking) at(visit)
  // A visit asks once, unless a limit stops the card right after an answer: that question is drawn on its own.
  const askedAgain = asking && !!visits.get(visit).response
  const read = file => file ? reportText(repo.id, job.id, file) : null
  const texts = new Map(await Promise.all([...visits.values()].flatMap(v => [v.question, v.response, v.instructions, ...v.advice.map(a => a.file)])
    .filter(Boolean).map(async f => [f.path, await read(f)])))
  const time = file => file?.written ? ms(file.written) : null
  const unanswerable = DEMO_MODE ? 'The demo is read-only, so answers are not sent from here.'
    : 'This question cannot be answered from the dashboard right now. Refresh the job, or answer from the agent CLI that runs it.'
  const slot = form && !sent ? '<div class="cv-slot" data-reply-slot></div>'
    : sent ? `<div class="cv-slot"><p class="cv-sent" role="status"><span class="spin" aria-hidden="true"></span>Sent. The job continues when its runner takes the answer.</p></div>`
    : asking ? `<div class="cv-slot"><p class="note" data-no-reply>${unanswerable}</p></div>` : ''
  // A chat: what a step says sits on the left in Reports' card, tinted while it waits for you or stopped;
  // your answers sit on the right; where the card went next is a quiet line between them.
  const agentOf = n => files.find(f => f.path.startsWith(`visit-${n}/`) && !/\/review-/.test(f.path))?.path.split('/')[1].replace(/\.md$/, '')
  const visitHtml = (tone, head, words, body, rest = '') => `<section class="cv-post ${tone}"><div class="cv-in"><div class="cv-stack">
    <h4>${head}</h4><div class="cv-line"><span class="cv-avatar">${icon('bot')}</span>${body}</div>${words ? `<p class="cv-meta ${tone}">${esc(words)}</p>` : ''}</div></div>${rest}</section>`
  const who = (n, name) => { const agent = agentOf(n); return agent && agent !== name ? `<b>${esc(agent)}</b> <small>${esc(name)} · ` : `<b>${esc(name)}</b> <small>` }
  const path = cardVisits(job, repo, live), posts = []
  // A question often carries the specification it asks about. The parts of it the Details tab already
  // shows (the card's own fields, by heading) fold away under one line instead of repeating.
  const shown = new Set((job.cardFields || []).map(f => f.label.toLowerCase()))
  const asked = (key, note, clamp) => {
    const repeat = shown.size ? [...note.matchAll(/^#{1,6}\s+(.+?)\s*$/gm)].find(m => shown.has(m[1].toLowerCase())) : null
    const own = repeat ? note.slice(0, repeat.index).trim() : note
    const html = questionHtml(own, repo.id, job.id) + (repeat ? `<details class="cv-repeat"><summary>${esc([...shown].length > 1 ? 'The specification it asks about' : 'What it refers to')}, as in Details</summary><div class="md">${markdown(note.slice(repeat.index), true)}</div></details>` : '')
    return clamp ? cvText(key, html, own.length > 600) : `<div class="md">${html}</div>`
  }
  for (const v of [...visits.values()].sort((a, b) => a.visit - b.visit)) {
    const step = stepAt(job, v.visit) || (v.visit === visit ? {id: job.workflow.pausedAt || job.stage, name: job.workflow.stepName || job.workflow.pausedAt || job.stage} : null)
    const current = v.visit === visit && asking && !v.response
    // Kugg itself asks for a repository: no step has started, so there is no step or visit to name.
    const own = current && !!job.awaitingRepositoryAt, name = own ? 'Kugg' : step?.name || `Visit ${v.visit}`
    if (v.instructions) {
      const text = texts.get(v.instructions.path) ?? '', when = time(v.instructions) ?? ms(job.updated)
      const known = path.find(p => p.number === v.visit), tone = known ? REPORT_TONES[known.tone] : ''
      posts.push({at: when, html: `<section class="cv-post"><div class="cv-reply mine"><div class="cv-stack"><div class="cv-bubble">${cvText(`i-${v.visit}`, markdown(text, true), text.length > 600)}</div><div class="cv-who"><b>You</b><span>resumed ${esc(name)} with instructions</span>${cvTime(when)}</div></div><span class="cv-avatar you">${icon('human')}</span></div></section>`})
    }
    if (!(v.question || v.response || current)) continue
    const question = current ? job.note : texts.get(v.question?.path)
    const when = time(v.question) ?? (current ? ms(waitingSince(job)) : time(v.response) ?? ms(job.created))
    const replies = []
    // The advice on the open question sits in the answer form, next to where it is used.
    if (!(current && form)) for (const a of v.advice) {
      const text = texts.get(a.file.path)
      if (!text) continue
      replies.push(`<div class="cv-reply advice cv-in"><div class="cv-stack"><div class="cv-who"><b>Advice · ${esc(consultantName(a.agent))}</b><span>a suggestion, not sent</span>${
        a.file.written ? cvTime(a.file.written) : ''}</div><div class="cv-line"><span class="cv-avatar">${icon('bot')}</span><div class="cv-bubble">${cvText(`a-${v.visit}-${a.agent}`, markdown(text, true), text.length > 600)}</div></div></div></div>`)
    }
    let after = ''
    if (v.response) {
      const answered = time(v.response) ?? when, index = answerEvent(job, answered)
      const changes = index >= 0 && job.events[index].text.startsWith('Human requested changes:')
      const text = texts.get(v.response.path) ?? ''
      replies.push(`<div class="cv-reply mine"><div class="cv-stack"><div class="cv-bubble">${text.trim() ? cvText(`r-${v.visit}`, markdown(text, true), text.length > 600) : '<p>An empty answer.</p>'}</div><div class="cv-who"><b>${esc(answerAuthor(job, v.visit))}</b><span>${changes ? 'requested changes' : 'answered'}</span>${cvTime(answered)}</div></div><span class="cv-avatar you">${icon('human')}</span></div>`)
      const moved = movedAfter(job, index, answered)
      if (moved) after = `<p class="rp-back moved cv-event">${configuredIcon(eventIcon(moved, repo))}<span>${movedText(moved.text, repo)} · ${esc(clock(moved.at))}</span></p>`
    }
    // A question nobody answered ends where the card ended.
    const ended = !v.response && !current ? movedAfter(job, -1, when) : null
    if (ended?.text.startsWith('Cancelled')) after = `<p class="rp-back moved cv-event">${actionIcon('cancel')}<span>Job cancelled · ${esc(clock(ended.at))}</span></p>`
    const body = question ? asked(`q-${v.visit}`, question, !current)
      : '<p class="note">This question was asked before the dashboard kept questions. The step\'s reports are in the Reports tab.</p>'
    const tone = current ? 'ask' : v.response ? 'ok' : ''
    posts.push({at: when, html: visitHtml(tone, own ? `<b>Kugg</b> <small>asked · ${cvTime(when)}</small>` : `${who(v.visit, name)}asked · visit ${v.visit} · ${cvTime(when)}</small>`,
      current ? TONE_WORDS.ask : v.response ? 'answered' : ended?.text.startsWith('Cancelled') ? 'cancelled' : 'not answered',
      `<div class="cv-card${current ? ' open' : ''}">${body}</div>`, (current ? slot : '') + replies.join('') + after)})
  }
  // An unclaimed, interrupted or failed card waits for an action: the form sits under its status.
  if (((form || job.stage === 'failed') && job.stage !== 'needs-human') || askedAgain) {
    const step = {id: job.workflow.pausedAt || job.stage, name: job.workflow.stepName || job.workflow.pausedAt || job.stage}
    const when = askedAgain ? ms(waitingSince(job)) : ms(job.updated)
    const waitingCli = awaitingCli(job)
    const what = askedAgain ? 'asked' : waitingCli ? 'waits for a CLI' : job.stage === 'failed' ? 'failed' : 'stopped'
    const body = askedAgain ? asked('again', job.note, false)
      : waitingCli
        ? `<p>Paste this command into your MCP client to start the job. Use a matching checkout to supply a missing repository, or choose one when asked.</p><pre class="cli-cmd"><code>${esc(takeoverCommand(repo.id, job.id))}</code></pre><div class="cli-cmd-actions">${copyCliButton(repo.id, job.id, true)}</div>`
      : interruptedNoteHtml(job, interruptedRunFor(job, visit))
    const tone = askedAgain ? 'ask' : waitingCli ? '' : job.stage === 'failed' ? 'stop' : 'halt'
    posts.push({at: when, html: visitHtml(tone, `${who(visit, step.name)}${what} · visit ${visit} · ${cvTime(when)}</small>`,
      waitingCli ? 'waiting for CLI' : TONE_WORDS[tone], `<div class="cv-card open">${body}</div>`, slot)})
  }
  if (!posts.length) return '<div class="cv"><p class="note">No questions yet. When a step asks you something, the question shows here with a place to answer it, and stays here with your answer.</p></div>'
  return '<div class="cv cv-chat">' + posts.sort((a, b) => a.at - b.at).map(p => p.html).join('') + '</div>'
}
// Draw the conversation only when it changed, and move the one answer form into the open question.
function showConversation(html) {
  const doc = $('d-doc'), key = 'conversation\n' + html, fresh = !openText?.startsWith('conversation\n')
  const typing = replyForm.contains(document.activeElement) ? document.activeElement : null
  const caret = typing?.selectionStart != null ? [typing.selectionStart, typing.selectionEnd] : null
  if (key !== openText) {
    const top = doc.scrollTop
    openText = key
    replyForm.remove()
    doc.innerHTML = html
    tick()
    if (!fresh) doc.scrollTop = top
  }
  const slot = doc.querySelector('[data-reply-slot]')
  if (!slot) replyForm.remove()
  else if (replyForm.parentNode !== slot) slot.append(replyForm)
  if (typing && typing.isConnected && document.activeElement !== typing) {
    typing.focus({preventScroll: true})
    if (caret) typing.setSelectionRange(...caret)
  }
  if (fresh) {
    const waiting = doc.querySelector('.cv-card.open')
    if (waiting) doc.scrollTop += waiting.closest('.cv-post').getBoundingClientRect().top - doc.getBoundingClientRect().top - 12
    else doc.scrollTop = doc.querySelector('.rv-h') ? 0 : doc.scrollHeight
  }
  if (open.focusReply && slot) {
    open.focusReply = false
    const field = R('reply-text')
    ;(!R('reply-repo-label').hidden ? R('reply-repo') : field.hidden ? R('reply-actions').querySelector('button') : field)?.focus({preventScroll: true})
  }
  refreshAdvice()
}
