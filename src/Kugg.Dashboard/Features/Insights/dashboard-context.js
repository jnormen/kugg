'use strict'

// Attempt logs are immutable once published. Keep them only for the open drawer.
const CardContext = (() => {
  const sources = {project:'Project',skill:'Skills',board:'Instructions & memory',card:'Card files',unknown:'Unclassified'}
  const modes = {timeline:'Timeline',files:'Files',optimize:'Optimize'}
  const operations = {prompt:'In prompt',read:'Read',write:'Write',search:'Search',script:'Script',web:'Web',shell:'Shell',other:'Other'}
  const label = (r,i) => `${i+1} · ${r.workspaceRun?.stepName || r.step} / ${r.step}`
  const elapsed = ms => ms < 1000 ? Math.round(ms)+' ms' : span(ms)
  const clean = p => p.replaceAll('\\','/').replace(/^\.\//,'')
  const boardSource = p => p.startsWith('skills/') ? 'skill' : 'board'
  const selected = (value,choice) => value===choice?' selected':''
  const quantity = (n,word,plural=word+'s') => n+' '+(n===1?word:plural)
  const count = (events,op) => events.filter(e=>e.operation===op).length

  async function load(entry, run) {
    if (!run.context?.saved || !run.context.events || !run.log?.endsWith('.log')) return null
    try {
      const result = JSON.parse(await readJobFile(entry.repo.id,entry.job.id,run.log.slice(0,-4)+'.context.log'))
      if (Array.isArray(result) && result.every(e=>e && typeof e.operation==='string' && Number.isFinite(Date.parse(e.at))
          && (e.path==null || typeof e.path==='string'))) return result
    } catch { /* The log may be unavailable on this runner. Keep recent signals. */ }
    return null
  }

  function recent(run) {
    return (run.signals || []).map(s=>{
      const op = String(s.tool).toLowerCase()
      const operation = ['read','view'].includes(op)?'read':['write','edit','file change'].includes(op)?'write':
        ['grep','glob'].includes(op)?'search':'other'
      return {at:s.at,path:s.path,operation,source:s.boardFile && s.path ? boardSource(clean(s.path)) : 'unknown'}
    })
  }

  function collect(runs,logs,filter) {
    const rows = new Map(), assigned = new Map(), events = [], attempts = []
    let partial = 0, opaque = 0, hidden = 0
    runs.forEach((run,i)=>{
      if (filter && filter!==String(i)) return
      const trace = logs.get(run.log)
      const agent = label(run,i)
      attempts.push(run)
      if (run.context?.truncated || (!trace && !(run.context?.saved && !run.context.events))) partial++
      opaque += run.context?.opaqueShell || 0
      for (const id of run.skills || []) {
        if (!assigned.has(id)) assigned.set(id,[])
        assigned.get(id).push(agent)
      }
      const prompt = (run.promptFiles||[]).map(p=>({at:run.started,operation:'prompt',source:boardSource(clean(p)),path:p}))
      for (const data of [...prompt,...(trace || recent(run))]) {
        const at = Date.parse(data.at)
        if (!Number.isFinite(at)) continue
        const event = {...data,at,end:Date.parse(data.end),agent,member:run.step,visit:run.workspaceRun?.visit}
        events.push(event)
        if (!data.path) { if (data.source==='external') hidden++; continue }
        const path = clean(data.path)
        // Older cards and live signals may contain raw paths rather than relative trace paths.
        if (/^(?:\/|[a-z]:|~\/)/i.test(path) || path.split('/').includes('..')) { hidden++; continue }
        const source = Object.hasOwn(sources,data.source)?data.source:'unknown'
        const key = JSON.stringify([source,source==='project'?'':run.workspaceRun?.workspace,path])
        if (!rows.has(key)) rows.set(key,{path,source,events:[]})
        rows.get(key).events.push(event)
      }
    })
    for (const row of rows.values()) {
      row.events.sort((a,b)=>a.at-b.at)
      row.reads = count(row.events.filter(e=>!e.failed),'read')
      row.writes = count(row.events.filter(e=>!e.failed),'write')
    }
    return {rows:[...rows.values()],events,assigned,partial,opaque,hidden,attempts}
  }

  function scripts(rows) {
    const groups = rows.filter(r=>r.events.some(e=>e.operation==='script'))
    if(!groups.length) return ''
    return '<h4>Observed scripts</h4>'+groups.map(row=>{
      const calls = row.events.filter(e=>e.operation==='script')
      const timed = calls.filter(e=>e.end>=e.at)
      const time = timed.length ? elapsed(timed.reduce((sum,e)=>sum+e.end-e.at,0))+' over '+quantity(timed.length,'timed call') : 'No timing'
      const sized = calls.filter(e=>e.outputChars!=null)
      const details = [sized.length ? sized.reduce((n,e)=>n+e.outputChars,0)+' chars from '+sized.length+' results' : '',
        calls.every(e=>e.repeated!=null) ? quantity(calls.filter(e=>e.repeated).length,'repeat invocation') : ''].filter(Boolean)
      return '<p><b>'+esc(row.path)+'</b> · '+quantity(calls.length,'call')+' · '+quantity(calls.filter(e=>e.failed).length,'reported failure')+' · '+[time,...details].join(' · ')+'</p>'
    }).join('')
  }

  function sizes(run) {
    const p = run.promptUsage, parts = []
    const size = n => n+' chars (~'+Math.ceil(n/4)+' tokens)'
    const h = p?.handoff
    if (h) {
      parts.push('At start · Card request · '+(h.repository?'Repository':'Card folder')+
        (h.summary?' · Card summary':'')+' · '+quantity(h.ownerNotes,'owner note'))
      for (const ref of h.references) parts.push('Visit '+ref.visit+' · '+ref.member+(ref.result?' → '+ref.result:' · Report'))
    } else if (run.tool !== 'tool') parts.push('At start · References unknown')
    const reads = run.context?.readEvidence
    if (reads) parts.push('Read evidence · '+reads.reported+' reported · '+reads.inferred+' inferred · '+
      reads.failed+' failed · '+reads.unknown+' without a result')
    if (run.context?.opaqueShell) parts.push(quantity(run.context.opaqueShell,'unclassified shell command'))
    if (run.context?.possibleScripts) parts.push(quantity(run.context.possibleScripts,'command')+
      ' mentioning a possible script · execution unknown')
    if (p) {
      parts.push('Prompt size · '+size(p.chars)+' · '+p.bytes+' UTF-8 bytes',
        'Template · instructions '+p.instructions+' · memory '+p.memory+' · card type '+p.cardType+' · brief '+p.brief+' chars')
      for (const skill of p.included) parts.push(skill.id+' @ '+skill.version+' · '+size(skill.chars))
    }
    for (const item of run.context?.output || [])
      parts.push(item.source+' output · '+size(item.chars)+' across '+quantity(item.results,'sized result'))
    if (run.firstActivityMs!=null) parts.push('First readable activity · '+elapsed(run.firstActivityMs))
    const os = run.resources
    if (os) parts.push('Direct process · '+os.samples+' samples · CPU '+(os.sampledCpuMs==null?'—':os.sampledCpuMs+' ms')+
      ' · max sampled memory '+(os.maxSampledBytes==null?'—':(os.maxSampledBytes/1048576).toFixed(1)+' MiB'))
    if (run.usageSamples!=null) parts.push(quantity(run.usageSamples,'usage update'))
    for (const m of run.modelUsage||[]) parts.push(m.model+' · '+(m.tokens??'—')+' tokens · uncached input '+(m.input??'—')+
      ' · cache read/write '+(m.cacheRead??'—')+'/'+(m.cacheWrite??'—')+' · output '+(m.output??'—')+
      (m.contextWindow?' · window '+m.contextWindow:'')+(m.costUsd!=null?' · $'+m.costUsd:''))
    if (run.contextWindow!=null) parts.push('Context window · '+run.contextWindow+' tokens · current occupancy unknown')
    if (run.compactions!=null) parts.push(quantity(run.compactions,'reported compaction'))
    if (run.context?.groupsLimited) parts.push('Limited script or skill breakdown')
    return parts.map(s=>'<br>'+esc(s)).join('')
  }

  function evidence(runs,filter) {
    return '<h4>Measurements by attempt</h4>'+runs.map((r,i)=>{
      const a = r.context?.activity, u = r.usage
      const source = ['Tokens '+(u?.tokenSource || (r.tokensReported?'reported':'unavailable')),
        'cost '+(r.estimatedCostUsd!=null && usdOf(r)==null?'estimated':u?.costSource || (usdOf(r)!=null?'known':'unavailable')),
        'time '+(u?.durationSource || 'unknown'), 'context '+(u?.contextSource || (r.context?'observed':'unavailable'))]
      const calls = a ? [quantity(a.calls,'tool call'),quantity(a.results,'result'),quantity(a.failures,'reported failure'),
        a.timed ? elapsed(a.elapsedMs)+' over '+quantity(a.timed,'timed call') : 'No timed calls'].join(' · ') : 'Tool counts unavailable'
      const kinds = a ? [quantity(a.shell,'shell call'),quantity(a.mcp,'MCP call'),quantity(a.web,'web search','web searches'),
        quantity(a.scripts,'script'),quantity(a.other,'other call'),quantity(a.inferred,'inferred operation')].join(' · ') : ''
      const repeated = a?.repeatedBeforeWrite
      const discovery = a?.filesBeforeWrite!=null ? quantity(a.filesBeforeWrite,'file')+' read · '+quantity(a.searchesBeforeWrite,'search','searches')+' before the first write' : ''
      return `<p><b>${esc(label(r,filter ? Number(filter) : i))}</b> · ${esc(r.tool||'Unknown adapter')}<br>${esc(source.join(' · '))}<br>${esc(calls)}
        ${sizes(r)}${kinds?'<br>'+esc(kinds):''}${discovery?'<br>'+esc(discovery):''}${repeated!=null?'<br>'+esc(quantity(repeated,'file'))+' read repeatedly before the first write':''}</p>`
    }).join('')+'<p>Start references show what the runner offered. A returned read shows tool activity only. Failure counts cover returned results. Shell and MCP calls can also be reads, searches or scripts. Durations add overlapping calls. Template sizes precede substitutions. Rough estimates use four characters per token. Output sizes cover reported text only.</p>'
  }

  function render(state, entry, runs) {
    const {mode,source,query,filter,logs} = state
    const {rows,assigned,partial,opaque,hidden,events,attempts} = collect(runs,logs,filter)
    const start = attempts.reduce((a,r)=>Math.min(a,Date.parse(r.started)),Infinity)
    const end = events.reduce((a,e)=>Math.max(a,e.end || e.at),attempts.reduce((a,r)=>Math.max(a,Date.parse(r.ended)||0),0))
    const total = Math.max(1,end-start)
    const visible = rows.filter(r=>(!source || r.source===source) && r.path.toLowerCase().includes(query.toLowerCase()))
    const timestamp = e => `+${elapsed(e.at-start)} · ${e.agent} · ${operations[e.operation] || 'Other'}${e.inferred?' (inferred)':''}${e.failed?' (failed)':''}${e.end>=e.at?' · '+elapsed(e.end-e.at):''}`
    const dot = e => {
      const width = e.end>e.at ? 100*(e.end-e.at)/total : 0
      const kind = Object.hasOwn(operations,e.operation)?e.operation:'other'
      return `<i title="${esc(timestamp(e))}" class="ctx-dot ${kind}${e.failed?' failed':''}${width?' interval':''}" style="left:${100*(e.at-start)/total}%;width:${width}%"></i>`
    }
    const rowHtml = row => {
      const {events,path,source,reads,writes} = row
      const scripts = count(events,'script')
      const info = [scripts && quantity(scripts,'script call'),reads && quantity(reads,'read'),writes && quantity(writes,'write'),count(events,'prompt') && 'In prompt',
        count(events,'search') && 'Search',events.some(e=>e.failed) && 'Failed',events.some(e=>e.inferred) && 'Inferred'].filter(Boolean).join(' · ')
      return `<details class="ctx-row"><summary><span><b>${esc(path)}</b><small>${sources[source]} · ${info || 'Other'}</small></span>
        ${mode==='timeline'?`<span class="ctx-track">${events.map(dot).join('')}</span>`:`<span>${quantity(events.length,'event')} · +${elapsed(events[0].at-start)}</span>`}</summary>
        ${events.map(e=>`<div>${esc(timestamp(e))}</div>`).join('')}</details>`
    }
    const firstWrite = events.filter(e=>e.operation==='write' && e.source==='project' && !e.failed).sort((a,b)=>a.at-b.at)[0]
    const repeats = visible.filter(r=>r.reads>1).sort((a,b)=>b.reads-a.reads)
    const project = rows.filter(r=>r.source==='project')
    const measured = n => partial && !n ? '—' : n
    const input = attempts.every(r=>r.tokensReported) ? attempts.reduce((n,r)=>n+Number(r.inputTokens||0),0) : null
    const directories = new Set(project.filter(r=>r.reads).map(r=>r.path.split('/').slice(0,-1).join('/')))
    const shared = field => project.filter(row=>new Set(row.events.filter(e=>e.operation==='read' && !e.failed)
      .map(e=>e[field]).filter(v=>v!=null)).size>1).length
    const skills = [...assigned].map(([id,agents])=>{
      const file = rows.filter(r=>r.source==='skill' && r.path==='skills/'+id+'/SKILL.md')
      const status = [file.some(r=>count(r.events,'prompt')) && 'In prompt',file.some(r=>r.reads) && 'Read observed'].filter(Boolean)
      return `<div><b>${esc(id)}</b> · ${status.join(' · ') || 'Assigned only'}<small>${esc(agents.join(', '))}</small></div>`
    }).join('')
    let body
    if (mode==='optimize') {
      body = evidence(attempts,filter)+scripts(visible)+`<h4>Repeated reads · ${quantity(repeats.length,'file')}</h4>
        <p>Expand a file to compare agents and timing. Check for duplicate discovery within one attempt. Rechecking an edit or reading a different range can be useful.</p>
        ${repeats.map(rowHtml).join('') || '<p>No repeated reads in this selection.</p>'}
        <h4>Before the first project write</h4><p>${firstWrite?elapsed(firstWrite.at-start)+' from start · '+quantity(events.filter(e=>e.at<firstWrite.at && e.operation==='search').length,'search','searches')+' · '+quantity(project.filter(r=>r.events.some(e=>e.at<firstWrite.at && e.operation==='read' && !e.failed)).length,'project file')+' read.':'No project write observed.'} ${filter?'':'Select one attempt to isolate its discovery work.'}</p>
        <h4>Context across selected attempts</h4><p>${measured(shared('agent'))} files read across attempts · ${measured(shared('member'))} across members · ${measured(shared('visit'))} across visits<br>${quantity(measured(directories.size),'project directory','project directories')} read · ${quantity(measured(project.filter(r=>r.reads && !r.writes).length),'file')} read without a write · ${input==null?'—':compact(input)} uncached input tokens across all activities.</p>
        <h4>Rework across this job</h4><p>${entry.quality?.reworkTokens==null?'Token coverage unavailable':compact(entry.quality.reworkTokens)+' tokens including verification'} · Compare similar jobs in Insights → Quality.</p>`
    } else {
      visible.sort(mode==='timeline'?(a,b)=>a.events[0].at-b.events[0].at:(a,b)=>a.source.localeCompare(b.source)||a.path.localeCompare(b.path))
      body = mode==='timeline' && visible.length ? `<div class="ctx-legend">${Object.entries(operations).map(([k,v])=>`<span class="${k}">${v}</span>`).join('')}</div>
        <div class="ctx-axis"><small>Elapsed time</small><span>0s <span>${elapsed(total/2)}</span> ${elapsed(total)}</span></div>`:''
      body += visible.map(rowHtml).join('') || '<p>No file observations match this selection.</p>'
      if (mode==='timeline') body+='<p>Dots mark events. Bars show observed tool duration where both timestamps exist. Expand a row for individual events.</p>'
    }
    return `<section class="ctx-view">
      <div class="ctx-head"><h3>Context${handbookHelp('metrics')}</h3><div class="seg">${Object.entries(modes).map(([id,title])=>`<button data-ctx-mode="${id}" aria-pressed="${mode===id}">${title}</button>`).join('')}</div></div>
      <select aria-label="Context attempt" data-ctx="filter"><option value="">All attempts (${runs.length})</option>${runs.map((r,i)=>`<option value="${i}"${selected(filter,String(i))}>${esc(label(r,i))}</option>`).join('')}</select>
      <div class="ctx-stats">${[[project.filter(r=>r.reads).length,'Project files read'],[project.filter(r=>r.writes).length,'Project files written'],[count(events,'search'),'Searches'],[assigned.size,'Skills assigned']].map(([n,title])=>`<span><strong>${measured(n)}</strong>${title}</span>`).join('')}</div>
      <p class="ctx-note">Observed activity only · ${partial?'Limited history for '+partial+' of '+attempts.length+' attempts · ':''}${quantity(measured(opaque),'opaque shell call')} · ${quantity(measured(hidden),'path')} withheld. Reads include inferred commands. Tool requests cannot prove what the model used.</p>
      ${skills?`<details class="ctx-skills"><summary>Assigned skills and prompt coverage (${assigned.size})</summary>${skills}</details>`:''}
      <div class="ctx-controls"><input type="search" aria-label="Filter paths" data-ctx="query" placeholder="Filter paths" value="${esc(query)}">
      <select data-ctx="source" aria-label="File source"><option value="">All sources</option>${Object.entries(sources).map(([k,v])=>`<option value="${k}"${selected(source,k)}>${v}</option>`).join('')}</select></div>
      ${body}</section>`
  }

  async function show(selection, entry) {
    const runs = (entry.job.steps || []).filter(r=>r.tool!=='tool')
    if (!runs.length) return showTab('context','<p class="note">No agent attempts recorded yet.</p>')
    const state = selection.contextView ??= {mode:'timeline',source:'',query:'',filter:'',logs:new Map(),pending:new Map()}
    const pending = runs.filter(r=>r.context?.saved && r.context.events && r.log && !state.logs.has(r.log))
    const current = () => open===selection && open.tab==='context' && findOpen()?.job===entry.job
    if (pending.length) {
      if (!$('d-doc').querySelector('.ctx-view')) showTab('context','<p class="note">Loading context…</p>')
      for (const r of pending) {
        if (!state.pending.has(r.log)) state.pending.set(r.log,load(entry,r))
        const data = await state.pending.get(r.log)
        state.pending.delete(r.log)
        if (data || entry.job.ended) state.logs.set(r.log,data)
        if (open!==selection || open.tab!=='context') return
      }
    }
    if (current()) showTab('context',render(state,entry,runs))
  }

  function update(event) {
    const el = event.target.closest('[data-ctx],[data-ctx-mode]')
    if (!el || !open?.contextView || open.tab!=='context') return
    const key = el.dataset.ctx
    if (event.type!==(key==='query'?'input':key?'change':'click')) return
    const pos = el.selectionStart
    open.contextView[key || 'mode'] = el.value || el.dataset.ctxMode || ''
    const selector = key?`[data-ctx="${key}"]`:`[data-ctx-mode="${el.dataset.ctxMode}"]`
    refreshDrawer().then(()=>{
      const next = $('d-doc').querySelector(selector)
      next?.focus({preventScroll:true})
      if (pos!=null) next?.setSelectionRange(pos,pos)
    })
  }
  for (const type of ['click','input','change']) document.addEventListener(type,update)
  return {show}
})()
