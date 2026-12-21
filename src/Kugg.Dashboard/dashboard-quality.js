'use strict'

// Trends use closed jobs grouped by creation date, just like the Insights period filter.
// The job list also shows open work. No inference from step order, outcome names or titles.
const Quality = (() => {
  let metric = 'failures', group = 'week'
  const sum = (rows, key) => rows.reduce((n,r) => n + r.quality[key], 0)
  const percent = n => Math.round(n * 100) + '%'
  const average = n => n.toFixed(2)
  const measured = r => r.quality?.questions != null
  const checked = r => measured(r) && !r.quality.unknown && r.quality.failed + r.quality.passed > 0
  const classified = r => measured(r) && !r.quality.unknown && r.job.qualityEvents.some(e => e.kind === 'decision')
  const known = key => r => r.quality?.[key] != null
  const attempts = r => (r.job.steps || []).filter(run=>run.tool!=='tool')
  const traced = r => attempts(r).length>0 && attempts(r).every(run=>run.context)
  const perJob = key => rows => rows.flatMap(attempts).reduce((total,run)=>total+run.context[key],0)/rows.length
  const firstWrite = r => Math.min(...attempts(r).filter(run=>run.context?.firstProjectWriteMs!=null)
    .map(run=>Date.parse(run.started)+run.context.firstProjectWriteMs)) - Math.min(...attempts(r).map(run=>Date.parse(run.started)))
  const timeToFirstAgent = r => Math.min(...attempts(r).map(run=>Date.parse(run.started))) - Date.parse(r.job.created)
  function median(values) {
    values.sort((a,b)=>a-b)
    const mid = Math.floor(values.length/2)
    return values.length%2 ? values[mid] : (values[mid-1]+values[mid])/2
  }
  // Each measure declares its own denominator. Missing prices never count as zero.
  const metrics = {
    failures: ['Failures per job', checked, rows => sum(rows,'failed')/rows.length, average],
    first: ['First pass yield',known('firstPass'),rows => sum(rows,'firstPass')/rows.length,percent],
    needs: ['Needs you per job',measured,rows => sum(rows,'questions')/rows.length,average],
    dependency: ['Jobs needing you',measured,rows => rows.filter(r=>r.quality.questions).length/rows.length,percent],
    rework: ['Jobs with rework',classified,rows => rows.filter(r=>r.quality.changes).length/rows.length,percent],
    cost: ['Rework cost',known('reworkUsd'),rows => sum(rows,'reworkUsd'),usd],
    share: ['Rework cost share',r=>known('reworkUsd')(r) && known('totalUsd')(r),
      rows => sum(rows,'totalUsd') ? sum(rows,'reworkUsd')/sum(rows,'totalUsd') : null,percent],
    time: ['Rework time',known('reworkMs'),rows => sum(rows,'reworkMs'),ms => span(ms)],
    delivery: ['Cost per delivery',r=>known('delivered')(r) && known('totalUsd')(r),
      rows => sum(rows,'delivered') ? sum(rows,'totalUsd')/sum(rows,'delivered') : null,usd],
    reworkTokens: ['Rework tokens',known('reworkTokens'),rows => sum(rows,'reworkTokens'),n=>compact(n)],
    reads: ['Observed read requests per job',traced,perJob('reads'),average],
    searches: ['Observed searches per job',traced,perJob('searches'),average],
    opaque: ['Opaque shell calls per job',traced,perJob('opaqueShell'),average],
    firstWrite: ['Mean time to first project write',r=>traced(r) && Number.isFinite(firstWrite(r)),
      rows=>rows.reduce((total,row)=>total+firstWrite(row),0)/rows.length,ms=>span(ms)],
    verifiedTokens: ['Tokens per verified delivery',r=>known('verifiedDelivery')(r) && known('totalTokens')(r),
      rows => sum(rows,'verifiedDelivery') ? sum(rows,'totalTokens')/sum(rows,'verifiedDelivery') : null,n=>compact(n)],
    verifiedCost: ['Cost per verified delivery',r=>known('verifiedDelivery')(r) && known('totalUsd')(r),
      rows => sum(rows,'verifiedDelivery') ? sum(rows,'totalUsd')/sum(rows,'verifiedDelivery') : null,usd],
    retries: ['Retries per job',known('retries'),rows => sum(rows,'retries')/rows.length,average],
    starts: ['Agent starts per job',r=>attempts(r).length>0,rows=>rows.flatMap(attempts).length/rows.length,average],
    startup: ['Time to first agent',r=>Number.isFinite(timeToFirstAgent(r)) && timeToFirstAgent(r)>=0,
      rows=>median(rows.map(timeToFirstAgent)),n=>span(n)],
    lead: ['Median time to verified delivery',r=>r.quality?.verifiedDelivery && ms(r.job.ended)>=ms(r.job.created),
      rows=>median(rows.map(r=>ms(r.job.ended)-ms(r.job.created))),n=>span(n)],
    technical: ['Technical failures per job',known('technicalFailures'),rows => sum(rows,'technicalFailures')/rows.length,average]
  }
  const overviewMetrics = Object.keys(metrics)
  const activityKeys = {
    calls:'Tool calls',results:'Tool results',failures:'Reported tool failures',shell:'Shell calls',
    mcp:'MCP calls',web:'Web searches',scripts:'Script calls',other:'Other calls',inferred:'Inferred operations',
    filesRead:'Distinct files read',filesWritten:'Distinct files written',directories:'Directories read',
    readOnlyFiles:'Files read without writing',repeatedFiles:'Files read repeatedly',
    repeatedBeforeWrite:'Repeated files before first write',searchesBeforeWrite:'Searches before first write',
    filesBeforeWrite:'Files read before first write'
  }
  const activity = r => r.context?.activity
  // Attempt measures use individual members, even when a read-only sibling has no write.
  function perAttempt(name,read,format=average) {
    return [name,row=>Number.isFinite(read(row.run)),rows=>rows.reduce((n,row)=>n+read(row.run),0)/rows.length,format]
  }
  metrics.attemptTokens = perAttempt('Tokens per attempt',r=>tokensOf(r),n=>compact(Math.round(n)))
  metrics.promptSize = perAttempt('Prompt characters',r=>r.promptUsage?.chars)
  metrics.skillSize = perAttempt('Included skill characters',r=>r.promptUsage?.included.reduce((n,s)=>n+s.chars,0))
  metrics.outputSize = perAttempt('Observed result characters',r=>r.context?.output?.length ? r.context.output.reduce((n,s)=>n+s.chars,0) : null)
  metrics.usageSamples = perAttempt('Usage updates',r=>r.usageSamples)
  metrics.sampledCpu = perAttempt('Sampled process CPU, ms',r=>r.resources?.sampledCpuMs)
  metrics.sampledMemory = perAttempt('Max sampled process memory, MiB',r=>r.resources?.maxSampledBytes/1048576)
  metrics.firstActivity = perAttempt('Time to first agent activity',r=>r.firstActivityMs,n=>Math.round(n)+' ms')
  metrics.attemptCost = perAttempt('Known cost per attempt',r=>usdOf(r),usd)
  metrics.attemptTime = perAttempt('Elapsed time per attempt',r=>r.ended ? ms(r.ended)-ms(r.started) : null,n=>span(n))
  metrics.attemptFirstWrite = perAttempt('Time to first write per attempt',r=>r.context?.firstProjectWriteMs,n=>span(n))
  for(const [key,name] of Object.entries(activityKeys)) {
    metrics['tool.'+key] = perAttempt(name+' per attempt',r=>
      r.context?.truncated && ['results','failures'].includes(key) ? null : activity(r)?.[key])
  }
  function ratio(name,field,base,format) {
    return Object.assign([name,({run})=>!run.context?.truncated && activity(run)?.[base]>0,rows=>{
      const sum = key => rows.reduce((s,row)=>s+activity(row.run)[key],0)
      return sum(field)/sum(base)
    },format],{tool:true})
  }
  metrics.failureRate = ratio('Failure rate among tool results','failures','results',percent)
  metrics.returnRate = ratio('Tool calls with results','results','calls',percent)
  metrics.scriptFailureRate = ratio('Failure rate among script results','scriptFailures','scriptResults',percent)
  metrics.scriptTime = ratio('Mean time per timed script','scriptMs','timedScripts',ms=>Math.round(ms)+' ms')
  metrics.toolTime = ratio('Mean time per timed call','elapsedMs','timed',ms=>Math.round(ms)+' ms')

  function measure(rows,id) {
    const [label,include,calculate,format] = metrics[id]
    const sample = rows.filter(include)
    const complete = !['delivery','verifiedCost','verifiedTokens'].includes(id) || sample.length === rows.length
    const value = sample.length && complete ? calculate(sample) : null
    return {label,value,text:value == null ? '—' : format(value),count:sample.length,total:rows.length}
  }
  const versions = job => Object.entries(job.boardVersions || {}).sort(([a],[b])=>a.localeCompare(b))
    .map(([board,version]) => board+' '+version).join(' · ') || 'Unknown version'
  function groupKey({job,repo,run}) {
    const members = run ? [run] : job.steps || []
    if (group === 'version') return versions(job)
    if (group === 'board') return repo.id
    if (group === 'repo') return job.repo || 'No repository recorded'
    if (group === 'type') return job.type || 'No type recorded'
    if (group === 'included') return [...new Set(members.flatMap(r=>(r.promptUsage?.included||[]).map(s=>s.id+' @ '+s.version)))].sort().join(' · ') || 'None recorded'
    if (group === 'skills' || group === 'agent' || group === 'adapter' || group === 'step') {
      const keys = members.flatMap(r => {
        if (group === 'step') return [r.workspaceRun?.stepId || r.step]
        if (group === 'agent') return [r.step]
        if (group === 'adapter') return [r.tool || 'Unknown']
        return r.skills || []
      })
      return [...new Set(keys)].sort().join(' · ') || 'None recorded'
    }
    if (group === 'model') {
      const models = members.filter(r=>r.tool!=='tool').flatMap(r=>r.models?.length?r.models:[r.requestedModel ? r.requestedModel+' (requested)' : 'Unknown'])
      return [...new Set(models)].sort().join(' · ') || 'Unknown'
    }
    const date = new Date(job.created)
    if (group === 'week') date.setUTCDate(date.getUTCDate() - (date.getUTCDay()+6)%7)
    return date.toISOString().slice(0,10)
  }
  function selector(key,title,options,selected) {
    const option = ([id,label]) => `<option value="${id}" ${selected===id?'selected':''}>${label}</option>`
    const items = Object.entries(options).map(([id,label]) => typeof label === 'object'
      ? `<optgroup label="${id}">${Object.entries(label).map(option).join('')}</optgroup>` : option([id,label])).join('')
    return `<label>${title}<select data-quality-filter="${key}">${items}</select></label>`
  }
  document.addEventListener('change',event=>{
    const key = event.target.dataset.qualityFilter
    if (!key) return
    if (key === 'metric') metric = event.target.value
    else group = event.target.value
    renderMonitor(visible())
    document.querySelector(`[data-quality-filter="${key}"]`)?.focus({preventScroll:true})
  })

  function trends(closed) {
    const options = {}
    for (const [id,[label]] of Object.entries(metrics)) {
      const kind = overviewMetrics.includes(id) ? 'Jobs' : id.startsWith('tool.') || metrics[id].tool ? 'Tool activity' : 'Agent attempts'
      ;(options[kind] ||= {})[id] = label
    }
    const groups = {week:'Week of creation',day:'Day of creation',version:'Board versions',board:'Board',repo:'Repository',type:'Card type',model:'Model set',skills:'Assigned skill set',included:'Included skill versions',agent:'Member set',step:'Step set',adapter:'Adapter set'}
    const controls = `<div class="eval-controls">${selector('metric','Measure',options,metric)}${selector('group','Compare by',groups,group)}</div>`
    const buckets = new Map()
    const byAttempt = !overviewMetrics.includes(metric)
    const samples = byAttempt ? closed.flatMap(row=>attempts(row).map(run=>({job:row.job,repo:row.repo,run}))) : closed
    for (const row of samples) {
      const key = groupKey(row)
      if (!buckets.has(key)) buckets.set(key,[])
      buckets.get(key).push(row)
    }
    const values = [...buckets.keys()].sort().map(key=>({key,...measure(buckets.get(key),metric)}))
    const max = metrics[metric][3] === percent ? 1 : values.reduce((n,r)=>Math.max(n,r.value || 0),0) || 1
    const bars = values.map(({key,text,count,total,value})=>{
      const label = group === 'version' ? key.replace(/\b[a-f\d]{16,}\b/gi,hash=>hash.slice(0,10)) : key
      return `<div class="eval-bar" title="${esc(key)}"><span>${esc(label)}</span>
        <meter aria-label="${esc(label)}" min="0" max="${max}" value="${value ?? 0}" ${value == null?'hidden':''}></meter>
        <b>${text}</b><small>${count} of ${total}</small></div>`
    }).join('')
    return panel('Quality trends',byAttempt?'Agent attempts in closed jobs · UTC':'Closed jobs · UTC',controls+bars,
      byAttempt ? 'Counts show eligible agent attempts. Skill sets describe the individual assignment. Failure rates use observed results. Durations use timed calls.'
        : 'Counts show eligible closed jobs. Sets describe the entire job. Weeks start on Monday. Missing data is excluded.')
  }

  const table = (headers,body) => `<div class="monitor-scroll"><table class="monitor-table"><thead><tr>${headers.map(h=>`<th>${h}</th>`).join('')}</tr></thead><tbody>${body}</tbody></table></div>`
  function coverage(entries) {
    const list = entries.flatMap(attempts)
    const n = predicate => list.filter(predicate).length+' of '+list.length
    const values = [['Tokens',r=>r.tokensReported],['Known cost',r=>usdOf(r)!=null],['Model',r=>r.models?.length],
      ['Turns',r=>r.turns!=null],['Duration',r=>r.durationMs!=null],
      ['Cache reads',r=>r.tokensReported && detailKnown(r,'cacheRead')],
      ['Cache writes',r=>r.tokensReported && detailKnown(r,'cacheWrite')],
      ['Reasoning',r=>r.tokensReported && detailKnown(r,'reasoning')],['Context summary',r=>r.context],['Tool calls',activity],
      ['Prompt size',r=>r.promptUsage],['First readable activity',r=>r.firstActivityMs!=null],
      ['Model breakdown',r=>r.modelUsage?.length],['Usage updates',r=>r.usageSamples>0],
      ['Process CPU',r=>r.resources?.sampledCpuMs!=null],['Process memory',r=>r.resources?.maxSampledBytes!=null],
      ['Sized tool results',r=>r.context?.output?.length],['Limited script or skill groups',r=>r.context?.groupsLimited],
      ['Full stored history',r=>r.context?.saved && !r.context.truncated]]
    const rows = values.map(([label,check])=>'<tr><td>'+label+'</td><td>'+n(check)+'</td></tr>').join('')
    return '<div data-coverage>'+panel('Measurement coverage','All agent attempts',table(['Measurement','Attempts with data'],rows),
      'Counts include open jobs. A full history covers observed events only. An opaque command can hide additional work.')+'</div>'
  }

  function comparisons(entries) {
    const groups = new Map()
    for(const entry of entries) for(const r of entry.job.steps||[]) {
      const key = JSON.stringify([r.workspaceRun?.workspace||entry.repo.id,r.workspaceRun?.stepId,r.step,
        [...(r.skills||[])].sort(),r.tool,modelOf(r)])
      if (!groups.has(key)) groups.set(key,[])
      groups.get(key).push(r)
    }
    const cells = [...groups].map(([key,list])=>{
      const [board,step,agent,skills,adapter,model] = JSON.parse(key)
      const observed = list.map(activity).filter(Boolean)
      const sum = field => observed.reduce((n,a)=>n+a[field],0)
      const tokens = list.filter(r=>r.tokensReported)
      const times = list.filter(r=>r.ended && ms(r.ended)>=ms(r.started)).map(r=>ms(r.ended)-ms(r.started)).sort((a,b)=>a-b)
      const priced = list.filter(r=>usdOf(r)!=null)
      const sample = (value,count) => count ? esc(value)+' <small>('+count+'/'+list.length+')</small>' : '—'
      const failures = list.filter(r=>['error','timeout','looping','stalled'].includes(r.status)).length
      return `<tr><td>${esc(board+' / '+(step||'—'))}<br>${esc(agent)}<br>${esc(skills.join(', ')||'—')}</td>
        <td>${esc(adapter||'—')}<br>${esc(model)}</td><td>${list.length}</td><td>${failures}</td>
        <td>${times.length?sample(span(median(times)),times.length):'—'}</td>
        <td>${sample(compact(tokens.reduce((n,r)=>n+tokensOf(r),0)),tokens.length)}</td>
        <td>${sample(usd(money(priced)),priced.length)}</td>
        <td>${sample(sum('calls'),observed.length)}</td><td>${observed.length?sum('failures')+' / '+sum('results'):'—'}</td>
        <td>${sample(sum('scripts'),observed.length)}</td></tr>`
    }).join('')
    return '<div data-attempts>'+panel('Work by step and skill set','All selected jobs',table(
      ['Step, member and skills','Adapter and model','Attempts','Technical errors','Median elapsed','Tokens','Known cost','Calls','Failed / results','Scripts'],cells),
      'Parentheses show attempt coverage. Totals belong to the whole assigned skill set. Compare similar tasks and check outcomes before changing instructions.')+'</div>'
  }

  function optimization(entries) {
    const skills = new Map(), scripts = new Map(), routes = new Map(), pairs = new Map()
    const append = (map,parts,value) => {
      const key = JSON.stringify(parts)
      if (!map.has(key)) map.set(key,[])
      map.get(key).push(value)
    }
    const rows = (map,make) => [...map].map(([key,list])=>'<tr>'+make(JSON.parse(key),list)
      .map(value=>'<td>'+esc(String(value??'—'))+'</td>').join('')+'</tr>').join('')
    const add = (list,key) => list.reduce((n,r)=>n+r[key],0)
    const covered = (list,key) => {
      const known = list.filter(r=>r[key]!=null)
      return known.length ? add(known,key)+' ('+known.length+'/'+list.length+')' : null
    }
    for(const entry of entries) {
      const {job} = entry, visits = new Map()
      for(const r of job.steps||[]) {
        const board = r.workspaceRun?.workspace||entry.repo.id
        const v = r.workspaceRun?.visit
        if(v!=null) {
          if(!visits.has(v)) visits.set(v,[])
          visits.get(v).push(r)
        }
        if(r.workspaceRun?.stepId) append(pairs,[board,r.workspaceRun.stepId,r.step,job.boardVersions?.[board]],r)
        for(const id of r.skills||[]) {
          const included = r.promptUsage?.included.filter(s=>s.id===id)
          const reads = r.context?.skillReads && !r.context.groupsLimited ?
            r.context.skillReads.find(s=>s.id===id)?.reads||0 : null
          append(skills,[board,id,included?.[0]?.version],{entry,reads,
            repeats:reads==null?null:Math.max(0,reads-1),included:included?Number(!!included.length):null,
            chars:included?.reduce((n,s)=>n+s.chars,0)})
        }
        for(const s of r.context?.scripts||[]) {
          const owner = s.source==='project' ? job.repo : board
          append(scripts,[owner||board,s.source,s.path,s.version],{...s,
            cpu:s.source==='observer'?r.resources?.sampledCpuMs:null,
            memory:s.source==='observer' && r.resources?.maxSampledBytes!=null?Math.round(r.resources.maxSampledBytes/1024):null})
        }
      }
      const seen = new Set()
      for(const e of job.qualityEvents||[]) {
        if(e.kind!=='decision') continue
        const key = JSON.stringify([e.board,e.step])
        const runs = visits.get(e.visit)||[]
        const times = runs.map(r=>[ms(r.started),r.ended?ms(r.ended):NaN]).sort((a,b)=>a[0]-b[0])
        let effort = null, overlap = null
        if(times.length && times.every(([start,end])=>end>=start)) {
          let until = -Infinity
          effort = overlap = 0
          for(const [start,end] of times) {
            effort += end-start
            overlap += Math.max(0,Math.min(until,end)-start)
            until = Math.max(until,end)
          }
        }
        append(routes,[e.board,e.step,e.destination,job.boardVersions?.[e.board]],{
          revisit:Number(seen.has(key)),rework:e.rework?1:['passed','failed','neutral'].includes(e.result)?0:null,effort,overlap,
          agents:runs.filter(r=>r.tool!=='tool').length,tools:runs.filter(r=>r.tool==='tool').length,
          cost:runs.length && runs.every(r=>usdOf(r)!=null)?money(runs):null})
        seen.add(key)
      }
    }
    const skillRows = rows(skills,([board,id,version],list)=>{
      const jobs = [...new Set(list.map(s=>s.entry))]
      const first = jobs.filter(e=>e.quality?.firstPass!=null)
      const rework = jobs.filter(e=>e.job.ended && classified(e))
      return [board+' / '+id,version||'—',list.length,covered(list,'included'),covered(list,'chars'),
        covered(list,'reads'),covered(list,'repeats'),jobs.length,first.length?sum(first,'firstPass')+' / '+first.length:null,
        rework.length?rework.filter(e=>e.quality.changes).length+' / '+rework.length:null]
    })
    const scriptRows = rows(scripts,([owner,source,path,version],list)=>{
      const timed = add(list,'timed'), sized = add(list,'sized')
      const label = source==='project' ? owner.split(/[\\/]/).filter(Boolean).at(-1)||'Repository' : owner
      return [label+' / '+source+' / '+path,version||'—',add(list,'calls'),add(list,'results'),add(list,'failures'),
        list.every(s=>s.repeats!=null)?add(list,'repeats'):null,timed?add(list,'elapsedMs')+' / '+timed:null,
        sized?add(list,'outputChars')+' / '+sized:null,covered(list,'cpu'),
        list.reduce((max,s)=>s.memory==null?max:Math.max(max??0,s.memory),null)]
    })
    const flowRows = rows(routes,([board,step,next,version],list)=>{
      const priced = list.filter(v=>v.cost!=null)
      return [board+' / '+step+' → '+(next||'—'),version?.slice(0,12),list.length,add(list,'revisit'),covered(list,'rework'),
        add(list,'agents'),add(list,'tools'),covered(list,'effort'),covered(list,'overlap'),
        priced.length?usd(add(priced,'cost'))+' ('+priced.length+'/'+list.length+')':null]
    })
    const paired = new Map([...pairs].filter(([,runs])=>runs.some(r=>r.tool==='tool') && runs.some(r=>r.tool!=='tool')))
    const pairRows = rows(paired,([board,step,member,version],runs)=>{
      const group = tool => runs.filter(r=>(r.tool==='tool')===tool && r.ended && ms(r.ended)>=ms(r.started))
      const agents = group(false), tools = group(true)
      const elapsed = list => list.length ? Math.round(median(list.map(r=>ms(r.ended)-ms(r.started)).sort((a,b)=>a-b))) : null
      const a = elapsed(agents), t = elapsed(tools)
      return [board+' / '+step+' / '+member,version?.slice(0,12),agents.length,a,tools.length,t,
        a!=null && t!=null?a-t:null]
    })
    const section = (name,title,columns,body,note) => body ? '<div data-'+name+'-usage>'+
      panel(title,'All selected jobs',table(columns,body),note)+'</div>' : ''
    return section('skill','Skill assignments and outcomes',['Skill','Included version','Assigned','Included','Template chars','Reads','Repeat reads','Jobs','First pass','With rework'],skillRows,
      'Counts in parentheses show assignment coverage. Reads cover SKILL.md requests. Outcomes describe whole jobs and can appear under several skills.')+
      section('script','Script activity',['Script','Version','Calls','Results','Failures','Repeat calls','Total ms / timed','Output chars / sized','Sampled CPU ms','Max sampled KiB'],scriptRows,
      'Repeat calls have identical command text within an attempt. Inputs on disk may change. Only identified paths and measured output are included.')+
      section('pair','Agent and tool time',['Member','Version','Timed agents','Median ms','Timed tools','Median ms','Agent − tool ms'],pairRows,
      'Same board, version, step and member. Tools can handle simpler cases. Differences are descriptive and do not establish savings.')+
      section('flow','Routes and repeated work',['From → destination','Version','Decisions','Revisits','Rework','Agents','Tools','Effort ms','Overlap ms','Known cost'],flowRows,
      'Revisits count returns to the source step. Overlap is total attempt time minus time active in the visit. Parentheses show measured visits. Compare similar work before attributing savings.')
  }

  function breakdown(entries) {
    const questions = new Map(), steps = new Map()
    for (const {job} of entries) for (const e of job.qualityEvents || []) {
      if (e.kind === 'question') questions.set(e.question,(questions.get(e.question)||0)+1)
      if (e.kind !== 'decision' || e.result === 'neutral') continue
      const key = e.board + ' / ' + e.step
      if (!steps.has(key)) steps.set(key,{passed:0,failed:0,unknown:0})
      const row = steps.get(key)
      if (e.result === 'passed') row.passed++
      else if (e.result === 'failed') row.failed++
      else row.unknown++
    }
    const byStep = [...steps].sort((a,b)=>b[1].failed-a[1].failed).map(([key,{passed,failed,unknown}])=>
      `<tr><td>${esc(key)}</td><td>${failed}</td><td>${passed}</td><td>${unknown}</td><td>${passed+failed ? percent(failed/(passed+failed)) : '—'}</td></tr>`).join('')
    const reasons = [...questions].map(([reason,n])=>`<span class="pill">${esc(reason)} · ${n}</span>`).join(' ')
    return panel('Where checks failed','All selected jobs',byStep ? table(['Board / step','Failed','Passed','Unknown','Failure rate'],byStep)
      : '<p>No classified checks recorded.</p>','One decision per step visit, even with multiple reviewers. This identifies where problems were detected. Neutral routes and skipped steps are excluded.')
      +panel('Needs you by reason','All recorded pauses',reasons || '<p>No recorded pauses.</p>',
        'Planned approvals and requests for help are counted separately from quality failures.')
  }

  // Keep the historical view separate from live totals. Never mutate the board snapshot.
  let saved = null
  const identity = ({repo,job}) => JSON.stringify([repo.id,job.id,job.created,job.updated])
  document.addEventListener('click',async event=>{
    const button = event.target.closest('[data-history-read]')
    if(!button) return
    const key = button.dataset.historyRead
    if(saved?.key===key) {
      saved=null
      renderMonitor(visible())
      return
    }
    const current = saved = {key}
    const [repo,job,created,updated] = JSON.parse(key)
    button.disabled = true
    try {
      const response = await fetch('/api/history-metrics?'+new URLSearchParams({repo,job}),{cache:'no-store'})
      if(!response.ok) throw new Error()
      const data = await response.json()
      if(data.created!==created || data.updated!==updated) throw new Error()
      current.data = data
    } catch { current.error = true }
    if(saved===current && document.querySelector('[data-quality]')) {
      renderMonitor(visible())
      document.querySelector('[data-history-report]')?.scrollIntoView({block:'nearest'})
    }
  })

  function historical(entries) {
    if(!saved) return ''
    const entry = entries.find(e=>identity(e)===saved.key)
    if(!entry) { saved=null; return '' }
    const data = saved.data
    if(!data) return '<p data-history-report role="status">'+(saved.error?'Could not read this history. Refresh the board and try again.':'Reading saved events…')+'</p>'
    const sources = {recorded:'Recorded',replayed:'Replayed',partial:'Partial',unavailable:'Unavailable'}
    const rows = data.rows.map(s=>{
      const run = entry.job.steps[s.number-1], a = s.context?.activity
      const flags = [s.modelRejected && 'Model rejected',s.connectionFailure && 'Connection failure',
        s.unavailableTools && s.unavailableTools+' unavailable tool calls',
        run.status==='stalled' && 'Stalled',s.context?.truncated && 'Limited history',
        s.context?.opaqueShell && 'Opaque commands'].filter(Boolean)
      const values = [s.number+' · '+run.step,(run.skills||[]).join(', ')||'—',sources[s.source],
        s.promptChars,s.tokens!=null?s.tokens+(s.recoveredTokens?'*':''):null,
        s.costUsd!=null?usd(s.costUsd)+(s.recoveredCost?'*':''):null,a?.calls,a?.failures,
        s.context?.searches,s.context?.reads,s.context?.opaqueShell,a?.scripts,
        flags.join(' · ') || '—']
      return '<tr>'+values.map(v=>'<td>'+esc(String(v??'—'))+'</td>').join('')+'</tr>'
    }).join('')
    const count = key => data.rows.filter(s=>s.source===key).length
    const scope = Object.entries(sources).map(([k,label])=>label+' '+count(k)).join(' · ')
    const summary = panel('Saved measurements · '+esc(entry.job.id),'Reader v'+data.version,
      '<p>'+scope+' · Duplicates skipped '+data.duplicates+'</p>'+table(
      ['Attempt','Skills','Source','Prompt chars','Tokens','Cost','Calls','Tool failures','Searches','Reads','Opaque shell','Scripts','Signals'],rows),
      'Replay uses saved events only. Partial rows show observations with gaps. * Recovered totals. Missing counters and ambiguous prompt sizes remain unknown. Board totals are unchanged.')
    const steps = data.rows.map(s=>({...entry.job.steps[s.number-1],context:s.context}))
    return '<div data-history-report>'+summary+optimization([{...entry,job:{...entry.job,steps}}])+'</div>'
  }

  // Columns with no known value in any selected job are left out.
  const jobColumns = [
    ['Needs you',q=>q?.questions??'—'],['Failed checks',null],['Rework requests',q=>q?.changes??'—'],
    ['Technical errors',q=>q?.technicalFailures??'—'],['Stopped',q=>q?.stopped??'—'],['Retries',q=>q?.retries??'—'],
    ['Rework time',q=>q?.reworkMs==null?'—':span(q.reworkMs)],['Rework cost',q=>usd(q?.reworkUsd??null)],['Total cost',q=>usd(q?.totalUsd??null)]]
  function jobs(entries) {
    const cells = entries.map(entry=>{
      const {quality:q} = entry, counted = measured(entry)
      const failures = !counted || !q.failed && !checked(entry) ? '—' : q.failed+(q.unknown?' + unknown':'')
      return jobColumns.map(([,value])=>value ? String(value(q)) : String(failures))
    })
    const shown = jobColumns.map((_,i)=>cells.some(row=>row[i]!=='—'))
    const body = entries.map((entry,index)=>{
      const {job,live,quality:q} = entry
      const counted = measured(entry)
      const facts = (job.qualityEvents || []).filter(e=>e.result==='failed'||e.rework||e.kind==='question')
      const detail = facts.map(e=>`<li>${esc([e.visit,e.board,e.step,e.outcome,e.result,e.question,e.rework?'rework':''].filter(Boolean).join(' · '))}</li>`).join('')
      const tokens = q?.totalTokens==null ? '' : ` · ${compact(q.totalTokens)} tokens${q.reworkTokens==null?'':`, ${compact(q.reworkTokens)} in rework`}`
      const notes = counted ? `${q.unknown} unknown decisions · ${q.unpriced} unpriced attempts${q.unresolved?' · rework unresolved':''}${tokens}` : 'No measurement history'
      const where = [cardStatus(job,live)[0], job.ended ? '' : job.workflow?.stepName].filter(Boolean).join(' · ')
      const history = DEMO_MODE || !job.steps?.length ? '' :
        `<button type="button" class="btn quiet" data-history-read="${esc(identity(entry))}">${saved?.key===identity(entry)?'Close analysis':'Analyze saved logs'}</button>`
      return `<tr><td>${jobLink(entry)}${history}<details><summary>${esc(where)} · Details</summary><small>${notes}</small>
        ${detail?`<ul>${detail}</ul>`:''}${q?.reworkVisits?.length?`<small>Rework visits · ${esc(q.reworkVisits.join(', '))}</small>`:''}</details></td>
        ${cells[index].filter((_,i)=>shown[i]).map(value=>`<td>${value}</td>`).join('')}</tr>`
    }).join('')
    return panel('Quality by job',plural(entries.length,'job')+' · closed first',table(['Job',...jobColumns.filter((_,i)=>shown[i]).map(([name])=>name)],body),
      'A dash means unknown or not applicable. Columns without any known value are hidden. Tokens are under Details. Rework includes the resolving check. Overlapping time and attempts are counted once.')
  }

  // The first answers: how many jobs ended well, where work went back and what to look at next.
  const plural = (n,word) => n+' '+word+(n===1?'':'s')
  const share = (part,whole) => whole ? percent(part/whole) : '—'
  const of = (part,whole,unit) => part+' of '+whole+' '+unit
  function summary(closed) {
    const classified = closed.filter(r=>r.quality?.verifiedDelivery!=null)
    if(!classified.length) return '<div data-quality-summary>'+panel('How the factory is doing',plural(closed.length,'closed job'),
      '<p class="quality-empty"><strong>No classified outcomes yet.</strong> Results appear when a closed job passes or fails a check that the board classifies. '
      +'Open <a href="#view-editor">Settings › Boards</a>, select a route and set its Quality measurements. Existing cards keep the board version they started with.</p>')+'</div>'
    const count = test => classified.filter(test).length
    const needs = closed.filter(r=>r.quality?.questions!=null)
    const tiles = tile('Verified deliveries',share(count(r=>r.quality.verifiedDelivery),classified.length),
        of(count(r=>r.quality.verifiedDelivery),classified.length,'closed jobs')+' · delivered, last check passed and no open rework')
      +tile('First pass',share(count(r=>r.quality.firstPass),classified.length),
        of(count(r=>r.quality.firstPass),classified.length,'closed jobs')+' · delivered without a failed check or rework')
      +tile('Rework',share(count(r=>r.quality.changes>0),classified.length),
        of(count(r=>r.quality.changes>0),classified.length,'closed jobs')+' · a check or the owner sent work back')
      +tile('Needed you',share(needs.filter(r=>r.quality.questions>0).length,needs.length),
        of(needs.filter(r=>r.quality.questions>0).length,needs.length,'closed jobs with recorded pauses')+' · paused for an answer or approval')
    const gap = classified.length<closed.length ? '<p class="metric-note">These rates leave out '+plural(closed.length-classified.length,'closed job')+' without a classified outcome.</p>' : ''
    return '<div data-quality-summary>'+panel('How the factory is doing',plural(closed.length,'closed job'),'<div class="metric-grid">'+tiles+'</div>'+gap)+'</div>'
  }

  // DORA measures as far as a factory can observe them. Production incidents are outside its view.
  function dora(closed) {
    const verified = closed.filter(r=>r.quality?.verifiedDelivery && ms(r.job.ended)>=ms(r.job.created))
    const classified = closed.filter(r=>r.quality?.verifiedDelivery!=null)
    if(!classified.length) return ''
    const lead = verified.length ? span(median(verified.map(r=>ms(r.job.ended)-ms(r.job.created)))) : '—'
    const first = Math.min(...classified.map(r=>ms(r.job.created))), last = Math.max(...classified.map(r=>ms(r.job.ended)))
    const weeks = Math.max(1,(last-first)/604800000)
    const rework = classified.filter(r=>r.quality.changes>0).length
    const tiles = tile('Lead time',lead,'Median from card created to verified delivery · '+of(verified.length,classified.length,'jobs'))
      +tile('Delivery frequency',(verified.length/weeks).toFixed(1)+' per week','Verified deliveries over '+plural(Math.round(weeks*10)/10,'week')+' of closed jobs')
      +tile('Sent back before delivery',share(rework,classified.length),of(rework,classified.length,'jobs')+' · a check or the owner sent work back. This is not the production change failure rate, which Kugg does not observe.')
    return '<div data-quality-dora>'+panel('Delivery performance (DORA)','Closed jobs',
      '<div class="metric-grid">'+tiles+'</div>','Time to restore service needs production incidents, which Kugg does not observe.')+'</div>'
  }

  const evidence = (entry,tab='reports') => {
    const label = 'Open #'+entry.job.id.split('-')[0]+' '+(entry.job.title||'')+' · Reports'
    return '<button type="button" class="quality-job" data-job-detail data-tab="'+tab+'" data-repo="'+esc(entry.repo.id)+'" data-job="'+esc(entry.job.id)
      +'" title="'+esc(label)+'" aria-label="'+esc(label)+'">#'+esc(entry.job.id.split('-')[0])+'</button>'
  }
  function problemSteps(entries) {
    const steps = new Map()
    for(const entry of entries) for(const e of entry.job.qualityEvents||[]) {
      if(!e.board || !e.step) continue
      const key = e.board+' / '+e.step
      if(!steps.has(key)) steps.set(key,{key,failed:0,passed:0,rework:0,questions:0,jobs:new Map()})
      const row = steps.get(key)
      if(e.kind==='question') row.questions++
      else if(e.kind==='decision' && e.result==='failed') row.failed++
      else if(e.kind==='decision' && e.result==='passed') row.passed++
      if(e.rework) row.rework++
      if(e.kind==='question' || e.result==='failed' || e.rework) row.jobs.set(entry.job.id,entry)
    }
    return [...steps.values()].filter(r=>r.jobs.size).sort((a,b)=>(b.failed+b.rework+b.questions)-(a.failed+a.rework+a.questions))
  }
  function problems(rows) {
    if(!rows.length) return ''
    const body = rows.map(r=>{
      const jobs = [...r.jobs.values()], shown = jobs.slice(0,6).map(e=>evidence(e)).join(' ')
      return '<tr><td>'+esc(r.key)+'</td><td>'+r.failed+'</td><td>'+r.rework+'</td><td>'+r.questions+'</td><td>'+share(r.failed,r.failed+r.passed)
        +'</td><td class="quality-jobs">'+shown+(jobs.length>6?' <small>+'+(jobs.length-6)+' more</small>':'')+'</td></tr>'
    }).join('')
    return '<div data-quality-problems>'+panel('Where problems arise','All selected jobs',table(['Board / step','Failed checks','Rework','Needed you','Failure rate','Jobs'],body),
      'One decision per step visit. Open a job to read the reports and the evidence behind each decision.')+'</div>'
  }
  function advice(entries,closed,rows) {
    const tips = []
    const worst = rows.find(r=>r.failed+r.rework>0)
    if(worst) tips.push('Most work was sent back at <strong>'+esc(worst.key)+'</strong>: '+plural(worst.failed,'failed check')+' and '+plural(worst.rework,'rework request')+' in '+plural(worst.jobs.size,'job')+'. Compare their reports before changing the step or its skills.')
    const asked = rows.filter(r=>r.questions).sort((a,b)=>b.questions-a.questions)[0]
    if(asked) tips.push('<strong>'+esc(asked.key)+'</strong> paused for you '+(asked.questions===1?'once':asked.questions+' times')+'. Check whether the request or the step instructions leave this decision open.')
    const technical = entries.reduce((n,r)=>n+(r.quality?.technicalFailures||0),0)
    if(technical) tips.push(plural(technical,'agent attempt')+' ended in a technical error such as a timeout or stall. Check Health for the affected tools.')
    const unclassified = closed.filter(r=>r.quality?.verifiedDelivery==null).length
    if(unclassified && unclassified<closed.length) tips.push('No classified outcome for '+plural(unclassified,'closed job')+'. Set Quality measurements on the routes that decide them.')
    const body = tips.length ? '<ul class="quality-advice">'+tips.map(t=>'<li>'+t+'</li>').join('')+'</ul>' : '<p>No recurring problem in the selected jobs.</p>'
    return '<div data-quality-advice>'+panel('What to improve','Based on recorded decisions',body)+'</div>'
  }

  // Assigned, included, read and called are separate observations. A read does not prove the advice was followed.
  function skillUse(entries) {
    const skills = new Map()
    for(const {job} of entries) for(const r of attempts({job})) for(const id of r.skills||[]) {
      if(!skills.has(id)) skills.set(id,{assigned:0,included:0,read:0,script:0,unknown:0})
      const s = skills.get(id)
      s.assigned++
      const included = r.promptUsage ? r.promptUsage.included.some(x=>x.id===id) : null
      const traced = r.context && r.context.skillReads && !r.context.groupsLimited
      const read = traced ? (r.context.skillReads.find(x=>x.id===id)?.reads||0)>0 : null
      const script = traced ? (r.context.scripts||[]).some(x=>x.source==='skill' && x.path.startsWith('skills/'+id+'/')) : null
      if(included) s.included++
      if(read) s.read++
      if(script) s.script++
      if(included==null && read==null) s.unknown++
    }
    if(!skills.size) return ''
    const all = [...skills.values()]
    if(all.every(s=>s.unknown===s.assigned)) return '<div data-skill-observed>'+panel('Skills in use','Agent attempts in the selected jobs',
      '<p>'+plural(skills.size,'skill')+' assigned in these jobs. No attempt left a prompt or trace record, so whether they were used is unknown.</p>')+'</div>'
    const body = [...skills].sort(([a],[b])=>a.localeCompare(b)).map(([id,s])=>
      '<tr><td>'+esc(id)+'</td><td>'+s.assigned+'</td><td>'+s.included+'</td><td>'+s.read+'</td><td>'+s.script+'</td><td>'+s.unknown+'</td></tr>').join('')
    return '<div data-skill-observed>'+panel('Skills in use','Agent attempts in the selected jobs',
      table(['Skill','Assigned','In the prompt','Read observed','Script called','Unknown'],body),
      'Counts are agent attempts. A skill in the prompt needs no separate read. A read shows the file was opened, not that its advice was followed. Unknown means the attempt left no prompt or trace record. Outcomes belong to whole jobs and are never attributed to one skill.')+'</div>'
  }

  let detailsOpen = false
  document.addEventListener('toggle',event=>{ if(event.target.matches?.('[data-quality-details]')) detailsOpen = event.target.open },true)

  function page(entries) {
    detailsOpen = document.querySelector('[data-quality-details]')?.open ?? detailsOpen
    const closed = entries.filter(r=>r.job.ended)
    const tracked = entries.filter(measured)
    const checkedJobs = closed.filter(checked)
    const failures = tracked.reduce((n,r)=>n+r.quality.failed,0)
    const head = tile('Needs you',tracked.length?sum(tracked,'questions'):'—',tracked.length+' of '+entries.length+' jobs tracked')
      +tile('Failed checks',tracked.some(r=>r.quality.failed+r.quality.passed)?failures:'—',sum(tracked,'unknown')+' unclassified or inconclusive decisions')
      +tile('Rework requests',tracked.length?sum(tracked,'changes'):'—','Owner and route requests · once per visit')
    const cards = overviewMetrics.map(id=>{
      const m = measure(closed,id)
      return tile(m.label,m.text,m.count+' of '+m.total+' closed jobs')
    }).join('')
    const gap = checkedJobs.length < closed.length ? '<p class="metric-note">Job rates need classified outcomes. Set Quality measurements on each route in Settings › Boards. Existing cards keep their original definitions.</p>' : ''
    const steps = problemSteps(entries)
    const flagged = r => Number(!!(r.quality?.failed||r.quality?.changes||r.quality?.questions))
    const ordered = [...entries].sort((a,b)=>Number(!!b.job.ended)-Number(!!a.job.ended) || flagged(b)-flagged(a))
    return `<div data-quality><p class="quality-scope">${plural(entries.length,'card')} created in this period · ${closed.length} closed · open jobs count only where noted</p>
      ${summary(closed)}${dora(closed)}${problems(steps)}${entries.length?advice(entries,closed,steps):''}${skillUse(entries)}${jobs(ordered)}${historical(entries)}
      <details class="quality-details" data-quality-details${detailsOpen?' open':''}><summary>All measures and technical details</summary>
      ${panel('Recorded events','All selected jobs',`<div class="metric-grid">${head}</div>`+gap)}
      <p class="metric-note">Verified delivery requires a classified delivery, a final non-neutral check that passed and no unresolved rework. Delivery ratios include unsuccessful jobs. Missing prices, usage or decisions leave the corresponding ratio unknown. Tokens include cache. Time to first agent is the median from creation, including owner waits and earlier actions.</p>
      ${closed.length?`<div class="metric-grid">${cards}</div>${trends(closed)}`:'<p class="lane-empty">Trends will appear when jobs close.</p>'}
      ${coverage(entries)}${comparisons(entries)}${optimization(entries)}${breakdown(entries)}</details></div>`
  }
  return {page}
})()
