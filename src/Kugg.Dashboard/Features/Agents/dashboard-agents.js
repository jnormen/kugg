'use strict'

const FactoryAgents = (() => {
  let timer, snapshot, previous, epoch=0
  const time = stamp => stamp ? new Date(stamp).toLocaleString(undefined,{dateStyle:'medium',timeStyle:'short'}) : '—'
  const active = a => a.runs?.[0] && !a.runs[0].ended
  const icons = {
    new:'plus', save:'save', start:'play', run:'play', stop:'stop', edit:'edit', delete:'trash', close:'close',
    history:'clock', schedule:'clock', check:'retry', install:'download', optimize:'optimize', draft:'plus',
    apply:'save', revert:'rework', form:'tune', yaml:'code'
  }
  const button = (cmd,label,style='') => `<button type="button" class="btn ${style}" data-agent-action="${cmd}">${icons[cmd] ? buttonLabel(icons[cmd], label) : esc(label)}</button>`
  const options = items => items.map(([id,text])=>`<option value="${esc(id)}">${esc(text)}</option>`).join('')
  const post = (action,body={}) => request('/api/agents/'+action,{
    method:'POST', headers:{'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'},
    body:JSON.stringify({workspace:activeWorkspace,...body})
  })
  async function request(url,params={}) {
    const res=await fetch(url,{cache:'no-store',...params})
    if(!res.ok) throw Error(await res.text() || 'Request failed')
    return res.json()
  }
  const get = setup=>request('/api/agents?workspace='+encodeURIComponent(activeWorkspace)+'&setup='+setup)
  const metricsNotice = 'The model provider may receive metrics for up to 20 closed jobs from this workspace in the last 30 days, including job numbers, board, step, model and skill IDs. The summary excludes titles, file paths and file contents.'
  const optimizationNotice = 'The runner and model provider may receive the skill instructions, metrics, ratings and suggested improvements for up to 20 matching closed jobs from the last 30 days. Model calls may incur charges. Review suggestions before applying.'
  const executionName=s=>s.execution==='local'?'Local server':s.execution==='personal'?'Personal runner':'Team runner'
  const matching = (data,cli,repository)=>(data.personal||[]).filter(m=>m.clis.includes(cli) &&
    (repository==null || (m.skillOpt && m.repositories.includes(repository))))
  function confirmMachine(data,spec) {
    if(spec.execution!=='personal') return
    const available=matching(data,spec.cli,spec.repository).filter(m=>!spec.runner || spec.runner===m.id)
    if(!available.length) throw Error('No matching personal runner online. Check Runners and edit the agent.')
    if(available.length>1) throw Error('Several personal runners match. Edit the agent and choose a machine.')
    return available[0]
  }
  const risk = (s,machine)=>`<p>${executionName(s)}${machine?' · '+esc(machine.name):''} · ${esc(s.cli)} · ${esc(s.model)}</p>`+(s.task==='skillopt'
    ? `SkillOpt can send excerpts from up to five recent ${esc(s.source)} sessions for <strong>${esc(s.repository)}</strong>, project context and ${esc(s.skill)} instructions to the provider. Model calls may incur charges. Suggestions only. No automatic edits.`
    : s.task==='optimize' ? optimizationNotice : `${s.input==='card-metrics'?'<p>'+metricsNotice+'</p>':''}${s.execution!=='local'?'The runner receives the instructions and input.':'The CLI runs on this server.'} The agent uses ${esc(s.cli)} and its configured tools without interactive approvals. Model calls may incur charges.`)

  function modal(title,html,topic = 'agents') {
    const d=document.createElement('dialog')
    d.className='skill-editor ag-dialog'
    d.setAttribute('aria-label', title)
    d.innerHTML=`${dialogHeading(title,topic)}${html}<p class="ag-error" role="alert"></p>`
    d.onclose=()=>d.remove()
    document.body.append(d)
    d.showModal()
    return d
  }
  function showError(err) {
    const host=document.querySelector('.ag-dialog[open] .ag-error') || $('agents-error')
    if(host) host.textContent=err.message
    else modal('Agents',`<p>${esc(err.message)}</p><form method="dialog"><footer><button class="btn">${buttonLabel('close','Close')}</button></footer></form>`)
  }
  function leave() { clearTimeout(timer); epoch++; snapshot=previous=null }
  function render() {
    $('monitor-scope').textContent='Workspace automation'
    if($('agents-list')) return
    if(DEMO_MODE) { $('monitor-body').innerHTML='<p class="lane-empty">Open a local workspace to run agents.</p>';return }
    $('monitor-controls').innerHTML=button('new','New agent','primary')
    $('monitor-controls').querySelector('button').onclick=e=>once(e.currentTarget,()=>edit().catch(showError))
    $('monitor-body').innerHTML='<div id="agents-note" role="status"></div><div id="agents-error" role="alert" class="ag-error"></div><div id="agents-list" aria-live="polite">Loading agents…</div>'
    $('agents-list').onclick=e=>{
      const b=e.target.closest('[data-agent-action]')
      if(b) once(b,()=>action(b.dataset.agentAction,b.closest('[data-agent-id]')?.dataset.agentId).catch(showError))
    }
    refresh()
  }
  async function refresh() {
    clearTimeout(timer)
    const ticket=++epoch
    try {
      const data=await get(false)
      if(ticket!==epoch || !$('agents-list')) return
      snapshot=data
      const html=list(data), host=$('agents-list')
      if(previous!==html) {
        const focused=host.contains(document.activeElement)?document.activeElement:null
        const id=focused?.closest('[data-agent-id]')?.dataset.agentId
        previous=html
        host.innerHTML=html
        tick()
        if(focused) host.querySelector((id?'[data-agent-id="'+CSS.escape(id)+'"] ':'')+'[data-agent-action="'+focused.dataset.agentAction+'"]')?.focus({preventScroll:true})
      }
    } catch(e) { if(ticket===epoch) showError(e) }
    finally {
      if(ticket===epoch && monitorView==='agents')
        timer=setTimeout(()=>document.hidden?leaveAndResume():refresh(),snapshot?.agents.some(active)?2000:15000)
    }
  }
  function leaveAndResume() {
    document.addEventListener('visibilitychange',()=>{if(monitorView==='agents') refresh()},{once:true})
  }
  function list({agents,folder,skillOpt,local}) {
    const next=agents.map(a=>a.next).filter(Boolean).sort()[0]
    const issues=agents.filter(a=>a.stale || a.error || ['failed','interrupted'].includes(a.runs?.[0]?.status)).length
    const tool=skillOpt.installed?`Installed · v${esc(skillOpt.version)}${skillOpt.latest?' · PyPI '+esc(skillOpt.latest):''}`:'Optional, for CLI sessions · Python 3.10+'
    const running=agents.filter(a=>a.runs?.[0]?.status==='running').length
    return `${countStrip([[running,'running',running?'busy':''],[agents.filter(a=>a.next).length,'scheduled'],
        [issues,'needs attention',issues?'stop':''],[next?time(next):'–','next run']])}
      ${agents.length?`<div class="unit-head"><h2>Your agents</h2><small>${agents.length}</small></div>
        <section class="unit-grid ag-list">${agents.map(row).join('')}</section>`:`<section class="ag-list"><div class="ag-empty">${icon('bot')}
        <h2>Run a task on its own</h2><p>Write instructions in AGENT.md, choose a model and run manually or on a schedule.</p>
        ${button('new','Create your first agent','primary')}</div></section>`}
      <section class="ag-tools"><div class="unit-head"><h2>Skill optimization</h2><small>A tool, not an agent</small></div>
        <div class="ag-tool">${actionIcon('optimize')}<div><strong>Optimize skills</strong>
          <p>Use completed jobs and evaluations. SkillOpt is optional for CLI sessions.</p></div>
          <div class="ag-actions">${button('versions','Skill versions')+button('optimize','Optimize','primary')}</div></div>
        ${local?`<div class="ag-tool">${actionIcon('download')}<div><strong>SkillOpt</strong><p>${tool}</p></div>
          ${skillOpt.installed?button('check','Check version'):button('install','Install SkillOpt')}</div>`:''}</section>
      <p class="ag-caption">Schedules keep Kugg running when tabs close. Missed runs are skipped while the server is offline. Times are shown in your browser’s time zone.</p>
      <small class="ag-caption">Local agent files · ${esc(folder)}</small>`
  }
  function availableTools(data,place) {
    return place==='local'?data.localClis:place==='team' || place==='remote'?data.teamClis:
      [...new Set(data.personal.flatMap(machine=>machine.clis))]
  }
  // A common schedule in plain words; anything else keeps its cron expression.
  function scheduleWords({cron,timeZone}) {
    const [minute,hour,day,month,weekday,...rest]=cron.trim().split(/\s+/), zone=' '+timeZone
    const days={'*':'Every day','1-5':'Weekdays',0:'Sundays',1:'Mondays',2:'Tuesdays',3:'Wednesdays',4:'Thursdays',5:'Fridays',6:'Saturdays',7:'Sundays'}[weekday]
    if(rest.length || day!=='*' || month!=='*' || !days || !/^\d+$/.test(minute) || !/^\d+$/.test(hour)) return cron+' ·'+zone
    return days+' at '+hour.padStart(2,'0')+':'+minute.padStart(2,'0')+zone
  }
  function row(a) {
    if(a.error) return `<article class="unit bad"><p class="ag-error">${esc(a.id)} · ${esc(a.error)}</p></article>`
    const s=a.spec,last=a.runs[0],status=last?.status||'ready',failed=['failed','interrupted'].includes(status)
    const available=availableTools(snapshot,s.execution).includes(s.cli)
    const machine=a.scheduledRunner || s.runner
    const state=status==='running'
      ? `<div class="wk"><span class="wk-ring" aria-hidden="true"></span>Working<time data-worked="0" data-from="${esc(last.started)}"></time></div>`
      : statePill(status==='completed'?'ok':failed?'stop':'',status,'ag-status')
    const when=a.stale?'<span class="stop">Review changes to resume</span>':a.next?'Next · '+time(a.next):s.schedule?'<span class="mut">Paused</span>':''
    return `<article class="unit ${active(a)?'busy':failed || a.stale?'bad':''}" data-agent-id="${esc(a.id)}">
      <div class="unit-top"><span class="unit-av">${icon('bot')}<span class="unit-badge">${harnessLogo(s.cli)}</span></span>
        <div><h3>${esc(s.name)}</h3><p>${available?esc(harnessName(s.cli)):'Saved CLI unavailable'} · ${s.model==='automatic'?'Automatic model':esc(s.model)}</p></div>${state}</div>
      <dl class="unit-facts">${unitFact(actionIcon('clock'),'Schedule',s.schedule?esc(scheduleWords(s.schedule))+(when?' · '+when:''):'<span class="mut">Only when you run it</span>')}
        ${unitFact(actionIcon(s.execution==='personal'?'laptop':'server'),'Runs on',executionName(s)+(s.execution==='personal'?' · '+esc(machine?machineLabel(machine):'picked automatically'):''))}
        ${s.input==='card-metrics'?unitFact(icon('observability'),'Reads','Job metrics, last 30 days'):''}
        ${s.skill?unitFact(actionIcon('optimize'),'Optimizes',esc(s.skill)+' · '+(s.task==='skillopt'?'SkillOpt':'Kugg')):''}
        ${unitFact(actionIcon('retry'),'Last run',(last?time(last.started):'<span class="mut">No runs yet</span>')+(a.runs.some(r=>r.proposal==='pending')?' · <span class="warn">Suggestion to review</span>':''))}</dl>
      <div class="unit-foot">${active(a)?button('stop','Stop','danger'):button('run','Run now','primary')+button('edit','Edit')}${last?button('history','History'):''}${active(a)?'':button('delete','Delete','danger quiet')}</div></article>`
  }
  function machineLabel(id) {
    return id ? snapshot.personal?.find(m=>m.id===id)?.name || 'Saved machine · '+id.slice(0,6) : 'Automatic selection'
  }
  // What an optimizer run proposes for a skill, with the one action that fits its state.
  function diff(p) {
    const lines=text=>(text||'').replace(/\r\n/g,'\n').split('\n')
    const a=lines(p.base), b=lines(p.body)
    let i=0, j=a.length, k=b.length
    while(i<Math.min(j,k) && a[i]===b[i]) i++
    while(i<j && i<k && a[j-1]===b[k-1]) {j--; k--}
    return [...a.slice(0,i).map(l=>'  '+l), ...a.slice(i,j).map(l=>'- '+l),
            ...b.slice(i,k).map(l=>'+ '+l), ...a.slice(j).map(l=>'  '+l)].join('\n')
  }
  async function versions() {
    const rows=await post('versions')
    const d=modal('Skill versions',rows.map(v=>`<details><summary>${esc(v.skill)} · ${time(v.saved)}${v.undone?' · Undone':''}</summary>
      <pre>${esc(diff(v))}</pre>${v.undone?'':`<button class="btn" data-version="${esc(v.id)}">Undo</button>`}</details>`).join('') || '<p>No applied versions yet.</p>')
    d.insertAdjacentHTML('beforeend','<form method="dialog"><footer><button class="btn">'+buttonLabel('close','Close')+'</button></footer></form>')
    d.onclick=e=>{
      const b=e.target.closest('[data-version]')
      if(b) once(b,async()=>{
        if(!await confirmAction({title:'Restore previous instructions?',html:'Kugg restores this workspace copy only if it still matches the applied version.',action:'Restore instructions',icon:'rework',tone:'primary',
          run:()=>post('undo-version',{run:b.dataset.version,confirm:true})})) return
        d.close()
        await versions()
      }).catch(showError)
    }
  }
  function suggestion(r) {
    if(r.input==='card-metrics' && r.report && !$('new-card').hidden)
      return `<div class="ag-actions" data-run="${esc(r.id)}">${button('draft','Draft improvement job')}</div>`
    const p=r.proposal
    if(!p) return ''
    const applied=p.status==='applied'
    return `<section class="ag-proposal" data-run="${esc(r.id)}"><div><strong>Suggestion for ${esc(p.skill)}</strong>
      <span class="ag-status ${applied?'completed':'ready'}">${applied?'Applied':'Not applied'}</span></div>
      <details><summary>Proposed instructions</summary><pre>${esc(diff(p))}</pre></details>
      <div class="ag-actions">${applied?button('revert','Undo'):button('apply','Apply to this workspace','primary')}</div></section>`
  }
  async function decide(cmd,body,run,dialog,warning) {
    const skill='<strong>'+esc(run.proposal.skill)+'</strong>'
    const send=()=>post(cmd,{...body,run:run.id,confirm:true})
    const sure=cmd==='apply'
      ? await confirmAction({title:'Apply this suggestion?',html:`Kugg writes the proposed instructions to this workspace’s own copy of ${skill}. New jobs in this workspace use them. The skill’s header, global skills and other workspaces stay as they are. You can undo this from the run history.${warning?'<p class="ag-error">'+esc(warning)+'</p>':''}`,action:'Apply suggestion',icon:'save',tone:'primary',run:send})
      : await confirmAction({title:'Undo this suggestion?',html:`The workspace’s ${skill} goes back to what it was before the suggestion was applied. The suggestion stays in the history.`,action:'Undo suggestion',icon:'rework',run:send})
    if(!sure) return
    // The close event is queued: take the old history out now, so two never show at once.
    dialog.close()
    dialog.remove()
    await refresh()
    return action('history',body.id)
  }
  function removeAgent(id,name,revision) {
    return confirmRemoval({noun:'agent',name,detail:id,
      effect:'Kugg will remove this agent, its schedule and its run history from the list.',
      path:'/api/agents/delete',body:{workspace:activeWorkspace,id,revision}})
  }
  async function install() {
    if(!await confirmAction({title:'Install SkillOpt?',html:'Kugg creates a separate Python environment on this server and downloads SkillOpt and its dependencies from PyPI. No sessions are read during installation.',action:'Install SkillOpt',icon:'download',tone:'primary',run:()=>post('install',{confirm:true})})) return false
    if(monitorView==='agents') refresh()
    return true
  }
  async function action(cmd,id) {
    $('agents-error').textContent=''
    if(cmd==='new') return edit()
    if(cmd==='versions') return versions()
    if(cmd==='optimize') return optimize()
    if(cmd==='install') return install()
    if(cmd==='check') {
      const latest=(await post('check')).latest
      if(!latest) throw Error('PyPI is unavailable. Try again later.')
      $('agents-note').textContent='Latest SkillOpt on PyPI · '+latest
      return refresh()
    }
    const a=snapshot.agents.find(item=>item.id===id)
    const body={id,revision:a.revision}
    if(cmd==='history') {
      const item=await post('open',{id})
      const d=modal(a.spec.name+' · Run history',item.runs.map((r,i)=>`<details ${i?'':'open'}><summary>${time(r.started)} · ${esc(r.trigger)} · ${esc(r.status)}</summary>
        <small>${r.ended?'Finished '+time(r.ended):'In progress'}</small><pre>${esc(r.report)}</pre>${suggestion(r)}</details>`).join('')+'<footer>'+button('close','Close')+'</footer>')
      d.querySelector('[data-agent-action=close]').onclick=()=>d.close()
      d.onclick=e=>{
        const draft=e.target.closest('[data-agent-action=draft]')
        if(draft) {
          const form=$('composer').elements
          if(form.request.value.trim()) {
            d.querySelector('.ag-error').textContent='You already have a draft in New job. Finish or clear it first.'
            return
          }
          const report=item.runs.find(r=>r.id===draft.closest('[data-run]').dataset.run).report
          form.request.value='Investigate the evidence below. Verify the proposed change against the project before acting.\n\n'+report
          d.close()
          $('new-card').click()
          return
        }
        const b=e.target.closest('[data-agent-action=apply],[data-agent-action=revert]')
        if(b) once(b,()=>decide(b.dataset.agentAction,body,item.runs.find(r=>r.id===b.closest('[data-run]').dataset.run),d,item.warning).catch(showError))
      }
      return
    }
    if(cmd==='edit') return edit(await post('open',{id}))
    if(cmd==='delete') {
      if(await removeAgent(id,a.spec.name,a.revision)) await refresh()
      return
    }
    if(cmd==='stop') {
      await confirmAction({title:'Stop '+a.spec.name+'?',html:'This cancels the current run. The schedule stays unchanged.',action:'Stop run',icon:'stop',
        run:()=>post('stop',{...body,run:a.runs[0].id})})
    }
    if(cmd==='run') {
      const machine=confirmMachine(a.spec.execution==='personal'?await get(a.spec.task==='skillopt'):snapshot,a.spec)
      await confirmAction({title:'Run '+a.spec.name+'?',html:risk(a.spec,machine),action:'Run now',icon:'resume',tone:'primary',
        run:()=>post('run',{...body,confirm:true,expectedRunner:machine?.id})})
    }
    await refresh()
  }
  // Optimizing runs from the owner's agent CLI over MCP: the CLI is the one their session uses, so the
  // dashboard only helps to word the request. A schedule is an agent of its own.
  async function optimize() {
    try {
      const data=await get(true)
      if(!data.local) return await edit(null,true,data)
      const review=data.agents.find(a=>a.spec?.input==='card-metrics')
      const d=modal('Optimize a skill',`${review?`<p>Looking for patterns across jobs? Open <a href="#view-agents" data-review>Agents → ${esc(review.spec.name)}</a>.</p>`:''}
        <p>Paste this into your agent CLI. It starts one optimizer run over MCP with that CLI, shows what it suggests and asks before it changes the skill.</p>
        <div class="skill-row"><label>Target skill<select name="skill">${options(data.skills.map(v=>[v.id,v.id+' · '+v.scope]))}</select></label>
        </div>
        <label>Prompt<textarea name="prompt" readonly rows="3" class="ag-prompt"></textarea></label>
        <p class="ag-note">${optimizationNotice} Choose Run or schedule to use optional SkillOpt sessions instead.</p>
        ${data.skillOpt.installed?'':'<p class="ag-note">SkillOpt is not installed on this server yet.</p>'}
        <footer>${button('close','Close')}${data.skillOpt.installed?'':button('install','Install SkillOpt')}${button('schedule','Run or schedule…')}<button type="button" class="btn primary" data-agent-action="copy" data-label="Copy prompt">${buttonLabel('copy','Copy prompt')}</button></footer>`, 'optimize')
      d.querySelector('[data-review]')?.addEventListener('click',()=>d.close())
      const q=key=>d.querySelector('[name='+key+']')
      const write=()=>{q('prompt').value=`/factory optimize the skill ${q('skill').value} in workspace ${activeWorkspace}`}
      d.onchange=write
      write()
      d.onclick=e=>{
        const b=e.target.closest('button')
        if(!b) return
        once(b,async()=>{
          const cmd=b.dataset.agentAction
          if(cmd==='copy') return copyToClipboard(q('prompt').value,b)
          if(cmd==='install') { if(await install()) { d.close(); await optimize() } return }
          d.close()
          if(cmd==='schedule') {
            const chosen=data.skills.find(v=>v.id===q('skill').value)
            await edit(null,true,{...data,skills:[chosen]},chosen)
          }
        }).catch(showError)
      }
    } catch(e) { showError(e) }
  }
  function goToList() {
    if(monitorView==='agents') refresh()
    else location.hash='#view-agents'
  }
  async function optimizeSkill(item) {
    try {
      const data = await get(true)

      data.skills = data.skills.filter(s => s.id === item.id && s.scope === item.scope)
      if (!data.skills.length) throw Error('This skill version is unavailable for optimization. Refresh Skills first.')
      if (monitorView === 'skills') await edit(null,true,data,item)
    } catch (error) { showError(error) }
  }
  async function edit(item=null,optimizer=false,data=null,target=null) {
    data ||= await get(false)
    const s=item?.definition.spec, skill=s?s.task!=='prompt':optimizer
    if(skill && !data.skills) data=await get(true)
    const used=new Set(data.agents.map(a=>a.id))
    const prefix=target ? ('optimize-'+target.id.toLowerCase().replace(/[^a-z0-9]+/g,'-')).slice(0,55) : 'kugg-optimize'
    let defaultId=prefix
    for(let i=2;used.has(defaultId);i++) defaultId=prefix+'-'+i
    const input=(key,label,value,extra='')=>`<label>${label}<input name="${key}" value="${esc(value)}" ${extra}></label>`
    const select=(key,label,values)=>`<label>${label}<select name="${key}">${options(values)}</select></label>`
    const zone=Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'
    const choices=[['personal','Personal runner'],['team','Team runner']]
    if(data.local || s?.execution==='local') choices.unshift(['local',data.local?'Local server':'Local server · unavailable'])
    const title=item?'Edit agent':skill?'Optimize a skill':'New agent'
    const d=modal(title,`<form class="ag-form">
      <div class="ag-switch">${button('form','Settings')+button('yaml','YAML')}</div>
      <div data-settings>
        <div class="skill-row">${input('name','Name',s?.name??(target?('Optimize '+target.id).slice(0,100):skill?'Optimize skill':''),'required maxlength="100"')+input('id','Agent ID',item?.definition.id??(skill?defaultId:''),item?'readonly':'required maxlength="63"')}</div>
        <div class="ag-grid">${select('execution','Run on',choices)+select('cli','CLI',[])+input('model','Model',s?.model||'automatic','required')}</div>
        <label data-machine hidden>Machine<select name="runner"></select></label>
        <small data-location></small>
        ${skill?'':`<label class="check"><input type="checkbox" name="metrics"> Include workspace job metrics in feature.md</label>
          <small data-metrics hidden>${metricsNotice} No model call when there are no eligible jobs.</small>`}
        ${skill?`<div class="skill-row">${select('method','Evidence',[['optimize','Kugg · factory jobs'],['skillopt','SkillOpt · CLI sessions']])+select('skill','Target skill',data.skills.map(v=>[v.id,v.id+' · '+v.scope]))}</div>
          <div class="ag-notice" data-native>${optimizationNotice}</div>
          <div data-transcripts hidden>${select('repository','Repository',data.repositories.map(p=>[p,p]))+select('source','Session history',[])}
          <div class="ag-notice">Uses up to five sessions started in this repository in the last 72 hours on the execution host. The provider may receive excerpts, project context and skill instructions. Each run can incur charges.</div></div>`:''}
        <label class="check"><input type="checkbox" name="scheduled" ${s?.schedule?'checked':''}> Set a schedule</label>
        <div data-schedule hidden>
          <div class="skill-row">${input('cron','Cron · minute hour day month weekday',s?.schedule?.cron||'0 8 * * 1-5')+input('zone','Time zone',s?.schedule?.timeZone||zone)}</div>
          <div class="ag-actions">${button('weekday','Weekdays at 08:00')+button('night','Daily at 02:00')+button('hour','Hourly')}</div>
          <label class="check"><input type="checkbox" name="enabled" ${s?.schedule?.enabled?'checked':''}> Enable unattended runs</label>
          <small data-next role="status"></small>
        </div>
      </div>
      <label data-yaml hidden>agent.yaml<textarea name="yaml" rows="13" spellcheck="false"></textarea></label>
      ${skill?'':`<label>AGENT.md<textarea name="markdown" required rows="6" placeholder="Describe the task, constraints and expected report.">${esc(item?.markdown)}</textarea></label>`}
      ${skill&&data.local&&!data.skillOpt.installed?'<div class="ag-actions" data-local-install>'+button('install','Install SkillOpt')+'<span>Requires Python 3.10+ on this server</span></div>':''}
      <footer>${item?button('delete','Delete agent','danger'):''}${button('close','Cancel')+(skill?button('start','Save & run'):'')+button('save','Save agent','primary')}</footer>
    </form>`, skill ? 'optimize' : 'agents')
    const f=d.querySelector('form'), field=k=>f.elements.namedItem(k), q=k=>f.querySelector('[data-'+k+']')
    f.onsubmit=e=>e.preventDefault()
    const value=k=>field(k)?.value.trim()
    let yaml=false, generated=item?.yaml, changed=false, previewTimer, counter=0
    function tools(saved) {
      const available=availableTools(data,value('execution'))
      populate(field('cli'),available,saved?.cli,'No CLI available')
      if(skill) populate(field('source'),data.skillOpt.sources.filter(id=>available.includes(id)),saved?.source,'No supported history')
    }
    function populate(cli,available,saved,empty) {
      cli.innerHTML=options(available.map(id=>[id,id]))
      cli.disabled=!available.length
      if(saved && !available.includes(saved)) {
        const previous=new Option('Saved CLI unavailable',saved)
        previous.disabled=true
        cli.prepend(previous)
      } else if(!available.length) cli.add(new Option(empty,''))
      if(saved) cli.value=saved
    }
    function machines(chosen) {
      const match=matching(data,value('cli'),skill && value('method')==='skillopt'?value('repository'):null)
      const names=match.map(m=>[m.id,m.name])
      if(chosen && !match.some(m=>m.id===chosen)) names.push([chosen,'Unavailable · '+chosen.slice(0,6)])
      field('runner').innerHTML=options([['',match.length===1?'Automatic · '+match[0].name:match.length?'Choose a matching machine':'No matching machine online'],...names])
      field('runner').value=chosen||''
    }
    function repositories(chosen, switching=false) {
      if(!skill) return
      const repos=value('execution')==='local'?data.repositories:data.runnerRepositories
      field('repository').innerHTML=options((repos||[]).map(p=>[p,p]))
      if(switching && !repos?.includes(chosen)) {
        field('repository').prepend(new Option('Choose a repository',''))
        field('repository').value=''
      } else if(chosen) {
        if(!repos?.includes(chosen)) field('repository').add(new Option('Unavailable · '+chosen,chosen))
        field('repository').value=chosen
      }
    }
    function fill(def) {
      const t=def.spec
      if((t.task!=='prompt')!==skill || (item && def.id!==item.definition.id)) throw Error('Keep the same task type and existing agent ID.')
      for(const [key,val] of Object.entries({id:def.id,name:t.name,execution:t.execution==='remote'?'team':t.execution,model:t.model,skill:t.skill,cron:t.schedule?.cron,zone:t.schedule?.timeZone}))
        if(val!=null && field(key)) field(key).value=val
      if(skill) field('method').value=t.task
      tools(t)
      repositories(t.repository)
      machines(t.runner)
      if(!skill) field('metrics').checked=t.input==='card-metrics'
      field('scheduled').checked=!!t.schedule
      field('enabled').checked=!!t.schedule?.enabled
    }
    function payload() {
      const spec={name:value('name'),execution:value('execution'),cli:value('cli'),model:value('model'),task:skill?value('method'):'prompt'}
      if(spec.execution==='personal' && value('runner')) spec.runner=value('runner')
      if(skill) {
        spec.skill=value('skill')
        if(spec.task==='skillopt') Object.assign(spec,{repository:value('repository'),source:value('source')})
      }
      else {
        spec.instructions='./AGENT.md'
        if(field('metrics').checked) spec.input='card-metrics'
      }
      if(field('scheduled').checked) spec.schedule={cron:value('cron'),timeZone:value('zone'),enabled:field('enabled').checked}
      return {markdown:field('markdown')?.value||'',...(yaml?{yaml:field('yaml').value}:generated?{yaml:generated}:{definition:{kind:'Agent',id:value('id'),spec}})}
    }
    function sync() {
      const place=value('execution')
      const sessions=skill && value('method')==='skillopt'
      if(skill){ q('native').hidden=sessions; q('transcripts').hidden=!sessions }
      q('machine').hidden=place!=='personal'
      if(q('local-install')) q('local-install').hidden=place!=='local'||!sessions
      q('location').textContent=place==='team'?'Waits for a team runner with this CLI.':place==='personal'
        ?'Automatic requires one matching machine. Schedules keep the machine selected when enabled.'
        :'The CLI runs on this server.'
      if(!value('cli') || field('cli').selectedOptions[0]?.disabled)
        q('location').textContent=place==='local'?'Install a supported CLI on this server or choose a runner.':'Connect a matching runner and reopen this editor. Check Health for available tools.'
      if(sessions && place!=='local') q('location').textContent+=' Connect a Git repository and enable SkillOpt on the runner with KUGG_RUNNER_SKILLOPT=1.'
      if(!skill) q('metrics').hidden=!field('metrics').checked
      q('schedule').hidden=!field('scheduled').checked
      clearTimeout(previewTimer)
      const n=++counter
      if(q('schedule').hidden || yaml) return
      q('next').textContent='Checking schedule…'
      const spec={name:'Preview',execution:value('execution'),task:'prompt',instructions:'./AGENT.md',cli:value('cli'),model:'automatic',schedule:{cron:value('cron'),timeZone:value('zone'),enabled:true}}
      previewTimer=setTimeout(async()=>{
        try {
          const result=await post('preview',{definition:{kind:'Agent',id:'preview',spec},markdown:'Preview'})
          if(n===counter) q('next').textContent=(field('enabled').checked?'Next run':'If enabled')+' · '+time(result.next)+' in your time zone'
        } catch(e) { if(n===counter) q('next').textContent=e.message }
      },300)
    }
    function mode(raw) {
      yaml=raw
      q('settings').hidden=raw
      q('yaml').hidden=!raw
      f.querySelector('[data-agent-action="form"]').setAttribute('aria-pressed',!raw)
      f.querySelector('[data-agent-action="yaml"]').setAttribute('aria-pressed',raw)
      sync()
    }
    if(item) fill(item.definition)
    else { tools(); repositories(); machines() }
    mode(false)
    f.oninput=e=>{
      changed=true
      if(e.target.closest('[data-settings]')) generated=null
      if(!item && e.target===field('name') && !field('id').dataset.custom)
        field('id').value=value('name').toLowerCase().replace(/[^a-z0-9]+/g,'-').replace(/^-|-$|^[0-9]+/g,'').slice(0,63)
      if(e.target===field('id')) field('id').dataset.custom='1'
      if(e.target.name==='execution') {
        tools(value('execution')===s?.execution?s:undefined)
        repositories(value('repository'),true)
      }
      if(['cli','execution','repository','method'].includes(e.target.name)) machines(value('runner'))
      if(e.target.closest('[data-schedule]') || ['scheduled','execution','metrics','cli','method'].includes(e.target.name)) sync()
    }
    d.addEventListener('close',()=>clearTimeout(previewTimer))
    d.oncancel=e=>{
      if(f.querySelector('[aria-busy=true]')) e.preventDefault()
      else if(changed) { e.preventDefault(); close() }
    }
    async function close() {
      if(!changed || await confirmAction({title:'Discard edits?',html:'The saved agent will stay unchanged.',action:'Discard edits',icon:'trash'})) d.close()
    }
    async function command(cmd) {
      d.querySelector('.ag-error').textContent=''
      if(cmd==='close') return close()
      if(cmd==='install') {
        if(await install()) { data.skillOpt.installed=true; f.querySelector('[data-agent-action="install"]').parentElement.textContent='SkillOpt installed' }
        return
      }
      if(cmd==='delete') {
        if(await removeAgent(item.definition.id,item.definition.spec.name,item.revision)) {
          d.close(); goToList()
        }
        return
      }
      if(['weekday','night','hour'].includes(cmd)) {
        field('cron').value={weekday:'0 8 * * 1-5',night:'0 2 * * *',hour:'0 * * * *'}[cmd]
        changed=true; generated=null; sync(); return
      }
      if(cmd===(yaml?'yaml':'form')) return
      if(!yaml && !value('cli')) throw Error('Choose a location with an available CLI.')
      const body=payload(), result=await post('preview',body)
      const {id,spec}=result.definition
      if((spec.task!=='prompt')!==skill || (item && id!==item.definition.id)) throw Error('Keep the same task type and existing agent ID.')
      if(target && spec.skill!==target.id) throw Error('Keep the selected skill or open Agents to choose another.')
      if(cmd==='form') {fill(result.definition);generated=result.yaml;mode(false);return}
      if(cmd==='yaml') {field('yaml').value=result.yaml;mode(true);return}
      const start=cmd==='start', enabled=spec.schedule?.enabled
      const machine=enabled||start?confirmMachine(data,spec):null
      if((start || enabled) && spec.task==='skillopt' && spec.execution==='local' && !data.skillOpt.installed) throw Error('Install SkillOpt before running or scheduling.')
      if((enabled||start) && !await confirmAction({title:enabled?'Enable unattended runs?':spec.task==='skillopt'?'Run SkillOpt now?':'Optimize from jobs?',
          html:risk(spec,machine)+(enabled?' <p>Next · '+time(result.next)+' (your time) · '+esc(spec.schedule.timeZone)+' schedule'+(start?' plus one run now':'')+'.</p>':''),
          action:start?'Save & run':'Enable schedule',icon:start?'resume':'clock',tone:'primary'})) return
      const confirmed={id,confirm:true,skillScope:target?.scope,expectedRunner:machine?.id}
      const saved=await post('save',{...body,...confirmed,revision:item?.revision})
      // A failed launch still leaves a saved agent. Return to its row to retry the run.
      try {
        if(start) await post('run',{...confirmed,revision:saved.revision})
      } finally {
        d.close()
        goToList()
      }
    }
    f.onclick=e=>{
      const b=e.target.closest('button')
      if(b && !b.disabled) once(b,()=>command(b.dataset.agentAction).catch(showError),f)
    }
  }
  return {render,leave,optimize,optimizeSkill}
})()
