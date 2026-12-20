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
  return (candidates.find(l => l.stages.includes(stage)) || candidates.find(l => l.stages.includes(job.stage)))?.key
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
  return `<button type="button" class="rv-btn${inline ? ' inline' : ''}" data-copy-cli data-repo="${esc(boardId)}" data-job="${esc(cardId)}" data-label="${esc(label)}" title="Copies the command to start this card from your CLI">${actionIcon('copy')}<span>${esc(label)}</span></button>`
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
  if (job.actions.some(a => a.id === 'answer')) return 'Read question and respond'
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
      const res = await fetch(Number.isSafeInteger(revision) ? '/api/boards?revision=' + revision : '/api/boards', { cache: 'no-store' })
      if (sessionUnavailable(res)) return
      if (!res.ok) throw new Error('Board request failed (' + res.status + ')')
      const snapshot = await res.json()
      // Scope the snapshot before any cards reach the board, editors, activity, game or notifications.
      if (activeWorkspace) snapshot.repos = snapshot.repos.filter(r => r.teamId === activeWorkspace)
      data = snapshot
      for (const repo of data.repos) for (const entry of repo.jobs) entry.job.actions = entry.actions
    }
    fetched = true
    loaded = true
    clockSkew = DEMO_MODE ? 0 : Date.now() - new Date(data.now).getTime()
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
    for (const r of data.repos) for (const j of r.jobs) announce(j.job, r)
    render()
    if (open) refreshDrawer()
    if (reviewing) renderReview()
    refreshAdvice()
    $('new-card').hidden = DEMO_MODE || monitorView === 'jobs' || dailyView() || !visibleSources().some(r => r.workspaceId && takesDashboardCards(r))
    tick()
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
function tick() {
  FactoryRunners.updateCard()
  if (FactorySignals.contactDue(now())) renderMonitor(visible())
  document.querySelectorAll('[data-since]').forEach((el) => { const value = ago(el.dataset.since); if(el.textContent !== value) el.textContent = value })
  document.querySelectorAll('[data-title-since]').forEach((el) => { const value = el.dataset.before + ago(el.dataset.titleSince) + el.dataset.after; if(el.title !== value) el.title = value })
}
// Prices are normalized by the adapter, including cards with legacy billing units.
const usdOf = s => s.knownCostUsd ?? s.costUsd ?? null
const modelOf = s => s.models?.[0] || (s.requestedModel ? s.requestedModel+' (requested)' : 'Unknown')
const tokensOf = s => s.tokensReported ? s.usage?.tokens ?? ['inputTokens','cacheReadTokens','cacheWriteTokens','outputTokens'].reduce((sum,k)=>sum+Number(s[k]||0),0) : null
const detailKnown = (s,key) => (s.reportedDetails ?? s.tokenDetails)?.[key] !== false
function spendBreakdown(runs) {
  const values = new Map()
  const add = (name,value) => values.set(name,(values.get(name) || 0)+value)
  for (const run of runs.filter(r=>!isToolRun(r))) {
    const usd = usdOf(run)
    if (usd != null) add(run.costUsd==null && run.credits!=null?'calculated':'reported',usd)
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
const repositoryId = r => r.repositoryId || r.id
// The first picker chooses whose boards to show: a workspace's.
const ownerId = r => r.teamId ? 'team:' + r.teamId : repositoryId(r)
const ownerName = r => r.teamName || r.name
// A card works in one repository: its git address, shown by its last part.
const cardRepo = job => job.repo || ''
const repoName = repo => repo ? repo.split(/[\\/]/).filter(Boolean).pop() : 'No repository'
let selectedCardRepo = ''
// A board by its owner and name: "unsquared / Dark Factory".
const boardTitle = r => ownerName(r) + ' / ' + (r.workspaceName || r.workspaceId || r.boardId || r.name)
// A card's place: on a workspace's board its own repository first, since the board holds several.
const cardPlace = (r, job) => (r.teamId && job.repo ? repoName(job.repo) + ' · ' : '') + boardTitle(r)
const repoSources = () => data.repos.filter(r => selectedRepo === 'all' || ownerId(r) === selectedRepo)
const visibleSources = () => repoSources().filter(r => !selectedWorkspace || r.workspaceId === selectedWorkspace)
function visible() {
  const sources = visibleSources()
  return sources.flatMap(repo => repo.jobs.map(j => ({...j, repo})))
    .filter(e => !selectedCardRepo || cardRepo(e.job) === selectedCardRepo)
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

// ---- Board ---------------------------------------------------------------------------------
// Cards keep their place while they work: oldest first by creation time, then by job id. A card
// without a creation time goes after those that have one.
function boardOrder(a, b) {
  const created = e => ms(e.job.created) || Infinity
  const [x, y] = [created(a), created(b)]
  if (x !== y) return x - y
  return a.job.id < b.job.id ? -1 : a.job.id > b.job.id ? 1 : 0
}

$('clear-focus').onclick = () => {
  clearBoardFilter()
  $('board').focus({preventScroll:true})
}
$('jump-column').onchange = event => {
  const picker = event.currentTarget
  const lane = [...$('board').querySelectorAll('[data-lane]')].find(el => el.dataset.lane === picker.value)
  picker.value = ''
  if (!lane) return
  lane.scrollIntoView({block:'nearest',inline:'start',behavior:reducedMotion() ? 'auto' : 'smooth'})
  lane.tabIndex = -1
  lane.focus({preventScroll:true})
}
function boardTools(boards, lanes, jobs) {
  const focus = $('clear-focus'), picker = $('jump-column'), edit = $('edit-current')
  focus.hidden = !boardFocus
  if (boardFocus) focus.textContent = 'Focused on #' + boardFocus.job.split('-')[0] + ' · Show all'
  const board = boards.length === 1 && boards[0]
  edit.hidden = DEMO_MODE || !board?.workspaceId
  if (!edit.hidden) edit.href = '#view-editor?board=' + encodeURIComponent(board.workspaceId)
  picker.hidden = boards.length > 1 || lanes.length < 2
  if (!picker.hidden) {
    const counts = new Map()
    for (const entry of jobs) {
      const key = laneKey(entry)
      counts.set(key,(counts.get(key) || 0) + 1)
    }
    setHtml(picker,'<option value="">Jump to column</option>' + lanes.map(lane =>
      `<option value="${esc(lane.key)}">${esc(lane.label)} (${counts.get(lane.key) || 0})</option>`).join(''))
  }
}

function render() {
  if (monitorView === 'home') return
  const all = allJobs()
  if (DEMO_MODE) {
    const repositories = [...new Map(data.repos.map(r => [ownerId(r), {id:ownerId(r), name:ownerName(r)}])).values()]
    if (selectedRepo !== 'all' && !repositories.some(r => r.id === selectedRepo)) selectedRepo = 'all'
    const options = [{ id: 'all', name: !repositories.length ? 'No workspace yet' : `All workspaces (${repositories.length})` }, ...repositories]
    setHtml($('repo'), options.map((r) => `<option value="${esc(r.id)}" ${r.id === selectedRepo ? 'selected' : ''}>${esc(r.name)}</option>`).join(''))
    // With one workspace there is nothing to choose.
    $('repo').parentElement.hidden = repositories.length === 1
  }
  // The repositories the shown boards' cards work in: a filter on the cards in every view.
  const cardRepos = [...new Set(visibleSources().flatMap(r => r.jobs.map(e => cardRepo(e.job))))].sort((a, b) => repoName(a).localeCompare(repoName(b)))
  if (selectedCardRepo && !cardRepos.includes(selectedCardRepo)) selectedCardRepo = ''
  $('card-repo').parentElement.hidden = cardRepos.length < 2
  setHtml($('card-repo'), [['', `All repositories (${cardRepos.length})`], ...cardRepos.map(r => [r, repoName(r)])].map(([id, name]) =>
    `<option value="${esc(id)}" ${id === selectedCardRepo ? 'selected' : ''}${id ? ` title="${esc(id || '')}"` : ''}>${esc(name)}</option>`).join(''))
  const boards = new Map(repoSources().filter(r => r.workspaceId).map(r => [r.workspaceId, r.workspaceName]))
  if (!boards.has(selectedWorkspace)) selectedWorkspace = ''
  const mapped = visibleSources().filter(r => r.workspaceId)
  const guide = new URL('/guide#flow-map', location.origin)
  if (mapped.length === 1) guide.searchParams.set('board', mapped[0].id)
  if (activeWorkspace) guide.searchParams.set('scope', activeWorkspace)
  document.querySelector('.guide-link').href = guide.pathname + guide.search + guide.hash
  $('workspace').parentElement.hidden = boards.size === 0 || (activeWorkspace && boards.size === 1)
  setHtml($('workspace'), [['', 'All boards'], ...boards].map(([id, name]) =>
    `<option value="${esc(id)}" ${id === selectedWorkspace ? 'selected' : ''}>${esc(name)}</option>`).join(''))

  const jobs = visible()
  // A picked card that this board no longer draws lets go, so the board is never all grey.
  if (boardFocus && !jobs.some(e => e.repo.id === boardFocus.repo && e.job.id === boardFocus.job)) boardFocus = null
  const count = (f) => jobs.filter(f).length
  const isRunning = e => working(e.job) && e.live && !prIsWaiting(e.job)
  const running = count(isRunning)
  const waiting = jobs.filter(needsYou)
  const lanes = boardLanes()
  const success = [...new Set([...['merged','done'].filter(s => lanes.some(l => l.stages.includes(s))),
    ...jobs.filter(e => completedCard(e.job)).map(e => e.job.stage)])]
  if (!success.length) success.push('done')
  const completion = success.length > 1 ? 'finished' : success[0]
  const isFinished = e => success.includes(e.job.stage)
  const completed = count(isFinished)
  const cost = spent(jobs)
  setHtml($('kpis'), `<div class="kpi">${icon('observability')}<b>${running}</b><span>running</span></div>
    <div class="kpi ${waiting.length ? 'hot' : ''}">${icon('human')}<b>${waiting.length}</b><span>need you</span></div>
    <div class="kpi">${icon('done')}<b>${completed}</b><span>${completion}</span></div>
    ${cost === null ? '' : `<div class="kpi" title="Known spend for these jobs. Open Insights for price coverage."><b>$${cost.toFixed(2)}</b><span>known cost</span></div>`}`)
  const totalWaiting = all.filter(needsYou).length
  document.title = (totalWaiting ? `(${totalWaiting}) ` : '') + 'Kugg'

  const first = waiting[0]
  $('alert').hidden = !first
  if (first) {
    $('alert').dataset.repo = first.repo.id; $('alert').dataset.job = first.job.id
    setHtml($('alert'), `${icon('human')}<b>${waiting.length === 1 ? '1 job needs you' : `${waiting.length} jobs need you`}</b><span>#${esc(first.job.id.split('-')[0])} ${esc(first.job.title)}${awaitingReply(first.job) ? '' : ' — ' + esc(first.job.note || first.job.stage)}</span>`)
  }

  const laneHtml = (lane, cards, id) => {
    const symbol = lane.icon
    const highlight = lane.highlight
    const graphic = symbol && (Object.hasOwn(ICON, symbol) ? icon(symbol) : esc(symbol))
    return `<section class="lane ${lane.tint ? 'tinted' : ''} ${highlight ? 'emphasis' : ''} ${highlight && cards.some(needsYou) ? 'attention' : ''}" data-lane="${esc(id)}" style="--lc:${esc(lane.color || 'currentColor')}${lane.tint ? ';--tint:' + esc(lane.tint) : ''}" aria-label="${esc(lane.label)}">
      <div class="lane-head">${graphic ? `<span class="ico">${graphic}</span>` : ''}<h2>${esc(lane.label)}</h2>${triggerMark(lane.triggers)}<span class="count">${cards.length}</span></div>
      ${lane.sub ? `<div class="lane-sub">${esc(lane.sub)}</div>` : ''}
      <div class="lane-body">${cards.map(entry => card(entry, lane.column)).join('') || (lane.empty ? `<div class="lane-empty">${esc(lane.empty)}</div>` : '')}</div></section>`
  }
  // Several boards at once: each board is a row of its own, with its own
  // columns and cards as they are. One board fills the page as before.
  const boardRows = visibleSources().filter(r => r.workspaceId || r.columns)
  const byBoard = boardRows.length > 1
  const matches = BoardControls.filter(jobs)
  boardTools(boardRows,lanes,matches)
  $('board').classList.toggle('by-board', byBoard)
  const html = !byBoard
    ? lanes.map((lane) => laneHtml(lane, matches.filter((e) => laneKey(e) === lane.key).sort(boardOrder), lane.key)).join('')
    : boardRows.map((repo) => {
      const mine = matches.filter((e) => e.repo.id === repo.id)
      const purpose = (repo.purpose || '').replace(/^#+\s*/gm, '').trim()
      const open = openPurposes.has(repo.id)
      const closed = closedBoards.has(repo.id)
      const busy = mine.filter(isRunning).length
      const finished = mine.filter(isFinished).length
      const waits = mine.filter(needsYou).length
      return `<section class="board-row ${closed ? 'closed' : ''}" data-row="${esc(repo.id)}" style="--bc:${esc(repo.color || 'var(--line-strong)')}" aria-label="${esc(boardTitle(repo))}">
        <div class="board-row-head">
          <h2><button type="button" class="board-fold" data-fold="${esc(repo.id)}" aria-expanded="${!closed}" title="${closed ? 'Expand' : 'Collapse'} ${esc(repo.workspaceName || repo.name)}">${svgLine(closed ? 'm9 6 6 6-6 6' : 'm6 9 6 6 6-6')}<span class="ico">${icon('board')}</span><span class="board-name">${esc(repo.workspaceName || repo.name)}</span></button></h2>
          ${activeWorkspace ? '' : `<small>${esc(ownerName(repo))}</small>`}
          ${purpose ? `<button type="button" class="board-info" data-purpose="${esc(repo.id)}" aria-expanded="${open}" aria-label="About ${esc(repo.workspaceName || repo.name)}" title="What this board is for">i</button>` : ''}
          ${!DEMO_MODE && repo.workspaceId ? `<a class="board-edit" href="#view-editor?board=${encodeURIComponent(repo.workspaceId)}" aria-label="Edit board ${esc(repo.workspaceName || repo.name)}">${buttonLabel('edit','Edit board')}</a>` : ''}
          <div class="board-summary">
            <span>${mine.length} card${mine.length === 1 ? '' : 's'}</span>
            <span class="c-state ${busy ? 'on' : ''}"><i></i>${busy} running</span>
            ${waits ? `<span class="board-needs"><i></i>${waits} need${waits === 1 ? 's' : ''} you</span>` : ''}
            <span>${finished} finished</span>
          </div>
        </div>
        ${purpose && open ? `<p class="board-row-purpose">${esc(purpose.length > 400 ? purpose.slice(0, 400) + '…' : purpose)}</p>` : ''}
        ${closed ? '' : `<div class="board-row-lanes">${workspaceLanes(repo).map((lane) => laneHtml(lane, mine.filter((e) => laneKey(e) === lane.key).sort(boardOrder), repo.id + '|' + lane.key)).join('')}</div>`}</section>`
    }).join('')
  const unplaced = matches.filter(e => laneKey(e) == null).sort(boardOrder)
  const errors = visibleSources().filter(r => r.configurationError)
  $('unplaced').hidden = !unplaced.length && !errors.length
  const unplacedHtml=errors.map(r => `<p>${esc(r.name)} · ${esc(r.configurationError)}</p>`).join('') +
    (unplaced.length ? '<h2>Cards outside configured columns</h2>' + unplaced.map(entry => card(entry)).join('') : '')
  if(shown.get($('unplaced'))!==unplacedHtml){updateBoardNodes($('unplaced'),unplacedHtml);shown.set($('unplaced'),unplacedHtml)}
  if (html !== lastBoard) { swapBoard(html, matches); lastBoard = html }
  $('board').removeAttribute('aria-busy')
  BoardControls.refresh(boardRows, matches)
  renderFeed(jobs)
  renderMonitor(jobs)
  arcadeJobs?.(jobs)
  playEntrance()
}

function stepColumn(repo, id) {
  return repo?.columns?.find(col => col.steps.includes(id))
}
function avatar(name, v, waiting, label, tone) {
  const cls = tone || (['PASS', 'CHANGES', 'ASK', 'FAIL'].includes(v) ? v : v === 'completed' ? 'PASS' : waiting ? 'wait' : '')
  return `<span class="av ${cls}" title="${esc(label || name)}: ${esc(v)}">${configuredIcon(name === 'human' ? 'human_review' : name)}</span>`
}

// The CLI the agents run in and the model of the step running now (or the last one); every model the job used on hover.
function agentOf(job) {
  const steps = (job.steps || []).filter((s) => !isToolRun(s))
  const step = steps.filter((s) => s.status === 'running').slice(-1)[0] || steps.slice(-1)[0]
  const tool = step?.tool || job.tool || ''
  const model = step?.models?.[0]
  const all = [...new Set(steps.flatMap((s) => s.models || []))]
  const label = [tool, model].filter(Boolean).join(' · ')
  return label ? `<span class="agent" title="${esc(all.length ? `models: ${all.join(', ')}` : tool)}">${esc(label)}</span>` : ''
}
const typeTag = (job) => `<span class="type">${typeIcon(job.type)}${esc(typeName(job.type))}</span>`

function costOf(job) {
  const usd = money(job.steps || [])
  if (usd !== null) return `$${usd.toFixed(2)}`
  const premium = (job.steps || []).map(s => s.premiumRequests).filter(Number.isFinite)
  return premium.length ? `${premium.reduce((sum, n) => sum + n, 0)} prem. req.` : ''
}

// A card names its repository when the cards shown work in more than one.
const repoTag = (repo, job) => !$('card-repo').parentElement.hidden && !selectedCardRepo
  ? `<span class="tag" title="${esc(cardRepo(job))}">${esc(repoName(cardRepo(job)))}</span>`
  : selectedRepo === 'all' && !data.repos.some(r => r.teamId) && data.repos.length > 1 ? `<span class="tag">${esc(repo.name)}</span>` : ''
const reviewButton = (job, repo, inline = false) => reviewable(job) ? `<button class="rv-btn${inline ? ' inline' : ''}" data-review data-repo="${esc(repo.id)}" data-job="${esc(job.id)}">${icon('diff')}${
  inline ? 'Review' : job.stage === 'needs-human' ? 'Review before you decide' : 'Review the change'}</button>` : ''
const cardAge = job => job.ended ? `<span>${ago(job.created, job.ended)}</span>` : since(job.created)

const activityLabels = {created:'Started the card', takeover:'Took over', answered:'Answered', rework:'Requested changes', repository:'Selected a repository'}
function answerAuthor(job, visit) {
  return job.interactions?.find(a => a.visit === visit && (a.action === 'answered' || a.action === 'rework'))?.actor || 'Unknown'
}
function participants(job) {
  const people = new Map()
  for (const {actor, action} of job.interactions || []) {
    if (actor?.trim()) people.set(actor.trim(), activityLabels[action] || 'Participated')
  }
  if (job.startedBy && !people.has(job.startedBy)) people.set(job.startedBy, 'Runner owner')
  return [...people]
}
function initials(name) {
  const words = name.split(/[\s._-]+/u).filter(Boolean)
  const letters = words.length > 1 ? [Array.from(words[0])[0], Array.from(words.at(-1))[0]] : Array.from(name).slice(0, 2)
  return letters.join('').toUpperCase()
}
function personMark(name) {
  return `<span class="person-mark" title="${esc(name)}">${esc(initials(name))}</span>`
}
function peopleButton(job) {
  const names = participants(job).map(([name]) => name)
  if (!names.length) return ''
  const label = esc('View timeline · ' + names.join(', '))
  const extra = names.length > 3 ? `<span class="person-mark extra">+${names.length - 3}</span>` : ''
  return `<button class="c-by" data-card-tab="timeline" title="${label}" aria-label="${label}">${names.slice(0,3).map(personMark).join('')}${extra}</button>`
}

// A question and its response share a visit. Count the open question before its file reaches the snapshot.
function questionCount(job, files) {
  const visits = new Set()
  let answered = false
  for (const file of files || []) {
    const m = /^(question|response)-(\d+)\.md$/.exec(file.path)
    if (!m) continue
    visits.add(+m[2])
    if (m[1] === 'response' && +m[2] === job.workflow?.visit) answered = true
  }
  if (job.stage === 'needs-human' && job.workflow) {
    if (answered) return visits.size + 1
    visits.add(job.workflow.visit)
  }
  return visits.size
}
function conversationButton(job, files) {
  const count = questionCount(job, files)
  if (!count) return ''
  const pending = job.stage === 'needs-human'
  const label = `Conversation · ${count} question${count === 1 ? '' : 's'}${pending ? ', one needs your answer' : ''}`
  return `<button class="c-talk${pending ? ' pending' : ''}" data-card-tab="conversation" title="${label}" aria-label="${label}">${actionIcon('conversation')}${count}</button>`
}

// Each card shows its current work and the owner's action.
function card({ job, repo, live, files }, column) {
  const [state, tone] = cardStatus(job, live), finished = tone === 'done' || tone === 'quiet', dim = !boardLit(job, repo), lit = boardLitOnly(job, repo)
  const waitingCli = awaitingCli(job)
  const tags = repoTag(repo, job), cost = costOf(job)
  const action = waitingCli ? copyCliButton(repo.id, job.id)
    : prNeedsHuman(job) ? pullRequestLink(job.pullRequest.url)
    : decisionLabel(job, repo, live) && !stopOnly(job) ? actionButton(job, repo, live) : reviewButton(job, repo)
  const stop = stopOnly(job) ? stopButton(job, repo, 'c-stop') : ''
  const cardTone = state === 'rejected' ? 'rejected' : waitingCli ? 'unclaimed' : tone
  const step = job.workflow?.stepName || (job.stage === 'rejected' ? state : job.stage)
  const runs = tone === 'run' && live && !waitingForRunner(job) && !prIsWaiting(job), asks = state === 'needs you'
  return `<article class="card tone-${cardTone} t-${esc(job.type || 'none')}${asks ? ' asks' : ''}${dim ? ' dim' : lit ? ' lit' : ''}" data-repo="${esc(repo.id)}" data-job="${esc(job.id)}" style="view-transition-name:${transitionName(repo, job)}">
    <button type="button" class="c-actions" aria-label="Actions for ${esc(job.title)}" aria-haspopup="dialog" aria-controls="card-actions" title="Actions">${actionIcon('more')}</button>
    <div class="c-head"><span class="c-type"><span class="type-bar${runs ? ' run-light' : ''}" aria-hidden="true"></span>${esc(typeName(job.type))}</span><span class="c-id"${
      job.reference ? ` title="Reference: ${esc(job.reference)}"` : ''}>#${esc(job.id.split('-')[0])}${job.reference ? ' · ' + esc(referenceLabel(job.reference)) : ''}</span><span class="c-state">${asks ? icon('human') : cardTone === 'rejected' ? icon('stopped') : tone === 'done' ? icon('done') : '<i></i>'}${state}</span></div>
    <div class="c-title ${job.stage === 'rejected' ? 'struck' : ''}">${cardSource(job)}<button class="open-btn" aria-label="Open ${esc(job.id)}: ${esc(job.title)}">${esc(job.title)}</button></div>
    ${tags ? `<div class="c-tags">${tags}</div>` : ''}
    ${finished || waitingCli ? '' : columnProgress(job, repo, live, column)}
    ${finished ? '' : waitingCli ? '<p class="c-now">Paste the command into your agent CLI to start.</p>' : nowLine(job, repo, live)}
    ${action}
    <div class="c-end">
      ${conversationButton(job, files)}
      ${cost ? `<span class="cost">${esc(cost)}</span>` : ''}${agentOf(job)}
      ${asks ? '' : `<span class="c-step" title="${esc(step)}">${esc(step)}</span>`}
      <span class="c-people">${cardAge(job)}${peopleButton(job)}</span>${stop}
    </div>
  </article>`
}

// A step queued for a runner on a runners-mode server has an assignment without a lease yet.
const waitingForRunner = job => Boolean(working(job) && job.assignment && !job.assignment.leaseId)
function runnerWaitText(job) {
  const ev = [...(job.events || [])].reverse().find(e => /waits for a runner/i.test(e.text || ''))
  return ev?.text || `Step '${job.workflow?.stepName || job.assignment?.step || job.stage}' waits for a runner.`
}

// The state word on a card, and the tone its dot and border take.
function cardStatus(job, live) {
  if (job.stage === 'failed') return ['failed', 'stop']
  if (job.stage === 'rejected') return [job.decision === 'cancelled' ? 'cancelled' : 'rejected', 'quiet']
  if (job.ended) return ['done', 'done']
  if (prNeedsHuman(job)) return ['needs you', 'warn']
  if (prIsWaiting(job)) return ['waiting', 'run']
  if (awaitingCli(job)) return ['waiting for CLI', 'warn']
  if (job.stage === 'stopped' || (working(job) && !live)) return ['stopped', 'warn']
  if (needsYou({ job, live })) return ['needs you', 'warn']
  if (waitingForRunner(job)) return ['waiting', 'run']
  return ['running', 'run']
}

const TONE_WORDS = { ok: 'done', back: 'sent the card back', run: 'running', ask: 'waits for you', stop: 'failed', halt: 'stopped', todo: 'not started' }
const FAILED_RUN = ['error', 'timeout', 'stalled', 'looping']
const isConsultation = run => run.step.startsWith('consult-')

// A step is drawn with its own icon, otherwise the icon its members share, otherwise its column's.
function stepIcon(repo, stepId, runIcons) {
  if (repo.stepDefinitions?.[stepId]?.marker?.icon) return repo.stepDefinitions[stepId].marker.icon
  const defined = Object.values(repo.stepDefinitions?.[stepId]?.icons || {}), icons = defined.length ? defined : runIcons
  return (new Set(icons).size === 1 ? icons[0] : null) || stepColumn(repo, stepId)?.icon || 'reviewer'
}

// The visits the card made to this board's steps, in order. A visit sent the card back when the step
// after it comes earlier on the board; the next visit then starts a new round. No outcome name but ASK
// is read: only where the card went, and which members chose the outcome its visit ended with.
function cardVisits(job, repo, live) {
  const board = job.workflow?.currentWorkspace || job.workflow?.workspace
  const here = workspace => !board || !workspace || workspace === board
  const byNumber = new Map()
  for (const run of job.steps || []) {
    const place = run.workspaceRun
    if (!place || !here(place.workspace) || isConsultation(run)) continue
    if (!byNumber.has(place.visit)) byNumber.set(place.visit, { number: place.visit, stepId: place.stepId, name: place.stepName || place.stepId, started: ms(run.started), runs: new Map() })
    byNumber.get(place.visit).runs.set(run.step, run)
  }
  const visits = [...byNumber.values()].sort((a, b) => a.number - b.number)
  const order = (repo.columns || []).flatMap(column => column.steps || []), rank = id => order.indexOf(id)
  const ended = (job.events || []).filter(e => e.outcome && e.stepId && here(e.workspace))
  visits.forEach((visit, i) => {
    const next = visits[i + 1]
    visit.icon = stepIcon(repo, visit.stepId, [...visit.runs.values()].map(r => r.workspaceRun.icon))
    visit.outcome = ended.find(e => e.stepId === visit.stepId && ms(e.at) >= visit.started && (!next || ms(e.at) <= next.started))?.outcome
    visit.back = !!next && rank(next.stepId) >= 0 && rank(next.stepId) < rank(visit.stepId)
    visit.current = !next && !job.ended
    visit.tone = !visit.current ? (visit.back ? 'back' : 'ok')
      : job.stage === 'failed' ? 'stop' : job.stage === 'needs-human' ? 'ask' : live && working(job) ? 'run' : 'halt'
    visit.members = visitMembers(visit, job, live)
  })
  return visits
}

// The members of a visit with the tone of how each ended. The visit the card is in also lists the
// members that have not started yet.
function visitMembers(visit, job, live) {
  const activities = visit.current ? job.workflow?.activities || {} : {}
  return [...new Set([...Object.keys(activities), ...visit.runs.keys()])].map(id => {
    const run = visit.runs.get(id), chose = run?.outcome || (activities[id] !== 'pending' ? activities[id] : null)
    const tone = !run ? 'todo' : run.status === 'running' ? (live ? 'run' : 'halt') : FAILED_RUN.includes(run.status) ? 'stop'
      : run.status === 'stopped' ? 'halt' : chose === 'ASK' ? 'ask' : visit.back && chose && chose === visit.outcome ? 'back' : 'ok'
    return { id, tone, icon: run?.workspaceRun.icon || job.workflow?.icons?.[id] || visit.icon }
  })
}

const pathMark = (kind, symbol, tone, title) => `<span class="${kind} ${tone}" title="${esc(title)}">${configuredIcon(symbol)}</span>`
// The board shows this column once. Reports keep every visit, including earlier rounds.
function columnProgress(job, repo, live, column) {
  if (!column?.steps.length || column.compact) return ''
  const steps = column.steps.filter(id => !repo.stepDefinitions?.[id]?.disabled)
  const current = job.awaitingRepositoryAt || (working(job) ? job.stage : job.workflow?.pausedAt || job.stage)
  const index = steps.indexOf(current)
  if (index < 0) return ''

  // A return to a previous step starts a fresh pass. Never show an old result as current.
  const visits = cardVisits(job, repo, live), last = visits.at(-1)
  const reached = new Map()
  for (const visit of visits) {
    if (visit.back || !steps.includes(visit.stepId)) reached.clear()
    else reached.set(visit.stepId, visit)
  }
  const waiting = waitingForRunner(job) || prIsWaiting(job)
  const marks = steps.map((id, i) => {
    const visit = i <= index && reached.get(id)
    const name = visit?.name || repo.stepDefinitions?.[id]?.name || id
    let tone = visit ? 'ok' : 'todo'
    if (i === index) {
      if (job.stage === 'needs-human' || prNeedsHuman(job)) tone = 'ask'
      else if (waiting) tone = 'todo'
      else tone = visit?.tone || (live && working(job) ? 'run' : 'todo')
    }
    const status = tone !== 'todo' ? TONE_WORDS[tone] : i === index ? 'waiting' : 'not reached'
    return {name, icon: visit?.icon || stepIcon(repo, id, []), tone, title: name + ' — ' + status}
  })
  const label = column.name + ': ' + marks.map(m => m.title).join(', ')
  const row = `<div class="c-path" role="img" aria-label="${esc(label)}"><small>${esc(marks[index].name)} · ${index + 1}/${steps.length}</small><span class="c-marks">${
    marks.map(m => pathMark('visit', m.icon, m.tone, m.title)).join('')}</span></div>`
  return row + (last?.stepId === current ? crewHtml(last) : '')
}

// Who works in the step the card is in, when it has several members: who is done, who runs, who asked.
function crewHtml(visit) {
  if (!visit?.current || visit.members.length < 2) return ''
  const label = visit.name + ': ' + visit.members.map(m => `${m.id} ${TONE_WORDS[m.tone]}`).join(', ')
  return `<div class="c-crew" role="img" aria-label="${esc(label)}"><small>Members</small>${
    visit.members.map(m => pathMark('member', m.icon, m.tone, `${m.id} — ${TONE_WORDS[m.tone]}`)).join('')}</div>`
}

// What happens now on a card: its running members and their last action, or the start of its question.
// The board card and the row of the jobs list each draw it their own way.
function nowState(job, repo, live) {
  if (prIsWaiting(job)) return { question: job.pullRequest.waitReason || 'Waiting for PR checks or merge confirmation.' }
  if (awaitingCli(job)) return { question: 'Waiting for a CLI to take over — copy the command and paste it in your CLI.' }
  const runs = (job.steps || []).filter(s => s.status === 'running' && !isConsultation(s))
  if (runs.length && working(job)) {
    const last = runs.at(-1)
    return { live, last, names: runs.map(s => s.step).join(', '), model: last.models?.[0],
      what: (last.recent || []).at(-1) || (isToolRun(last) ? 'running a tool, no model' : 'starting…'),
      hung: live && runs.find(s => !isToolRun(s) && (now() - ms(s.lastEventAt || s.started)) / 1000 > (repo.stallWarningSeconds || 300)) }
  }
  if (waitingForRunner(job) && live) return { question: runnerWaitText(job) }
  const question = ['needs-human', 'failed'].includes(job.stage) ? (job.note || '').replace(/[*#`]/g, '').split('\n').find(line => line.trim()) : ''
  return question ? { question } : null
}

// One line of what happens now: the running members and their last action, or the start of the question.
function nowLine(job, repo, live) {
  const state = nowState(job, repo, live)
  if (!state) return ''
  if (state.question) return `<p class="c-now" title="${esc(state.question)}">${esc(state.question)}</p>`
  const {last, model, what, hung} = state
  const names = `<b>${esc(state.names)}</b>${model ? ` · ${esc(model)}` : ''}`
  if (!live) return `<p class="c-now">${names} stopped ${since(last.lastEventAt || last.started)} ago — last: ${esc(what)}</p>`
  return hung ? `<p class="c-now stall" title="Nothing from the agent since this command started. It is stopped as hung after ${repo.stallTimeoutMinutes || 20} min without output.">${
    names} — no output for ${since(hung.lastEventAt || hung.started)}: ${esc(what)}</p>` : `<p class="c-now">${names} · active ${since(last.lastEventAt || last.started)} ago — ${esc(what)}</p>`
}

// ---- Activity feed -------------------------------------------------------------------------
const FEEDS = [['all', 'All'], ['decisions', 'Decisions'], ['verdicts', 'Verdicts']]
// The owner stopped the run by hand: shown in red with a cross in the events and beside the run it ended.
const STOPPED_BY_OWNER = /^Stopped by the owner\b/
function stoppedByOwner(job, run) {
  return run.status === 'stopped' && !!run.ended
    && (job.events || []).some(ev => STOPPED_BY_OWNER.test(ev.text) && Math.abs(ms(ev.at) - ms(run.ended)) < 15000)
}
function eventTone(t) {
  if (STOPPED_BY_OWNER.test(t)) return 'stop'
  if (/^(Waiting for a response:|Human requested changes:|Entered needs-human$)/.test(t)) return 'warn'
  if (/^Human answered:/.test(t)) return 'good'
  if (/^Entered (done|merged)$/.test(t)) return 'done'
  if (/^Entered rejected$/.test(t)) return 'stop'
  return /Merged|: MERGED$/.test(t) ? 'done' : /FAIL|Failed|ESCALATE|REJECT|ALERT/.test(t) ? 'stop'
    : /CHANGES|Stopped|Resumed|WARN|declined/.test(t) ? 'warn' : /PASS|APPROVE|ACCEPT/.test(t) ? 'good' : ''
}
function eventIcon(t, repo) {
  if (STOPPED_BY_OWNER.test(t)) return 'stopped'
  if (/^(Waiting for a response:|Human (answered|requested changes):)/.test(t)) return 'human'
  if (/^Entered (done|merged)$/.test(t)) return 'done'
  if (/^Entered rejected$/.test(t)) return 'failed'
  if (t.startsWith('Entered ')) return stepColumn(repo, t.slice(8))?.icon || 'job'
  if (repo?.stepDefinitions) {
    const step = Object.keys(repo.stepDefinitions).find(id => t.startsWith(repo.stepDefinitions[id].name + ': '))
    if (step) return stepColumn(repo, step)?.icon || 'job'
  }
  return 'job'
}
function renderFeed(jobs) {
  if (!localStorage.getItem('factory.activity')) setActivity(innerWidth >= 1200 && jobs.some(e => e.job.events?.length), false)
  const events = jobs.flatMap((e) => (e.job.events || []).map((ev) => ({ ...ev, job: e.job, repo: e.repo })))
    .filter((ev) => feedFilter === 'all' || (feedFilter === 'decisions' ? /APPROVE|ESCALATE|^Waiting for a response:|^Human (answered|requested changes):|^Entered (done|merged|rejected)$/.test(ev.text) : /PASS|CHANGES|FAIL|health/.test(ev.text)))
    .sort((a, b) => ms(b.at) - ms(a.at)).slice(0, 80)
  const filter = FEEDS.map(([k, l]) => `<button data-feed="${k}" aria-pressed="${k === feedFilter}">${l}</button>`).join('')
  let day = null
  const items = events.map((ev) => {
    const d = new Date(ev.at), label = d.toDateString() === new Date().toDateString() ? 'Today' : d.toLocaleDateString(undefined, { weekday: 'short', month: 'short', day: 'numeric' })
    const head = label !== day ? `<li class="a-day">${esc(label)}</li>` : ''
    day = label
    return `${head}<li class="a-item ${eventTone(ev.text)}" data-repo="${esc(ev.repo.id)}" data-job="${esc(ev.job.id)}">
      <span class="dot">${configuredIcon(eventIcon(ev.text, ev.repo))}</span>
      <div><div class="a-meta">${esc(d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }))} <b>#${esc(ev.job.id.split('-')[0])}</b> ${esc(ev.job.title.slice(0, 40))}${ev.job.title.length > 40 ? '…' : ''}</div>
      <div class="a-text">${esc(ev.text.startsWith('Waiting for a response:') ? 'Decision requested' : ev.text)}</div></div></li>`
  }).join('') || '<li class="lane-empty">Nothing has happened yet.</li>'
  const html = filter + '|' + items
  if (html === lastFeed) return
  lastFeed = html
  $('a-filter').innerHTML = filter
  $('a-list').innerHTML = items
}

// ---- Drawer --------------------------------------------------------------------------------
// Where a card started: a card handed to another board is listed there as "<id>~<home workspace>".
function originOf(repo, id) {
  const cut = id.lastIndexOf('~')
  return JSON.stringify([repositoryId(repo), cut < 0 ? repo.workspaceId : id.slice(cut + 1), cut < 0 ? id : id.slice(0, cut)])
}
// The card a drawer or review shows. When it was handed to another board, target follows it there.
function locate(target) {
  const repo = data.repos.find((r) => r.id === target?.repo)
  let entry = repo?.jobs.find((j) => j.job.id === target.job)
  if (entry) return { ...entry, repo }
  if (!repo?.workspaceId) return null
  const origin = originOf(repo, target.job)
  for (const r of data.repos) {
    if (!r.workspaceId) continue
    entry = r.jobs.find((j) => originOf(r, j.job.id) === origin)
    if (entry) { target.repo = r.id; target.job = entry.job.id; return { ...entry, repo: r } }
  }
  return null
}
const GONE = '<p class="note">This card is no longer on this board: it was moved or removed. Close this view and open the card from the board.</p>'
function findOpen() { return locate(open) }
function expandCard(full) {
  $('drawer').classList.toggle('expanded', full)
  const button = $('d-size')
  button.title = full ? 'Restore card size' : 'Expand card'
  button.setAttribute('aria-label', button.title)
  button.innerHTML = actionIcon(full ? 'shrink' : 'expand')
}
$('d-size').onclick = () => expandCard(!$('drawer').classList.contains('expanded'))

function openDrawer(repo, job, returnFocus, file = null, tab = null, focusReply = false) {
  tab ||= file ? 'reports' : null
  open = { repo, job, file, tab, returnFocus, focusReply }
  // A card that waits for an answer or failed opens on its conversation; any other on its details.
  if (!tab) { const e = findOpen(); open.tab = e && (e.job.stage === 'needs-human' || e.job.stage === 'failed' || answerable(e.job, e.repo, e.live)) ? 'conversation' : 'details' }
  openText = null
  expandCard(false)
  $('drawer').hidden = false
  document.body.classList.add('open')
  $('drawer').querySelector('.close').focus()
  return refreshDrawer()
}
// A job link opens its owning board, including when its stage has no configured column.
function showOnBoard(repoId, jobId) {
  const entry = locate({ repo: repoId, job: jobId })
  if (!entry) return
  if (DEMO_MODE) selectedRepo = ownerId(entry.repo)
  $('board-search').value = ''
  selectedWorkspace = entry.repo.workspaceId || ''
  if (selectedCardRepo && cardRepo(entry.job) !== selectedCardRepo) selectedCardRepo = ''
  // The job keeps its colour on the board; every other card turns grey until the owner shows all again.
  boardFocus = { repo: entry.repo.id, job: entry.job.id }
  render()
  addEventListener('hashchange', () => {
    const card = [...document.querySelectorAll('#board .card, #unplaced .card')].find(c =>
      c.dataset.repo === entry.repo.id && c.dataset.job === entry.job.id)
    if (!card) return
    card.scrollIntoView({ block: 'nearest', inline: 'center', behavior: reducedMotion() ? 'auto' : 'smooth' })
    card.classList.remove('moved'); void card.offsetWidth; card.classList.add('moved')
    card.querySelector('.open-btn').focus({ preventScroll: true })
  }, { once: true })
  location.hash = '#view-boards'
}
function closeDrawer() {
  if (!open) return
  const back = open.returnFocus
  open = null
  document.body.classList.remove('open')
  setTimeout(() => { if (!open) { $('drawer').hidden = true; replyForm.remove() } }, 260)
  // The board is drawn again while the page is open: the focus goes back to the same card as it is now.
  if (back && !back.isConnected && back.closest?.('.job-row')) {
    const current = [...document.querySelectorAll('.job-row button[data-job]')].find(button =>
      button.dataset.job === back.dataset.job && button.dataset.repo === back.dataset.repo)
    ;(current || $('monitor-title')).focus()
    return
  }
  const card = back && !back.isConnected ? back.closest?.('.card') : null
  const prefix = card?.closest?.('.signal-alerts') ? '.signal-alerts ' : card?.matches?.('.signal-card') ? '.signal-roster ' : ''
  const live = card && document.querySelector(prefix + '.card[data-repo="' + CSS.escape(card.dataset.repo) + '"][data-job="' + CSS.escape(card.dataset.job) + '"]')
  ;(live ? live.querySelector('.open-btn') || live : back)?.focus?.()
}
// Draw a tab that is built from the board alone, and only when it changed: the point someone is
// reading on the journey line must not be swept away by the next poll.
function showTab(tab, html) {
  const key = `${tab}\n${html}`
  if (key === openText) return
  openText = key
  $('d-doc').innerHTML = html
  tick()
}
async function refreshDrawer() {
  const entry = findOpen()
  FactoryRunners.updateCard()
  if (!entry) {
    if (!open || openText === GONE) return
    openText = GONE
    setHtml($('d-people'), '')
    $('d-meta').innerHTML = '<span class="pill warn">moved or removed</span>'
    $('d-doc').innerHTML = GONE
    return
  }
  let { job } = entry
  const { repo, files, live } = entry
  const waitingCli = awaitingCli(job)
  const stopped = working(job) && !live && !prIsWaiting(job) && !waitingCli
  $('d-head').className = `d-head t-${job.type || 'none'}`
  $('d-top').innerHTML = `${typeTag(job)}<span class="meta">#${esc(job.id.split('-')[0])} · ${esc(repo.name)}</span>`
  $('d-title').textContent = job.title
  $('d-body').classList.toggle('with-people', open.tab === 'conversation' || open.tab === 'details')
  const [status] = cardStatus(job, live)
  const people = participants(job)
  setHtml($('d-people'), `<h4>On this card</h4>
    <p>Status <strong>${esc(status)}</strong></p><p>Step <strong>${esc(job.workflow?.stepName || job.stage)}</strong></p>
    ${job.assignment?.runnerName ? `<p>Runner <strong>${esc(job.assignment.runnerName)}</strong></p>` : ''}
    ${entry.handoffNote ? `<p>${esc(entry.handoffNote)}</p>` : ''}
    ${people.length ? '<h4>People</h4>' : ''}${people.map(([name, role]) => `<div class="d-person">${personMark(name)}<div>${esc(name)}<small>${role}</small></div></div>`).join('')}
    <button class="report-link" id="d-history">View timeline</button>`)
  const stageCls = job.stage === 'needs-human' || stopped || waitingCli || prNeedsHuman(job) ? 'warn' : job.stage === 'failed' ? 'stop' : completedCard(job) ? 'done' : ''
  const canCopyTakeover = entry.canTakeOver ?? (!job.ended && !job.recovery && (waitingCli || waitingForRunner(job) || (!live && job.stage !== 'needs-human')))
  $('d-meta').innerHTML = [`<span class="pill ${stageCls}">${esc(job.stage === 'needs-human' ? status : prNeedsHuman(job) ? `${job.stage} · needs you` : waitingCli ? `${job.stage} · waiting for CLI` : stopped ? `${job.stage} · stopped` : job.stage)}</span>`,
    referencePill(job), peopleButton(job), job.branch ? `<span class="pill code">${esc(job.branch)}${job.base ? ` → ${esc(job.base)}` : ''}</span>` : '', agentOf(job) ? `<span class="pill">${agentOf(job)}</span>` : '',
    `<span class="pill">${ago(job.created, job.ended)}</span>`,
    // The job's own buttons sit at the end of its head, the same on every tab: they act on the job,
    // not on the document below.
    `<span class="d-actions">${hasChange(job) ? `<button class="rv-btn inline" data-review data-repo="${esc(repo.id)}" data-job="${esc(job.id)}">${icon('diff')}Review</button>` : ''}${
      canCopyTakeover ? FactoryRunners.cliButton(repo, job) || copyCliButton(repo.id, job.id, true, waitingCli ? 'Copy CLI command' : 'Take over in CLI') : ''}${
      waitingCli ? '' : prNeedsHuman(job) ? pullRequestLink(job.pullRequest.url) : decisionLabel(job, repo, live) ? actionButton(job, repo, live, true) : ''}${
      Evaluations.button(entry)}${DEMO_MODE || live || job.assignment ? '' : '<button type="button" class="btn ws-remove" data-delete-card>' + buttonLabel('trash','Delete card') + '</button>'}</span>`].join('')
  const waits = answerable(job, repo, live)
  const conversationTab = document.querySelector('.d-tab[data-tab="conversation"]')
  const changesTab = document.querySelector('.d-tab[data-tab="changes"]')
  const hasGitCode = Boolean(job.branch || job.mergeCommit || job.publishedHead || job.pullRequest?.url)
  if (changesTab) changesTab.hidden = !hasGitCode
  if (!hasGitCode && open.tab === 'changes') open.tab = 'details'
  const questions = questionCount(job, files)
  $('d-waiting').hidden = !questions && !waits
  $('d-waiting').classList.toggle('pending', waits)
  $('d-waiting').textContent = questions || (waits ? '!' : '')
  conversationTab.setAttribute('aria-label', waits ? 'Conversation, a question waits for you' : 'Conversation')
  if (open.tab !== 'conversation') replyForm.remove()
  $('drawer').querySelectorAll('.d-tab').forEach((t) => t.setAttribute('aria-selected', t.dataset.tab === open.tab))

  if (open.tab === 'conversation') {
    if (waits) setUpReply(repo, job)
    else replyTarget = null
    const selection = open
    const conversation = await conversationHtml(repo, job, files, live)
    if (open !== selection || open.tab !== 'conversation' || findOpen()?.job.id !== job.id) return
    showConversation(conversation)
    return
  }
  if (open.tab === 'details') {
    const selection = open
    const details = await cardDetailsHtml(repo, job, files)
    if (open !== selection || open.tab !== 'details' || findOpen()?.job.id !== job.id) return
    showTab('details', details ? '<section class="card-fields">' + details + '</section>' : '<p class="note">No details recorded for this card.</p>')
    return
  }


  if (open.tab === 'changes') {
    const diff = await jobDiff(repo.id, job)
    if (open?.tab !== 'changes' || open.job !== job.id || open.repo !== repo.id) return
    if (open.diff === diff && openText?.startsWith('changes\n') && open.layout === diffMode) return
    open.diff = diff
    open.layout = diffMode
    showTab(open.tab, changesHtml(diff, 'dw', reviewKey(repo,job)) + (diff.files?.length ? '' : pullRequestLink(diff.url)))
    return
  }
  if (open.tab === 'context') {
    await CardContext.show(open, entry)
    return
  }
  if (open.tab === 'runs') {
    showTab(open.tab, runsTable(job, $('d-doc').clientWidth - 60, files, repo))
    if (open.journeyIndex != null) showJourneyDetail(open.journeyIndex, true)
    return
  }
  if (open.tab === 'timeline') {
    showTab(open.tab, timelineHtml(job, files, repo, live))
    return
  }
  const paths = files.map((f) => f.path)
  const selection = open
  const texts = Object.fromEntries(await Promise.all(files.map(async (f) => [f.path, await reportText(selection.repo, selection.job, f)])))
  if (open !== selection || open.tab !== 'reports' || findOpen()?.job.id !== job.id) return
  const coverage = reportCoverage(job, texts)
  if (coverage) job = { ...job, coverage }
  // The report asked for (from the timeline, or a link) unfolds; otherwise the one most worth reading now.
  if (!open.unfolded) {
    const reports = paths.filter((p) => !/^(response|instructions)-\d+\.md$/.test(p))
    const first = open.file && paths.includes(open.file) ? open.file : job.coverage?.complete === false && paths.includes('spec.md') ? 'spec.md'
      : paths.includes('summary.md') ? 'summary.md' : paths.includes('pr.md') ? 'pr.md' : reports.filter((p) => p.startsWith('visit-')).at(-1) || reports.at(-1) || null
    open.unfolded = new Set(first ? [first] : [])
    open.scrollTo = first
  }
  const html = 'reports\n' + reportsHtml(job, repo, files, live, texts)
  const doc = $('d-doc')
  if (html !== openText) {
    const top = doc.scrollTop
    openText = html
    doc.innerHTML = html.slice(8)
    doc.scrollTop = top
    tick()
  }
  for (const entry of doc.querySelectorAll('.rp-entry')) entry.open = open.unfolded.has(entry.dataset.file)
  const target = open.scrollTo && doc.querySelector(`.rp-entry[data-file="${CSS.escape(open.scrollTo)}"]`)
  if (target) {
    doc.scrollTop += target.getBoundingClientRect().top - doc.getBoundingClientRect().top - 12
    if (open.focusReport) target.querySelector('summary').focus({ preventScroll: true })
  }
  open.scrollTo = open.focusReport = null
}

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
        senders.length ? `${esc(senders.join(', '))} sent` : 'Sent'} the card back to ${esc(next.name)}.</p>` : ''}</section>`)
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
    <span>${run.status === 'running' ? 'Writing its report.' : 'Left no report.'}${run.log ? ` <button type="button" class="btn quiet" data-log="${esc(run.log)}" data-title="${esc(member)}">Log</button>` : ''}</span></div>`
  const facts = run ? `<div class="rp-facts">${isToolRun(run) ? `<span>${ownerMark('tool')}A tool, no model</span>`
      : `<span>${ownerMark(ownerOf(run))}<code>${esc((run.models || []).join(' → ') || 'the CLI\'s default model')}</code>${run.tool ? ' · ' + esc(run.tool) : ''}</span>`}${
      took != null ? `<span>took ${span(took)}</span>` : ''}<span>${esc(new Date(run.started).toLocaleString())}</span>${
      run.log ? `<button type="button" class="btn quiet apart" data-log="${esc(run.log)}" data-title="${esc(member)}">${actionIcon('details')}Log</button>` : ''}</div>` : ''
  const body = text === null ? `<p class="note">Could not read ${esc(f.path)}.</p>`
    : f.path === 'spec.md' ? specView(text, job)
    : `<div class="md">${markdown(text)}</div>`
  return `<details class="rp-entry" ${f.path === 'summary.md' ? 'open' : ''} data-file="${esc(f.path)}"><summary>${symbolHtml}${who}<span class="rp-side">${side}<span class="rp-chev">${svgLine('m9 18 6-6-6-6')}</span></span>
    <p>${headlineHtml(reportHeadline(text))}</p></summary><div class="rp-body">${facts}${body}</div></details>`
}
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
        return { files: parseDiff(body.patch || ''), truncated: body.truncated, url: body.url }
      })
      .catch(() => ({ files: [], error: 'Could not reach the dashboard.' })))
    const pending = diffs.get(key)
    pending.then((diff) => { if (diff.error) setTimeout(() => { if (diffs.get(key) === pending) diffs.delete(key) }, DIFF_RETRY_MS) })
  }
  return diffs.get(key)
}

// git's unified diff into files and hunks, each line with its old and new line number.
function parseDiff(patch) {
  const files = []
  let file = null, hunk = null, oldNo = 0, newNo = 0
  for (const line of patch.replace(/\r/g, '').split('\n')) {
    if (line.startsWith('diff --git ')) {
      const m = /^diff --git a\/(.*) b\/(.*)$/.exec(line)
      file = { from: m?.[1] ?? line.slice(11), to: m?.[2] ?? line.slice(11), status: 'M', add: 0, del: 0, hunks: [], binary: false }
      files.push(file); hunk = null
      continue
    }
    if (!file) continue
    const h = /^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@/.exec(line)
    if (h) { hunk = { head: line, lines: [] }; file.hunks.push(hunk); oldNo = Number(h[1]); newNo = Number(h[2]); continue }
    if (!hunk) {
      if (line.startsWith('new file mode')) file.status = 'A'
      else if (line.startsWith('deleted file mode')) file.status = 'D'
      else if (line.startsWith('rename from ')) { file.status = 'R'; file.from = line.slice(12) }
      else if (line.startsWith('rename to ')) file.to = line.slice(10)
      else if (line.startsWith('Binary files')) file.binary = true
      continue
    }
    if (line[0] === '+') { hunk.lines.push({ k: 'add', n: newNo++, t: line.slice(1) }); file.add++ }
    else if (line[0] === '-') { hunk.lines.push({ k: 'del', o: oldNo++, t: line.slice(1) }); file.del++ }
    else if (line[0] === ' ') hunk.lines.push({ k: 'ctx', o: oldNo++, n: newNo++, t: line.slice(1) })
  }
  return files
}

const FILE_STATUS = { A: 'added', M: 'modified', D: 'deleted', R: 'renamed' }
const LARGE_FILE = 600   // changed lines past which a file's diff starts folded
const filePath = (f) => f.status === 'D' ? f.from : f.to
function pathHtml(f) {
  const show = (p) => { const cut = p.lastIndexOf('/') + 1; return `${esc(p.slice(0, cut))}<b>${esc(p.slice(cut))}</b>` }
  return `<span class="fpath" title="${esc(f.status === 'R' ? `${f.from} → ${f.to}` : filePath(f))}">${f.status === 'R' ? `${show(f.from)} → ${show(f.to)}` : show(filePath(f))}</span>`
}
// Five blocks, green for added lines and red for removed, as git's --stat draws them.
function spark(f) {
  const total = f.add + f.del, add = total ? Math.round((f.add / total) * 5) : 0, del = total ? Math.min(5 - add, Math.round((f.del / total) * 5)) : 0
  return `<span class="spark" aria-hidden="true">${'<i class="a"></i>'.repeat(add)}${'<i class="d"></i>'.repeat(del)}${'<i></i>'.repeat(5 - add - del)}</span>`
}
const counts = (f) => `<span class="fnum">+${f.add} −${f.del}</span>`
const SIGN = { add: '+', del: '-', ctx: ' ' }
const numCell = (l, n, side) => `<td class="ln ${l.k}">${n==null?'':`<button type="button" data-review-line="${side} line ${n}" aria-label="Note on ${side} line ${n}">${n}</button>`}</td>`
document.addEventListener('click',event=>{
  const line = event.target.closest('[data-review-line]')
  if (!line) return
  const note = line.closest('.dfile').querySelector('[data-review-note]')
  note.value = (note.value + (note.value?' · ':'') + line.dataset.reviewLine + ' ').slice(0,note.maxLength)
  note.dispatchEvent(new Event('input',{bubbles:true}))
  note.focus()
})
function unifiedRows(h) {
  return `<tr class="hunk"><td colspan="3">${esc(h.head)}</td></tr>` + h.lines.map((l) =>
    `<tr>${numCell(l, l.o,'Old')}${numCell(l, l.n,'New')}<td class="c ${l.k}">${SIGN[l.k]}${esc(l.t)}</td></tr>`).join('')
}
// Side by side: each run of removed lines faces the run of added lines that replaces it.
function splitRows(h) {
  const side = (l, n, face='New') => l ? `${numCell(l, n, face)}<td class="c ${l.k}">${esc(l.t)}</td>` : '<td class="ln empty"></td><td class="c empty"></td>'
  let rows = `<tr class="hunk"><td colspan="4">${esc(h.head)}</td></tr>`
  for (let i = 0; i < h.lines.length;) {
    const l = h.lines[i]
    if (l.k === 'ctx') { rows += `<tr>${side(l, l.o,'Old')}${side(l, l.n)}</tr>`; i++; continue }
    const removed = [], added = []
    while (i < h.lines.length && h.lines[i].k === 'del') removed.push(h.lines[i++])
    while (i < h.lines.length && h.lines[i].k === 'add') added.push(h.lines[i++])
    for (let j = 0; j < Math.max(removed.length, added.length); j++) rows += `<tr>${side(removed[j], removed[j]?.o,'Old')}${side(added[j], added[j]?.n)}</tr>`
  }
  return rows
}
// The file list with each file's size of change, then every file's diff. scope keeps the ids of
// the drawer's copy and the review's copy apart.
// Notes stay in this tab, scoped to the job and revision. They never enter a report or approval.
const fileNotes = new Map()
const reviewKey = (repo,job) => JSON.stringify([repo.id,job.id,job.publishedHead,job.mergeCommit,job.workflow?.visit])
document.addEventListener('input',event=>{
  const row = event.target.closest('[data-review-file]')
  if (!row) return
  const key = row.dataset.reviewFile
  const note = row.querySelector('[data-review-note]').value
  const viewed = row.querySelector('[data-viewed]').checked
  if (note || viewed) fileNotes.set(key,{note,viewed})
  else fileNotes.delete(key)
})
function changesHtml(diff, scope, revision) {
  if (diff.error) return `<p class="note">${esc(diff.error)}</p>`
  if (!diff.files.length) return '<p class="note">This job changes no file.</p>'
  const add = diff.files.reduce((t, f) => t + f.add, 0), del = diff.files.reduce((t, f) => t + f.del, 0)
  const bar = `<div class="chg-bar"><span class="sum"><b>${diff.files.length}</b> ${diff.files.length === 1 ? 'file' : 'files'} changed · <b>+${add}</b> <b>−${del}</b></span>
    <span class="seg" role="group" aria-label="Diff layout">${[['unified', 'Unified'], ['split', 'Side by side']].map(([mode, label]) =>
      `<button data-diff-mode="${mode}" aria-pressed="${diffMode === mode}">${label}</button>`).join('')}</span></div>`
  const list = `<ul class="chg-files">${diff.files.map((f, i) => `<li><button data-jump="${scope}-f${i}"><span class="fst ${f.status}" title="${FILE_STATUS[f.status]}">${f.status}</span>${
    pathHtml(f)}${counts(f)}${spark(f)}</button></li>`).join('')}</ul>`
  const rows = diffMode === 'split' ? splitRows : unifiedRows
  const blocks = diff.files.map((f, i) => {
    const body = f.binary ? '<div class="dnote">Binary file: not shown.</div>'
      : !f.hunks.length ? `<div class="dnote">${f.status === 'R' ? 'Renamed, content unchanged.' : 'No change to the content.'}</div>`
      : `<div class="dwrap"><table class="diff ${diffMode}">${f.hunks.map(rows).join('')}</table></div>`
    const key = JSON.stringify([revision,filePath(f)])
    const saved = fileNotes.get(key)
    const notes = `<div class="file-review" data-review-file="${esc(key)}">
      <label><input type="checkbox" data-viewed ${saved?.viewed?'checked':''}> Viewed</label>
      <input type="text" data-review-note maxlength="1000" aria-label="Private note for ${esc(filePath(f))}" placeholder="Private note · this tab only" value="${esc(saved?.note || '')}"></div>`
    return `<details class="dfile" id="${scope}-f${i}" ${f.add + f.del > LARGE_FILE ? '' : 'open'}><summary><span class="fst ${f.status}" title="${FILE_STATUS[f.status]}">${f.status}</span>${
      pathHtml(f)}${counts(f)}</summary>${notes}${body}</details>`
  }).join('')
  return pullRequestLink(diff.url) + bar + list + blocks + (diff.truncated ? '<p class="note">The diff is longer than the dashboard shows; the rest is in the branch.</p>' : '')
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
    ? '<p class="note">This example is read-only. Choose Respond on another card in Jobs to try answering a question.</p>'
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

// ---- A job's journey ------------------------------------------------------------------------
// What a human did, and how a job ended, as the timeline's events say it: label, icon, tone, and
// whether the time before it was spent waiting for that human.
const MOMENTS = [
  [/^Waiting for a response:/, 'Needs you', 'human', 'warn', false],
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
    const at = ms(ev.at), moment = MOMENTS.find(([pattern]) => pattern.test(ev.text))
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
      note, recent, status: s.status,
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
    <div class="jread" id="j-read">Click a step for its summary, report and log. The time on each stretch is what it took to reach the next point.</div>`
}

// ---- The trace: when each step ran, on one time axis ---------------------------------------
let ganttDetails = []
const TICK_STEPS = [1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 14400].map((sec) => sec * 1000)
function ganttHtml(job, entry) {
  const bars = []
  for (const s of job.steps || [])
    bars.push({ label: s.step, start: ms(s.started), end: s.ended ? ms(s.ended) : null,
      icon:s.workspaceRun?.icon || (Object.hasOwn(ICON,s.step) ? s.step : 'reviewer'), model:(s.models || []).join(' → ') || s.tool,
      activity:s.workspaceRun?.stepName || s.step, status:s.status, visit:s.workspaceRun?.visit,
      kind: ['done', 'running'].includes(s.status) ? 'agent' : 'bad', text: stepLine(s) })
  const points = journey(job)
  for (const p of points) {
    if (p.activeWait) bars.push({ label:'waiting for you', start:p.start, end:null, kind:'wait', text:p.text })
    if (p.waited) bars.push({ label: p.human ? 'waiting for you' : 'stopped', start: p.start - p.waited, end: p.start, kind: 'wait', text: `${p.label} — ${p.text}` })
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
    text: `${clock(new Date(b.start).toISOString())} → ${b.end ? clock(new Date(b.end).toISOString()) : (b.kind === 'wait' ? 'waiting' : 'running')}, ${span((b.end ?? now()) - b.start)} — ${b.text}` }))
  const rows = bars.map((b, i) => {
    const width = `max(3px, ${(((b.end ?? now()) - b.start) / total * 100).toFixed(3)}%)`
    const palette = ['--accent','--t-task','--t-story','--good']
    const hue = [...b.label].reduce((n,c) => n + c.codePointAt(0), 0) % palette.length
    const tone = {agent:palette[hue],wait:'--warn',bad:'--stop'}[b.kind]
    const glyph = b.icon || (b.kind === 'wait' ? 'human' : 'job')
    const subtitle = b.model || (b.kind === 'wait' ? 'Waiting' : '')
    const state = b.status || (b.kind === 'wait' ? 'waiting' : b.kind === 'bad' ? 'failed' : b.end ? 'done' : 'running')
    const mark = state === 'done' ? '✓' : state === 'running' ? '●' : state === 'waiting' ? '◷' : '×'
    const evaluate = Evaluations.visitButton(entry, b.visit)
    return `<div class="g-row" style="--tone:var(${tone})" data-g="${i}" tabindex="0" role="${evaluate ? 'group' : 'img'}" aria-label="${esc(`${ganttDetails[i].title}: ${state}, ${ganttDetails[i].text}`)}">
      <span class="lbl"><i aria-hidden="true">${configuredIcon(glyph)}</i><span><b>${esc(b.label)}</b>${subtitle ? `<small title="${esc(subtitle)}">${esc(subtitle)}</small>` : ''}</span></span>
      <span class="g-track"><i class="g-bar ${b.kind} ${!b.end && b.kind !== 'wait' ? 'running' : ''}" style="left:${pct(b.start)};width:${width}"><span>${mark} ${esc(b.activity || b.label)}</span></i></span>
      <span class="dur">${b.end ? esc(span(b.end - b.start)) : since(new Date(b.start).toISOString())}${evaluate}</span></div>`
  }).join('')
  const legend = [['agent', 'agent or tool run'], ['bad', 'run that failed or was stopped'], ['wait', 'waiting for you, or stopped']]
    .filter(([kind]) => bars.some((b) => b.kind === kind))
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
    parts.push(`<p class="jread-note">${detail.status === 'running' ? 'Still running — no report written yet.' : 'No report written — open the log for details.'}</p>`)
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
    return `<li class="${eventTone(ev.text)}"><span class="d ${took === null ? 'none' : ''}" title="${took === null ? 'the first event' : 'time since the event before'}">${took === null ? 'start' : `+${span(took)}`}</span>
      <span class="dot">${configuredIcon(eventIcon(ev.text, repo))}</span>
      <div><div class="a-text">${esc(ev.text.replace(STOPPED_BY_OWNER, 'Stopped manually'))}</div><div class="a-meta">${esc(new Date(ev.at).toLocaleString())} · ${span(ms(ev.at) - ms(job.created))} in</div>${report}</div></li>`
  })
  return `${activity}${ganttHtml(job, {job, repo, live})}<h4 class="runs-h">Events</h4><ol class="tl">${rows.reverse().join('')}</ol>`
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
  const cost = s => usdOf(s) != null ? '$'+usdOf(s).toFixed(4)
    : s.estimatedCostUsd != null ? 'Est. $'+Number(s.estimatedCostUsd).toFixed(4)
    : s.costNote && !isToolRun(s) ? esc(s.costNote) : '—'
  const detail = (s,k,field) => detailKnown(s,k) ? n(s[field]) : '—'
  const rows = steps.map((s) => `<tr${stoppedByOwner(job, s) ? ' class="by-owner"' : ''}><td><span class="st ${esc(s.status)}"></span>${esc(s.step)}${
      stoppedByOwner(job, s) ? `<span class="run-stopped" title="You stopped this run">${icon('stopped')}Stopped manually</span>` : ''}${
      s.log ? `<button type="button" class="log-link" data-log="${esc(s.log)}" data-title="${esc(s.step)}">log</button>` : ''}</td>
    <td>${esc((s.models || []).join(', ') || (isToolRun(s) ? 'tool' : modelOf(s)))}${!isToolRun(s) && s.modelSource ? '<br><small>'+esc([s.tool,s.modelSource,s.requestedModel].filter(Boolean).join(' · '))+'</small>' : ''}</td>
    ${s.tokensReported ? `<td>${n(s.inputTokens)}</td><td>${n(s.outputTokens)}</td><td>${detail(s,'cacheRead','cacheReadTokens')} / ${detail(s,'cacheWrite','cacheWriteTokens')}</td><td>${detail(s,'reasoning','thinkingTokens')}</td><td>${esc(s.turns ?? '—')}</td>` : na(s)}
    <td>${cost(s)}</td><td>${time(s)}</td></tr>`).join('')
  const reported = steps.filter((s) => s.tokensReported)
  const sum = (k) => reported.reduce((t, s) => t + Number(s[k] || 0), 0)
  const usd = money(steps)
  const agents = steps.filter(s=>!isToolRun(s))
  const totalOf = (field,key) => reported.length && reported.every(s=>!key || detailKnown(s,key)) ? n(sum(field)) : '—'
  const totalMs = steps.reduce((t, s) => t + Number(s.durationMs || 0), 0)
  const total = `<tr class="total"><td>Total</td><td>${steps.length} runs</td><td>${totalOf('inputTokens')}</td><td>${totalOf('outputTokens')}</td>
    <td>${totalOf('cacheReadTokens', 'cacheRead')} / ${totalOf('cacheWriteTokens', 'cacheWrite')}</td><td>${totalOf('thinkingTokens', 'reasoning')}</td><td>${agents.length && agents.every(s=>s.turns!=null) ? agents.reduce((t,s)=>t+s.turns,0) : '—'}</td>
    <td>${usd === null ? '—' : `$${usd.toFixed(4)}`}</td><td>${steps.every(s=>s.durationMs!=null) ? Math.round(totalMs / 1000)+'s' : '—'}</td></tr>`
  const live = steps.filter((s) => s.status === 'running' && (s.recent || []).length)
  return `${waitBanner}${tiles(job, points)}${journeyHtml(job, points, width, files, repo)}<h4 class="runs-h">Every agent and tool run ${handbookHelp('metrics')}</h4><table class="runs"><thead><tr><th>Step</th><th>Model</th><th>In</th><th>Out</th><th>Cache read / write</th><th>Thinking</th><th>Turns</th><th>Cost</th><th>Time</th></tr></thead>
    <tbody>${rows}${total}</tbody></table>
    <p class="runs-note" data-spend>${esc(spendBreakdown(agents))}</p>
    <p class="runs-note">Tokens reported for ${reported.length} of ${agents.length} agent runs · Prices known for ${agents.filter(s=>usdOf(s)!=null).length} of ${agents.length}. Totals include available values only. Reasoning is included in output. Estimates are excluded. Open Context → Optimize for sources and tool coverage.</p>
    ${live.map((s) => `<div class="now-box"><h4>${esc(s.step)} — now</h4><ol>${s.recent.map((r) => `<li>${esc(r)}</li>`).join('')}</ol></div>`).join('')}`
}

// ---- Events --------------------------------------------------------------------------------
const previewImage = /^!\[([^\]\r\n]{1,140})\]\(previews\/([a-zA-Z0-9][a-zA-Z0-9_.-]{0,120}\.png)\)[ \t]*\r?$/gm
function questionHtml(note, repo, job) {
  // Promote a decision the author explicitly marked. Other questions keep their original order.
  const heading = /^(?:#{1,6}\s+Decision needed\b|\*\*Decision needed[.:]?\*\*)/im.exec(note)
  const format = text => {
    const paragraph = value => markdown(value, true, {question:true})
    let html = '', start = 0
    // Resolve only card-local screenshots. Never fetch an agent-supplied URL.
    for (const match of text.matchAll(previewImage)) {
      const url = esc('/api/card-preview?' + new URLSearchParams({repo, job, file:match[2]}))
      const caption = esc(match[1])
      html += paragraph(text.slice(start, match.index))
        + '<figure class="card-preview"><a href="'+url+'" target="_blank" rel="noopener"><img src="'+url+'" alt="'+caption+'"></a><figcaption>'+caption+'</figcaption></figure>'
      start = match.index + match[0].length
    }
    return html + paragraph(text.slice(start))
  }
  if (!heading || !heading.index) return format(note)
  return format(note.slice(heading.index)) + '<details><summary>Background and evidence</summary>' +
    format(note.slice(0, heading.index)) + '</details>'
}
let replyTarget = null, replySending = false, replyAsking = false, consultants = new Map(), consulting = null, replySent = null
// The answer form is one node, moved under the open question of the Conversation tab each time it is drawn,
// so what the owner is writing survives every redraw. R finds its parts also while it is not on the page.
const replyForm = $('reply-home').content.firstElementChild
const R = id => replyForm.querySelector('#' + id)
const replyShown = () => !!replyTarget && replyForm.isConnected
// What the server is told about the question: the form keeps the card's title and actions for itself.
const replyRequest = ({title, actions, interruption, ...target}) => target
// How each answer action looks and what it tells the owner. Advice has its own part of the form.
const REPLY_ACTIONS = {
  answer: {icon: 'send', tone: ' primary', hint: 'Sends your answer. The card continues.'},
  rework: {icon: 'rework', tone: '', hint: 'Sends your text as feedback and returns the card to be reworked.'},
  resume: {icon: 'resume', tone: ' primary', hint: 'Runs the interrupted step again. Members that already delivered are not run again.'},
  instructions: {icon: 'edit', tone: '', hint: 'Runs the interrupted step again with what you wrote.'},
  discard: {icon: 'rework', tone: '', hint: 'Resets uncommitted files in the runner worktree and retries the step from a clean branch.'},
  cancel: {icon: 'cancel', tone: ' danger apart', hint: 'Closes the card for good without merging.'},
}
const MISSING_TEXT = {answer: 'Write your answer first.', rework: 'Write what should change first.', instructions: 'Write the new instructions first.'}
// A card the owner can answer, resume or cancel from its Conversation tab.
const answerable = (job, repo, live) => !!decisionLabel(job, repo, live) && !stopOnly(job)
// The answer buttons open the card on its Conversation tab, at the question, ready to write.
function openReply(repoId, jobId, button) {
  const repo = data.repos.find(r => r.id === repoId)
  const entry = repo?.jobs.find(entry => entry.job.id === jobId)
  if (!entry || !answerable(entry.job, repo, entry.live)) return false
  if (open && open.repo === repoId && open.job === jobId) {
    open.tab = 'conversation'; open.focusReply = true; openText = null
    refreshDrawer()
  } else openDrawer(repoId, jobId, button, null, 'conversation', true)
  return true
}
// The latest run for an interrupted or failed step, so its log and status can guide recovery.
function interruptedRunFor(job, visit) {
  const steps = [...(job.steps || [])].reverse()
  return steps.find(s => s.log && s.workspaceRun?.visit === visit && s.status !== 'done')
    || steps.find(s => s.log && s.status !== 'done')
    || steps.find(s => s.log)
    || null
}
// Suggested recovery instructions for an interrupted or failed card. Each button fills the reply box
// so the owner can review or edit before resuming.
function recoverySuggestions(job) {
  const run = interruptedRunFor(job, job.workflow?.visit)
  const list = []
  if (run?.access !== 'read-only') {
    list.push({
      label: 'Continue from worktree',
      hint: 'Fill instructions to inspect existing uncommitted changes and finish the step.',
      text: 'Continue from the unfinished changes already in the worktree. Run `git status` and `git diff` first, finish what remains, and deliver the report.',
    })
  }
  if (run?.status === 'timeout' || run?.status === 'stalled') {
    list.push({
      label: 'Diagnose slow command',
      hint: 'Fill instructions to find why the previous command was slow or stalled before retrying it.',
      text: 'Before running the slow command again, diagnose why it took so long or stalled, narrow or fix the cause, and verify with a focused run.',
    })
  } else if (run?.status === 'looping') {
    list.push({
      label: 'Try another approach',
      hint: 'Fill instructions to break out of the repeated call and try a different approach.',
      text: 'Stop repeating the same call. Inspect the root cause and try a different approach from the current state.',
    })
  } else {
    list.push({
      label: 'Diagnose and fix',
      hint: 'Fill instructions to inspect the error from the previous run and fix the root cause.',
      text: 'Inspect what failed in the previous run, fix the root cause, and deliver the report.',
    })
  }
  list.push({
    label: 'Summarize & ask me',
    hint: 'Fill instructions to pause with ASK and report what is blocking progress.',
    text: 'Do not retry the slow or failing command yet. Summarize what is done, what is blocking progress and the options, then return ASK.',
  })
  return list
}
function interruptedNoteHtml(job, run) {
  let note = job.note || ''
  // When the log button is shown right below, drop the unclickable local filesystem path tail.
  if (run?.log && note) note = note.replace(/(?:,\s*or\s+see|;\s*see|\.\s*See)\s+\S+\.log\s*$/i, '.').replace(/\.\.$/, '.')
  const text = note ? `<div class="md">${markdown(note, true)}</div>` : '<p>The run stopped before the step finished.</p>'
  const actions = run?.log
    ? `<div class="cv-card-actions"><button type="button" class="btn cv-log-btn" data-log="${esc(run.log)}" data-title="${esc(run.step)}">${actionIcon('details')}Open log</button></div>`
    : ''
  const recent = run?.recent?.length
    ? `<details class="cv-recent"><summary>Recent activity (${run.recent.length})</summary><ol>${run.recent.map(r => `<li>${esc(r)}</li>`).join('')}</ol></details>`
    : ''
  return text + actions + recent
}
// Point the form at the question the card waits with now. What the owner wrote stays as long as it
// is the same question; a new question starts with an empty form.
function setUpReply(repo, job) {
  const interrupted = job.stage !== 'needs-human'
  const target = {workspace:repo.id, job:job.id, visit:job.workflow.visit}
  if (interrupted) target.interruptedAt = job.updated
  // interruptedAt guards the write on the server. An update to the same failed attempt
  // changes that token without changing what the owner is writing instructions for.
  const interruption = interrupted && JSON.stringify([job.stage, job.failedAt, job.note, job.steps?.length, job.steps?.at(-1)?.started])
  const same = replyTarget && replyTarget.workspace === repo.id && replyTarget.job === job.id
    && replyTarget.visit === target.visit && replyTarget.interruption === interruption
  if (same && interrupted) replyTarget.interruptedAt = job.updated
  const repositoryQuestion = !!job.awaitingRepositoryAt && !interrupted
  const repositories = repositoryQuestion ? repo.repositories || [] : null
  // Label the two choices on a visual approval explicitly. Ordinary questions still take an answer.
  const previewDecision = !interrupted && !repositoryQuestion && job.actions.some(a => a.id === 'rework')
    && !!job.note?.match(previewImage)
  const actions = JSON.stringify([job.actions, repositories, previewDecision])
  const copy = R('reply-notes')
  const revision = reviewKey(repo,job)
  const comments = []
  for (const [key,{note}] of fileNotes) {
    const [scope,path] = JSON.parse(key)
    if (scope===revision && note.trim()) comments.push(path+' — '+note.trim())
  }
  copy.hidden = !comments.length || !!repositories || !job.actions.some(a=>a.id in MISSING_TEXT)
  copy.onclick = ()=>{
    const field = R('reply-text')
    const next = [field.value,...comments].filter(Boolean).join('\n')
    if (next.length>field.maxLength) { R('reply-error').textContent = 'Shorten your answer or notes first.'; return }
    field.value = next
    field.focus()
  }
  if (same && replyTarget.actions === actions) return
  if (!same) {
    const textField = R('reply-text'), fieldLabel = replyForm.querySelector('label[for="reply-text"]')
    textField.hidden = fieldLabel.hidden = !!repositories || !job.actions.some(a => a.id in MISSING_TEXT)
    textField.value = ''
    textField.removeAttribute('aria-invalid')
    textField.placeholder = interrupted ? 'What the agent should do differently. Leave empty to resume as it was.' : 'Write your answer, or what should change…'
    fieldLabel.textContent = interrupted ? 'New instructions' : previewDecision ? 'Your feedback' : 'Your answer'
    if (previewDecision) textField.placeholder = 'Confirm the proposal or describe what should change…'
    const suggestionsBox = R('reply-suggestions')
    const showSuggestions = interrupted && !textField.hidden && job.actions.some(a => a.id === 'instructions')
    suggestionsBox.hidden = !showSuggestions
    if (showSuggestions) {
      const items = recoverySuggestions(job)
      suggestionsBox.innerHTML = `<span class="reply-suggestions-label">Suggestions</span>`
        + items.map(s => `<button type="button" class="btn" data-suggest="${esc(s.text)}" title="${esc(s.hint)}">${esc(s.label)}</button>`).join('')
    } else suggestionsBox.replaceChildren()
    R('reply-keep').hidden = repositoryQuestion || interrupted || textField.hidden
    R('reply-remember').checked = false
    R('reply-error').textContent = R('reply-ask-error').textContent = ''
    adviceKey = null
    replySending = replyAsking = false
    R('reply-advice').innerHTML = ''
    loadConsultants(repo.id, job.actions.some(a => a.id === 'consult'))
    replyTarget = {...target, title: job.title, actions, interruption}
    FactoryRunners.offer(repo, job, replyTarget)
  } else replyTarget.actions = actions
  const picker = R('reply-repo'), previous = same ? picker.value : ''
  R('reply-repo-label').hidden = !repositories?.length
  if (repositories?.length) {
    picker.replaceChildren(new Option('Choose a repository…', ''), ...repositories.map(r => new Option(r.name, r.identity)))
    picker.value = repositories.some(r => r.identity === previous) ? previous : ''
  }
  const row = R('reply-actions')
  row.replaceChildren()
  const showDiscard = interrupted && (job.recovery || /unfinished work|worktree/i.test(job.note || '')) && job.actions.some(a => a.id === 'resume')
  for (const action of job.actions) {
    if (action.id === 'cancel' && showDiscard) {
      const look = REPLY_ACTIONS.discard
      const discard = document.createElement('button')
      discard.type = 'submit'; discard.value = 'discard'; discard.className = 'btn' + look.tone; discard.title = look.hint
      discard.innerHTML = buttonLabel(look.icon, 'Discard unfinished work & retry')
      row.append(discard)
    }
    const look = REPLY_ACTIONS[action.id]
    if (!look) continue
    const choice = document.createElement('button')
    choice.type = 'submit'; choice.value = action.id; choice.className = 'btn' + look.tone; choice.title = look.hint
    if (action.id === 'answer' && repositories && !repositories.length) {
      choice.type = 'button'
      choice.dataset.repoAdd = repo.teamId
      choice.dataset.name = repo.teamName
      choice.innerHTML = buttonLabel('plus', 'Add repository')
      choice.title = 'Add a repository to this workspace, then choose it for the card.'
      choice.onclick = () => openRepositoryDialog(choice, pollLoop)
    } else if (action.id === 'answer' && previewDecision) {
      choice.innerHTML = buttonLabel('save', 'Approve')
      choice.title = 'Accept this proposal and continue with your feedback.'
    } else choice.innerHTML = buttonLabel(look.icon, action.label)
    row.append(choice)
  }
  lockReply()
}
// No action in the form can be taken twice, or while an agent is being asked.
function lockReply() {
  const locked = replySending || replyAsking
  R('runner-choice').disabled = locked
  for (const choice of R('reply-actions').children) choice.disabled = locked
  R('reply-consult').disabled = locked || !R('reply-agent').value
  if (replyAsking) R('reply-consult').setAttribute('aria-busy', 'true')
  else R('reply-consult').removeAttribute('aria-busy')
}
// The experts in the experts/ folder, for a second opinion before the human answers.
async function loadConsultants(board, offered) {
  const ask = R('reply-ask'), select = R('reply-agent')
  ask.hidden = true
  ask.open = false
  consultants = new Map()
  select.replaceChildren(new Option('Choose an expert…', '', true, true))
  select.options[0].disabled = true
  R('reply-agent-about').textContent = ''
  lockReply()
  if (!offered || DEMO_MODE) return
  try {
    const res = await fetch('/guide/map?' + new URLSearchParams({id: board, view: 'structure'}))
    const experts = res.ok ? (await res.json()).experts || [] : []
    if (replyTarget?.workspace !== board || !experts.length) return
    for (const expert of experts) {
      const info = {id: expert.id, name: expert.title || expert.name || expert.id, description: expert.description || ''}
      consultants.set(expert.id, info)
      if (expert.name && !consultants.has(expert.name)) consultants.set(expert.name, info)
      select.add(new Option(info.name, expert.id))
    }
    ask.hidden = false
  } catch { /* the question can still be answered without advice */ }
}
const consultantName = id => consultants.get(id)?.name || id
R('reply-agent').onchange = () => {
  R('reply-agent-about').textContent = consultants.get(R('reply-agent').value)?.description || ''
  lockReply()
}
R('reply-consult').onclick = async () => {
  const target = replyTarget, agent = R('reply-agent').value
  if (!target || !agent || replySending || replyAsking) return
  R('reply-ask-error').textContent = ''
  // The runner needs a moment to start the agent: show at once that it was asked, until the board
  // shows the run, the advice or the end of the attempt.
  const seen = data.repos.find(r => r.id === target.workspace)?.jobs.find(e => e.job.id === target.job)?.job.updated
  consulting = {job: target.job, agent, since: seen}
  refreshAdvice()
  try {
    const res = await fetch('/api/workspace/answer', {method: 'POST',
      headers: {'Content-Type':'application/json', 'X-Kugg-Dashboard':'workspace'},
      body: JSON.stringify({...replyRequest(target), answer: '', rework: false, consult: agent})})
    if (!res.ok) throw new Error(await res.text())
    pollLoop()
  } catch (err) {
    consulting = null
    R('reply-ask-error').textContent = err.message
    refreshAdvice()
  }
}
// Advice arrives as consult-<visit>-<agent>.md in the job folder while the dialog is open.
let adviceKey = null
// Why the last request for advice on this question gave none: the runner logs it on the card. Older
// attempts are left out once the card is asked again, and so is anything from before it began to wait.
function consultFailures(job) {
  const failures = []
  for (const event of [...(job.events || [])].reverse()) {
    if (event.text.startsWith('Waiting for a response') || / for advice$/.test(event.text) && event.text.startsWith('Asked ')) break
    if (event.text.startsWith('No advice from ')) failures.unshift(event.text)
  }
  return failures
}
async function refreshAdvice() {
  if (!replyShown()) return
  const target = replyTarget, prefix = `consult-${target.visit}-`
  const entry = data.repos.find(r => r.id === target.workspace)?.jobs.find(e => e.job.id === target.job)
  if (!entry) return
  const files = (entry.files || []).map(f => f.path).filter(path => path.startsWith(prefix))
  const running = Object.keys(entry.job.running || {}).filter(name => name.startsWith('consult-')).map(name => name.slice(8))
  // Any change to the card after the ask means the runner took it: from then on the board says what runs.
  if (consulting && (consulting.job !== target.job || running.includes(consulting.agent) || entry.job.updated !== consulting.since)) consulting = null
  const asking = consulting ? [consulting.agent] : running
  replyAsking = asking.length > 0
  lockReply()
  const failures = asking.length ? [] : consultFailures(entry.job)
  const key = JSON.stringify([files, asking, running, failures, entry.job.updated])
  if (key === adviceKey) return
  adviceKey = key
  const advice = await Promise.all(files.map(async path => ({agent: path.slice(prefix.length, -3), text: await readJobFile(target.workspace, target.job, path)})))
  if (replyTarget !== target) return
  const stop = agent => running.includes(agent)
    ? `<button type="button" class="btn" data-stop data-repo="${esc(target.workspace)}" data-job="${esc(target.job)}">${buttonLabel('stop', 'Stop asking')}</button>` : ''
  R('reply-advice').innerHTML = failures.map(text => `<p class="ask-failed" role="alert">${esc(text)}</p>`).join('')
    + asking.map(agent => `<p class="asking"><span class="spin" aria-hidden="true"></span><span>Asking <b>${esc(consultantName(agent))}</b>. This takes a few minutes.
      You can close this window: the advice is saved on the card and shown here when you open it again.</span>${stop(agent)}</p>`).join('')
    + advice.filter(a => a.text).map(a => `<details open><summary>Advice from ${esc(consultantName(a.agent))}</summary><div class="md">${markdown(a.text, true)}</div>${
      section(a.text, 'Draft answer') ? `<button type="button" class="btn primary" data-draft="${esc(a.agent)}">${buttonLabel('edit', 'Use as draft answer')}</button>` : ''}</details>`).join('')
  // What was asked shows even where no agent can be chosen to ask again.
  if (R('reply-advice').childElementCount) {
    R('reply-ask').hidden = false
    R('reply-ask').open = true
  }
  for (const button of R('reply-advice').querySelectorAll('[data-draft]')) button.onclick = () => {
    const field = R('reply-text'), draft = section(advice.find(a => a.agent === button.dataset.draft).text, 'Draft answer')
    // What the owner already wrote is theirs: the draft goes below it.
    field.value = field.value.trim() ? field.value.trimEnd() + '\n\n' + draft : draft
    field.removeAttribute('aria-invalid')
    R('reply-error').textContent = ''
    field.scrollIntoView({block: 'center'})
    field.focus()
  }
}
R('reply-text').oninput = () => {
  R('reply-text').removeAttribute('aria-invalid')
  R('reply-error').textContent = ''
}
replyForm.onsubmit = async (event) => {
  event.preventDefault()
  const choice = event.submitter, action = choice?.value, field = R('reply-repo-label').hidden ? R('reply-text') : R('reply-repo'), answer = field.value.trim(), error = R('reply-error')
  if (!replyTarget || !action || replySending || replyAsking) return
  error.textContent = ''
  const selectedRunner = R('reply-runner').hidden ? '' : R('runner-choice').value
  if (action === 'discard' && selectedRunner) {
    error.textContent = 'Discard clears unfinished work and any saved recovery point. Choose Automatic or resume without discarding changes.'
    return
  }
  const runner = (action === 'resume' || action === 'instructions') && selectedRunner || undefined
  if (action === 'resume' && answer) {
    error.textContent = 'You wrote instructions. Choose Resume with instructions to send them, or empty the box to resume as it was.'
    return
  }
  if (action in MISSING_TEXT && !answer) {
    error.textContent = field === R('reply-repo') ? 'Choose a repository first.' : MISSING_TEXT[action]
    field.setAttribute('aria-invalid', 'true')
    field.focus()
    return
  }
  const target = replyTarget, interruptedAt = target.interruptedAt
  if (runner && (!await confirmAction({title: 'Resume on this runner?', icon: 'resume', tone: 'primary',
    yes: 'Resume', no: 'Cancel', html: '<p><b>' + esc(R('runner-choice').selectedOptions[0].textContent) + '</b></p><p>'
      + esc(R('runner-note').textContent) + '</p><p>If this runner goes offline before starting, stop the run to choose again.</p>'}) || target !== replyTarget)) return
  if (action === 'cancel' && !await confirmAction({title: 'Cancel this card?', icon: 'cancel', yes: 'Yes, cancel the card', no: 'No, keep it',
    html: `<p><b>#${esc(target.job.split('-')[0])} · ${esc(target.title)}</b></p>
      <ul><li>The card is closed for good and cannot be resumed.</li><li>Nothing is merged. Kugg may remove the worktree and a remote branch marked as disposable.</li>${
      answer ? '<li>The text you wrote is not sent.</li>' : ''}</ul>`})) return
  if (action === 'discard' && !await confirmAction({title: 'Discard unfinished work and retry?', icon: 'rework', yes: 'Yes, discard & retry', no: 'No, keep files',
    html: `<p><b>#${esc(target.job.split('-')[0])} · ${esc(target.title)}</b></p>
      <ul><li>Uncommitted changes and untracked files in the runner worktree are removed. A saved recovery point will also be deleted.</li><li>Already committed work on the card branch stays intact, and the step starts clean.</li>${
      answer ? '<li>Your instructions will be sent with the retry.</li>' : ''}</ul>`})) return
  if (target !== replyTarget || target.interruptedAt !== interruptedAt) return
  replySending = true
  lockReply()
  try {
    await once(choice, async () => {
      const res = await fetch('/api/workspace/answer', {method: 'POST',
        headers: {'Content-Type':'application/json', 'X-Kugg-Dashboard':'workspace'},
        body: JSON.stringify({...replyRequest(target), runner, answer, cancel: action === 'cancel', rework: action === 'rework', discardUnfinishedWork: action === 'discard', remember: R('reply-remember').checked})})
      if (!res.ok) throw new Error(await res.text())
    })
    // Until the runner takes the answer, the question says it was sent instead of offering the form again.
    const entry = data.repos.find(r => r.id === target.workspace)?.jobs.find(e => e.job.id === target.job)
    replySent = {job: target.job, visit: target.visit, updated: entry?.job.updated}
    replyTarget = null
    replyForm.remove()
    openText = null
    if (open) refreshDrawer()
    pollLoop()
  } catch (err) {
    error.textContent = err.message
  } finally {
    replySending = false
    lockReply()
  }
}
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
  return `<div class="md cv-clamp">${html}</div><button type="button" class="btn quiet cv-more" data-more="${esc(key)}">Show all</button>`
}
const cvTime = at => `<time datetime="${esc(new Date(at).toISOString())}" title="${esc(new Date(at).toLocaleString())}">${esc((dayLabel(new Date(at)) === 'Today' ? '' : dayLabel(new Date(at)) + ' ') + clock(at))}</time>`
async function cardDetailsHtml(repo, job, files) {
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
  if (!sent) replySent = null
  const asking = job.stage === 'needs-human' && !!job.note
  if (asking) at(visit)
  // A visit asks once, unless a limit stops the card right after an answer: that question is drawn on its own.
  const askedAgain = asking && !!visits.get(visit).response
  const read = file => file ? reportText(repo.id, job.id, file) : null
  const texts = new Map(await Promise.all([...visits.values()].flatMap(v => [v.question, v.response, v.instructions, ...v.advice.map(a => a.file)])
    .filter(Boolean).map(async f => [f.path, await read(f)])))
  const time = file => file?.written ? ms(file.written) : null
  const waitingSince = () => ms([...(job.events || [])].reverse().find(ev => ev.text.startsWith('Waiting for a response'))?.at || job.updated)
  const slot = form && !sent ? '<div class="cv-slot" data-reply-slot></div>'
    : sent ? `<div class="cv-slot"><p class="cv-sent" role="status"><span class="spin" aria-hidden="true"></span>Sent. The card continues when its runner takes the answer.</p></div>` : ''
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
    const name = step?.name || `Visit ${v.visit}`
    const current = v.visit === visit && asking && !v.response
    if (v.instructions) {
      const text = texts.get(v.instructions.path) ?? '', when = time(v.instructions) ?? ms(job.updated)
      const known = path.find(p => p.number === v.visit), tone = known ? REPORT_TONES[known.tone] : ''
      posts.push({at: when, html: `<section class="cv-post"><div class="cv-reply mine"><div class="cv-stack"><div class="cv-bubble">${cvText(`i-${v.visit}`, markdown(text, true), text.length > 600)}</div><div class="cv-who"><b>You</b><span>resumed ${esc(name)} with instructions</span>${cvTime(when)}</div></div><span class="cv-avatar you">${icon('human')}</span></div></section>`})
    }
    if (!(v.question || v.response || current)) continue
    const question = current ? job.note : texts.get(v.question?.path)
    const when = time(v.question) ?? (current ? waitingSince() : time(v.response) ?? ms(job.created))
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
      if (moved) after = `<p class="rp-back moved cv-event">${configuredIcon(eventIcon(moved.text, repo))}<span>${movedText(moved.text, repo)} · ${esc(clock(moved.at))}</span></p>`
    }
    // A question nobody answered ends where the card ended.
    const ended = !v.response && !current ? movedAfter(job, -1, when) : null
    if (ended?.text.startsWith('Cancelled')) after = `<p class="rp-back moved cv-event">${actionIcon('cancel')}<span>Card cancelled · ${esc(clock(ended.at))}</span></p>`
    const body = question ? asked(`q-${v.visit}`, question, !current)
      : '<p class="note">This question was asked before the dashboard kept questions. The step\'s reports are in the Reports tab.</p>'
    const tone = current ? 'ask' : v.response ? 'ok' : ''
    posts.push({at: when, html: visitHtml(tone, `${who(v.visit, name)}asked · visit ${v.visit} · ${cvTime(when)}</small>`,
      current ? TONE_WORDS.ask : v.response ? 'answered' : ended?.text.startsWith('Cancelled') ? 'cancelled' : 'not answered',
      `<div class="cv-card${current ? ' open' : ''}">${body}</div>`, (current ? slot : '') + replies.join('') + after)})
  }
  // An unclaimed, interrupted or failed card waits for an action: the form sits under its status.
  if (((form || job.stage === 'failed') && job.stage !== 'needs-human') || askedAgain) {
    const step = {id: job.workflow.pausedAt || job.stage, name: job.workflow.stepName || job.workflow.pausedAt || job.stage}
    const when = askedAgain ? waitingSince() : ms(job.updated)
    const waitingCli = awaitingCli(job)
    const what = askedAgain ? 'asked' : waitingCli ? 'waits for a CLI' : job.stage === 'failed' ? 'failed' : 'stopped'
    const body = askedAgain ? asked('again', job.note, false)
      : waitingCli
        ? `<p>Paste this command into your MCP client to start the card. Use a matching checkout to supply a missing repository, or choose one when asked.</p><pre class="cli-cmd"><code>${esc(takeoverCommand(repo.id, job.id))}</code></pre><div class="cli-cmd-actions">${copyCliButton(repo.id, job.id, true)}</div>`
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
$('repo').onchange = (e) => { boardFocus = null; selectedRepo = e.target.value; selectedWorkspace = ''; lastBoard = null; lastFeed = ''; entering = true; render() }
$('card-repo').onchange = e => { boardFocus = null; selectedCardRepo = e.target.value; lastBoard = null; lastFeed = ''; entering = true; render() }
$('workspace').onchange = e => { boardFocus = null; selectedWorkspace = e.target.value; lastBoard = null; lastFeed = ''; entering = true; render() }
$('new-card').innerHTML = buttonLabel('plus', 'New card')
R('reply-consult').innerHTML = buttonLabel('advice', 'Get advice')
$('new-card').onclick = () => newCardFrom(visibleSources().find(r => r.workspaceId && r.workspaceId === selectedWorkspace && takesDashboardCards(r))?.id)
// Stop a running card from its own button. The owner sees which agents stop and what happens to
// the card before anything is stopped.
async function stopCard(button) {
  const repo = data.repos.find(r => r.id === button.dataset.repo)
  const job = repo?.jobs.find(entry => entry.job.id === button.dataset.job)?.job
  const key = button.dataset.repo + '/' + button.dataset.job
  if (!job || button.getAttribute('aria-busy') === 'true') return
  const runs = (job.steps || []).filter(s => s.status === 'running')
  const members = runs.length
    ? runs.map(s => `<li><b>${esc(s.step)}</b>${s.models?.length ? ` · ${esc(s.models[0])}` : ''}, running for ${esc(ago(s.started))}</li>`)
    : Object.entries(job.running || {}).map(([name, started]) => `<li><b>${esc(name)}</b>, running for ${esc(ago(started))}</li>`)
  const where = job.workflow?.stepName || job.stage
  if (!await confirmAction({title: 'Stop this run?', icon: 'stop', yes: 'Yes, stop the run', no: 'No, keep it running',
    html: `<p><b>#${esc(job.id.split('-')[0])} · ${esc(job.title)}</b></p>
      <p>${members.length ? 'Stopped at once:' : `Whatever runs in ${esc(where)} is stopped at once.`}</p>${members.length ? `<ul>${members.join('')}</ul>` : ''}
      <ul><li>What an agent was in the middle of is lost. Reports and commits it already made stay.</li>
      <li>The card stays in <b>${esc(where)}</b>, marked as interrupted. Nothing has to be started again from the beginning.</li>
      <li>Afterwards you choose: <b>Resume</b>, <b>Resume with instructions</b> or <b>Cancel card</b>.</li></ul>`})) return
  stopping.set(key, now())
  const label = button.querySelector('span')
  button.setAttribute('aria-busy', 'true')
  button.disabled = true
  label.textContent = 'Stopping…'
  try {
    const request = releaseAt => fetch('/api/workspace/answer', {method: 'POST',
      headers: {'Content-Type':'application/json', 'X-Kugg-Dashboard':'workspace'},
      body: JSON.stringify({workspace: repo.id, job: job.id, visit: job.workflow.visit, answer: '', rework: false, stop: true, releaseAt})})
    const res = await request()
    if (!res.ok) {
      const reason = await res.text()
      if (res.status !== 409 || !reason.includes('Release card requires confirmation')) throw new Error(reason)
      if (!await confirmAction({title: 'Release card?', icon: 'stop', yes: 'Release card', no: 'Keep ownership',
        html: '<p>Storage may be shared. Only release this card if you have checked that the other machine stopped running it. Otherwise two runners could change the same work.</p>'})) {
        stopping.delete(key)
        button.removeAttribute('aria-busy')
        button.disabled = false
        label.textContent = 'Stop run'
        return
      }
      const released = await request(job.updated)
      if (!released.ok) throw new Error(await released.text())
    }
    pollLoop()
  } catch (err) {
    stopping.delete(key)
    button.removeAttribute('aria-busy')
    button.disabled = false
    button.title = err.message
    label.textContent = 'Could not stop. Try again'
  }
}
document.addEventListener('click', async (e) => {
  if (e.target.closest('[data-delete-card]') && open) {
    const entry = findOpen()
    if (!entry) return
    const {repo, job} = entry
    const removed = await confirmRemoval({
      noun:'card', name:job.id, detail:repo.workspaceName + ' · ' + job.title,
      effect:'Kugg will archive this card and its history. Its files, Git branch and worktree stay on disk.',
      path:'/api/workspace/delete-card', body:{workspace:repo.id, job:job.id, updated:job.updated}
    })
    if (removed) {
      closeDrawer()
      if (boardFocus?.repo === repo.id && boardFocus.job === job.id) clearBoardFilter()
      await pollLoop()
    }
    return
  }
  const actions = e.target.closest('.c-actions')
  if (actions) return BoardControls.show(actions.closest('.card'), actions)
  const stop = e.target.closest('[data-stop]')
  if (stop) { e.stopPropagation(); return stopCard(stop) }
  const fold = e.target.closest('[data-fold]')
  if (fold) {
    const top = fold.getBoundingClientRect().top
    if (!closedBoards.delete(fold.dataset.fold)) {
      closedBoards.add(fold.dataset.fold)
      openPurposes.delete(fold.dataset.fold)
    }
    localStorage.setItem('factory.boards.closed', JSON.stringify([...closedBoards]))
    render()
    // Keep the summary under the pointer when folding a long board from its sticky heading.
    if (fold.isConnected) $('board').scrollTop += fold.getBoundingClientRect().top - top
    return
  }
  const purpose = e.target.closest('[data-purpose]')
  if (purpose) {
    // What the board is for, under its name: shown and hidden by the i beside it.
    const show = !openPurposes.delete(purpose.dataset.purpose)
    if (show) openPurposes.add(purpose.dataset.purpose)
    render()
    if (show) purpose.closest('.board-row').querySelector('.board-row-purpose')?.scrollIntoView({block:'nearest'})
    return
  }
  const resumeHere = e.target.closest('[data-resume-here]')
  if (resumeHere) { e.stopPropagation(); FactoryRunners.showCommand(resumeHere); return }
  const copyCli = e.target.closest('[data-copy-cli]')
  if (copyCli) { e.stopPropagation(); once(copyCli, () => copyToClipboard(takeoverCommand(copyCli.dataset.repo, copyCli.dataset.job), copyCli)); return }
  const reply = e.target.closest('[data-reply]')
  if (reply) return openReply(reply.dataset.repo, reply.dataset.job, reply)
  const suggest = e.target.closest('[data-suggest]')
  if (suggest) {
    const field = R('reply-text')
    field.value = suggest.dataset.suggest
    field.removeAttribute('aria-invalid')
    R('reply-error').textContent = ''
    field.focus()
    field.setSelectionRange(field.value.length, field.value.length)
    return
  }
  const jpt = e.target.closest('.jpt')
  if (jpt) return toggleJourneyPin(jpt)
  const log = e.target.closest('[data-log]')
  if (log && open) return openRunLog(log, open.repo, open.job, log.dataset.log, log.dataset.title)
  if (e.target.closest('[data-review-close]')) return closeReview()
  const review = e.target.closest('[data-review][data-repo][data-job]')
  if (review) { e.stopPropagation(); return openReview(review.dataset.repo, review.dataset.job, review) }
  const jump = e.target.closest('[data-jump]')
  if (jump) { const target = document.getElementById(jump.dataset.jump); if (target) { target.open = true; target.scrollIntoView({ block: 'start' }) } return }
  const mode = e.target.closest('[data-diff-mode]')
  if (mode) {
    diffMode = mode.dataset.diffMode; localStorage.setItem('factory.diff', diffMode)
    if (reviewing) { reviewing.drawn = null; renderReview() }
    if (open?.tab === 'changes') { openText = null; refreshDrawer() }
    return
  }
  const feed = e.target.closest('[data-feed]')
  if (feed) { feedFilter = feed.dataset.feed; localStorage.setItem('factory.feed', feedFilter); lastFeed = ''; renderFeed(visible()); return }
  // On the board a card picked by a click keeps its colour and every other card turns grey; a click on
  // the board around the cards shows them all again, as Escape does.
  if (boardFocus && e.target.closest('.board-area') && !e.target.closest('.card, button, a, select, input, label, summary')) return clearBoardFilter()
  const shortcut = e.target.closest('[data-card-tab]')
  if (shortcut && !shortcut.closest('#drawer')) {
    const card = shortcut.closest('article.card')
    if (card) return openDrawer(card.dataset.repo, card.dataset.job, shortcut, null, shortcut.dataset.cardTab)
  }
  const opener = e.target.closest(':is(.alert, .a-item, .card)[data-repo][data-job]')
  if (opener?.matches('.card') && opener.closest('#board, #unplaced')) { boardFocus = { repo: opener.dataset.repo, job: opener.dataset.job }; render() }
  if (opener && !opener.closest('.drawer')) {
    const button = opener.querySelector('.open-btn') || opener
    if (opener.matches('.alert') && openReply(opener.dataset.repo, opener.dataset.job, button)) return
    return openDrawer(opener.dataset.repo, opener.dataset.job, button)
  }
  const report = e.target.closest('.rp-entry > summary')?.parentElement
  if (report && open?.unfolded) {
    // A redraw can replace the details element before its native toggle event arrives.
    e.preventDefault()
    report.open = !report.open
    if (report.open) open.unfolded.add(report.dataset.file)
    else open.unfolded.delete(report.dataset.file)
    return
  }
  // A link to a report opens it in the story, unfolded, and moves the focus there.
  const f = e.target.closest('[data-file]:not(.rp-entry)')
  if (f && open) {
    open.file = f.dataset.file; (open.unfolded ||= new Set()).add(f.dataset.file)
    open.tab = 'reports'; open.scrollTo = f.dataset.file; open.focusReport = true; openText = null
    return refreshDrawer()
  }
  const t = e.target.closest('#drawer .d-tab')
  if (open && (t || e.target.closest('#d-history, #d-meta [data-card-tab]'))) {
    open.tab = t?.dataset.tab || 'timeline'
    if (!t) document.querySelector('#drawer [data-tab=timeline]').focus()
    openText = null
    return refreshDrawer()
  }
  const more = e.target.closest('[data-more]')
  if (more && open) { (open.expanded ||= new Set()).add(more.dataset.more); return refreshDrawer() }
  if (e.target.closest('[data-close]')) closeDrawer()
})
// The reports the owner unfolds stay unfolded while the card's page is open, through every poll.
$('d-doc').addEventListener('toggle', (e) => {
  const entry = e.target.closest?.('.rp-entry')
  if (!entry || !open?.unfolded || e.target !== entry) return
  if (entry.open) open.unfolded.add(entry.dataset.file)
  else open.unfolded.delete(entry.dataset.file)
}, true)
document.addEventListener('keydown', (e) => {
  // A confirmation opened from the drawer answers Escape itself; the drawer stays.
  if (document.querySelector('dialog[open]')) return
  if (e.key === 'Escape' && reviewing) return closeReview()
  if (e.key === 'Escape' && open) return closeDrawer()
  if (e.key === 'Escape' && boardFocus && monitorView === 'boards') return clearBoardFilter()
  const dialog = reviewing ? $('review') : open ? $('drawer') : null
  if (e.key === 'Tab' && dialog) {
    const items = [...dialog.querySelectorAll('button, [href], summary, textarea, select, input, [tabindex="0"]')].filter((el) => el.getClientRects().length && !el.disabled)
    if (!items.length) return
    const [first, last] = [items[0], items[items.length - 1]]
    if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus() }
    else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus() }
  }
})

// ---- Markdown: just enough for the factory's files ------------------------------------------
function inline(s) {
  const codes = []
  s = esc(s).replace(/`([^`]+)`/g, (_, c) => `\u0000${codes.push(c) - 1}\u0000`)
  s = s.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>')
       .replace(/(^|[^*\w])\*([^*\s][^*]*)\*/g, '$1<em>$2</em>')
       .replace(/\[([^\]]+)\]\((https?:\/\/[^)\s]+)\)/g, '<a href="$2" target="_blank" rel="noopener noreferrer">$1</a>')
  return s.replace(/\u0000(\d+)\u0000/g, (_, i) => `<code>${codes[i]}</code>`)
}
const acPrefix = /^(?:\*\*)?(AC-\d+)\b(?:\*\*)?[ \t]*[:.)–—-]?[ \t]*/i
function criterionPanel({ id, title, paragraphs = '', result, pending = false }) {
  const state = !result ? '' : result.covered ? 'verified' : 'gap'
  const label = result ? (result.covered ? 'Verified' : 'Not covered') : pending ? 'Not verified' : ''
  const status = label ? `<span class="ac-status">${icon(result ? result.covered ? 'test' : 'failed' : 'acceptance')}${label}</span>` : ''
  const reason = result?.covered === false ? `<p class="ac-reason">${esc(result.evidence)}</p>` : ''
  return `<div class="ac-item ${state}"><div class="ac-meta"><span class="doc-ref">${id ? `<span class="sr">Acceptance criterion </span>${esc(id)}` : 'Acceptance criterion'}</span>${status}</div>
    ${title ? `<h4 class="ac-title">${inline(title)}</h4>` : ''}${paragraphs}${reason}</div>`
}
function criterionHtml(text, inCriteria, job) {
  const id = text.match(acPrefix)
  if (!id && !inCriteria) return null
  const body = text.slice(id?.[0].length || 0).trim()
  // Keep source offsets, but never interpret words inside code or links as clause markers.
  const masked = body.replace(/`[^`\n]+`|\[[^\]]+\]\([^)]+\)/g, (s) => '_'.repeat(s.length))
  const markers = [...masked.matchAll(/(?<!\S)(?:\*\*)?(Given|Givet|When|När|Then|Då|And|Och|But|Men)(?:\*\*)?(?=[:\s])/gi)]
  const first = markers.find((m) => /^(given|givet)$/i.test(m[1]) && (!m.index || /[:—–\n]\s*$/.test(masked.slice(0, m.index))))
  let title = '', paragraphs
  if (first) {
    title = body.slice(0, first.index).trim().replace(/[:—–]$/, '').trim()
    const clauses = markers.filter((m) => m.index >= first.index && (m === first ||
      /\n[ \t]*$/.test(masked.slice(0, m.index)) ||
      (/^(When|När|Then|Då)$/i.test(m[1]) && /^[A-ZÅÄÖ]/.test(m[1]))))
    paragraphs = clauses.map((m, n) => {
      const rest = body.slice(m.index + m[0].length, clauses[n + 1]?.index).trimEnd()
      return `<p class="criterion-line"><strong>${esc(m[1])}</strong>${inline(rest)}</p>`
    }).join('')
  } else {
    if (!id) return null
    paragraphs = `<p>${inline(body)}</p>`
  }
  const result = id && job?.coverage?.criteria?.[id[1].toUpperCase()]
  if (!first && result) { title = body; paragraphs = '' }
  return criterionPanel({ id: id?.[1], title, paragraphs:paragraphs+(id && job?.coverage?.builds ? evidenceLines(job.coverage,id[1].toUpperCase()) : ''), result, pending: !!job?.coverage })
}
function tone(first) {
  if (/^(VERDICT:\s*PASS|GATE:\s*PASS|APPROVE|HEALTH:\s*OK)\b/i.test(first)) return 'good'
  if (/^(VERDICT:\s*CHANGES|HEALTH:\s*WARN)\b/i.test(first)) return 'warn'
  if (/^(ESCALATE|GATE:\s*FAIL|HEALTH:\s*ALERT)\b/i.test(first)) return 'stop'
  return null
}
function splitSummary(lines) {
  const start = lines.findIndex((l) => /^##\s+Summary\s*$/i.test(l))
  if (start === -1) return { lines, summary: null }
  let end = start + 1
  while (end < lines.length && !/^#{1,2}\s/.test(lines[end])) end++
  return { lines: [...lines.slice(0, start), ...lines.slice(end)], summary: lines.slice(start + 1, end).join('\n') }
}
function headingIcon(title) {
  const key = title.toLowerCase()
  if (key.includes('summary')) return 'spec'
  if (key.includes('acceptance')) return 'acceptance'
  if (key.includes('user story') || key.includes('stories')) return 'user_story'
  if (key.includes('decision') || key.includes('adr')) return 'decision'
  if (key.includes('finding') || key.includes('blocking')) return 'failed'
  if (key.includes('suggestion')) return 'diff'
  if (key.includes('question')) return 'human'
  if (key.includes('assumption') || key.includes('out of scope') || key.includes('limit')) return 'limits'
  if (key.includes('scope') || key.includes('context')) return 'context'
  if (key.includes('what changed') || key.includes('changed')) return 'diff'
  if (key.includes('test run') || key.includes('checked') || key.includes('proof')) return 'test'
  if (key.includes('output') || key.includes('log')) return 'spec'
  if (key.includes('why') || key.includes('for the human')) return 'human'
  return null
}
function markdown(src, nested, { inCriteria = false, specJob = null, question = false } = {}) {
  const raw = src.replace(/\r/g, '').split('\n')
  const split = nested ? { lines: raw, summary: null } : splitSummary(raw)
  const lines = split.lines
  let i = 0, html = ''
  if (!nested) {
    const firstIndex = lines.findIndex((l) => l.trim())
    const first = (lines[firstIndex] || '').trim().replace(/^[#*>\s]+|\*+$/g, '')
    const t = tone(first)
    if (t) { html += `<div class="verdict ${t}">${icon(t === 'good' ? 'test' : t === 'warn' ? 'issue' : 'failed')} ${esc(first)}</div>`; i = firstIndex + 1 }
    if (split.summary !== null) html += `<section class="summary"><h2>${icon('spec')}<span>Summary</span></h2>${markdown(split.summary, true)}</section>`
  }
  const listPrefix = /^\s*([-*+]|\d+[.)])\s+/
  const isList = (l) => listPrefix.test(l)
  const isCriterion = l => !question && acPrefix.test(l.trimStart())
  const isBlock = (l) => /^(#{1,6}\s|```|\s*>|\s*\|)/.test(l) || isList(l) || isCriterion(l)
  while (i < lines.length) {
    const line = lines[i]
    if (!line.trim()) { i++; continue }
    if (line.startsWith('```')) {
      const lang = line.slice(3).trim().toLowerCase(), body = []; i++
      while (i < lines.length && !lines[i].startsWith('```')) body.push(lines[i++])
      i++
      html += lang === 'diff'
        ? `<pre><code>${body.map((l) => `<span class="dl ${l[0] === '+' ? 'add' : l[0] === '-' ? 'del' : ''}">${esc(l) || ' '}</span>`).join('')}</code></pre>`
        : `<pre><code>${esc(body.join('\n'))}</code></pre>`
      continue
    }
    const h = line.match(/^(#{1,6})\s+(.*)$/)
    if (h) {
      const n = Math.min(h[1].length, 4)
      const name = h[2].replace(/[*_`]/g, '').trim()
      inCriteria = /^Acceptance criteria:?$/i.test(name)
      const story = n === 3 && h[2].match(/^(US-\d+)\b\s*[:–—-]?\s*(.+)$/i)
      if (story) {
        html += `<h3 class="story-title"><span class="doc-ref">${esc(story[1])}</span>${inline(story[2])}</h3>`
        i++; continue
      }
      const headingIconName = n === 2 || n === 3 ? headingIcon(name) : null
      const headingClass = headingIconName ? ' class="md-section"' : ''
      html += `<h${n}${headingClass}>${headingIconName ? icon(headingIconName) : ''}<span>${inline(h[2])}</span></h${n}>`
      i++
      continue
    }
    if (/^\s*>/.test(line)) {
      const body = []
      while (i < lines.length && /^\s*>/.test(lines[i])) body.push(lines[i++].replace(/^\s*>\s?/, ''))
      html += `<blockquote>${markdown(body.join('\n'), true, {question})}</blockquote>`; continue
    }
    if (/^\s*\|/.test(line)) {
      const rows = []
      while (i < lines.length && /^\s*\|/.test(lines[i])) rows.push(lines[i++].trim())
      const cells = (r) => r.replace(/^\||\|$/g, '').split('|').map((c) => inline(c.trim()))
      const body = rows.filter((r) => !/^\|[\s:|-]+\|$/.test(r))
      html += '<table>' + body.map((r, n) => `<tr>${cells(r).map((c) => n ? `<td>${c}</td>` : `<th>${c}</th>`).join('')}</tr>`).join('') + '</table>'
      continue
    }
    if (isList(line) || isCriterion(line)) {
      const ordered = /^\s*\d+[.)]/.test(line), items = []
      while (i < lines.length && (isList(lines[i]) || isCriterion(lines[i]))) {
        const l = lines[i++], indent = l.match(/^\s*/)[0].length
        const parts = [l.replace(listPrefix, '').trim()]
        while (i < lines.length && lines[i].trim() && !isBlock(lines[i])) parts.push(lines[i++].trim())
        items.push({ indent, text: parts.join('\n') })
      }
      const lis = items.map(({ indent, text }) => {
        const task = text.match(/^\[([ xX])\]\s+([\s\S]*)$/)
        const style = indent ? ` style="margin-left:${indent * 0.6}em"` : ''
        const criterion = !question && criterionHtml(text, inCriteria, specJob)
        if (criterion) return `<li class="criterion"${style}>${criterion}</li>`
        return task ? `<li class="task ${task[1] === ' ' ? '' : 'checked'}"${style}>${inline(task[2])}</li>` : `<li${style}>${inline(text)}</li>`
      }).join('')
      html += ordered ? `<ol>${lis}</ol>` : `<ul>${lis}</ul>`
      continue
    }
    const para = []
    while (i < lines.length && lines[i].trim() && !isBlock(lines[i])) para.push(lines[i++])
    html += `<p>${inline(para.join(' '))}</p>`
  }
  return html
}

$('board').innerHTML = skeletonBoard()
$('board').setAttribute('aria-busy', 'true')
// An invalidation during a snapshot needs one more read, however many files changed.
let pendingRefresh = false, refreshing = null, requestedRevision, readRetry
function pollLoop(revision) {
  if (sessionEnded) return
  requestedRevision = revision
  pendingRefresh = true
  return refreshing ??= (async () => {
    try {
      do {
        pendingRefresh = false
        clearTimeout(readRetry)
        if (await poll(requestedRevision) === false && !sessionEnded) readRetry = setTimeout(pollLoop, 3000)
      } while (pendingRefresh && !sessionEnded)
    } finally { refreshing = null }
  })()
}

let pollTimer = null
async function refreshServerInfo() {
  const button = $('server-version')
  try {
    const response = await fetch('/api/instance', {cache: 'no-store'})
    if (!DEMO_MODE && sessionUnavailable(response)) return
    if (!response.ok) throw new Error()
    const info = await response.json()
    const version = info.version.split('+')[0]
    button.textContent = 'v' + version
    button.setAttribute('aria-label', 'About Kugg v' + version)
    $('about-version').textContent = info.version
    $('about-address').textContent = location.origin
    $('about-environment').textContent = info.container ? 'Container' : info.cliManaged ? 'CLI-managed server' : 'Host process'
    $('about-runner').textContent = info.ownRunner ? 'Built-in runner enabled' : 'External runners only'
    button.hidden = false
  } catch {
    // A missing instance endpoint must never block the dashboard.
    button.hidden = true
  }
}

async function startLiveBoard() {
  $('server-version').onclick = event => {
    // WebKit does not focus a button on click. Give the dialog a return target.
    event.currentTarget.focus({ preventScroll: true })
    $('about-kugg').showModal()
  }
  if (DEMO_MODE) {
    refreshServerInfo()
    return pollLoop()
  }
  const connection = new signalR.HubConnectionBuilder().withUrl('/live/boards')
    .withAutomaticReconnect().build()
  liveConnection = connection
  connection.on('BoardsChanged', pollLoop)
  const interrupted = () => { liveInterrupted = true; updateConnection() }
  connection.onreconnected(() => { liveInterrupted = false; refreshServerInfo(); return pollLoop() })
  connection.onreconnecting(() => {
    interrupted()
    // The server closes the socket when its authentication ticket expires.
    refreshServerInfo()
  })
  async function connect() {
    if (sessionEnded) return
    try {
      await connection.start()
      liveInterrupted = false
    } catch {
      if (sessionEnded) return
      interrupted()
      await pollLoop()
      clearTimeout(pollTimer)
      if (!sessionEnded) pollTimer = setTimeout(connect, 5000)
      return
    }
    refreshServerInfo()
    await pollLoop()
  }
  connection.onclose(() => {
    if (sessionEnded) return
    interrupted()
    refreshServerInfo()
    pollTimer = setTimeout(connect, 5000)
  })
  await connect()
}
async function startDashboard() {
  if (!DEMO_MODE) {
    $('repo').parentElement.remove()
    const url = new URL(location.href)
    const legacy = new URLSearchParams(url.hash.split('?')[1])
    const board = url.searchParams.get('board') || ''
    activeWorkspace = url.searchParams.get('workspace') || legacy.get('workspace') ||
      (board.includes('/') ? board.split('/')[0] : '')
    // Old bookmarks with only a view can open directly when the destination is unambiguous.
    if (!activeWorkspace && url.hash.startsWith('#view-') && url.hash !== '#view-workspaces') {
      try {
        const list = await workspaceList()
        if (list.length === 1) activeWorkspace = list[0].id
      } catch { /* The index displays an error and offers a retry. */ }
    }
    if (activeWorkspace) {
      url.searchParams.set('workspace', activeWorkspace)
      if (legacy.has('workspace')) url.hash = url.hash.split('?')[0]
      history.replaceState(null, '', url)
      editor.workspace = activeWorkspace
      setWorkspaceName(activeWorkspace)
      document.querySelector('.workspace-path').hidden = false
    }
  }
  initMonitor()
  document.addEventListener('visibilitychange', () => { if (!document.hidden) pollLoop() })
  setInterval(tick, 1000)
  await startLiveBoard()
  demo?.openExample(openDrawer)
}
const firstPoll = startDashboard()
