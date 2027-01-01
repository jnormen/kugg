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
  // The repositories the shown boards' cards work in.
  const repoCounts = new Map()
  for (const {job} of visibleSources().flatMap(r => r.jobs)) for (const id of filterRepos(job)) repoCounts.set(id, (repoCounts.get(id) || 0) + 1)
  const cardRepos = [...repoCounts.keys()].sort((a, b) => repoName(a).localeCompare(repoName(b)))
  if (selectedCardRepo && !cardRepos.includes(selectedCardRepo)) selectedCardRepo = ''
  $('card-repo').parentElement.hidden = cardRepos.length < 2
  setHtml($('card-repo'), [['', 'All repositories'], ...cardRepos.map(r => [r, `${repoName(r)} (${repoCounts.get(r)})`])].map(([id, name]) =>
    `<option value="${esc(id)}" ${id === selectedCardRepo ? 'selected' : ''}${id && id !== NO_REPOSITORY ? ` title="${esc(id)}"` : ''}>${esc(name)}</option>`).join(''))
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
            <span>${mine.length} job${mine.length === 1 ? '' : 's'}</span>
            <span class="c-state ${busy ? 'on' : ''}"><i></i>${busy} running</span>
            ${waits ? `<span class="board-needs"><i></i>${waits} need${waits === 1 ? 's' : ''} you</span>` : ''}
            <span>${finished} finished</span>
          </div>
        </div>
        ${purpose && open ? `<p class="board-row-purpose">${esc(purpose.length > 400 ? purpose.slice(0, 400) + '…' : purpose)}</p>` : ''}
        ${closed ? '' : `<div class="board-row-lanes">${workspaceLanes(repo).map((lane) => laneHtml(lane, mine.filter((e) => laneKey(e) === lane.key).sort(boardOrder), repo.id + '|' + lane.key)).join('')}</div>`}</section>`
    }).join('')
  const errors = visibleSources().filter(r => r.configurationError)
  $('board-errors').hidden = !errors.length
  setHtml($('board-errors'), errors.map(r => `<p>${esc(r.name)} · ${esc(r.configurationError)}</p>`).join(''))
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
function repoLine(repo, job) {
  const line = (name, title, more = 0) => `<div class="c-where" title="${esc(title)}">${actionIcon('repo')}<b>${esc(name)}</b>${more ? `<small>+${more}</small>` : ''}</div>`
  const repos = jobRepos(job)
  if (!$('card-repo').parentElement.hidden && !selectedCardRepo) return repos.length ? line(repoName(repos[0]), repos.join(', '), repos.length - 1) : ''
  return selectedRepo === 'all' && !data.repos.some(r => r.teamId) && data.repos.length > 1 ? line(repo.name, repo.name) : ''
}
const reviewButton = (job, repo, inline = false) => reviewable(job) ? `<button class="rv-btn${inline ? ' inline' : ''}" data-review data-repo="${esc(repo.id)}" data-job="${esc(job.id)}">${icon('diff')}${
  inline ? 'Review' : job.stage === 'needs-human' ? 'Review before you decide' : 'Review the change'}</button>` : ''
const cardAge = job => job.ended ? `<span>${ago(job.created, job.ended)}</span>` : since(job.created)

const activityLabels = {created:'Started the job', takeover:'Took over', answered:'Answered', rework:'Requested changes', repository:'Selected a repository'}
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
function peopleButton(job, named = false) {
  const names = participants(job).map(([name]) => name)
  if (!names.length) return ''
  const label = esc('View timeline · ' + names.join(', '))
  const extra = names.length > 3 ? `<span class="person-mark extra">+${names.length - 3}</span>` : ''
  const name = named ? `<span class="c-by-name">${esc(names[0])}</span>` : ''
  return `<button class="c-by" data-card-tab="timeline" title="${label}" aria-label="${label}">${names.slice(0,3).map(personMark).join('')}${extra}${name}</button>`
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

// A card outside its step's column says which step it stopped in: the column no longer shows it.
function stopLine(job, repo, state) {
  const verb = {'needs you': prNeedsHuman(job) ? 'Waiting' : 'Asked', stopped: 'Stopped', failed: 'Failed'}[state]
  const id = job.failedAt || job.workflow?.pausedAt
  const step = job.workflow?.stepName || repo.stepDefinitions?.[id]?.name || id
  return verb && step ? `<div class="c-stopped">${svgLine('M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18M10 9v6M14 9v6')}<span>${verb} in ${esc(step)}</span></div>` : ''
}

// Shown wherever a job is worked on: a turning ring and the time agents have spent, without the waiting.
// The ring stops and turns amber when the agent has gone silent or its runner is out of contact.
const isWorking = (job, live) => live && cardStatus(job, live)[0] === 'running'
const isSilent = (job, repo, live) => contactLost(job) || !!nowState(job, repo, live)?.hung
function workStrip({job, repo, live}) {
  if (!isWorking(job, live)) return ''
  const starts = (job.steps || []).filter(s => s.status === 'running').map(s => ms(s.started)).filter(Number.isFinite)
  // Runs that ended count up to the start of the running ones; from there tick() adds the time since.
  const from = starts.length ? Math.min(...starts) : null, done = occupiedMillis([{job, live}], ms(job.created), from ?? now())
  const time = from !== null ? `<time data-worked="${done || 0}" data-from="${new Date(from).toISOString()}"></time>` : done ? `<time>${stopwatch(done)}</time>` : ''
  return `<div class="wk${isSilent(job, repo, live) ? ' silent' : ''}" title="Time agents have worked on this job, without waiting"><span class="wk-ring" aria-hidden="true"></span>Working${time}</div>`
}

// A tag keeps its colour everywhere: the name picks it. None of them means a state.
const TAG_COLORS = 6
function tagDot(name) {
  let sum = 0
  for (const letter of name.toLowerCase()) sum = (sum * 31 + letter.codePointAt(0)) % 997
  return `<i style="--f:var(--tag-${sum % TAG_COLORS + 1})"></i>`
}
function tagRow(tags = []) {
  if (!tags?.length) return ''
  const more = tags.slice(2)
  return `<div class="c-topics" aria-label="Tags">${tags.slice(0, 2).map(name => `<span>${tagDot(name)}<b>${esc(name)}</b></span>`).join('')}${
    more.length ? `<span title="${esc(more.join(', '))}" aria-label="${esc(more.join(', '))}">+${more.length}</span>` : ''}</div>`
}

// Who runs a working card: the harness, its model and the thinking level when one was asked for or reported.
function runLine(job) {
  const run = (job.steps || []).findLast(s => s.status === 'running' && !isConsultation(s) && !isToolRun(s))
  if (!run) return ''
  const harness = run.tool || job.tool, model = run.models?.[0] || (/^auto(matic)?$/i.test(run.requestedModel || '') ? '' : run.requestedModel), level = run.reportedEffort || run.requestedEffort
  if (!harness && !model) return ''
  const title = [harness && harnessName(harness), model, level && 'thinking ' + level].filter(Boolean).join(' · ')
  return `<div class="c-run" title="${esc(title)}">${harness ? harnessLogo(harness) : ''}<b>${esc(model || harnessName(harness))}</b>${level ? `<span>${esc(level)}</span>` : ''}</div>`
}

// A card that waits for something other than the owner says what for. A runner that has not come in ten minutes
// may need the owner after all, so the row turns amber and the card says which runner the job needs.
// With no runner online the wait cannot end by itself: the card says so at once and how to start one.
const LONG_WAIT = 10 * 60000
function waitState(job, live) {
  if (cardStatus(job, live)[0] !== 'waiting') return null
  if (prIsWaiting(job)) return { text: 'Waiting for checks', since: waitStart(job), title: job.pullRequest.waitReason || 'Waiting for PR checks or merge confirmation.' }
  const delayed = scheduled(job, live)
  if (delayed) {
    const at = new Date(job.workflow.notBefore), today = at.toDateString() === new Date(now()).toDateString()
    return { text: 'Starts at', at: at.toLocaleString(undefined, today ? {timeStyle: 'short'} : {day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit'}), title: delayed }
  }
  const since = waitStart(job), title = runnerWaitText(job)
  if (FactoryRunners.noneOnline(job)) return { text: 'No runner online', since, title, long: true, start: FactoryRunners.startsHere(job) }
  const long = now() - ms(since) >= LONG_WAIT
  const needs = title.match(/waits for a runner: (.+)/i)?.[1] || ''
  return { text: 'Waiting for runner', since, title, long, reason: long && needs ? needs[0].toUpperCase() + needs.slice(1) : '' }
}
// The wait began when the runner was asked for after the last run, otherwise when the card entered the step.
function waitStart(job) {
  const events = job.events || [], entered = events.findLast(e => /^Entered /.test(e.text || ''))?.at
  const from = Math.max(ms(entered) || 0, ...(job.steps || []).map(s => ms(s.ended)).filter(Number.isFinite))
  return events.find(e => ms(e.at) >= from && /waits for a runner/i.test(e.text || ''))?.at || entered || job.updated
}
const waitRow = wait => `${wait.start ? '<p class="c-now">Start it with <b>kugg start</b>.</p>' : ''}${wait.reason ? `<p class="c-now" title="${esc(wait.title)}">${esc(wait.reason)}</p>` : ''}<div class="wt" title="${esc(wait.title)}">${
  actionIcon('clock')}${wait.text}<time>${wait.since ? since(wait.since) : esc(wait.at)}</time></div>`

// Each card shows its current work and the owner's action.
function card({ job, repo, live, files }, column) {
  const [state, tone] = cardStatus(job, live), finished = tone === 'done' || tone === 'quiet', dim = !boardLit(job, repo), lit = boardLitOnly(job, repo)
  const waitingCli = awaitingCli(job)
  const action = waitingCli ? copyCliButton(repo.id, job.id)
    : prNeedsHuman(job) ? pullRequestLink(job.pullRequest.url)
    : decisionLabel(job, repo, live) && !stopOnly(job) ? actionButton(job, repo, live) : reviewButton(job, repo)
  const stop = stopOnly(job) ? stopButton(job, repo, 'c-stop') : ''
  const cardTone = state === 'rejected' ? 'rejected' : waitingCli ? 'unclaimed' : tone
  const step = job.workflow?.stepName || (job.stage === 'rejected' ? state : job.stage)
  const progress = finished || waitingCli ? '' : columnProgress(job, repo, live, column), stopped = progress || column?.compact ? '' : stopLine(job, repo, state)
  const work = workStrip({job, repo, live}), asks = state === 'needs you', wait = waitState(job, live)
  // Work and waiting have their own row. The word in the corner is for everything else.
  const word = state === 'running' || wait ? '' : `<span class="c-state">${asks ? icon('human') : cardTone === 'rejected' ? icon('stopped') : tone === 'done' ? icon('done') : '<i></i>'}${state}</span>`
  return `<article class="card tone-${cardTone} t-${esc(job.type || 'none')}${asks ? ' asks' : ''}${work ? ' working' : ''}${work && isSilent(job, repo, live) ? ' silent' : ''}${wait ? ' waits' : ''}${wait?.long ? ' long' : ''}${dim ? ' dim' : lit ? ' lit' : ''}" data-repo="${esc(repo.id)}" data-job="${esc(job.id)}" style="view-transition-name:${transitionName(repo, job)}">
    <button type="button" class="c-actions" aria-label="Actions for ${esc(job.title)}" aria-haspopup="dialog" aria-controls="card-actions" title="Actions">${actionIcon('more')}</button>
    <div class="c-head"><span class="c-type"><span class="type-bar" aria-hidden="true"></span>${esc(typeName(job.type))}</span><span class="c-id"${
      job.reference ? ` title="Reference: ${esc(job.reference)}"` : ''}>#${esc(job.id.split('-')[0])}${job.reference ? ' · ' + esc(referenceLabel(job.reference)) : ''}</span>${word}</div>
    <div class="c-title ${job.stage === 'rejected' ? 'struck' : ''}"><button class="open-btn" aria-label="Open ${esc(job.id)}: ${esc(job.title)}">${esc(job.title)}</button></div>
    ${repoLine(repo, job)}
    ${tagRow(job.tags)}
    ${stopped}
    ${progress}
    ${finished || wait ? '' : waitingCli ? '<p class="c-now">Paste the command into your agent CLI to start.</p>' : nowLine(job, repo, live)}
    ${action}
    ${work ? runLine(job) + work : ''}${wait ? waitRow(wait) : ''}
    <div class="c-end">
      ${conversationButton(job, files)}
      ${asks || stopped ? '' : `<span class="c-step" title="${esc(step)}">${esc(step)}</span>`}
      <span class="c-people">${work || wait ? '' : cardAge(job)}${peopleButton(job)}</span>${stop}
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
const contactLost = job => working(job) && now() >= FactoryRunners.contactDeadline(job.assignment)
// A delay comes from the route a decision took: name the decision logged before the delayed entry.
function scheduled(job,live) {
  const start=job.workflow?.notBefore
  if(!(live && working(job) && !job.assignment?.leaseId && start && ms(start)>now())) return
  const events=job.events||[], entered=events.findLastIndex(e=>e.delayed)
  const decision=entered<0 ? null : events.slice(0,entered).findLast(e=>e.outcome)
  return 'Scheduled for '+new Date(start).toLocaleString(undefined,{dateStyle:'medium',timeStyle:'short'})+(decision?' after '+decision.text:'')
}
// When the card started waiting for the owner: later events such as advice must not make the question look new.
// A missing repository is logged as the question itself rather than as a pause for the owner.
const waitingSince = job => (job.events || []).findLast(ev => ev.asksOwner || ev.text === job.note)?.at || job.updated
function nextAction({job,repo,live}) {
  if(job.stage==='failed') return 'Check the failure before resuming'
  if(job.ended) return 'Finished'
  if(job.awaitingRepositoryAt) return 'Choose a repository'
  if(job.stage==='needs-human') return 'Review the request and respond'
  if(prIsWaiting(job)) return prNeedsHuman(job)?'Open the pull request':'Wait for the next check'
  if(awaitingCli(job)) return 'Start in your CLI'
  if(contactLost(job)) return 'Runner contact lost. Check the runner before retrying'
  if(!live || job.stage==='stopped') return 'Check saved work before resuming'
  const delayed=scheduled(job,live)
  if(delayed) return delayed
  if(waitingForRunner(job)) return 'Waiting for an eligible runner'
  if(nowState(job,repo,live)?.hung) return 'Check the inactive agent'
  return 'Waiting for the step result'
}
// Intervals between observed labels. Missing boundaries cannot establish elapsed time.
function phaseSummary(run) {
  const starts=run?.phaseStartedMs || []
  return run?.phases?.map((name,i)=>{
    const from=starts[i], to=starts[i+1]
    return Number.isFinite(from) && Number.isFinite(to) && to>=from ?
      name+' ('+span(to-from)+')' : name
  }).join(' → ')
}
function jobState(entry) {
  const {job,repo,live}=entry, current=nowState(job,repo,live)
  const last=job.events?.at(-1), contact=job.assignment?.lastContact
  const lines=[
    ['Status',cardStatus(job,live)[0]],
    [job.ended?'Result':'Latest',(job.ended && job.note) || current?.question || current?.what || last?.text || job.note || 'Unknown'],
    ['Reported phases',phaseSummary(job.steps?.at(-1))],
    ['Last contact',contact && ago(contact)+' ago'],
    ['Next',nextAction(entry)]
  ]
  return '<dl data-job-state>'+lines.filter(([,v])=>v).map(([k,v])=>'<dt>'+k+'</dt><dd>'+(k==='Result'||k==='Latest'?'<div class="md">'+markdown(v,true)+'</div>':esc(v))+'</dd>').join('')+'</dl>'
}
function cardStatus(job, live) {
  if (job.stage === 'failed') return ['failed', 'stop']
  if (job.stage === 'rejected') return [job.decision === 'cancelled' ? 'cancelled' : 'rejected', 'quiet']
  if (job.ended) return ['done', 'done']
  if (prNeedsHuman(job)) return ['needs you', 'warn']
  if (prIsWaiting(job)) return ['waiting', 'run']
  if (awaitingCli(job)) return ['waiting for CLI', 'warn']
  if (job.stage === 'stopped' || (working(job) && !live)) return ['stopped', 'warn']
  if (needsYou({ job, live })) return ['needs you', 'warn']
  if (scheduled(job,live) || waitingForRunner(job)) return ['waiting', 'run']
  return ['running', 'run']
}

const TONE_WORDS = { ok: 'done', back: 'sent the job back', run: 'running', ask: 'waits for you', stop: 'failed', halt: 'stopped', todo: 'not started' }
const FAILED_RUN = ['error', 'timeout', 'stalled', 'looping']
const isConsultation = run => run.step.startsWith('consult-')

// A step is drawn with its own icon, otherwise the icon its members share, otherwise its column's.
function stepIcon(repo, stepId, runIcons) {
  if (repo.stepDefinitions?.[stepId]?.marker?.icon) return repo.stepDefinitions[stepId].marker.icon
  const defined = Object.values(repo.stepDefinitions?.[stepId]?.icons || {}), icons = defined.length ? defined : runIcons
  return (new Set(icons).size === 1 ? icons[0] : null) || stepColumn(repo, stepId)?.icon || 'reviewer'
}

// The visits the card made to this board's steps, in order. A visit sent the job back when the step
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

const pathMark = (kind, symbol, tone, title, name = '') => `<span class="${kind} ${tone}${name && ' named'}" title="${esc(title)}">${configuredIcon(symbol)}${esc(name)}</span>`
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
    visit.members.map(m => pathMark('member', m.icon, m.tone, `${m.id} — ${TONE_WORDS[m.tone]}`, m.id)).join('')}</div>`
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
  const delayed=scheduled(job,live)
  if (delayed) return {question:delayed}
  if (waitingForRunner(job) && live) return { question: runnerWaitText(job) }
  const question = ['needs-human', 'failed'].includes(job.stage) ? (job.note || '').replace(/[*#`]/g, '').split('\n').find(line => line.trim()) : ''
  return question ? { question } : null
}

// One line only when something is not as usual: the question, the failure, a stopped or a silent agent.
function nowLine(job, repo, live) {
  if (live && contactLost(job)) return `<p class="c-now stall">No contact with the runner${job.assignment.lastContact ? ' for ' + since(job.assignment.lastContact) : ''}</p>`
  const state = nowState(job, repo, live)
  if (!state) return ''
  if (state.question) return `<p class="c-now" title="${esc(state.question)}">${esc(state.question)}</p>`
  const {last, what, hung} = state
  if (!live) return `<p class="c-now" title="${esc(what)}">Last: ${esc(what)}, ${since(last.lastEventAt || last.started)} ago</p>`
  return hung ? `<p class="c-now stall" title="Last: ${esc(what)}. The agent is stopped as hung after ${repo.stallTimeoutMinutes || 20} min without output.">No output for ${since(hung.lastEventAt || hung.started)}</p>` : ''
}

// ---- Activity feed -------------------------------------------------------------------------
const FEEDS = [['all', 'All'], ['decisions', 'Decisions'], ['verdicts', 'Verdicts']]
// The owner stopped the run by hand: shown in red with a cross in the events and beside the run it ended.
const STOPPED_BY_OWNER = /^Stopped by the owner\b/
function stoppedByOwner(job, run) {
  return run.status === 'stopped' && !!run.ended
    && (job.events || []).some(ev => STOPPED_BY_OWNER.test(ev.text) && Math.abs(ms(ev.at) - ms(run.ended)) < 15000)
}
function eventTone(ev) {
  const t = ev.text
  if (STOPPED_BY_OWNER.test(t)) return 'stop'
  if (ev.asksOwner || /^(Human requested changes:|Entered needs-human$)/.test(t)) return 'warn'
  if (/^Human answered:/.test(t)) return 'good'
  if (/^Entered (done|merged)$/.test(t)) return 'done'
  if (/^Entered rejected$/.test(t)) return 'stop'
  return /Merged|: MERGED$/.test(t) ? 'done' : /FAIL|Failed|ESCALATE|REJECT|ALERT/.test(t) ? 'stop'
    : /CHANGES|Stopped|Resumed|WARN|declined/.test(t) ? 'warn' : /PASS|APPROVE|ACCEPT/.test(t) ? 'good' : ''
}
function eventIcon(ev, repo) {
  const t = ev.text
  if (STOPPED_BY_OWNER.test(t)) return 'stopped'
  if (ev.asksOwner || /^Human (answered|requested changes):/.test(t)) return 'human'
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
    .filter((ev) => feedFilter === 'all' || (feedFilter === 'decisions' ? ev.asksOwner || /APPROVE|ESCALATE|^Human (answered|requested changes):|^Entered (done|merged|rejected)$/.test(ev.text) : /PASS|CHANGES|FAIL|health/.test(ev.text)))
    .sort((a, b) => ms(b.at) - ms(a.at)).slice(0, 80)
  const filter = FEEDS.map(([k, l]) => `<button data-feed="${k}" aria-pressed="${k === feedFilter}">${l}</button>`).join('')
  let day = null
  const items = events.map((ev) => {
    const d = new Date(ev.at), label = d.toDateString() === new Date().toDateString() ? 'Today' : d.toLocaleDateString(undefined, { weekday: 'short', month: 'short', day: 'numeric' })
    const head = label !== day ? `<li class="a-day">${esc(label)}</li>` : ''
    day = label
    return `${head}<li class="a-item ${eventTone(ev)}" data-repo="${esc(ev.repo.id)}" data-job="${esc(ev.job.id)}">
      <span class="dot">${configuredIcon(eventIcon(ev, ev.repo))}</span>
      <div><div class="a-meta">${esc(d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }))} <b>#${esc(ev.job.id.split('-')[0])}</b> ${esc(ev.job.title.slice(0, 40))}${ev.job.title.length > 40 ? '…' : ''}</div>
      <div class="a-text">${esc(ev.asksOwner ? 'Decision requested' : ev.text)}</div></div></li>`
  }).join('') || '<li class="lane-empty">Nothing has happened yet.</li>'
  const html = filter + '|' + items
  if (html === lastFeed) return
  lastFeed = html
  $('a-filter').innerHTML = filter
  $('a-list').innerHTML = items
}
