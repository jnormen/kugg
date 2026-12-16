// The browser doesn't own a runner. The server offers only eligible machines for this retry.
const FactoryRunners = (() => {
  async function get(query = '') {
    const response = await fetch('/api/runners' + query, {cache:'no-store'})
    if (!response.ok) throw new Error('Runner status unavailable. Try again.')
    return response.json()
  }

  function show() {
    const dialog = document.createElement('dialog')
    dialog.className = 'skill-editor ws-dialog runner-list'
    dialog.setAttribute('aria-labelledby', 'runner-title')
    dialog.innerHTML = '<h2 id="runner-title">Runners</h2><p class="note">Personal and team runners on this server. Online means polling or seen within two minutes. <a href="/guide#recover-unfinished-code" target="_blank" rel="noopener">Set up encrypted recovery ' + actionIcon('external') + '</a></p>'
      + '<div data-machines>Loading…</div><form method="dialog"><footer><button class="btn" autofocus>Close</button></footer></form>'
    const list = dialog.querySelector('[data-machines]')
    let timer
    async function refresh() {
      try {
        const {runners} = await get()
        setHtml(list, runners.map(r => {
          const state = !r.online ? 'Offline' : r.active ? 'Running' : r.polling ? 'Polling' : 'Online'
          return '<section><strong>' + esc(r.name) + '</strong><span class="tag ' + (r.online ? 'good' : 'warn') + '">' + state + '</span>'
            + '<small>' + (r.team ? 'Team' : 'Personal') + ' · ' + esc(r.clis.join(', ') || 'No agent CLI') + ' · ' + r.checkouts + ' repos' + (r.team ? '' : r.recoveryEnabled ? ' · Recovery on' : ' · Recovery off') + '</small>'
            + '<small>' + r.active + ' active · Last seen ' + since(r.lastSeen) + ' ago</small></section>'
        }).join('') || '<p>No recent runners. Open Kugg on the machine with your checkout and use <b>server</b> to check its connection.</p>')
        tick()
      } catch (error) { list.textContent = error.message }
      if (dialog.open) timer = setTimeout(refresh, 5000)
    }
    dialog.onclose = () => { clearTimeout(timer); dialog.remove() }
    document.body.append(dialog)
    dialog.showModal()
    refresh()
  }

  function control(controls) {
    if (DEMO_MODE || !data.runners || controls.querySelector('[data-runners]')) return
    const button = document.createElement('button')
    button.type = 'button'
    button.className = 'btn'
    button.dataset.runners = ''
    button.textContent = 'Runners'
    button.setAttribute('aria-haspopup','dialog')
    button.onclick = show
    controls.prepend(button)
  }

  // Signals and the drawer must cross the contact threshold together, even
  // when a missing heartbeat means there is no new board snapshot.
  function contactDeadline(lease) {
    if (!lease?.leaseId) return Infinity
    return Math.min(lease.lastContact ? ms(lease.lastContact) + 30000 : Infinity,
      lease.expires ? ms(lease.expires) : Infinity)
  }

  const connectionHint = 'On your runner machine, run kugg start for a local server or kugg server to check a remote connection.'

  function updateCard() {
    const line = $('d-runner')
    const job = open && data.runners && !DEMO_MODE && findOpen()?.job
    const lease = job?.assignment
    const hint = $('d-recovery')
    const message = job && !job.ended && recoveryStatus(job)
    hint.hidden = !message
    if (message) {
      hint.dataset.state = message.state
      if (hint.firstElementChild.textContent !== message.text) hint.firstElementChild.textContent = message.text
    }
    line.hidden = !lease
    if (!lease) return
    const name = lease.runnerName || 'Runner'
    const left = Math.ceil((ms(lease.expires) - now()) / 1000)
    const delayed = now() >= contactDeadline(lease)
    line.classList.toggle('delayed', delayed)
    let text
    if (!lease.leaseId) text = lease.runnerId ? 'Waiting for ' + name + '. Stop the run to choose again.'
      : 'Waiting for a matching runner.' + (job.teamRuns ? '' : ' ' + connectionHint)
    else if (left <= 0) text = name + ' · Lease expired. Waiting for the server to update the step.'
    else if (delayed) text = name + ' · No contact for ' + ago(lease.lastContact) + '. Lease expires in ' + Math.floor(left / 60) + 'm ' + left % 60 + 's if contact stays lost.'
    else text = name + (lease.lastContact ? ' · Last contact ' + ago(lease.lastContact) + ' ago' : ' · Step leased')
    if (line.textContent !== text) line.textContent = text
  }

  function canResumeHere(job) {
    return !DEMO_MODE && data.runners && !job.teamRuns && job.startedBy && job.tool &&
      !job.assignment && job.actions?.some(a => a.id === 'resume')
  }

  function cliButton(repo, job) {
    if (!canResumeHere(job)) return ''
    return '<button type="button" class="btn" data-resume-here data-repo="' + esc(repo.id) +
      '" data-job="' + esc(job.id) + '" aria-haspopup="dialog">Resume in CLI</button>'
  }

  function recoveryStatus(job) {
    const saved = job.recovery?.savedAt
    if (saved && now() - ms(saved) >= 7 * 86400000)
      return {state:'warning', text:'Recovery point expired. Check the original worktree before retrying.'}
    const time = saved ? new Date(saved).toLocaleString(undefined, {dateStyle:'medium',timeStyle:'short'}) : ''
    if (job.recoveryStatus === 'skipped')
      return {state:'warning', text:'Recovery save skipped. ' + (saved ? 'Last saved ' + time + '.' : 'No recovery point saved.')}
    if (saved) {
      const prefix = job.recoveryStatus === 'restored' ? 'Restored draft from ' : 'Encrypted draft saved '
      return {state:'saved', text:prefix + time + ' · base ' + job.recovery.baseHead.slice(0, 10) + '. Requires the same recovery key.'}
    }
    if (job.assignment?.recoveryKeyId)
      return {state:'pending', text:job.recoveryStatus === 'clean' ? 'No eligible changes to save.' : 'Recovery enabled · no draft saved yet.'}
    return null
  }

  function usesRepository(repo, job) {
    const mode = repo.stepDefinitions?.[job.failedAt || job.stage]?.repository
    return mode === 'required' || (mode === 'optional' && !!job.repo)
  }

  function recoveryNote(repo, job) {
    const commit = job.publishedHead ? 'Last accepted commit ' + job.publishedHead.slice(0, 10) + '. ' : ''
    const recovery = recoveryStatus(job)
    if (recovery) return commit + recovery.text + ' Newer edits may still be local.'
    return commit + (!usesRepository(repo, job) ? 'Only files reported to the server follow the card.' : 'Unpushed work stays on the original machine.')
  }

  function showCommand(button) {
    const repo = data.repos.find(r => r.id === button.dataset.repo)
    const job = repo?.jobs.find(entry => entry.job.id === button.dataset.job)?.job
    if (!job || !canResumeHere(job)) return
    const origin = new URL(location.origin)
    if (origin.hostname === '127.0.0.1') origin.hostname = 'localhost'
    const command = '/factory resume here ' + job.id + ' on ' + repo.id + ' from ' + origin.origin + ' interruptedAt ' + job.updated
    const dialog = document.createElement('dialog')
    dialog.className = 'skill-editor ws-dialog resume-cli'
    dialog.setAttribute('aria-labelledby', 'resume-cli-title')
    dialog.innerHTML = '<h2 id="resume-cli-title">Resume in CLI</h2><p>On the destination computer, select the same Kugg server and enable your personal runner. Paste this into your agent CLI'
      + (!usesRepository(repo, job) ? '.' : ' in the matching checkout.') + '</p>'
      + '<pre class="cli-cmd"><code>' + esc(command) + '</code></pre>'
      + '<p class="note">This attempt keeps the same owner and agent. ' + esc(recoveryNote(repo, job)) + '</p>'
      + '<form method="dialog"><footer><button type="button" class="btn primary" data-label="Copy command" autofocus>Copy command</button><button class="btn">Close</button></footer></form>'
    const copy = dialog.querySelector('[data-label]')
    copy.onclick = () => copyToClipboard(command, copy)
    dialog.onclose = () => dialog.remove()
    document.body.append(dialog)
    dialog.showModal()
  }

  function offer(repo, job, target) {
    const block = R('reply-runner'), select = R('runner-choice'), note = R('runner-note'), refresh = R('runner-refresh')
    block.hidden = !canResumeHere(job)
    const options = R('runner-options'), status = R('runner-availability')
    options.open = false
    status.textContent = ''
    select.replaceChildren(new Option('Automatic · any matching runner', ''))
    if (block.hidden) return
    note.textContent = recoveryNote(repo, job)
    const summary = options.querySelector('summary')
    select.onchange = () => { summary.textContent = select.value ? 'Resume on ' + select.selectedOptions[0].textContent : 'Advanced options' }
    select.onchange()
    async function load() {
      status.textContent = 'Checking matching runners…'
      refresh.disabled = true
      try {
        const {targets} = await get('?' + new URLSearchParams({board:repo.id, job:job.id}))
        if (replyTarget !== target) return
        const previous = select.value
        const choices = targets.map(item => new Option(item.name, item.id))
        if (previous && !targets.some(item => item.id === previous))
          choices.push(new Option('Unavailable · choose again', previous))
        select.replaceChildren(new Option('Automatic · any matching runner', ''), ...choices)
        select.value = previous
        select.onchange()
        status.textContent = targets.length ? 'Matching personal runners online: ' + targets.length
          : 'No matching personal runner available to select. Resume queues the job until a runner can take it. ' + connectionHint
      } catch (error) {
        if (replyTarget === target) status.textContent = error.message
      } finally { if (replyTarget === target) refresh.disabled = false }
    }
    refresh.onclick = load
    load()
  }

  return {control, updateCard, contactDeadline, offer, cliButton, showCommand}
})()
