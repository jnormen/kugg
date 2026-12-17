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
    technical: ['Technical failures per job',known('technicalFailures'),rows => sum(rows,'technicalFailures')/rows.length,average]
  }
  function measure(rows,id) {
    const [label,include,calculate,format] = metrics[id]
    const sample = rows.filter(include)
    const value = sample.length ? calculate(sample) : null
    return {label,value,text:value == null ? '—' : format(value),count:sample.length,total:rows.length}
  }
  const versions = job => Object.entries(job.boardVersions || {}).sort(([a],[b])=>a.localeCompare(b))
    .map(([board,version]) => board+' '+version).join(' · ') || 'Unknown version'
  function groupKey({job,repo}) {
    if (group === 'version') return versions(job)
    if (group === 'board') return repo.id
    if (group === 'repo') return job.repo || 'No repository recorded'
    if (group === 'type') return job.type || 'No type recorded'
    if (group === 'model') {
      const models = (job.steps || []).filter(r=>r.tool!=='tool').flatMap(r=>r.models?.length?r.models:[r.requestedModel ? r.requestedModel+' (requested)' : 'Unknown'])
      return [...new Set(models)].sort().join(' · ') || 'Unknown'
    }
    const date = new Date(job.created)
    if (group === 'week') date.setUTCDate(date.getUTCDate() - (date.getUTCDay()+6)%7)
    return date.toISOString().slice(0,10)
  }
  function selector(key,title,options,selected) {
    return `<label>${title}<select data-quality-filter="${key}">${Object.entries(options).map(([id,label])=>
      `<option value="${id}" ${selected===id?'selected':''}>${label}</option>`).join('')}</select></label>`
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
    const options = Object.fromEntries(Object.entries(metrics).map(([id,[label]])=>[id,label]))
    const groups = {week:'Week of creation',day:'Day of creation',version:'Board versions',board:'Board',repo:'Repository',type:'Card type',model:'Model set'}
    const controls = `<div class="eval-controls">${selector('metric','Measure',options,metric)}${selector('group','Compare by',groups,group)}</div>`
    const buckets = new Map()
    for (const row of closed) {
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
    return panel('Quality trends','Closed jobs · UTC',controls+bars,
      'Counts show included jobs out of all closed jobs. Weeks start on Monday. Missing data is excluded. Compare similar work and check coverage before drawing conclusions.')
  }

  const table = (headers,body) => `<div class="monitor-scroll"><table class="monitor-table"><thead><tr>${headers.map(h=>`<th>${h}</th>`).join('')}</tr></thead><tbody>${body}</tbody></table></div>`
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

  function jobs(entries) {
    const body = entries.map(entry=>{
      const {job,quality:q} = entry
      const counted = measured(entry)
      const failures = !counted || !q.failed && !checked(entry) ? '—' : q.failed+(q.unknown?' + unknown':'')
      const facts = (job.qualityEvents || []).filter(e=>e.result==='failed'||e.rework||e.kind==='question')
      const detail = facts.map(e=>`<li>${esc([e.visit,e.board,e.step,e.outcome,e.result,e.question,e.rework?'rework':''].filter(Boolean).join(' · '))}</li>`).join('')
      const notes = counted ? `${q.unknown} unknown decisions · ${q.unpriced} unpriced attempts${q.unresolved?' · rework unresolved':''}` : 'No measurement history'
      return `<tr><td>${jobLink(entry)}<details><summary>${esc(job.stage)} · Details</summary><small>${notes}</small>
        ${detail?`<ul>${detail}</ul>`:''}${q?.reworkVisits?.length?`<small>Rework visits · ${esc(q.reworkVisits.join(', '))}</small>`:''}</details></td>
        <td>${q?.questions??'—'}</td><td>${failures}</td><td>${q?.changes??'—'}</td><td>${q?.technicalFailures??'—'}</td>
        <td>${q?.stopped??'—'}</td><td>${q?.retries??'—'}</td><td>${q?.reworkMs==null?'—':span(q.reworkMs)}</td>
        <td>${usd(q?.reworkUsd??null)}</td><td>${usd(q?.totalUsd??null)}</td>
        <td>${q?.reworkTokens==null?'—':compact(q.reworkTokens)}</td><td>${q?.totalTokens==null?'—':compact(q.totalTokens)}</td></tr>`
    }).join('')
    return panel('Quality by job',entries.length+' jobs · including open work',table(
      ['Job','Needs you','Failed checks','Rework requests','Technical errors','Stopped','Retries','Rework time','Rework cost','Total cost','Rework tokens','Total tokens'],body),
      'A dash means unknown or not applicable. Rework includes the resolving check. Overlapping time and attempts are counted once.')
  }

  function page(entries) {
    const closed = entries.filter(r=>r.job.ended)
    const tracked = entries.filter(measured)
    const checkedJobs = closed.filter(checked)
    const failures = tracked.reduce((n,r)=>n+r.quality.failed,0)
    const head = tile('Needs you',tracked.length?sum(tracked,'questions'):'—',tracked.length+' of '+entries.length+' jobs tracked')
      +tile('Failed checks',tracked.some(r=>r.quality.failed+r.quality.passed)?failures:'—',sum(tracked,'unknown')+' unclassified or inconclusive decisions')
      +tile('Rework requests',tracked.length?sum(tracked,'changes'):'—','Owner and route requests · once per visit')
    const cards = Object.keys(metrics).map(id=>{
      const m = measure(closed,id)
      return tile(m.label,m.text,m.count+' of '+m.total+' closed jobs')
    }).join('')
    const gap = checkedJobs.length < closed.length ? '<p class="metric-note">Job rates need classified outcomes. Set Quality measurements on each route in the board editor. Existing cards keep their original definitions.</p>' : ''
    return `<div data-quality>${panel('Recorded events','All selected jobs',`<div class="metric-grid">${head}</div>`+gap)}
      <p class="metric-note">Verified delivery requires a classified delivery, a final non-neutral check that passed and no unresolved rework. Totals include unsuccessful classified jobs with complete usage. Tokens include cache.</p>
      ${closed.length?`<div class="metric-grid">${cards}</div>${trends(closed)}`:'<p class="lane-empty">Trends will appear when jobs close.</p>'}
      ${breakdown(entries)}${jobs(entries)}</div>`
  }
  return {page}
})()
