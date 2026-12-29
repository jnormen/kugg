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
  const archived = repo?.archived?.find(j => j.job.id === target.job)
  if (!repo?.workspaceId) return archived ? { ...archived, repo } : null
  const origin = originOf(repo, target.job)
  for (const r of data.repos) {
    if (!r.workspaceId) continue
    entry = r.jobs.find((j) => originOf(r, j.job.id) === origin)
    if (entry) { target.repo = r.id; target.job = entry.job.id; return { ...entry, repo: r } }
  }
  return archived ? { ...archived, repo } : null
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
// Code of this job that only one computer has: what the job still needs, or what a finished job left behind.
function unpushedHtml({job, repo, unpushedWork: work}) {
  if (work) {
    const step = work.startOverFrom && (repo.stepDefinitions?.[work.startOverFrom]?.name || work.startOverFrom)
    return '<p>' + esc(work.explanation) + ' Wait for ' + esc(work.owner || 'that computer') + (step ? ', or take over in your CLI and start over from ' + esc(step) + '.' : '.') + '</p>'
  }
  const computers = new Map()
  for (const old of job.oldWork || []) computers.set(old.runnerId, [...(computers.get(old.runnerId) || []), old])
  return [...computers].map(([runner, items]) => {
    const {owner, runnerName} = items[0]
    return '<div data-old-work="' + esc(runner) + '"><p>' + esc((owner ? owner + '’s old' : 'Old') + ' work is still on ' + runnerName) + '<small>'
      + items.map(old => esc(repoName(old.repository) + ': ' + old.detail)).join('<br>') + '</small></p><span><button type="button" class="btn" data-old-keep>' + buttonLabel('save', 'Keep')
      + '</button><button type="button" class="btn danger" data-old-throw>' + buttonLabel('trash', 'Throw away') + '</button></span></div>'
  }).join('')
}
$('d-work').onclick = async event => {
  const button = event.target.closest('button'), entry = button && findOpen()
  if (!entry) return
  const throwAway = 'oldThrow' in button.dataset, runner = button.closest('[data-old-work]').dataset.oldWork
  const settle = async () => {
    const result = await fetch('/api/workspace/old-work', {method: 'POST', headers: {'Content-Type':'application/json', 'X-Kugg-Dashboard':'workspace'},
      body: JSON.stringify({workspace: entry.repo.id, job: entry.job.id, runner, throwAway})})
    if (!result.ok) throw Error(await result.text())
    await pollLoop()
  }
  if (throwAway) {
    const items = entry.job.oldWork.filter(old => old.runnerId === runner)
    await confirmAction({title: 'Throw away this old work?', icon: 'trash', action: 'Throw away', run: settle,
      html: '<ul>' + items.map(old => '<li>' + esc(repoName(old.repository) + ': ' + old.detail) + '</li>').join('')
        + '</ul><p>It was never pushed and cannot be restored. ' + esc(items[0].runnerName) + ' removes it the next time it is online.</p>'})
  } else {
    try { await once(button, settle) }
    catch (error) { await confirmAction({title: 'Could not keep the old work', html: '<p>' + esc(error.message) + '</p>'}) }
  }
}
// A job link opens the job's board. An archived job is on no board: it opens itself.
function showOnBoard(repoId, jobId, link) {
  const entry = locate({ repo: repoId, job: jobId })
  if (!entry) return
  if (entry.archived) return openDrawer(repoId, jobId, link, null, 'details')
  if (DEMO_MODE) selectedRepo = ownerId(entry.repo)
  BoardControls.showAll()
  selectedWorkspace = entry.repo.workspaceId || ''
  if (selectedCardRepo && (cardRepo(entry.job) || NO_REPOSITORY) !== selectedCardRepo) selectedCardRepo = ''
  // The job keeps its colour on the board; every other card turns grey until the owner shows all again.
  boardFocus = { repo: entry.repo.id, job: entry.job.id }
  render()
  addEventListener('hashchange', () => {
    const card = [...document.querySelectorAll('#board .card')].find(c =>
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
    setHtml($('d-meta'), '<span class="pill warn">moved or removed</span>')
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
    <p>Status <strong>${entry.archived ? 'archived · ' : ''}${esc(status)}</strong></p><p>Step <strong>${esc(job.awaitingRepositoryAt ? 'Choose a repository' : job.workflow?.stepName || job.stage)}</strong></p>
    ${sourceName(job) ? `<p>Started via <strong>${esc(sourceName(job))}</strong></p>` : ''}
    ${job.assignment?.runnerName ? `<p>Runner <strong>${esc(job.assignment.runnerName)}</strong></p>` : ''}
    ${entry.handoffNote && !entry.unpushedWork ? `<p>${esc(entry.handoffNote)}</p>` : ''}
    ${people.length ? '<h4>People</h4>' : ''}${people.map(([name, role]) => `<div class="d-person">${personMark(name)}<div>${esc(name)}<small>${role}</small></div></div>`).join('')}
    <button class="btn" id="d-history">View timeline</button>`)
  const stageCls = job.stage === 'needs-human' || stopped || waitingCli || prNeedsHuman(job) ? 'warn' : job.stage === 'failed' ? 'stop' : completedCard(job) ? 'done' : ''
  const canCopyTakeover = entry.canTakeOver ?? (!job.ended && !job.recovery && (waitingCli || waitingForRunner(job) || (!live && job.stage !== 'needs-human')))
  // Replaced only when it differs: the ring of a working job must not start over on every poll.
  setHtml($('d-meta'), [entry.archived ? '<span class="pill">archived</span>' : '', `<span class="pill ${stageCls}">${esc(job.stage === 'needs-human' ? status : prNeedsHuman(job) ? `${job.stage} · needs you` : waitingCli ? `${job.stage} · waiting for CLI` : stopped ? `${job.stage} · stopped` : job.stage)}</span>`,
    entry.archived ? '' : workStrip(entry), peopleButton(job, true), referencePill(job), `<span class="pill">${ago(job.created, job.ended)}</span>`,
    job.branch ? `<span class="pill code quiet" title="${esc(job.branch)}${job.base ? ` → ${esc(job.base)}` : ''}">${esc(job.branch)}${job.base ? ` → ${esc(job.base)}` : ''}</span>` : '', prNeedsHuman(job) && entry.pullRequests?.length < 2 ? '' : pullRequestPills(entry), agentOf(job) ? `<span class="pill quiet">${agentOf(job)}</span>` : '',
    // The job's own buttons sit at the end of its head, the same on every tab: they act on the job,
    // not on the document below.
    `<span class="d-actions">${hasChange(job) ? `<button class="rv-btn inline" data-review data-repo="${esc(repo.id)}" data-job="${esc(job.id)}">${icon('diff')}Review</button>` : ''}${
      canCopyTakeover ? FactoryRunners.cliButton(repo, job) || copyCliButton(repo.id, job.id, true, waitingCli ? 'Copy CLI command' : 'Take over in CLI') : ''}${
      waitingCli ? '' : prNeedsHuman(job) ? pullRequestLink(job.pullRequest.url) : decisionLabel(job, repo, live) ? actionButton(job, repo, live, true) : ''}${
      Evaluations.button(entry)}${DEMO_MODE || entry.archived || live || job.assignment ? '' : '<button type="button" class="btn danger" data-delete-card>' + buttonLabel('archive','Archive job') + '</button>'}</span>`].join(''))
  const unpushed = DEMO_MODE || entry.archived ? '' : unpushedHtml(entry)
  $('d-work').hidden = !unpushed
  setHtml($('d-work'), unpushed)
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
    showTab('details', jobState(entry) + (details ? '<section class="card-fields">' + details + '</section>' : '<p class="note">No details recorded for this card.</p>'))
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
  if (open.tab === 'files') {
    await CardFiles.show(open, entry)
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
