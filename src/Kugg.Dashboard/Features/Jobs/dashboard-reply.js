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
let replyTarget = null, replyAsking = false, consultants = new Map(), consulting = null, replySent = null
// The answer form is one node, moved under the open question of the Conversation tab each time it is drawn,
// so what the owner is writing survives every redraw. R finds its parts also while it is not on the page.
const replyForm = $('reply-home').content.firstElementChild
const R = id => replyForm.querySelector('#' + id)
// The questions whose answers are on their way. The owner can open another job before the server replies.
const replySending = new Set()
const replyKey = target => target && JSON.stringify([target.workspace, target.job, target.visit, target.interruption])
const replyShown = () => !!replyTarget && replyForm.isConnected
// What the server is told about the question: the form keeps the card's title and actions for itself.
const replyRequest = ({title, actions, interruption, ...target}) => target
// How each answer action looks and what it tells the owner. Advice has its own part of the form.
const REPLY_ACTIONS = {
  answer: {icon: 'send', tone: ' primary', hint: 'Sends your answer. The job continues.'},
  rework: {icon: 'rework', tone: '', hint: 'Sends your text as feedback and returns the job to be reworked.'},
  resume: {icon: 'resume', tone: ' primary', hint: 'Runs the interrupted step again. Members that already delivered are not run again.'},
  instructions: {icon: 'edit', tone: '', hint: 'Runs the interrupted step again with what you wrote.'},
  discard: {icon: 'rework', tone: '', hint: 'Resets uncommitted files in the runner worktree and retries the step from a clean branch.'},
  cancel: {icon: 'cancel', tone: ' danger', hint: 'Closes the job for good without merging.'},
}
// The answer that lets a job without a repository go on. The server reads exactly this sentence.
const WITHOUT_REPOSITORY = 'continue without a repository'
// A terminal and an agent must be told what to write. Here there are buttons, so only the question is shown.
function plainRepositoryQuestion(job) {
  const plain = 'This job needs a repository for the next step. Which one should it use? You can also continue without one and work with files only.'
  if (job.awaitingRepositoryAt && job.stage === 'needs-human') job.note = plain
  for (const event of job.events || []) if (event.text.startsWith('Which repository is this for?')) event.text = plain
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
  const visit=run?.workspaceRun
  const position=job.steps?.indexOf(run)
  const previous=visit && position>0 && job.steps.slice(0,position).findLast(s=>
    s.step===run.step && s.workspaceRun?.visit===visit.visit &&
    s.workspaceRun?.stepId===visit.stepId && s.workspaceRun?.workspace===visit.workspace)
  const attempt=s=>esc([s.tool,modelOf(s),s.status,s.outcome].filter(Boolean).join(' · '))
  const comparison=previous?'<p class="note">Previous attempt · '+attempt(previous)+'<br>Latest attempt · '+attempt(run)+'</p>':''
  return text + comparison + actions + recent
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
  // An agent that wants to turn the job down waits here first: answer it, or stop the job and archive it.
  const rejection = !interrupted && job.workflow.destination === 'rejected' && job.actions.some(a => a.id === 'rework')
  const actions = JSON.stringify([job.actions, repositories, previewDecision])
  const copy = R('reply-notes')
  const revision = reviewKey(repo,job)
  const comments = reviewComments(revision)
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
    replyAsking = false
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
    if (!look || rejection && action.id === 'answer') continue
    const choice = document.createElement('button')
    choice.type = 'submit'; choice.value = action.id; choice.className = 'btn' + look.tone; choice.title = look.hint
    if (action.id === 'answer' && repositories && !repositories.length) {
      choice.type = 'button'
      choice.dataset.repoAdd = repo.teamId
      choice.dataset.name = repo.teamName
      choice.innerHTML = buttonLabel('plus', 'Add repository')
      choice.title = 'Add a repository to this workspace, then choose it for the job.'
      choice.onclick = () => openRepositoryDialog(choice, pollLoop)
    } else if (action.id === 'answer' && previewDecision) {
      choice.innerHTML = buttonLabel('save', 'Approve')
      choice.title = 'Accept this proposal and continue with your feedback.'
    } else if (rejection && action.id === 'rework') {
      choice.classList.add('primary')
      choice.innerHTML = buttonLabel('send', 'Send answer')
      choice.title = 'Sends your answer. The step looks at the job again.'
    } else if (rejection && action.id === 'cancel') {
      choice.type = 'button'
      choice.dataset.deleteCard = ''
      choice.innerHTML = buttonLabel('archive', 'Archive job')
      choice.title = 'Stops the job and moves it to the archive.'
    } else choice.innerHTML = buttonLabel(look.icon, action.label)
    row.append(choice)
    if (action.id === 'answer' && repositories) {
      const without = document.createElement('button')
      without.type = 'submit'; without.value = 'without'; without.className = 'btn'
      without.title = 'The job works with files only and does not ask again.'
      without.innerHTML = buttonLabel('details', 'Continue without repository')
      row.append(without)
    }
  }
  lockReply()
}
// No action in the form can be taken twice, or while an agent is being asked.
function lockReply() {
  const locked = replySending.has(replyKey(replyTarget)) || replyAsking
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
  if (!target || !agent || replySending.has(replyKey(target)) || replyAsking) return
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
    if (event.asksOwner || / for advice$/.test(event.text) && event.text.startsWith('Asked ')) break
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
  const choice = event.submitter, action = choice?.value, field = R('reply-repo-label').hidden ? R('reply-text') : R('reply-repo')
  const answer = action === 'without' ? WITHOUT_REPOSITORY : field.value.trim(), error = R('reply-error')
  if (!replyTarget || !action || replySending.has(replyKey(replyTarget)) || replyAsking) return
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
  const target = replyTarget, interruptedAt = target.interruptedAt, key = replyKey(target)
  const about = `<p><b>#${esc(target.job.split('-')[0])} · ${esc(target.title)}</b></p>`
  const send = async () => {
    if (target !== replyTarget || target.interruptedAt !== interruptedAt) throw Error('The job changed. Close this and look at it again.')
    replySending.add(key)
    lockReply()
    try {
      const res = await fetch('/api/workspace/answer', {method: 'POST',
        headers: {'Content-Type':'application/json', 'X-Kugg-Dashboard':'workspace'},
        body: JSON.stringify({...replyRequest(target), runner, answer, cancel: action === 'cancel', rework: action === 'rework', discardUnfinishedWork: action === 'discard', remember: R('reply-remember').checked})})
      if (!res.ok) throw new Error(await res.text())
    } finally {
      replySending.delete(key)
      lockReply()
    }
  }
  const question = runner ? {title: 'Resume on this runner?', icon: 'resume', tone: 'primary', action: 'Resume',
      html: '<p><b>' + esc(R('runner-choice').selectedOptions[0].textContent) + '</b></p><p>'
        + esc(R('runner-note').textContent) + '</p><p>If this runner goes offline before starting, stop the run to choose again.</p>'}
    : action === 'cancel' ? {title: 'Cancel this job?', icon: 'cancel', action: 'Cancel job', cancel: 'Keep job',
      html: `${about}<ul><li>The job is closed for good and cannot be resumed.</li><li>Nothing is merged. Kugg may remove the worktree and a remote branch marked as disposable.</li>${
        answer ? '<li>The text you wrote is not sent.</li>' : ''}</ul>`}
    : action === 'discard' ? {title: 'Discard unfinished work and retry?', icon: 'rework', action: 'Discard & retry',
      html: `${about}<ul><li>Uncommitted changes and untracked files in the runner worktree are removed. A saved recovery point will also be deleted.</li><li>Already committed work on the job branch stays intact, and the step starts clean.</li>${
        answer ? '<li>Your instructions will be sent with the retry.</li>' : ''}</ul>`}
    : null
  try {
    if (question) { if (!await confirmAction({...question, run: send})) return }
    else await once(choice, send)
  } catch (err) {
    error.textContent = err.message
    return
  }
  // Until the runner takes the answer, the question says it was sent instead of offering the form again.
  const entry = data.repos.find(r => r.id === target.workspace)?.jobs.find(e => e.job.id === target.job)
  replySent = {job: target.job, visit: target.visit, updated: entry?.job.updated}
  // The form may hold another job's answer by now.
  if (replyKey(replyTarget) === key) {
    replyTarget = null
    replyForm.remove()
    openText = null
  }
  if (open) refreshDrawer()
  pollLoop()
}
