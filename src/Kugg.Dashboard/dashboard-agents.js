'use strict'

const FactoryAgents = (() => {
  let timer, snapshot, previous, epoch=0
  const time = stamp => stamp ? new Date(stamp).toLocaleString(undefined,{dateStyle:'medium',timeStyle:'short'}) : '—'
  const active = a => a.runs?.[0] && !a.runs[0].ended
  const button = (cmd,label,style='') => `<button type="button" class="btn ${style}" data-agent-action="${cmd}">${label}</button>`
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
  const risk = s=>s.task==='skillopt'
    ? `SkillOpt can send excerpts from up to five recent ${esc(s.source)} sessions for <strong>${esc(s.repository)}</strong>, project context and ${esc(s.skill)} instructions to ${esc(s.cli)}. Model calls may incur charges. Suggestions only. No automatic edits.`
    : `${s.execution==='remote'?'A team runner will receive the agent instructions.':'The CLI runs on this server.'} The agent uses ${esc(s.cli)} and its configured tools without interactive approvals. Model calls may incur charges.`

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
    else modal('Agents',`<p>${esc(err.message)}</p><form method="dialog"><button class="btn">Close</button></form>`)
  }
  function leave() { clearTimeout(timer); epoch++; snapshot=previous=null }
  function render() {
    $('monitor-scope').textContent='Workspace automation'
    if($('agents-list')) return
    if(DEMO_MODE) { $('monitor-body').innerHTML='<p class="lane-empty">Open a local workspace to run agents.</p>';return }
    $('monitor-controls').innerHTML=button('new','+ New agent','primary')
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
    const tool=skillOpt.installed?`Installed · v${esc(skillOpt.version)}${skillOpt.latest?' · PyPI '+esc(skillOpt.latest):''}`:'Optional · Python 3.10+'
    return `<section class="ag-stats">
      <div>Running<strong>${agents.filter(a=>a.runs?.[0]?.status==='running').length}</strong></div>
      <div>Scheduled<strong>${agents.filter(a=>a.next).length}</strong></div>
      <div>Needs attention<strong class="${issues?'ag-error':''}">${issues}</strong></div>
      <div>Next run · your time<strong>${time(next)}</strong></div></section>
      <section class="ag-list">${agents.length?agents.map(row).join(''):`<div class="ag-empty">${menuIcon('agents')}
        <h2>Run a task on its own</h2><p>Write instructions in AGENT.md, choose a model and run manually or on a schedule.</p>
        ${button('new','Create your first agent','primary')}</div>`}</section>
      ${local?`<section class="ag-tool"><div><strong>SkillOpt Sleep</strong> <small>${tool}</small>
        <p>Review suggested improvements from recent coding sessions. Nothing changes until you apply a suggestion.</p></div>
        <div class="ag-actions">${skillOpt.installed?button('check','Check version'):button('install','Install SkillOpt')}${button('optimize','Optimize','primary')}</div></section>`:''}
      <p class="ag-caption">Schedules keep Kugg running when tabs close. Missed runs are skipped while the server is offline. Times are shown in your browser’s time zone.</p>
      <small class="ag-caption">Local agent files · ${esc(folder)}</small>`
  }
  function row(a) {
    if(a.error) return `<article class="ag-error">${esc(a.id)} · ${esc(a.error)}</article>`
    const s=a.spec,last=a.runs[0],status=last?.status||'ready'
    return `<article data-agent-id="${esc(a.id)}"><div><strong>${esc(s.name)}</strong>
      <small>${s.execution==='remote'?'Remote · Team':'Local'} · ${esc(s.cli)} · ${esc(s.model)}</small>
      ${s.skill?'<small>SkillOpt · '+esc(s.skill)+'</small>':''}</div>
      <div><span class="ag-status ${esc(status)}">${esc(status)}</span><small>${last?time(last.started):'No runs yet'}</small>
      ${a.runs.some(r=>r.proposal==='pending')?'<small class="ag-waiting">Suggestion to review</small>':''}</div>
      <div>${a.stale?'<span class="ag-error">Review changes to resume</span>':a.next?'Next · '+time(a.next):s.schedule?'Paused':'Manual'}
      <small>${s.schedule?esc(s.schedule.cron+' · '+s.schedule.timeZone):'No schedule'}</small></div>
      <div class="ag-actions">${last?button('history','History'):''}${active(a)?button('stop','Stop','danger'):button('edit','Edit')+button('run','Run now','primary')+button('delete','Delete','ws-remove')}</div></article>`
  }
  // What an optimizer run proposes for a skill, with the one action that fits its state.
  function suggestion(r) {
    const p=r.proposal
    if(!p) return ''
    const applied=p.status==='applied'
    return `<section class="ag-proposal" data-run="${esc(r.id)}"><div><strong>Suggestion for ${esc(p.skill)}</strong>
      <span class="ag-status ${applied?'completed':'ready'}">${applied?'Applied':'Not applied'}</span></div>
      <details><summary>Proposed instructions</summary><pre>${esc(p.body)}</pre></details>
      <div class="ag-actions">${applied?button('revert','Undo'):button('apply','Apply to this workspace','primary')}</div></section>`
  }
  async function decide(cmd,body,run,dialog,warning) {
    const skill='<strong>'+esc(run.proposal.skill)+'</strong>'
    const sure=cmd==='apply'
      ? await confirmAction({title:'Apply this suggestion?',html:`Kugg writes the proposed instructions to this workspace’s own copy of ${skill}. New cards in this workspace use them. The skill’s header, global skills and other workspaces stay as they are. You can undo this from the run history.${warning?'<p class="ag-error">'+esc(warning)+'</p>':''}`,yes:'Apply',no:'Cancel',icon:'save',tone:'primary'})
      : await confirmAction({title:'Undo this suggestion?',html:`The workspace’s ${skill} goes back to what it was before the suggestion was applied. The suggestion stays in the history.`,yes:'Undo',no:'Keep it',icon:'cancel'})
    if(!sure) return
    await post(cmd,{...body,run:run.id,confirm:true})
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
    if(!await confirmAction({title:'Install SkillOpt?',html:'Kugg creates a separate Python environment on this server and downloads SkillOpt and its dependencies from PyPI. No sessions are read during installation.',yes:'Install',no:'Cancel',icon:'save',tone:'primary'})) return false
    await post('install',{confirm:true})
    if(monitorView==='agents') refresh()
    return true
  }
  async function action(cmd,id) {
    $('agents-error').textContent=''
    if(cmd==='new') return edit()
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
      if(await confirmAction({title:'Stop '+a.spec.name+'?',html:'This cancels the current run. The schedule stays unchanged.',yes:'Stop',no:'Cancel',icon:'stop'}))
        await post('stop',{...body,run:a.runs[0].id})
    }
    if(cmd==='run' && await confirmAction({title:'Run '+a.spec.name+'?',html:risk(a.spec),yes:'Run now',no:'Cancel',icon:'resume',tone:'primary'}))
      await post('run',{...body,confirm:true})
    await refresh()
  }
  // Optimizing runs from the owner's agent CLI over MCP: the CLI is the one their session uses, so the
  // dashboard only helps to word the request. A schedule is an agent of its own.
  async function optimize() {
    try {
      const data=await get(true)
      if(!data.local) throw Error('SkillOpt needs a local dashboard host with access to the project’s CLI sessions.')
      const repos=data.repositories||[]
      const name=path=>path.split(/[\\/]/).filter(Boolean).pop()
      const d=modal('Optimize a skill',`<p>Paste this into your agent CLI. It starts one optimizer run over MCP with that CLI, shows what it suggests and asks before it changes the skill.</p>
        <div class="skill-row"><label>Target skill<select name="skill">${options(data.skills.map(v=>[v.id,v.id+' · '+v.scope]))}</select></label>
        ${repos.length>1?`<label>Repository<select name="repository">${options(repos.map(v=>[name(v),v]))}</select></label>`:''}</div>
        <label>Prompt<textarea name="prompt" readonly rows="3" class="ag-prompt"></textarea></label>
        <p class="ag-note">The run reads up to five sessions started in the repository in the last 72 hours. The provider may receive excerpts, project context and skill instructions. Each run can incur charges.</p>
        ${data.skillOpt.installed?'':'<p class="ag-note">SkillOpt is not installed on this server yet.</p>'}
        <footer><button type="button" class="btn primary" data-agent-action="copy" data-label="Copy prompt">Copy prompt</button>${data.skillOpt.installed?'':button('install','Install SkillOpt')}${button('schedule','Run on a schedule…')+button('close','Close')}</footer>`, 'optimize')
      const q=key=>d.querySelector('[name='+key+']')
      const write=()=>{q('prompt').value=`/factory optimize the skill ${q('skill').value} in workspace ${activeWorkspace}`+(q('repository')?` for repository ${q('repository').value}`:'')}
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
          if(cmd==='schedule') await edit(null,true,data)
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
      if (!data.local) throw Error('Open a local dashboard on the machine with the repository and CLI sessions.')
      data.skills = data.skills.filter(s => s.id === item.id && s.scope === item.scope)
      if (!data.skills.length) throw Error('This skill version is unavailable to SkillOpt. Refresh Skills first.')
      if (monitorView === 'skills') await edit(null,true,data,item)
    } catch (error) { showError(error) }
  }
  async function edit(item=null,optimizer=false,data=null,target=null) {
    data ||= await get(false)
    const s=item?.definition.spec, skill=s?s.task==='skillopt':optimizer
    if(skill && !data.skills) data=await get(true)
    const used=new Set(data.agents.map(a=>a.id))
    const prefix=target ? ('optimize-'+target.id.toLowerCase().replace(/[^a-z0-9]+/g,'-')).slice(0,55) : 'skillopt'
    let defaultId=prefix
    for(let i=2;used.has(defaultId);i++) defaultId=prefix+'-'+i
    const input=(key,label,value,extra='')=>`<label>${label}<input name="${key}" value="${esc(value)}" ${extra}></label>`
    const select=(key,label,values)=>`<label>${label}<select name="${key}">${options(values)}</select></label>`
    const zone=Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'
    const choices=data.local && !skill?[['local','Local · this server'],['remote','Remote · team runner']]:skill?[['local','Local · this server']]:[['remote','Remote · team runner']]
    const title=item?'Edit agent':skill?'Optimize a skill':'New agent'
    const d=modal(title,`<form class="ag-form">
      <div class="ag-switch">${button('form','Settings')+button('yaml','YAML')}</div>
      <div data-settings>
        <div class="skill-row">${input('name','Name',s?.name??(target?('Optimize '+target.id).slice(0,100):skill?'SkillOpt Sleep':''),'required maxlength="100"')+input('id','Agent ID',item?.definition.id??(skill?defaultId:''),item?'readonly':'required maxlength="63"')}</div>
        <div class="ag-grid">${select('execution','Run on',choices)+select('cli','CLI',data.clis.map(c=>[c,c]))+input('model','Model',s?.model||'automatic','required')}</div>
        <small data-location></small>
        ${skill?`${select('repository','Repository',data.repositories.map(p=>[p,p]))}
          <div class="skill-row">${select('skill','Target skill',data.skills.map(v=>[v.id,v.id+' · '+v.scope]))+select('source','Session history',[['codex','Codex · archived sessions'],['claude','Claude Code']])}</div>
          <div class="ag-notice">${!data.repositories.length?'Connect a repository in Settings first. ':''}${!data.skills.length?'Add a skill in Skills first. ':''}Uses up to five sessions started in this repository in the last 72 hours. The provider may receive excerpts, project context and skill instructions. Each run can incur charges. Review proposals in History.</div>`:''}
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
      ${skill&&!data.skillOpt.installed?'<div class="ag-actions">'+button('install','Install SkillOpt')+'<span>Requires Python 3.10+ on this server</span></div>':''}
      <footer>${button('save','Save agent','primary')+(skill?button('start','Save & run'):'')+button('close','Cancel')+(item?button('delete','Delete','danger apart'):'')}</footer>
    </form>`, skill ? 'optimize' : 'agents')
    const f=d.querySelector('form'), field=k=>f.elements.namedItem(k), q=k=>f.querySelector('[data-'+k+']')
    f.onsubmit=e=>e.preventDefault()
    const value=k=>field(k)?.value.trim()
    let yaml=false, generated=item?.yaml, changed=false, previewTimer, counter=0
    function fill(def) {
      const t=def.spec
      if((t.task==='skillopt')!==skill || (item && def.id!==item.definition.id)) throw Error('Keep the same task type and existing agent ID.')
      for(const [key,val] of Object.entries({id:def.id,name:t.name,execution:t.execution,model:t.model,cli:t.cli,repository:t.repository,skill:t.skill,source:t.source,cron:t.schedule?.cron,zone:t.schedule?.timeZone}))
        if(val!=null && field(key)) field(key).value=val
      field('scheduled').checked=!!t.schedule
      field('enabled').checked=!!t.schedule?.enabled
    }
    function payload() {
      const spec={name:value('name'),execution:value('execution'),cli:value('cli'),model:value('model'),task:skill?'skillopt':'prompt'}
      if(skill) Object.assign(spec,{repository:value('repository'),skill:value('skill'),source:value('source')})
      else spec.instructions='./AGENT.md'
      if(field('scheduled').checked) spec.schedule={cron:value('cron'),timeZone:value('zone'),enabled:field('enabled').checked}
      return {markdown:field('markdown')?.value||'',...(yaml?{yaml:field('yaml').value}:generated?{yaml:generated}:{definition:{kind:'Agent',id:value('id'),spec}})}
    }
    function sync() {
      q('location').textContent=value('execution')==='remote'?'Waits for kugg-runner --team with this CLI.':skill?'The CLI runs on this server.':'Runs in a separate task folder with this CLI’s tools. No repository checkout.'
      q('schedule').hidden=!field('scheduled').checked
      clearTimeout(previewTimer)
      const n=++counter
      if(q('schedule').hidden || yaml) return
      q('next').textContent='Checking schedule…'
      const spec={name:'Preview',execution:'local',task:'prompt',instructions:'./AGENT.md',cli:'codex',model:'automatic',schedule:{cron:value('cron'),timeZone:value('zone'),enabled:true}}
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
    else field('cli').value='codex'
    mode(false)
    f.oninput=e=>{
      changed=true
      if(e.target.closest('[data-settings]')) generated=null
      if(!item && e.target===field('name') && !field('id').dataset.custom)
        field('id').value=value('name').toLowerCase().replace(/[^a-z0-9]+/g,'-').replace(/^-|-$|^[0-9]+/g,'').slice(0,63)
      if(e.target===field('id')) field('id').dataset.custom='1'
      if(e.target.closest('[data-schedule]') || ['scheduled','execution'].includes(e.target.name)) sync()
    }
    d.addEventListener('close',()=>clearTimeout(previewTimer))
    d.oncancel=e=>{ if(changed) { e.preventDefault(); close() } }
    async function close() {
      if(!changed || await confirmAction({title:'Discard edits?',html:'The saved agent will stay unchanged.',yes:'Discard',no:'Keep editing',icon:'trash'})) d.close()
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
      const body=payload(), result=await post('preview',body)
      const {id,spec}=result.definition
      if((spec.task==='skillopt')!==skill || (item && id!==item.definition.id)) throw Error('Keep the same task type and existing agent ID.')
      if(target && spec.skill!==target.id) throw Error('Keep the selected skill or open Agents to choose another.')
      if(cmd==='form') {fill(result.definition);generated=result.yaml;mode(false);return}
      if(cmd==='yaml') {field('yaml').value=result.yaml;mode(true);return}
      const start=cmd==='start', enabled=spec.schedule?.enabled
      if((start || enabled) && skill && !data.skillOpt.installed) throw Error('Install SkillOpt before running or scheduling.')
      if((enabled||start) && !await confirmAction({title:enabled?'Enable unattended runs?':'Run SkillOpt now?',
          html:risk(spec)+(enabled?' <p>Next · '+time(result.next)+' (your time) · '+esc(spec.schedule.timeZone)+' schedule'+(start?' plus one run now':'')+'.</p>':''),
          yes:start?'Save & run':'Enable schedule',no:'Cancel',icon:'save',tone:'primary'})) return
      const saved=await post('save',{...body,id,revision:item?.revision,confirm:true,skillScope:target?.scope})
      d.close()
      goToList()
      if(start){await post('run',{id,revision:saved.revision,confirm:true,skillScope:target?.scope});goToList()}
    }
    f.onclick=e=>{
      const b=e.target.closest('button')
      if(b) once(b,()=>command(b.dataset.agentAction).catch(showError))
    }
  }
  return {render,leave,optimize,optimizeSkill}
})()
