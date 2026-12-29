const iconPath = name => Object.hasOwn(ICON, name) ? ICON[name] : ICON.reviewer
const configuredIcon = name => !name ? '' : Object.hasOwn(ICON, name) ? icon(name) : esc(name)
const icon = (name) => `<svg class="i" viewBox="0 0 24 24" aria-hidden="true">${iconPath(name)}</svg>`
const TYPES = { story: 'Story', bug: 'Bug', issue: 'Issue', task: 'Task' }
const typeName = (type, fallback = 'Job') => Object.hasOwn(TYPES, type) ? TYPES[type] : type || fallback
const typeIcon = type => icon(Object.hasOwn(TYPES, type) ? type : 'job')

const working = job => !job.ended && !['needs-human','failed','stopped','merged','rejected','done'].includes(job.stage)
const isToolRun = s => s.tool === 'tool'
// How a step's outcome reads from the route the card took, whatever the outcome is called: a pause
// waits for the owner (ASK), a route back to a step the card has been in is a return (CHANGES).
function routeTone(job, index) {
  const events = job.events || [], ev = events[index], to = ev.destination
  if (ev.outcome === 'ASK' || to === 'needs-human') return 'ASK'
  const here = (workspace) => !workspace || !ev.workspace || workspace === ev.workspace
  return to === ev.stepId || events.slice(0, index).some((e) => here(e.workspace) && e.text === 'Entered ' + to)
    || (job.steps || []).some((s) => s.workspaceRun?.stepId === to && here(s.workspaceRun.workspace) && ms(s.started) < ms(ev.at)) ? 'CHANGES' : 'PASS'
}
const awaitingCli = job => !!(job && job.awaitingTakeover && !job.ended)
const prIsWaiting = job => working(job) && job.stage === job.pullRequest?.observationStep && job.pullRequest.status === 'active'
const prNeedsHuman = job => prIsWaiting(job) && job.pullRequest.requiresHuman
const needsYou = (e) => prNeedsHuman(e.job) || e.job.stage === 'needs-human' || e.job.stage === 'failed' || (working(e.job) && !e.live && !prIsWaiting(e.job) && !awaitingCli(e.job))
const columnCache = new WeakMap()
// The boards whose purpose is shown under their name, when several boards are on the page.
const openPurposes = new Set()
// Boards the owner folded away in the view of several boards: only the heading row stays.
const closedBoards = new Set(JSON.parse(localStorage.getItem('factory.boards.closed') || '[]'))
// Where new cards come in, by source: its name and icon. A source for later keeps its own name.
const TRIGGER_SOURCES = Object.fromEntries(FactoryTriggers.builtIns.map(item => [item.source,item]))
const triggerLabel = source => TRIGGER_SOURCES[source]?.name || source
const triggerCaption = t => t.source === 'trigger' ? t.settings + ' (preview only)' : t.settings && ['jira','azure-devops'].includes(t.source)
  ? (t.source === 'jira' ? 'Jira Cloud' : 'Azure DevOps') + ' (no automatic start)' : triggerLabel(t.source)
const triggerIcon = source => icon(TRIGGER_SOURCES[source]?.icon || 'trigger')
// An agent CLI by its own logo, so a harness is recognised before its name is read.
const harnessName = id => Object.hasOwn(SOURCE_MARKS, id) ? SOURCE_MARKS[id].name : id
const harnessLogo = id => `<span class="cli-logo ${Object.hasOwn(SOURCE_MARKS, id) ? id : 'other'}" aria-hidden="true">${Object.hasOwn(SOURCE_MARKS, id)
  ? `<svg viewBox="0 0 24 24"><path d="${SOURCE_MARKS[id].path}"/></svg>` : esc(String(id || '?').slice(0, 2))}</span>`
// The parts of a card that stands for one thing you own: an agent, a machine, a harness.
const unitFact = (glyph, label, html) => `<div>${glyph}<dt>${label}</dt><dd>${html}</dd></div>`
const statePill = (tone, text, cls = '') => `<span class="state-pill ${tone} ${cls}">${esc(text)}</span>`
const countStrip = (counts, cls = '') => `<div class="count-strip ${cls}">${counts.map(([value, label, tone]) =>
  `<div class="${tone || ''}"><strong>${esc(value)}</strong> ${label}</div>`).join('')}</div>`
function cardSource({source, sourceCli}) {
  if (!source) return ''
  const cli = source === 'mcp' || source === 'cli'
  const key = cli ? sourceCli : source
  const mark = Object.hasOwn(SOURCE_MARKS, key) && SOURCE_MARKS[key]
  const name = mark ? mark.name : cli ? 'CLI / MCP' : triggerLabel(source)
  const label = esc('Started via ' + name)
  const glyph = mark
    ? `<svg class="i" viewBox="0 0 24 24" aria-hidden="true"><path fill="currentColor" stroke="none" d="${mark.path}"/></svg>`
    : triggerIcon(cli ? 'mcp' : source)
  return `<span class="c-source" role="img" aria-label="${label}" title="${label}">${glyph}</span>`
}
// The mark on a column that receives new cards; pointing at it names the sources.
// Whether cards can be started on a board from the dashboard: one of its columns lists that trigger.
const takesDashboardCards = repo => (repo.columns || []).some(c => (c.triggers || []).some(t => t.source === 'dashboard'))
const triggerMark = triggers => !triggers?.length ? '' : `<span class="lane-trigger" role="img" aria-label="${esc('New cards come in here from: ' + triggers.map(triggerCaption).join(', '))}">${icon('trigger')}<span class="lane-tip" aria-hidden="true"><b>New cards come in from</b>${
  triggers.map(t => `<span class="lane-tip-row">${triggerIcon(t.source)}${esc(triggerCaption(t))}</span>`).join('')}</span></span>`
function workspaceLanes(repo) {
  if (!repo) return []
  if (columnCache.has(repo)) return columnCache.get(repo)
  const lanes = (repo.columns || []).map(col => ({
    key: col.name, column: col,
    label: col.name, sub: col.description, icon: col.icon, color: col.color, tint: col.background || repo.color, triggers: col.triggers,
    empty: col.emptyText, highlight: col.highlight, stages: [...col.steps, ...col.states]
  }))
  columnCache.set(repo, lanes)
  return lanes
}

// The column a card is in. A card always has one: a state no column shows waits where the owner looks,
// in the column for questions and failures, or else in the last one.
function laneKey(entry) {
  const {job, live, repo} = entry
  const stage = working(job) && !live && !prIsWaiting(job) && !awaitingCli(job) ? 'stopped' : job.stage
  const candidates = (repo.columns || repo.workspaceId) ? workspaceLanes(repo)
    : repoSources().filter(r => repositoryId(r) === repositoryId(repo)).flatMap(workspaceLanes)
  // A saved question may still point at an earlier layout. The board owns the waiting state.
  if (stage === 'needs-human' || prNeedsHuman(job)) {
    const waiting = candidates.find(l => l.column.states.includes('needs-human'))
    if (waiting) return waiting.key
    if (stage === 'needs-human' && candidates.some(l => l.key === job.workflow?.questionColumn)) return job.workflow.questionColumn
  }
  const at = [stage, job.stage, 'needs-human', 'failed'].map(name => candidates.find(l => l.stages.includes(name))).find(Boolean)
  return (at || candidates.at(-1))?.key
}
const $ = (id) => document.getElementById(id)
const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c])
// Replace an element's content only when it changed: an open repo menu stays open, and a live
// region is not announced again for the same text.
const shown = new WeakMap()
function setHtml(el, html) {
  if (shown.get(el) === html) return
  shown.set(el, html)
  el.innerHTML = html
}

let data = { repos: [] }, clockSkew = 0, lastBoard = null, lastFeed = ''
// The workspace belongs to this document. Only the demo has a cross-workspace picker.
let activeWorkspace = ''
let selectedRepo = 'all'
let selectedWorkspace = ''
let feedFilter = localStorage.getItem('factory.feed') || 'all'
let open = null, openText = null
const seenStages = new Map()
const laneOf = new Map()   // card key → lane it was drawn in, to spot moves

// A CSS identifier per card, unique across repos: "card-<repo>-<job>".
// A card keeps one name on every board it visits, so a handoff glides it to the next board the way
// a step glides it to the next lane. The name comes from where the card started, not where it is.
const transitionName = (repo, job) => repo.workspaceId
  ? `card-${JSON.parse(originOf(repo, job.id)).join('-')}`.replace(/[^a-zA-Z0-9_-]/g, '_')
  : `card-${repo.id}-${job.id}`.replace(/[^a-zA-Z0-9_-]/g, '_')
const reducedMotion = () => window.matchMedia?.('(prefers-reduced-motion: reduce)').matches

// Entrances. The board brings each column in with its cards already visible. The
// jobs, the Insights tiles and panels and the library's groups rise into place. It plays once per
// opening, when the view is drawn with its data: a poll that redraws the view does not play it again.
let loaded = false, entering = true
const ENTER_BLOCKS = '.job-row, .lane-empty, .metric, .panel, .skill-group'
function entranceItems() {
  if (monitorView === 'boards') return [...$('board').querySelectorAll('.lane')]
    .map((lane, i) => [lane, Math.min(i, 3) * 12, 'translateX(-5px)'])
  return [...$('monitor-body').querySelectorAll(ENTER_BLOCKS)].map((el, i) => [el, Math.min(i, 12) * 45, 'translateY(12px)'])
}
function playEntrance() {
  if (!entering || (!loaded && monitorView !== 'workspaces')) return
  const items = entranceItems()
  // Not drawn yet (a library still reading its files): the draw that brings the blocks plays it.
  if (!items.length) return
  entering = false
  if (reducedMotion() || !Element.prototype.animate) return
  const board = monitorView === 'boards'
  for (const [el, delay, from] of items) el.animate([{ opacity: board ? .9 : 0, transform: from }, { opacity: 1, transform: 'none' }],
    { duration: board ? 160 : 240, delay, easing: 'cubic-bezier(0.23, 1, 0.32, 1)', fill: 'backwards', id: 'enter' })
}
// Placeholders until the first answer (see .sk). Their widths vary, so the rows do not look stamped out.
const skBar = (width, cls = '') => `<span class="sk ${cls}"${width ? ` style="width:${width}%"` : ''}></span>`
const skeletonRows = () => Array.from({ length: 6 }, (_, i) => `<li class="job-row sk-row" aria-hidden="true">${skBar(0, 'round')}`
  + `<span class="sk-lines">${skBar(28 + (i * 17) % 30)}${skBar(50 + (i * 23) % 40)}</span><span></span>${skBar(0, 'pill')}</li>`).join('')
const skeletonBoard = () => [3, 2, 1, 2].map((cards, i) => `<section class="lane sk-lane" aria-hidden="true"><div class="lane-head">${skBar(0, 'round')}${skBar(30 + i * 9)}</div>`
  + `<div class="lane-body">${Array.from({ length: cards }, (_, j) => `<div class="card sk-card">${skBar(30 + j * 8)}${skBar(85 - j * 12)}${skBar(55)}</div>`).join('')}</div></section>`).join('')
const skeletonTiles = () => '<div class="metric-grid">' + Array.from({ length: 4 }, (_, i) => `<div class="metric sk-tile" aria-hidden="true">${skBar(55 + i * 8)}`
  + `<span class="sk big" style="width:${35 + i * 7}%;margin:12px 0 10px"></span>${skBar(80)}</div>`).join('') + '</div>'
  + '<section class="panel sk-tile" aria-hidden="true">' + skBar(25) + '<span class="sk" style="height:160px;margin-top:14px"></span></section>'

// Keep lanes, cards and their running animations attached across polls. Match card and lane
// identities before their position, so insertion, sorting and transfers update the right elements.
const boardPartContent=new WeakMap()
function updateBoardNodes(container, html) {
  const draft=document.createElement('template')
  draft.innerHTML=html
  const identity=el=>el.hasAttribute('data-job') && el.matches('article.card')
    ? JSON.stringify([el.dataset.repo,el.dataset.job])
    : el.classList.contains('lane') ? el.dataset.lane : el.classList.contains('board-row') ? 'row:' + el.dataset.row : null
  const cards=new Map([...container.querySelectorAll('article.card')].map(el=>[identity(el),el]))
  const removed=[]
  function sync(parent, source) {
    const existing=[...parent.children], used=new Set()
    let position=parent.firstElementChild
    for(const next of source.children){
      const key=identity(next)
      const samePart=el=>!used.has(el) && el.localName===next.localName && identity(el)===key && el.classList[0]===next.classList[0]
      let el=next.matches('article.card')?cards.get(key):existing.find(samePart)
      if(!el){
        el=next.cloneNode(false)
        parent.insertBefore(el,position)
      }else if(el!==position){
        if(parent.moveBefore && el.isConnected)parent.moveBefore(el,position)
        else parent.insertBefore(el,position)
      }
      used.add(el)
      position=el.nextElementSibling
      if(el.isEqualNode(next))continue
      for(const attr of [...el.attributes])if(!next.hasAttribute(attr.name))el.removeAttribute(attr.name)
      for(const attr of next.attributes)if(el.getAttribute(attr.name)!==attr.value)el.setAttribute(attr.name,attr.value)
      // Only containers whose children are separate board parts need reconciliation. Inside a
      // part, replace changed content while keeping sibling buttons and animation layers intact.
      if(el.matches('article.card, .lane, .lane-body, .board-row, .board-row-lanes, .board-row-head, .board-row-head h2'))sync(el,next)
      else {
        const content=next.innerHTML
        if(boardPartContent.get(el)!==content && el.innerHTML!==content)el.innerHTML=content
        boardPartContent.set(el,content)
      }
    }
    for(const el of existing)if(!used.has(el))removed.push([parent,el])
  }
  sync(container,draft.content)
  for(const [parent,el] of removed)if(el.parentNode===parent)el.remove()
}

let boardRevision=0
function swapBoard(html, jobs) {
  const revision=++boardRevision
  const moved = []
  const drawn = new Set()
  let structural = false
  for (const e of jobs) {
    const key = transitionName(e.repo, e.job)
    // The board is part of the place: two boards may name a lane alike.
    const lane = JSON.stringify([e.repo.id, laneKey(e)])
    drawn.add(key)
    if (!laneOf.has(key)) structural = true
    else if (laneOf.get(key) !== lane) moved.push(key)
    laneOf.set(key, lane)
  }
  for (const key of [...laneOf.keys()]) if (!drawn.has(key)) { laneOf.delete(key); structural = true }
  structural ||= moved.length > 0
  const counts = new Map([...$('board').querySelectorAll('.lane')].map(l=>[l.dataset.lane,l.querySelector('.count')?.textContent]))
  const apply = () => {
    if(revision!==boardRevision)return
    const board = $('board'), active = board.contains(document.activeElement) ? document.activeElement : null
    const held = active?.closest('.card')
    updateBoardNodes(board,html)
    // Two cards with one name would cancel the whole transition: while a card is listed on both
    // boards of a handoff, only the first keeps the name.
    const named = new Set()
    for (const card of board.querySelectorAll('article.card')) {
      const name = card.style.viewTransitionName
      if (named.has(name)) card.style.viewTransitionName = 'none'
      else named.add(name)
    }
    if (held && document.activeElement!==active) {
      const next = [...board.querySelectorAll('.card')].find((c) => c.dataset.repo === held.dataset.repo && c.dataset.job === held.dataset.job)
      const same = next && [...next.querySelectorAll('button')].find((b) => b.className === active.className)
      const target = same || next?.querySelector('.open-btn')
      target?.focus({ preventScroll: true })
    }
    BoardControls.sync()
    tick()
    for (const card of board.querySelectorAll('article.card')) if (moved.includes(card.style.viewTransitionName)) card.classList.add('moved')
    board.querySelectorAll('.lane').forEach(l => {
      const count = l.querySelector('.count')
      if (count && counts.has(l.dataset.lane) && counts.get(l.dataset.lane) !== count.textContent) {
        count.classList.add('bump'); setTimeout(() => count.classList.remove('bump'), 220)
      } else if(structural) count?.classList.remove('bump')
    })
  }
  // Apply offscreen changes immediately so navigation can focus the updated card.
  if (!structural || !document.startViewTransition || reducedMotion() || open || monitorView !== 'boards' || !lastBoard) return apply()
  const transition = document.startViewTransition(apply)
  // A resize can cancel the animation after the DOM changed. If apply itself
  // fails, finished rejects too and the update error still reaches the page.
  transition.ready.catch(() => transition.finished)
}

let arcadeJobs
$('arcade').onclick = async event => {
  // WebKit does not focus a clicked button. Give the dialog a return target.
  event.currentTarget.focus({ preventScroll: true })
  try {
    const arcade = await import('/dashboard-arcade.js')
    if (!$('star-shift')) arcadeJobs = arcade.play(() => { arcadeJobs = null })
  } catch (error) {
    console.error(error)
    window.alert('The games could not be loaded. Try reloading the dashboard.')
  }
}

const ACTIVITY_WIDTH = 340
function setActivity(show, remember = true) {
  $('activity').hidden = !show
  $('activity-split').hidden = !show
  $('activity-toggle').setAttribute('aria-pressed', show)
  if (remember) localStorage.setItem('factory.activity', show ? 'on' : 'off')
}
setActivity(localStorage.getItem('factory.activity') === 'on', false)
const density = $('card-density')
density.value = localStorage.getItem('factory.density') || 'standard'
if (!density.value) density.value = 'standard'
document.body.dataset.density = density.value
density.onchange = () => {
  document.body.dataset.density = density.value
  localStorage.setItem('factory.density', density.value)
}
$('activity-toggle').onclick = () => setActivity($('activity').hidden)
$('activity-close').onclick = () => setActivity(false)

;(function resizableActivity() {
  const split = $('activity-split'), panel = $('activity'), layout = document.querySelector('.layout')
  if (!split || !panel || !layout) return
  let width = Number(localStorage.getItem('factory.activityWidth')) || ACTIVITY_WIDTH
  const set = wanted => {
    const max = Math.max(ACTIVITY_WIDTH, Math.min(760, layout.clientWidth - 360))
    width = Math.round(Math.min(max, Math.max(240, wanted)))
    panel.style.setProperty('--activity-width', width + 'px')
    split.setAttribute('aria-valuemin', '240')
    split.setAttribute('aria-valuemax', String(max))
    split.setAttribute('aria-valuenow', String(width))
  }
  const keep = () => localStorage.setItem('factory.activityWidth', String(width))
  set(width)
  split.onpointerdown = event => {
    event.preventDefault()
    split.setPointerCapture(event.pointerId)
    document.body.classList.add('be-resizing')
    const stop = save => {
      split.onpointermove = split.onpointerup = split.onpointercancel = null
      document.body.classList.remove('be-resizing')
      if (save) keep()
    }
    split.onpointermove = move => set(layout.getBoundingClientRect().right - move.clientX)
    split.onpointerup = () => stop(true)
    split.onpointercancel = () => stop(false)
  }
  split.onkeydown = event => {
    const by = { ArrowLeft: 24, ArrowRight: -24 }[event.key]
    if (by) { event.preventDefault(); set(width + by); keep() }
  }
  split.ondblclick = () => { set(ACTIVITY_WIDTH); keep() }
  window.addEventListener('resize', () => { if (!panel.hidden && layout.clientWidth > 0) set(width) })
})()

let notify = localStorage.getItem('factory.notify') === 'on' && 'Notification' in window && Notification.permission === 'granted'
$('notify').setAttribute('aria-pressed', notify)
$('notify').onclick = e => once(e.currentTarget, async () => {
  if (!('Notification' in window)) return
  if (!notify && Notification.permission !== 'granted' && (await Notification.requestPermission()) !== 'granted') return
  notify = !notify
  localStorage.setItem('factory.notify', notify ? 'on' : 'off')
  $('notify').setAttribute('aria-pressed', notify)
})
// What a job that just changed state has to say to someone who is not looking at the board:
// everything that waits for a human, and a merge. Null for a step that just moves on.
const awaitingReply = job => job?.workflow && job.stage === 'needs-human'
const stopOnly = job => job.actions?.length === 1 && job.actions[0].id === 'stop'
// A card's reference is whatever its creator wrote: a ticket key, or a link the browser can open.
function referenceLabel(reference) {
  if (!/^https?:\/\//.test(reference)) return reference
  try { return new URL(reference).pathname.split('/').filter(Boolean).pop() || new URL(reference).host }
  catch { return reference }
}
function referencePill(job) {
  if (!job.reference) return ''
  return /^https?:\/\//.test(job.reference)
    ? `<a class="pill code" href="${esc(job.reference)}" target="_blank" rel="noopener noreferrer" title="Open ${esc(job.reference)}">${esc(referenceLabel(job.reference))} ${actionIcon('external')}</a>`
    : `<span class="pill code" title="Reference: where the request came from">${esc(job.reference)}</span>`
}
function takeoverCommand(boardId, cardId) {
  return `/factory take over ${cardId} on ${boardId}`
}
function copyCliButton(boardId, cardId, inline = false, label = 'Copy CLI command') {
  return `<button type="button" class="rv-btn${inline ? ' inline' : ''}" data-copy-cli data-repo="${esc(boardId)}" data-job="${esc(cardId)}" data-label="${esc(label)}" title="Copies the command to start this job from your CLI">${actionIcon('copy')}<span>${esc(label)}</span></button>`
}
async function copyToClipboard(text, button) {
  try {
    if (navigator.clipboard?.writeText) await navigator.clipboard.writeText(text)
    else {
      const box = document.createElement('textarea')
      box.value = text; box.setAttribute('readonly', ''); box.style.position = 'fixed'; box.style.opacity = '0'
      const parent = button.closest('dialog') || document.body
      parent.append(box)
      try {
        box.select()
        if (!document.execCommand('copy')) throw new Error('Clipboard unavailable')
      } finally { box.remove() }
    }
    const label = button.dataset.label || 'Copy CLI command'
    button.innerHTML = `${actionIcon('save')}<span>Copied</span>`
    clearTimeout(button._copyTimer)
    button._copyTimer = setTimeout(() => { if (button.isConnected) button.innerHTML = `${actionIcon('copy')}<span>${esc(label)}</span>` }, 2000)
  } catch {
    const label = button.dataset.label || 'Copy CLI command'
    button.innerHTML = `${actionIcon('copy')}<span>${esc(label)}</span>`
  }
}
function decisionLabel(job, repo, live) {
  if (!job.actions?.length) return ''
  if (job.awaitingRepositoryAt && job.actions.some(a => a.id === 'answer')) return 'Choose repository'
  if (job.actions.some(a => a.id === 'answer')) return 'Respond'
  if (job.actions.some(a => a.id === 'resume')) return 'Resume or cancel'
  return job.actions.filter(a => a.id !== 'consult').map(a => a.label).join(' · ')
}
// Cards whose stop was requested, until the runner lets go of them.
const stopping = new Map()
const STOP_PATIENCE_MS = 30000
// The one button a card offers: stop while it runs, otherwise open its question or its choices.
function actionButton(job, repo, live, inline = false, label = decisionLabel(job, repo, live)) {
  if (!label) return ''
  const size = inline ? ' inline' : ''
  if (stopOnly(job)) return stopButton(job, repo, 'rv-btn stop' + size)
  stopping.delete(repo.id + '/' + job.id)
  const symbol = job.actions.some(a => a.id === 'answer') ? icon('human') : actionIcon(job.actions.some(a => a.id === 'resume') ? 'resume' : 'cancel')
  return `<button class="rv-btn${size}" data-reply data-repo="${esc(repo.id)}" data-job="${esc(job.id)}">${symbol}<span>${esc(label)}</span></button>`
}
// stopCard reads the card from data-repo and data-job and writes its progress into the <span>.
function stopButton(job, repo, className) {
  const busy = now() - (stopping.get(repo.id + '/' + job.id) ?? -Infinity) < STOP_PATIENCE_MS
  return `<button type="button" class="${className}" data-stop data-repo="${esc(repo.id)}" data-job="${esc(job.id)}" title="Stops the agents that run now. The card stays where it is."${
    busy ? ' disabled aria-busy="true"' : ''}>${actionIcon('stop')}<span>${busy ? 'Stopping…' : esc(job.actions[0].label)}</span></button>`
}
const completedCard = job => Boolean(job.ended) && !['failed', 'stopped', 'needs-human', 'rejected'].includes(job.stage)
function newsOf(job) {
  if (awaitingReply(job)) return 'Decision requested'
  if (job.stage === 'needs-human') return `needs you: ${job.note || ''}`
  if (job.stage === 'failed') return `failed: ${job.note || ''}`
  if (completedCard(job)) return job.mergeCommit ? `merged into ${job.base}` : 'Completed'
  return null
}
function announce(job, repo) {
  const key = `${repo.id}/${job.id}`, before = seenStages.get(key), state = job.stage
  seenStages.set(key, state)
  if (!notify || before === undefined || before === state) return
  const text = newsOf(job)
  if (text) new Notification(`${job.id} · ${repo.name}`, { body: text, tag: key })
}

// ---- Data ----------------------------------------------------------------------------------
// Every poll redraws from the data; what is drawn is only replaced when it differs (see setHtml
// and swapBoard), so an idle board costs nothing and a stall warning still appears on time.
let lastRefresh = '', liveInterrupted = false, sessionEnded = false, liveConnection
function sessionUnavailable(response) {
  if (sessionEnded) return true
  if (response.status !== 401 && response.status !== 403) return false
  sessionEnded = true
  fileNotes.clear()
  try { sessionStorage.removeItem(draftStore) } catch { /* No tab storage available. */ }
  clearTimeout(readRetry)
  clearTimeout(pollTimer)
  const expired = response.status === 401, dialog = $('session-ended')
  $('session-title').textContent = expired ? 'Session expired' : 'Access denied'
  $('session-help').textContent = (expired ? 'Sign in again to continue.' : 'Check your workspace access with an administrator.') +
    ' Reloading this tab discards unsaved edits.'
  const action = dialog.querySelector('button')
  action.textContent = expired ? 'Sign in again' : 'Reload'
  action.onclick = () => location.reload()
  dialog.oncancel = event => event.preventDefault()
  dialog.showModal()
  updateConnection($('session-title').textContent)
  liveConnection?.stop()
  return true
}
function updateConnection(problem = '') {
  const message = problem || (liveInterrupted ? 'Reconnecting…' : '')
  const status = message && lastRefresh ? message + ' Last updated ' + lastRefresh : message
  $('conn').className = status ? 'conn down' : 'conn'
  $('conn').title = status || 'live · ' + lastRefresh
  if ($('sync-status').textContent !== status) $('sync-status').textContent = status
}
function snapshotReady() {
  lastRefresh = new Date().toLocaleTimeString()
  updateConnection()
}
const DEMO_MODE = /^\/demo\/?$/.test(location.pathname) || new URLSearchParams(location.search).get('demo') === '1'

// Archived jobs only pile up. A snapshot carries how many there are and the version of the archive;
// the jobs themselves are read when a view shows them, and again when that version changes.
let archive = null
const archiveReady = () => !data.archiveVersion || archive?.version === data.archiveVersion
const showsArchive = () => monitorView === 'insights' ? insightsTab !== 'signals' : monitorView === 'jobs' && showArchived
const archiveNeeded = () => !archiveReady() && (showsArchive() || open && !locate(open) || reviewing && !locate(reviewing) || BoardControls.waiting())
function attachArchive() {
  if (!data.archiveVersion) return
  for (const repo of data.repos) {
    // A job archived between the two reads is in both.
    const live = new Set(repo.jobs.map(({job}) => job.id + ' ' + job.created))
    repo.archived = (archive?.boards.get(repo.id) || []).filter(({job}) => !live.has(job.id + ' ' + job.created))
  }
}
async function loadArchive() {
  const version = data.archiveVersion
  try {
    const res = await fetch('/api/archived-jobs', { cache: 'no-store' })
    if (sessionUnavailable(res)) return false
    if (!res.ok) throw new Error('Archive request failed (' + res.status + ')')
    const boards = new Map((await res.json()).repos.map(repo => [repo.id, repo.archived]))
    for (const {job} of [...boards.values()].flat()) plainRepositoryQuestion(job)
    archive = {version, boards}
    attachArchive()
    return true
  } catch (error) {
    console.error(error)
    return false
  }
}
// A refresh under way reads the archive itself, just before it draws.
const requestArchive = () => { if (loaded && !refreshing) pollLoop() }

// A redraw between press and release replaces the button, and the browser then sends no click. Refreshes wait
// for the release. The limit keeps a held button or a lost release from stopping the live view.
const PRESS_LIMIT_MS = 2000
let released = null, release = () => {}
document.addEventListener('pointerdown', () => {
  release()
  released = new Promise(done => {
    const limit = setTimeout(() => release(), PRESS_LIMIT_MS)
    release = () => { clearTimeout(limit); released = null; release = () => {}; done() }
  })
}, true)
// The click follows the release in the same turn, so let it through first.
for (const end of ['pointerup', 'pointercancel']) document.addEventListener(end, () => setTimeout(() => release()), true)

let demo
async function poll(revision) {
  let fetched = false
  try {
    if (DEMO_MODE) {
      if (!data.repos.length) {
        demo = await import(new URL('dashboard-demo.js', location.pathname.startsWith('/demo') ? location.origin + '/' : location.href))
        data = demo.demoBoards()
      }
    } else {
      const res = await fetch('/api/boards?archived=count' + (Number.isSafeInteger(revision) ? '&revision=' + revision : ''), { cache: 'no-store' })
      if (sessionUnavailable(res)) return
      if (!res.ok) throw new Error('Board request failed (' + res.status + ')')
      const snapshot = await res.json()
      // Scope the snapshot before any cards reach the board, editors, activity, game or notifications.
      if (activeWorkspace) snapshot.repos = snapshot.repos.filter(r => r.teamId === activeWorkspace)
      data = snapshot
      attachArchive()
      for (const {job} of data.repos.flatMap(repo => [...repo.jobs || [], ...repo.archived || []])) plainRepositoryQuestion(job)
      for (const repo of data.repos) for (const entry of repo.jobs) entry.job.actions = entry.actions
    }
    fetched = true
    loaded = true
    clockSkew = DEMO_MODE ? 0 : Date.now() - new Date(data.now).getTime()
    await released
    if (monitorView === 'home') {
      await renderWorkspaces()
      snapshotReady()
      return true
    }
    if (activeWorkspace) {
      if (data.repos.length) setWorkspaceName(data.repos[0].teamName)
      else {
        const ws = (await workspaceList()).find(ws => ws.id === activeWorkspace)
        if (!ws) { location.replace('/?missing=' + encodeURIComponent(activeWorkspace)); return true }
        setWorkspaceName(ws.name)
      }
    }
    // Nothing may wait between this and the drawing below: a view opened meanwhile would miss its jobs.
    const complete = !archiveNeeded() || await loadArchive()
    if (sessionEnded) return
    for (const r of data.repos) for (const j of r.jobs) announce(j.job, r)
    render()
    if (open && (complete || locate(open))) refreshDrawer()
    if (reviewing && (complete || locate(reviewing))) renderReview()
    refreshAdvice()
    $('new-card').hidden = DEMO_MODE || !repoSources().some(r => r.workspaceId && takesDashboardCards(r))
    tick()
    if (!complete) {
      updateConnection('Disconnected. Check the Kugg server.')
      return false
    }
    snapshotReady()
    return true
  } catch (err) {
    updateConnection(fetched ? 'Could not display the board.' : 'Disconnected. Check the Kugg server.')
    console.error(err)
    return false
  }
}
const now = () => Date.now() - clockSkew
function ago(iso, end) {
  const ms = Math.max(0, (end ? new Date(end).getTime() : now()) - new Date(iso).getTime())
  const m = Math.floor(ms / 60000), s = Math.floor(ms / 1000), h = Math.floor(m / 60)
  // A day or more reads as days and hours, as span() does: 6d 0h ago, not 144h 08m ago.
  return h >= 24 ? `${Math.floor(h / 24)}d ${h % 24}h` : m >= 60 ? `${Math.floor(m / 60)}h ${String(m % 60).padStart(2, '0')}m` : m >= 1 ? `${m}m` : `${s}s`
}
// Running times are drawn empty and filled in here, so a clock that moves never counts as a change.
const since = (iso) => `<span data-since="${esc(iso)}"></span>`
// How long agents have worked, to the second: 20m 07s, 1h 02m 14s. A day or more reads as span() writes it.
function stopwatch(millis) {
  const s = Math.max(0, Math.floor(millis / 1000)), h = Math.floor(s / 3600), pad = n => String(n).padStart(2, '0')
  const rest = `${h ? pad(Math.floor(s / 60) % 60) : Math.floor(s / 60)}m ${pad(s % 60)}s`
  return h >= 24 ? span(millis) : h ? `${h}h ${rest}` : rest
}
function tick() {
  FactoryRunners.updateCard()
  if (!released && FactorySignals.contactDue(now())) renderMonitor(visible())
  document.querySelectorAll('[data-since]').forEach((el) => { const value = ago(el.dataset.since); if(el.textContent !== value) el.textContent = value })
  document.querySelectorAll('[data-worked]').forEach((el) => { const value = stopwatch(Number(el.dataset.worked) + Math.max(0, now() - ms(el.dataset.from))); if(el.textContent !== value) el.textContent = value })
  document.querySelectorAll('[data-title-since]').forEach((el) => { const value = el.dataset.before + ago(el.dataset.titleSince) + el.dataset.after; if(el.title !== value) el.title = value })
}
// Prices are normalized by the adapter, including cards with legacy billing units.
const usdOf = s => s.knownCostUsd ?? s.costUsd ?? null
const modelOf = s => s.models?.[0] || (s.requestedModel ? s.requestedModel+' (requested)' : 'Unknown')
// Why a run got its model, in the words of the board: inherited from the job, pinned, or Automatic and why.
const MODEL_REASON = {card:'from job', step:'pinned on step', member:'pinned on member', owner:'owner’s answer', 'CLI default':'Automatic'}
const modelReason = s => {
  const source = s.modelSource || '', fallback = source.endsWith(' fallback'), base = fallback ? source.slice(0, -9) : source
  const text = base.startsWith('automatic: ') ? 'Automatic: ' + base.slice(11) : MODEL_REASON[base] || base
  return fallback ? text + ' · fallback' : text
}
const tokensOf = s => s.tokensReported ? s.usage?.tokens ?? ['inputTokens','cacheReadTokens','cacheWriteTokens','outputTokens'].reduce((sum,k)=>sum+Number(s[k]||0),0) : null
const detailKnown = (s,key) => (s.reportedDetails ?? s.tokenDetails)?.[key] !== false
const knownPriceSource = run => run.costUsd==null && run.credits!=null?'calculated':'reported'
function spendBreakdown(runs) {
  const values = new Map()
  const add = (name,value) => values.set(name,(values.get(name) || 0)+value)
  for (const run of runs.filter(r=>!isToolRun(r))) {
    const usd = usdOf(run)
    if (usd != null) add(knownPriceSource(run),usd)
    else if (run.estimatedCostUsd!=null) add('estimated',run.estimatedCostUsd)
    else if (tokensOf(run)!=null) add('unpriced tokens',tokensOf(run))
    else add('unmetered',1)
  }
  return [...values].map(([key,n])=>(['unmetered','unpriced tokens'].includes(key)?n.toLocaleString():'$'+n.toFixed(4))+' '+key).join(' · ')
}
function money(steps) {
  const usd = steps.map(usdOf).filter((v) => v !== null)
  return usd.length ? usd.reduce((sum, v) => sum + v, 0) : null
}
const spent = (jobs) => money(jobs.flatMap((e) => e.job.steps || []))
const ms = (iso) => new Date(iso).getTime()
const clock = (iso) => new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })
// How long something took: 42s, 2m 10s, 3h 02m.
function span(millis) {
  const s = Math.max(0, Math.round(millis / 1000)), m = Math.floor(s / 60), h = Math.floor(m / 60), d = Math.floor(h / 24)
  // A day or more reads as days and hours: 5d 21h, not 141h 07m.
  return d ? `${d}d ${h % 24}h` : h ? `${h}h ${String(m % 60).padStart(2, '0')}m` : m ? `${m}m ${String(s % 60).padStart(2, '0')}s` : `${s}s`
}
const compact = (n) => n >= 1e6 ? `${(n / 1e6).toFixed(1)}M` : n >= 1e4 ? `${(n / 1e3).toFixed(1)}K` : Number(n).toLocaleString()
const allJobs = (sources=data.repos) => sources.flatMap((r) => r.jobs.map((j) => ({ ...j, repo: r })))
const archivedCount = sources => sources.reduce((sum, r) => sum + (r.archivedCount ?? r.archived?.length ?? 0), 0)
const archivedJobs = sources => sources.flatMap(r => (r.archived || []).map(j => ({ ...j, repo: r })))
const repositoryId = r => r.repositoryId || r.id
// The first picker chooses whose boards to show: a workspace's.
const ownerId = r => r.teamId ? 'team:' + r.teamId : repositoryId(r)
const ownerName = r => r.teamName || r.name
// A card's first repository: its git address, shown by its last part.
const cardRepo = job => job.repo || ''
const NO_REPOSITORY = 'none'
const repoName = repo => repo && repo !== NO_REPOSITORY ? repo.split(/[\\/]/).filter(Boolean).pop() : 'No repository'
let selectedCardRepo = ''
// A board by its owner and name: "unsquared / Dark Factory".
const boardTitle = r => ownerName(r) + ' / ' + (r.workspaceName || r.workspaceId || r.boardId || r.name)
// A card's place: on a workspace's board its own repository first, since the board holds several.
const cardPlace = (r, job) => (r.teamId && job.repo ? repoName(job.repo) + ' · ' : '') + boardTitle(r)
const repoSources = () => data.repos.filter(r => selectedRepo === 'all' || ownerId(r) === selectedRepo)
// The board and repository filters sit on Boards and only act there.
const visibleSources = () => repoSources().filter(r => monitorView !== 'boards' || !selectedWorkspace || r.workspaceId === selectedWorkspace)
function visible() {
  const sources = visibleSources()
  return sources.flatMap(repo => repo.jobs.map(j => ({...j, repo})))
    .filter(e => monitorView !== 'boards' || !selectedCardRepo || (cardRepo(e.job) || NO_REPOSITORY) === selectedCardRepo)
}

function boardLanes() {
  const sources = visibleSources()
  const lanes = sources.filter(r => r.workspaceId || r.columns).flatMap(workspaceLanes)
  const distinct = new Map()
  for (const lane of lanes) {
    const existing = distinct.get(lane.key)
    if (existing) existing.stages.push(...lane.stages)
    else distinct.set(lane.key, {...lane, stages:[...lane.stages]})
  }
  return [...distinct.values()]
}
