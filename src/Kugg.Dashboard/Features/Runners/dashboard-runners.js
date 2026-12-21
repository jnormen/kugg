// The browser doesn't own a runner. The server offers only eligible machines for this retry.
const FactoryRunners = (() => {
  async function get(query = '') {
    const response = await fetch('/api/runners' + query, {cache:'no-store'})
    if (!response.ok) throw new Error('Runner status unavailable. Try again.')
    return response.json()
  }

  const role = r => (r.team?'Team':'Personal') + (r.checkouts==null?'':' · '+r.checkouts+(r.checkouts===1?' repository':' repositories'))
  const recovery = r => r.team || r.recoveryEnabled==null ? '' : ' · Recovery '+(r.recoveryEnabled?'on':'off')
  const tools = r => r.clis.join(' · ') || (r.active?'Awaiting runner details':'No agent CLI')

  function support(r, clis=r.clis) {
    return clis.map(id => {
      const flags = r.measurements?.[id]
      if (!flags) return ''
      const names = ['tokens','model','cost','tools','turns','modelBreakdown','usageUpdates','toolOutput'].filter(key => flags[key])
        .map(key=>key.replace(/[A-Z]/g,c=>' '+c.toLowerCase()))
      return '<small>'+esc(id)+' can report '+(names.join(', ') || 'no optional measurements')+'</small>'
    }).join('')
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
            + '<small>' + role(r) + ' · ' + esc(tools(r)) + recovery(r) + '</small>' + support(r)
            + '<small>' + r.active + ' active · Last seen ' + since(r.lastSeen) + ' ago</small></section>'
        }).join('') || '<p>No recent runners. Open Kugg on the machine with your checkout and use <b>server</b> to check its connection.</p>')
        tick()
      } catch (error) { setHtml(list, esc(error.message)) }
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
      + '<form method="dialog"><footer><button type="button" class="btn primary" data-label="Copy command" autofocus>'+buttonLabel('copy','Copy command')+'</button><button class="btn">Close</button></footer></form>'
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
      refresh.disabled = true
      refresh.setAttribute('aria-busy','true')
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
      } finally {
        if (replyTarget === target) {
          refresh.disabled = false
          refresh.removeAttribute('aria-busy')
        }
      }
    }
    refresh.onclick = load
    load()
  }

  let timer, generation = 0
  function leave() { clearTimeout(timer); generation++ }

  function queueLines(waiting) {
    return waiting.slice().sort((a,b)=>ms(a.offered)-ms(b.offered)).map((task,i)=>runLine(task,i+1)).join('')
  }

  function runLine(task, waiting) {
    const name=task.agent || task.card
    const detail=task.agent ? 'Agent' : task.board+' / '+task.step
    const target=task.team?'Team':'Personal'
    const match=task.targetBusy?'Waiting for the target branch':task.matching===0?'No matching runner online':'Waiting for a runner to finish other work'
    return `<div class="rn-task"><div>${icon(task.agent?'bot':'job')}<b>${waiting?waiting+' · ':''}${esc(name)}</b></div>
      <small>${esc(detail)} · ${esc(task.cli || 'Any CLI')}${waiting?' · '+target:''}</small>
      ${waiting?`<small>${match} · Queued ${since(task.offered)} ago</small>`:''}</div>`
  }

  function capacity(runners) {
    const online = runners.filter(r=>r.online)
    if (!online.length) return 'No runners online'
    if (online.some(r=>!Number.isFinite(r.capacity))) return 'Capacity unknown'
    const limit=online.reduce((sum,r)=>sum+r.capacity,0)
    return 'Up to '+limit+(limit===1?' step':' steps')+' at once'
  }

  function machines({runners,waiting=[]}) {
    const online=runners.filter(r=>r.online).length
    const active=runners.reduce((n,r)=>n+r.active,0)
    return `<div class="ag-stats rn-stats">
      <div>Online<strong>${online}</strong></div><div>Offline<strong>${runners.length-online}</strong></div>
      <div>Running<strong>${active}</strong></div><div>Queued<strong>${waiting.length}</strong></div></div>
      ${waiting.length?`<section class="rn-queue"><h2>Waiting for a runner</h2><p>Oldest first. Eligibility determines which job starts next.</p>${queueLines(waiting)}</section>`:''}
      <section class="ag-list rn-machines">${runners.map(r=>{
        const state=!r.online?'Offline':r.active?'Running':'Online'
        return `<article><div><strong>${esc(r.name)}</strong>
          <small>${role(r)}</small>
          <small>${esc(tools(r))}${r.skillOpt?' · SkillOpt':''}</small>${support(r)}</div>
          <div><span class="ag-status ${!r.online?'stopped':r.active?'running':'completed'}">${state}</span>
            <small>${r.polling?'Polling for work':'Last seen '+since(r.lastSeen)+' ago'}</small>
            <small>${r.capacity?r.active+' running · Limit '+r.capacity:r.active+' active'}${recovery(r)}</small></div>
          <div>${r.tasks?.map(t=>runLine(t,false)).join('') || '<small>No active work</small>'}</div></article>`
      }).join('') || '<div class="ag-empty"><h2>No recent runners</h2><p>Open Kugg on the machine with your CLI or connect a team runner.</p></div>'}</section>
      <p class="ag-caption">${capacity(runners)} across online runners. Other workspaces may share this limit. A job also needs the right tools and access. Work in this workspace · Refreshes every 5 seconds. A runner stays online for two minutes after last contact and disappears after ten minutes.</p>`
  }

  function health({runners,waiting=[]},message) {
    const boards=repoSources(), jobs=allJobs(boards)
    const problems=boards.filter(b=>b.configurationError)
    const blocked=jobs.filter(inInbox).sort(byUrgency)
    const runs=jobs.flatMap(e=>e.job.steps||[]).filter(s=>!isToolRun(s) && s.tool)
    const first=new Set()
    for(const {job} of jobs) {
      const seen=new Set()
      for(const run of job.steps||[]) {
        if(seen.has(run.tool)) continue
        seen.add(run.tool)
        first.add(run)
      }
    }
    function startup(records) {
      const timed=records.filter(r=>Number.isFinite(r.firstActivityMs) && r.firstActivityMs>=0)
      if(!timed.length) return ''
      const sample=rows=>rows.length?Math.round(median(rows.map(r=>r.firstActivityMs).sort((a,b)=>a-b)))+' ms ('+rows.length+')':'Unknown'
      return '<small>Median to first activity · First attempt per job '+sample(timed.filter(r=>first.has(r)))+
        ' · Later attempts '+sample(timed.filter(r=>!first.has(r)))+'</small>'
    }
    const online=runners.filter(r=>r.online)
    const tools=new Set(online.flatMap(r=>r.clis))
    const running=runners.reduce((n,r)=>n+r.active,0)
    const unmatched=waiting.filter(task=>task.matching===0 && !task.targetBusy)
    const issues=runs.filter(s=>tools.has(s.tool))
      .filter(s=>Number.isFinite(ms(s.started))).sort((a,b)=>ms(b.started)-ms(a.started))
    const group=(title,link,label,body)=>'<section><div class="jobs-head"><h2>'+title+'</h2><a href="#view-'+link+'">'+label+'</a></div>'+body+'</section>'
    const harnesses=[...tools].sort().map(id=>{
      const machines=online.filter(r=>r.clis.includes(id))
      const records=runs.filter(s=>s.tool===id)
      const latest=issues.find(s=>s.tool===id)
      const warning=latest?.connectionFailed?'Latest attempt failed to connect. Check access on the runner.':
        latest?.modelRejected?'Latest attempt could not use the requested model. Check the selection.':''
      const choices=[...new Set(records.map(s=>[
        s.requestedModel?'Requested '+s.requestedModel:s.modelSource?'':'Request unknown',s.modelSource,
        s.models?.length?'Reported '+s.models.join(', '):'Model not reported'
      ].filter(Boolean).join(' · ')))]
      return '<article><strong>'+esc(id)+'</strong> · '+esc(machines.map(r=>r.name).join(', '))+
        (warning?'<p>'+warning+' · '+esc(ago(latest.started))+' ago</p>':'')+
        '<details data-tool="'+esc(id)+'"><summary>Models and measurements</summary>'+
        machines.map(r=>support(r,[id])).join('')+
        '<small>Observed choices · '+esc(choices.join(' / ') || 'None yet')+'</small>'+startup(records)+'</details></article>'
    }).join('')
    const readiness=problems.map(b=>'<p>'+esc(b.workspaceName)+' · '+esc(b.configurationError)+'</p>').join('') ||
      (boards.length?'<p>'+boards.length+(boards.length===1?' board':' boards')+' · No configuration errors reported</p>':'<p>Create a board to define the work.</p>')
    const [title,advice,link,label]=
      problems.length?['Board configuration needs attention',readiness,'workspaces','Check boards']:
      !boards.length?['Set up your first board','Choose a template or create your own workflow.','workspaces','Set up a board']:
      blocked.length?[blocked.length===1?'1 job needs you':blocked.length+' jobs need you',esc(nextAction(blocked[0])),'inbox','Open Inbox']:
      message?[esc(message),'Check the runner connection before starting work.','runners','View runners']:
      !online.length?['No runners online','Run <code>kugg start</code> on the machine with your agent CLI.','runners','Check runners']:
      unmatched.length?['No matching runner','Check the required tool, repository and access for the waiting work.','runners','Check queue']:
      !tools.size?['No agent tools reported','Connect a runner with the CLI you want to use.','runners','Check runners']:
      waiting.length?['Work is waiting','Check the queue for the reason each step is waiting.','runners','View queue']:
      ['No jobs waiting',running?'Work is in progress. Follow individual steps in Jobs.':'Open Home to start a job. Check tool access on the runner before the first run.',running?'jobs':'overview',running?'View jobs':'Open Home']
    return '<div class="factory-health">'+group(title,link,label,'<div>'+advice+'</div>')+
      (blocked.length?group('Needs you','inbox','All in Inbox',blocked.slice(0,3).map(e=>'<p>'+jobLink(e)+' · '+esc(nextAction(e))+'</p>').join('')):'')+
      group('Work in this workspace','runners','View runners',
        (message?'<p>'+esc(message)+'</p>':'<p>'+running+' running · '+waiting.length+' waiting</p>')+
        (online.length?'<small>'+esc(capacity(runners))+', shared across workspaces. Each step needs a matching runner.</small>':'')+
        (waiting.length?queueLines(waiting):''))+
      group('Connected agent tools','agents','Manage agents',harnesses?
        harnesses+'<small>Sign-in and billing are unverified. Model preference follows the owner, member, step, card, then CLI default. Fallback can change the model used. <a href="#view-editor">Check model settings</a></small>':
        '<p>'+(message?'Availability unknown.':'No online runner reports an agent CLI. Run <code>kugg start</code> on the machine with the tool installed.')+'</p>')+
      group('Boards and connections','workspaces','Manage boards',(problems.length?'':readiness)+
        '<div data-projects></div><a href="#view-connections">Check connections</a>')+'</div>'
  }

  function render(diagnostics=false) {
    $('monitor-scope').textContent='Workspace execution'
    if ($('rn-list')) return
    $('monitor-controls').replaceChildren()
    const host=$('monitor-body')
    if(DEMO_MODE) { host.innerHTML=diagnostics?health({runners:[]},'Demo · no live runners'):'<p class="lane-empty">Connect to a Kugg server to see live runners.</p>';return }
    host.innerHTML='<div id="rn-list">Checking runners…</div>'
    const list=$('rn-list'), ticket=++generation
    let integrations=''
    function showProjects() {
      const target=list.querySelector('[data-projects]')
      if(target && ticket===generation && list.isConnected) setHtml(target,integrations)
    }
    if(diagnostics) FactoryConnections.post('list').then(({connections})=>{
      integrations=connections.map(({definition:{spec}})=>'<p>'+esc(spec.name)+' · '+esc(FactoryConnections.providerName(spec.provider))+' · Configured, access unverified</p>').join('') || '<p>No project integrations configured.</p>'
    }).catch(()=>{integrations='<p>Project settings unavailable.</p>'}).finally(showProjects)
    async function refresh() {
      if(ticket!==generation || !list.isConnected) return
      if(!document.hidden) {
        try {
          const status=await get('?workspace='+encodeURIComponent(activeWorkspace))
          if(ticket!==generation || !list.isConnected) return
          const expanded=new Set([...list.querySelectorAll('details[open]')].map(el=>el.dataset.tool))
          setHtml(list,diagnostics?health(status):machines(status))
          for(const el of list.querySelectorAll('details[data-tool]')) el.open=expanded.has(el.dataset.tool)
          tick()
        } catch(error) {
          if(ticket!==generation || !list.isConnected) return
          if(diagnostics) setHtml(list,health({runners:[]},error.message))
          else list.textContent=error.message
        }
        if(diagnostics) showProjects()
      }
      timer=setTimeout(refresh,5000)
    }
    refresh()
  }

  return {get, capacity, control, updateCard, contactDeadline, offer, cliButton, showCommand, render, leave}
})()
