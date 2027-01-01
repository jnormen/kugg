// The browser doesn't own a runner. The server offers only eligible machines for this retry.
const FactoryRunners = (() => {
  async function get(query = '') {
    const response = await fetch('/api/runners' + query, {cache:'no-store'})
    if (!response.ok) throw new Error('Runner status unavailable. Try again.')
    return response.json()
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
    return commit + (!usesRepository(repo, job) ? 'Only files reported to the server follow the job.' : 'Unpushed work stays on the original machine.')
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
      + '<form method="dialog"><footer><button class="btn">'+buttonLabel('close','Close')+'</button><button type="button" class="btn primary" data-label="Copy command" autofocus>'+buttonLabel('copy','Copy command')+'</button></footer></form>'
    const copy = dialog.querySelector('[data-label]')
    copy.onclick = () => once(copy, () => copyToClipboard(command, copy))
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
      }
    }
    refresh.onclick = () => once(refresh, load)
    refresh.onclick()
  }

  // The board hears of changes to jobs, never of a runner that went away. Ask only while a job has waited a minute:
  // a runner that is about to connect must not look like a missing one.
  const WAIT_BEFORE_ASKING = 60000, ASK_EVERY = 5000
  let missing = new Set(), asked = 0
  const noneOnline = job => missing.has(job.id)
  // kugg start brings back the personal runner of a local server only.
  const startsHere = job => !job.teamRuns && ['localhost', '127.0.0.1'].includes(location.hostname)
  async function watchWaits(draw) {
    if (DEMO_MODE || !activeWorkspace || document.hidden || Date.now() - asked < ASK_EVERY) return
    const waits = allJobs().map(e => e.job).filter(job => waitingForRunner(job) && now() - ms(waitStart(job)) >= WAIT_BEFORE_ASKING)
    if (!waits.length && !missing.size) return
    asked = Date.now()
    let online = null
    try { online = waits.length ? (await get('?workspace=' + encodeURIComponent(activeWorkspace))).runners.filter(r => r.online) : [] } catch { /* unknown is not offline */ }
    const before = [...missing].join()
    missing = new Set(online ? waits.filter(job => !online.some(r => Boolean(r.team) === Boolean(job.teamRuns))).map(job => job.id) : [])
    if ([...missing].join() === before) return
    await released
    draw()
    tick()
  }

  let timer, generation = 0
  function leave() { clearTimeout(timer); generation++ }

  function queueLines(waiting) {
    return waiting.slice().sort((a,b)=>ms(a.offered)-ms(b.offered)).map((task,i)=>queuedStep(task,i+1)).join('')
  }

  const jobOf = task => task.card && allJobs().find(e => e.job.id === task.card && e.repo.workspaceId === task.board)?.job
  const taskName = task => { const job = jobOf(task); return task.agent || (job ? '#' + job.id.split('-')[0] + ' ' + job.title : task.card) }

  function queuedStep(task, position) {
    const detail=task.agent ? 'Agent' : task.board+' / '+task.step
    const target=task.team?'Team':'Personal'
    const match=task.targetBusy?'Waiting for the target branch':task.matching===0?'No matching runner online':'Waiting for a runner to finish other work'
    return `<div class="rn-task"><b>${position} · ${esc(taskName(task))}</b>
      <small>${esc(detail)} · ${esc(task.cli ? 'needs '+harnessName(task.cli) : 'Any CLI')} · ${target} · ${match} · Queued ${since(task.offered)} ago</small></div>`
  }

  function capacity(runners) {
    const online = runners.filter(r=>r.online)
    if (!online.length) return 'No runners online'
    if (online.some(r=>r.capacity===0)) return ''
    if (online.some(r=>!Number.isFinite(r.capacity))) return 'Capacity unknown'
    const limit=online.reduce((sum,r)=>sum+r.capacity,0)
    return 'Up to '+limit+(limit===1?' step':' steps')+' at once'
  }

  // What a machine works on, with the same clock as the job's card when the job is on this page.
  function runningTask(task) {
    const started=(jobOf(task)?.steps || []).filter(s=>s.status==='running').map(s=>s.started).sort()[0]
    return `<li><span class="wk-ring" aria-hidden="true"></span>${task.cli?harnessLogo(task.cli):''}<span>${esc(taskName(task))} <small>· ${esc(task.agent?'Agent':task.step)}</small></span>
      ${started?`<time data-worked="0" data-from="${esc(started)}"></time>`:''}</li>`
  }

  const shownTasks=6
  function machine(r) {
    const [name,...id]=r.name.split(' · '), limit=Number.isFinite(r.capacity) && r.capacity>0 ? r.capacity : 0
    const tasks=r.tasks || [], more=r.active-Math.min(tasks.length,shownTasks)
    const about=[r.team?'Team runner':'Personal runner',...id,limit?'up to '+limit+(limit===1?' step':' steps')+' at once':''].filter(Boolean)
    const work=r.active ? `<p class="rn-load">${esc(r.active)}${limit?' / '+limit:''} running</p><ul>${tasks.slice(0,shownTasks).map(runningTask).join('')}</ul>${more>0?`<p>and ${more} more</p>`:''}`
      : r.online ? '<p>Idle.'+(r.polling && r.clis.some(cli=>r.signedIn?.[cli]!==false)?' Ready for the next step.':'')+'</p>' : r.lastSeen ? '<p>Last seen '+since(r.lastSeen)+' ago</p>' : '<p>Not seen yet</p>'
    return `<article class="unit ${!r.online?'off':r.active?'busy':''}">
      <div class="unit-top"><span class="unit-av host">${actionIcon(r.team?'server':'laptop')}<span class="unit-led" aria-hidden="true"></span></span>
        <div><h3>${esc(name)}</h3><p>${esc(about.join(' · '))}</p></div>${statePill(r.online?'ok':'',r.online?'Online':'Offline')}</div>
      <ul class="rn-tools" aria-label="Agent CLIs">${r.clis.map(cli=>`<li>${harnessLogo(cli)}${esc(harnessName(cli))}${r.signedIn?.[cli]===false?'<small>Not signed in</small>':''}</li>`).join('')
        || `<li>${r.active?'Awaiting runner details':'No agent CLI'}</li>`}</ul>
      <div class="rn-work">${work}</div></article>`
  }

  function machines({runners,waiting=[]}) {
    const online=runners.filter(r=>r.online).length
    const active=runners.reduce((n,r)=>n+r.active,0)
    const summary=capacity(runners)
    return countStrip([[online,'online'],[runners.length-online,'offline'],[active,'running',active?'busy':''],[waiting.length,'queued']],'rn-stats')
      + (waiting.length?`<section class="rn-queue"><h2>Waiting for a runner</h2>${queueLines(waiting)}</section>`:'')
      + (runners.length?`<div class="unit-head"><h2>Machines</h2></div><section class="unit-grid rn-machines">${runners.map(machine).join('')}</section>`
        : '<div class="ag-empty"><h2>No recent runners</h2><p>Open Kugg on the machine with your CLI or connect a team runner.</p></div>')
      + (summary?`<p class="ag-caption">${summary}</p>`:'')
  }

  function render(diagnostics=false) {
    $('monitor-scope').textContent='Workspace execution'
    if ($('rn-list')) return
    $('monitor-controls').replaceChildren()
    const host=$('monitor-body')
    host.innerHTML='<div id="rn-list">Checking runners…</div>'
    const list=$('rn-list'), ticket=++generation
    const health = diagnostics ? FactoryHealth.mount(list) : null
    if (DEMO_MODE) {
      if (health) health(null, 'Demo · no live runners')
      else list.innerHTML='<p class="lane-empty">Connect to a Kugg server to see live runners.</p>'
      return
    }
    async function refresh() {
      if(ticket!==generation || !list.isConnected) return
      if(!document.hidden) {
        try {
          const status=await get('?workspace='+encodeURIComponent(activeWorkspace))
          if(ticket!==generation || !list.isConnected) return
          if (health) health(status)
          else setHtml(list,machines(status))
          tick()
        } catch(error) {
          if(ticket!==generation || !list.isConnected) return
          if (health) health(null,error.message)
          else setHtml(list,esc(error.message))
        }
      }
      timer=setTimeout(refresh,5000)
    }
    refresh()
  }

  return {get, capacity, updateCard, watchWaits, noneOnline, startsHere, contactDeadline, offer, cliButton, showCommand, render, leave}
})()

