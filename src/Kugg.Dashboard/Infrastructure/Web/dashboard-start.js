$('repo').onchange = (e) => { boardFocus = null; selectedRepo = e.target.value; selectedWorkspace = ''; lastBoard = null; lastFeed = ''; entering = true; render() }
$('card-repo').onchange = e => { boardFocus = null; selectedCardRepo = e.target.value; lastBoard = null; lastFeed = ''; entering = true; render() }
$('workspace').onchange = e => { boardFocus = null; selectedWorkspace = e.target.value; lastBoard = null; lastFeed = ''; entering = true; render() }
$('new-card').innerHTML = buttonLabel('plus', 'New job')
R('reply-consult').innerHTML = buttonLabel('advice', 'Get advice')
$('new-card').onclick = newCardFromView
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
  const request = releaseAt => fetch('/api/workspace/answer', {method: 'POST',
    headers: {'Content-Type':'application/json', 'X-Kugg-Dashboard':'workspace'},
    body: JSON.stringify({workspace: repo.id, job: job.id, visit: job.workflow.visit, answer: '', rework: false, stop: true, releaseAt})})
  let mustRelease = false
  if (!await confirmAction({title: 'Stop this run?', icon: 'stop', action: 'Stop run',
    html: `<p><b>#${esc(job.id.split('-')[0])} · ${esc(job.title)}</b></p>
      <p>${members.length ? 'Stopped at once:' : `Whatever runs in ${esc(where)} is stopped at once.`}</p>${members.length ? `<ul>${members.join('')}</ul>` : ''}
      <ul><li>What an agent was in the middle of is lost. Reports and commits it already made stay.</li>
      <li>The card stays in <b>${esc(where)}</b>, marked as interrupted. Nothing has to be started again from the beginning.</li>
      <li>Afterwards you choose: <b>Resume</b>, <b>Resume with instructions</b> or <b>Cancel job</b>.</li></ul>`,
    run: async () => {
      const res = await request()
      if (res.ok) return
      const reason = await res.text()
      mustRelease = res.status === 409 && reason.includes('Release job requires confirmation')
      if (!mustRelease) throw Error(reason)
    }})) return
  if (mustRelease && !await confirmAction({title: 'Release job?', icon: 'stop', action: 'Release job',
    html: '<p>Storage may be shared. Only release this job if you have checked that the other machine stopped running it. Otherwise two runners could change the same work.</p>',
    run: async () => {
      const released = await request(job.updated)
      if (!released.ok) throw Error(await released.text())
    }})) return
  // The runner lets go of the job a moment later. Until the next poll shows it, the button says so.
  stopping.set(key, now())
  button.setAttribute('aria-busy', 'true')
  button.disabled = true
  button.querySelector('span').textContent = 'Stopping…'
  pollLoop()
}
document.addEventListener('click', async (e) => {
  if (e.target.closest('[data-delete-card]') && open) {
    const entry = findOpen()
    if (!entry) return
    const {repo, job} = entry
    const places = entry.unpushedWork ? [job.workPlace?.runnerName || 'one computer'] : [...new Set((job.oldWork || []).map(old => old.runnerName))]
    const archived = await confirmAction({title: 'Archive this job?', icon: 'archive', action: 'Archive job', tone: job.ended ? 'primary' : 'danger',
      html: `<p><b>#${esc(job.id.split('-')[0])} · ${esc(job.title)}</b></p><p>${job.ended ? 'It leaves the board.' : 'It stops here and leaves the board. It cannot be resumed.'}
        You can still read everything about it under Jobs, Archived. Its files, Git branch and worktree stay on disk.</p>${places.length ? `<p>Work that is not pushed stays on ${esc(places.join(', '))}.</p>` : ''}`,
      run: async () => {
        const result = await fetch('/api/workspace/delete-card', {method: 'POST', headers: {'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'},
          body: JSON.stringify({workspace: repo.id, job: job.id, name: job.id, updated: job.updated})})
        if (!result.ok) throw Error(await result.text())
      }})
    if (archived) {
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
  const mode = e.target.closest('[data-diff-mode]')
  if (mode || e.target.closest('[data-reload-diff]')) {
    if(mode) {
      diffMode = mode.dataset.diffMode
      localStorage.setItem('factory.diff',diffMode)
    } else diffs.clear()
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
  if (opener?.matches('.card') && opener.closest('#board')) { boardFocus = { repo: opener.dataset.repo, job: opener.dataset.job }; render() }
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
  if (reviewShortcut(e)) return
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
