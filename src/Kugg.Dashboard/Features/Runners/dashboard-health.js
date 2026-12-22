'use strict'

const FactoryHealth = (() => {
  function support(r, id) {
    const flags = r.measurements?.[id]
    if (!flags) return ''
    const names = ['tokens','model','cost','tools','turns','modelBreakdown','usageUpdates','toolOutput'].filter(key => flags[key])
      .map(key=>key.replace(/[A-Z]/g,c=>' '+c.toLowerCase()))
    return '<small>'+esc(id)+' can report '+(names.join(', ') || 'no optional measurements')+'</small>'
  }

  const name = id => Object.hasOwn(SOURCE_MARKS,id) ? SOURCE_MARKS[id].name : id
  const count = (n,what) => n+' '+what+(n===1?'':'s')
  const facts = pairs => '<dl>'+pairs.map(([label,value]) =>
    '<dt>'+esc(label)+'</dt><dd>'+esc(value)+'</dd>').join('')+'</dl>'
  const advice = text => '<div class="hc-action">'+esc(text)+'</div>'
  const paragraph = text => '<p>'+esc(text)+'</p>'
  const title = text => '<h3>'+esc(text)+'</h3>'
  const elapsed = date => {
    const minutes = Math.floor((now()-ms(date))/60000)
    return minutes>=1 && minutes<60 ? count(minutes,'minute') : ago(date)
  }

  function queueCheck(waiting,online) {
    const blocked = task => !task.targetBusy && task.matching===0
    const stuck = waiting.filter(blocked).length
    const reading = stuck ? count(stuck,'step')+(stuck===1?' has':' have')+' no matching runner'
      : waiting.length ? count(waiting.length,'step')+' waiting' : 'No steps waiting'
    if (!waiting.length) return {reading,detail:title('Queue is empty')+paragraph('No steps are waiting for a runner or a target branch.')}
    const ordered = [...waiting].sort((a,b)=>Number(blocked(b))-Number(blocked(a)) || ms(a.offered)-ms(b.offered))
    const detail = ordered.map(task => {
      const role = task.team?'team':'personal'
      const cli = task.cli ? name(task.cli) : ''
      const machines = online.filter(r=>Boolean(r.team)===Boolean(task.team))
      let reason, next = ''
      if (task.targetBusy) reason = 'Waiting for the target branch'
      else if (!blocked(task)) reason = 'Waiting for a matching runner to take the step'
      else if (!machines.length) {
        reason = 'No '+role+' runner online'
        const needs = [cli,task.usesRepository && 'access to the job’s repository'].filter(Boolean)
        next = 'Start a '+role+' runner'+(needs.length?' with '+needs.join(' and '):'')+'.'
      } else {
        reason = 'No matching '+role+' runner'
        next = 'Check the runner’s workspace access'+(task.usesRepository?', repository checkout':'')+' and installed CLI.'
      }
      const explain = blocked(task) && !machines.length && online.length===1
        ? paragraph('This step needs a '+role+' runner. The only runner online is '+(online[0].team?'a team runner.':'personal.')) : ''
      const target = task.agent ? [['Agent',task.agent]] : [['Job',task.card],['Board',task.board],['Step',task.step]]
      return title(reason)+explain+facts([...target,['Harness',cli||'Any'],['Waiting',elapsed(task.offered)]])+(next?advice(next):'')
    }).join('')
    return {reading,detail,issue:stuck>0}
  }

  function runnerCheck(runners,online) {
    if (!online.length) return {issue:true,reading:'None online',detail:title('No runners online')+
      paragraph('Queued steps need an eligible runner.')+advice('Run kugg start for a local server or check your remote connection with kugg server.')}
    const running = runners.reduce((n,r)=>n+r.active,0)
    const summary = online.length>1 && FactoryRunners.capacity(runners)
    const detail = (summary ? paragraph(summary) : '') + online.map(r=>{
      const kind = r.team?'team':'personal'
      return title(r.name)+paragraph(r.capacity?'This '+kind+' runner can take up to '+count(r.capacity,'step')+' at once.'
        :r.capacity===0?'This '+kind+' runner has no step limit.':'This '+kind+' runner has not reported its capacity.')+facts([
          ['Status','Online'],['Last seen',r.lastSeen?ago(r.lastSeen)+' ago':'Unknown'],
          ['Running',r.active+(r.capacity?' of '+r.capacity:'')],['Harnesses',r.clis.map(name).join(', ') || 'None reported']])
    }).join('')
    return {reading:online.length+' online · '+running+' running',detail}
  }

  function attempts(boards) {
    const records = []
    for (const {job,repo} of allJobs(boards)) {
      const seen = new Set()
      for (const [index,run] of (job.steps||[]).entries()) {
        if (!run.tool || isToolRun(run)) continue
        records.push({run,job:job.id,first:!seen.has(run.tool),key:run.attemptId ||
          JSON.stringify([repo.id,job.id,run.step,run.tool,run.started,index])})
        seen.add(run.tool)
      }
    }
    return records.sort((a,b)=>(ms(b.run.started)||0)-(ms(a.run.started)||0))
  }

  function modelInfo(run) {
    const values = [run.requestedModel && 'Requested '+run.requestedModel,modelReason(run),
      run.models?.length && 'Reported '+run.models.join(', ')]
    return values.filter(Boolean).join(' · ') || 'Model not reported'
  }

  function timings(records) {
    const samples = records.filter(({run})=>Number.isFinite(run.firstActivityMs) && run.firstActivityMs>=0)
    if (!samples.length) return ''
    const sample = first => {
      const times = samples.filter(r=>r.first===first).map(r=>r.run.firstActivityMs).sort((a,b)=>a-b)
      return times.length ? Math.round(median(times))+' ms ('+times.length+')' : '—'
    }
    return paragraph('Median to first activity · first attempt '+sample(true)+' · later attempts '+sample(false))
  }

  function toolChecks(online,records) {
    const tools = [...new Set(online.flatMap(r=>r.clis))].sort().map(id=>{
      const machines = online.filter(r=>r.clis.includes(id))
      const runs = records.filter(r=>r.run.tool===id)
      const latest = runs[0]?.run
      return {id,machines,runs,latest}
    })
    const failed = tools.filter(t=>t.latest?.connectionFailed || t.machines.some(r=>r.signedIn?.[t.id]===false))
    const rejected = tools.filter(t=>t.latest?.modelRejected)
    const harnesses = {
      issue:failed.length>0 || (!tools.length && !!online.length),
      unknown:!online.length,
      reading:failed.length ? failed.map(t=>name(t.id)).join(', ')+(failed.length===1?' needs':' need')+' attention' : tools.length ? tools.length+' installed' : 'None reported',
      detail:title(tools.length ? tools.length+(tools.length===1?' harness':' harnesses')+' installed' : 'No harness reported')+
        (!tools.length ? paragraph('Check that a runner is online and can find the agent CLI.') : '')+
        tools.map(({id,machines,latest})=>{
          const signedOut = machines.some(r=>r.signedIn?.[id]===false)
          const status = machines.map(r=>[r.name,r.signedIn?.[id]===false?'Signed out':r.signedIn?.[id]?'Signed in':'Sign-in unknown'])
          return title(name(id))+(latest?.connectionFailed ? paragraph('Latest attempt failed to connect. Check the CLI connection on the runner.') : '')+
            (signedOut ? paragraph('Sign in to the CLI on the runner marked signed out.') : '')+facts(status)+
            machines.map(r=>support(r,id)).join('')
        }).join('')
    }
    const observed = tools.filter(t=>t.latest)
    const models = {
      issue:!!rejected.length,unknown:!observed.length,
      reading:rejected.length ? 'Model rejected by '+rejected.map(t=>name(t.id)).join(', ') :
        observed.length?'No rejections on latest runs':'No runs reported',
      detail:title('Latest model requests')+(observed.length ? observed.map(({id,latest,runs})=>
        facts([[name(id),modelInfo(latest)]])+(latest.modelRejected ?
          advice('The requested model was rejected. Check model access for this CLI on the runner.'):'')+timings(runs)).join('') :
        paragraph('No agent runs recorded for the online harnesses.'))
    }
    return {harnesses,models}
  }

  function checks(status,message,boards,records) {
    const runners = status?.runners||[], online = runners.filter(r=>r.online)
    const unavailable = {reading:'Unavailable',unknown:true,detail:title(message)+paragraph('Runner and queue data cannot be verified.')}
    const {harnesses,models} = toolChecks(online,records)
    const problems = boards.filter(b=>b.configurationError)
    const configured = {
      issue:!!problems.length,unknown:!boards.length,
      reading:problems.length ? count(problems.length,'configuration error') : boards.length ? boards.length+' loaded' : 'No boards yet',
      detail:problems.length ? title('Board configuration errors')+facts(problems.map(b=>[b.name||b.id,b.configurationError]))+
        advice('Correct the reported configuration and reload the board.') :
        boards.length ? title(count(boards.length,'board')+' loaded')+paragraph('No board configuration errors were reported.') :
        title('No boards in this workspace')
    }
    return [
      {id:'queue',label:'Job queue',...(status?queueCheck(status.waiting||[],online):unavailable)},
      {id:'runners',label:'Runners',...(status?runnerCheck(runners,online):unavailable)},
      {id:'harnesses',label:'Harnesses',topic:'healthHarnesses',...(status?harnesses:unavailable)},
      {id:'models',label:'Models',...(status?models:unavailable)},
      {id:'boards',label:'Boards',topic:'healthBoards',...configured}
    ]
  }
  function history() {
    const bars = $('health-bars'), log = $('health-log')
    let recent = [], selected
    function show() {
      const record = recent.find(r=>r.key===selected)
      log.hidden = !record
      if (record) {
        const {run,job} = record
        log.textContent = [job,run.step,name(run.tool),ago(run.started)+' ago',record.label,modelInfo(run)].filter(Boolean).join(' · ')
      }
      for (const [i,bar] of [...bars.children].entries()) bar.setAttribute('aria-pressed',String(recent[i]===record))
    }
    bars.onclick = event=>{
      const button = event.target.closest('button')
      if (!button) return
      selected = recent[button.dataset.index].key
      show()
    }
    return records=>{
      recent = records.filter(r=>r.run.started && Number.isFinite(ms(r.run.started))).slice(0,40).reverse()
      let errors = 0
      const html = recent.map((record,i)=>{
        const {run} = record
        const failure = run.connectionFailed, rejected = run.modelRejected
        if (failure || rejected) errors++
        record.label = failure?'Connection failed':rejected?'Model rejected':'No connection or model error reported'
        const text = esc([name(run.tool),record.job,new Date(run.started).toLocaleString(),record.label].join(' · '))
        return `<button data-index="${i}" class="${failure?'failed':rejected?'rejected':''}" title="${text}" aria-label="${text}">${failure?'×':rejected?'!':''}</button>`
      }).join('')
      $('health-count').textContent = recent.length ? count(errors,'error')+' in '+count(recent.length,'attempt') : 'No attempts recorded'
      $('health-plot').hidden = !recent.length
      const focused = bars.contains(document.activeElement) && document.activeElement.dataset.index
      setHtml(bars,html)
      if (focused && !bars.contains(document.activeElement)) bars.children[focused]?.focus({preventScroll:true})
      show()
    }
  }

  function mount(host) {
    host.className='hc'
    host.innerHTML=`
      <div id="health-grid">
        <div class="hc-heading"><div class="hc-pair"><h2>Checks ${handbookHelp('health')}</h2><small id="health-age">Checking…</small></div>
          <div class="hc-labels"><span>Check</span><span>Reading</span></div></div>
        <section id="health-detail"><div class="hc-signal"></div><div class="hc-answer"></div><span class="hc-help"></span></section>
        <section id="health-history">
          <div class="hc-pair"><div><h2>Agent run history ${handbookHelp('attempts')}</h2>
            <small>Connection failures and rejected models</small></div><strong id="health-count"></strong></div>
          <div id="health-plot" hidden>
            <div id="health-bars"></div>
            <div class="hc-legend"><small>Oldest</small><div><span>No connection or model error</span><span class="rejected">Model rejected</span><span class="failed">Connection failed</span></div><small>Newest</small></div>
            <div id="health-log" role="status" hidden></div>
          </div>
        </section>
      </div>`
    const grid = $('health-grid'), detail = $('health-detail'), updateHistory = history()
    const buttons = new Map()
    let rows = [], selected
    function select() {
      const row = rows.find(row=>row.id===selected) || rows.find(row=>row.issue) || rows[1]
      for (const [id,button] of buttons) button.setAttribute('aria-pressed',String(row.id===id))
      const current = buttons.get(row.id)
      if (current.nextElementSibling!==detail) current.after(detail)
      detail.dataset.state = current.dataset.state
      detail.setAttribute('aria-label',row.label)
      setHtml(detail.querySelector('.hc-signal'),icon(row.issue?'limits':row.unknown?'context':'done')+row.label)
      setHtml(detail.querySelector('.hc-answer'),row.detail)
      setHtml(detail.querySelector('.hc-help'),handbookHelp(row.topic||row.id))
    }
    function add(row) {
      const button = document.createElement('button')
      button.dataset.check = row.id
      button.setAttribute('aria-controls','health-detail')
      button.onclick = ()=>{ selected = row.id; select() }
      button.onkeydown = event=>{
        const offset = {ArrowDown:1,ArrowUp:-1,j:1,k:-1}[event.key]
        if (!offset) return
        event.preventDefault()
        const index = rows.findIndex(r=>r.id===row.id)
        const next = buttons.get(rows[(index+offset+rows.length)%rows.length].id)
        next.click()
        next.focus()
      }
      $('health-history').before(button)
      buttons.set(row.id,button)
      return button
    }
    return (status,message)=>{
      const boards = repoSources(), records = attempts(boards)
      rows = checks(status,message,boards,records)
      for (const row of rows) {
        const button = buttons.get(row.id) || add(row)
        button.dataset.state = row.issue?'warn':row.unknown?'unknown':'ok'
        setHtml(button,'<strong>'+row.label+'</strong><span>'+esc(row.reading)+'</span>'+
          '<svg class="i" viewBox="0 0 24 24" aria-hidden="true"><path d="m9 6 6 6-6 6"/></svg>')
      }
      const issues = rows.filter(r=>r.issue).length
      const summary = message || (issues ? count(issues,'issue')+(issues===1?' needs':' need')+' attention' :
        rows.some(r=>r.unknown)?'Some checks unavailable':'No current issues')
      const state = message?'unknown':issues?'warn':rows.some(r=>r.unknown)?'unknown':'ok'
      const badge = `<span class="hc-summary" role="status" data-state="${state}">${icon(state==='warn'?'limits':state==='unknown'?'context':'done')}${esc(summary)}</span>`
      const controls = $('monitor-controls')
      if (controls.textContent!==summary) controls.innerHTML = badge
      const age = $('health-age')
      age.textContent = status ? 'Updated just now' : 'Unavailable'
      const updated = new Date(now()).toISOString()
      // If polling stalls or the tab goes into the background, keep showing the age of the last response.
      if (status) setTimeout(()=>{
        if (age.isConnected && age.dataset.updated===updated) age.innerHTML = 'Updated '+since(updated)+' ago'
      }, 10000)
      age.dataset.updated = updated
      select()
      updateHistory(records)
    }
  }

  return {mount}
})()
