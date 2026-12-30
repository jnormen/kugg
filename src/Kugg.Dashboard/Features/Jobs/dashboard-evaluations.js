'use strict'

const Evaluations = (() => {
  const criteria = {
    goal: 'Goal fulfillment', correctness: 'Result correctness', evidence: 'Evidence quality',
    instructions: 'Instruction adherence', decision: 'Decision quality', tools: 'Tool usage'
  }
  const percent = n => n == null ? 'Unknown' : Math.round(n * 100) + '%'
  const ratio = (count, total) => total ? count / total : null
  const visitName = c => c?.visit == null ? 'Whole job' : `Visit ${c.visit} · ${c.board || ''} / ${c.step}`
  const scope = e => e.visit == null ? 'Whole job' : visitName(e.checks[0])
  const when = date => new Date(date).toLocaleString()
  const eligible = ({job, live}) => !DEMO_MODE && (job.ended || ['failed','stopped'].includes(job.stage)) && !job.assignment && !live
  const button = (entry, label = 'Evaluate job', id = '') => eligible(entry)
    ? `<button type="button" class="btn" data-evaluate="${esc(id)}" data-repo="${esc(entry.repo.id)}" data-job="${esc(entry.job.id)}">${buttonLabel('details', label)}</button>` : ''

  function visitButton(entry, visit) {
    if (visit == null || !entry || !eligible(entry)) return ''
    return `<button type="button" data-evaluate="" data-eval-visit="${esc(visit)}" data-repo="${esc(entry.repo.id)}" data-job="${esc(entry.job.id)}"
      title="Evaluate visit ${esc(visit)}" aria-label="Evaluate visit ${esc(visit)}">Eval</button>`
  }

  async function request(url, body) {
    const response = await fetch(url, body ? {
      method:'POST', headers:{'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'}, body:JSON.stringify(body)
    } : {cache:'no-store'})
    if (!response.ok) throw new Error(await response.text() || 'Unable to load evaluations.')
    return response.json()
  }

  function source(path, label) {
    return path ? `<details data-eval-source="${esc(path)}"><summary>${esc(label)}</summary><pre></pre></details>` : ''
  }

  function findings(checks, job, current) {
    const done = checks.filter(c => c.status === 'done')
    const compared = done.filter(c => c.matches != null)
    const matched = compared.filter(c => c.matches).length
    const metric = (label, n, total) => `<div><small>${label}</small><strong>${percent(ratio(n,total))}</strong> ${n} of ${total}</div>`
    return `<div class="eval-scores">${metric('Report match',matched,compared.length)}${metric('Attempts completed',done.length,checks.length)}</div>
      <p class="metric-note">Report match checks member, outcome and text against the delivery receipt. ${done.length-compared.length} completed attempts could not be compared. Neither measure establishes correctness.</p>
      ${source('feature.md','View request')}
      ${checks.map(c => {
        const run = job.steps[c.number-1]
        const changed = current && c.fingerprint && current[c.number-1]?.fingerprint !== c.fingerprint
        const context = [run?.durationMs != null ? span(run.durationMs) : '', ...(run?.models || []), ...(run?.skills || [])]
        return `<article class="eval-check">
          <small>${esc(visitName(c))} · Attempt ${c.number}</small>
          <b>${esc(c.member)} · ${esc(c.outcome || c.status)}</b>
          ${c.matches ? '<span class="pill done">Report matched</span>' : ''}
          <small>${esc(context.filter(Boolean).join(' · '))}</small>
          ${run?.traceId ? `<small>Trace <code>${esc(run.traceId)}</code></small>` : ''}
          ${c.finding ? `<p>${esc(c.finding)}</p>` : ''}
          ${c.suggestion ? `<small>${esc(c.suggestion)}</small>` : ''}
          ${changed ? '<small>Report changed or unavailable since this evaluation.</small>' : source(c.report, c.report)}
          ${source(run?.log,'View attempt log')}
        </article>`
      }).join('') || '<p>No recorded attempts.</p>'}`
  }

  function discovery(saved) {
    if (!saved) return `<details><summary>Discovery · optional answer key</summary>
      <p>Enter one exact project-relative path per line. Each attempt is ranked by distinct observed reads. Missing or limited evidence remains unknown.</p>
      <label>Expected entry files<textarea name="expected" maxlength="4000" rows="2"></textarea></label>
      <label>Explicitly unnecessary files<textarea name="excluded" maxlength="4000" rows="2"></textarea></label>
      <label>Up to three ranked guesses from names alone<textarea name="candidates" maxlength="1600" rows="3"></textarea></label></details>`
    const key = saved.answerKey
    if (!key) return ''
    return `<h3>Discovery</h3><p class="eval-note">Expected · ${esc(key.expected.join(', '))}<br>
      Excluded · ${esc(key.excluded.join(', ') || '—')}<br>
      Names-only rank ${key.namesRank ?? '—'} · ${esc(key.candidates.join(', ') || '—')}</p>` +
      saved.discoveryResults.map(r=>`<p>Attempt ${r.attempt} · ${r.rank==null?'Insufficient evidence':
        (r.rank ? 'First matching read at rank '+r.rank+' · '+(r.elapsedMs==null?'—':r.elapsedMs+' ms')+
          ' · latest reported tokens '+(r.reportedTokens??'—') : 'No match observed')+
          ' · '+r.files+' other files · '+r.searches+' searches · excluded reads across attempt '+(r.excludedReads??'—')}</p>`).join('')+
      '<small>Ranks count observed requests. Zero means no match. Token snapshots can precede the matching read.</small>'
  }

  function ratings(saved) {
    return `<h3>Human ratings</h3><div class="eval-ratings">${Object.entries(criteria).map(([key,label]) =>
      saved ? `<div><small>${label}</small>${percent(saved.ratings?.[key])}</div>` :
      `<label>${label}<select name="${key}"><option value="">Unknown</option><option value="1">Met · 1</option><option value="0.5">Partly met · 0.5</option><option value="0">Missed · 0</option></select></label>`
    ).join('')}</div>${saved ?
      `<p class="eval-note">${esc(saved.reason)}</p>${saved.improvement ? `<h3>Suggested improvement</h3><p class="eval-note">${esc(saved.improvement)}</p>` : ''}` :
      `<label>Reasons and evidence<textarea name="reason" maxlength="2000" rows="3" placeholder="Explain any ratings and cite the relevant reports."></textarea></label>
       <label>Suggested improvement<textarea name="improvement" maxlength="2000" rows="2"></textarea></label>`}`
  }

  const followLabels = {regression:'Regression', reopened:'Reopened issue', correction:'Corrective PR',
    incident:'Incident', revert:'Revert', request:'New request', clean:'No confirmed miss'}
  function revertPlan(state,saved) {
    const delivery = state.delivery, follow = saved?.followUp
    if (!delivery || follow?.kind!=='regression' || !follow.control || saved.ended!==state.ended ||
        saved.delivery.commit!==delivery.commit || saved.delivery.pullRequest!==delivery.pullRequest) return ''
    const request = [
      'Investigate the confirmed regression following '+delivery.commit+'.',
      delivery.pullRequest, 'Evidence — '+follow.evidence, 'Regression check — '+follow.control,
      'Reproduce on the current target and compare with the exact pre-merge revision. Stop if attribution or the correct parent is uncertain.',
      'Preserve subsequent work. If safe, propose a minimal revert on a fresh branch in a separate pull request.',
      'Run the regression check and required suites. Request independent review and explicit owner approval. Do not merge automatically.'
    ].filter(Boolean).join('\n')
    return '<details data-revert-plan><summary>Prepare a revert PR request</summary>'+
      '<p class="eval-note">'+esc(request)+'</p><button class="btn" type="button" data-copy-plan>Copy request</button> '+
      '<button class="btn" type="button" data-prepare-revert>Draft a new job</button></details>'
  }
  function followUp(state, saved, visit) {
    const delivery = saved ? saved.delivery : state.delivery
    if (!delivery || (!saved && visit)) return ''
    const revision = '<p class="eval-note">'+esc(delivery.pullRequest || 'Local delivery')+'<br>'+esc(delivery.commit)+'</p>'
    const f = saved?.followUp
    if (f) return '<h3>Delivery follow-up · '+esc(followLabels[f.kind])+'</h3>'+revision+
      '<p class="eval-note">'+esc(f.evidence)+(f.occurred?' · '+esc(when(f.occurred)):'')+'</p>'+
      (f.control?'<h4>Regression check</h4><p class="eval-note">'+esc(f.control)+'</p>'+
        '<button type="button" class="btn" data-copy-control data-label="Copy regression check">'+buttonLabel('copy','Copy regression check')+'</button>':'')+revertPlan(state,saved)
    const choices = Object.entries(followLabels).filter(([id])=>id!=='clean'||state.windowClosed)
      .map(([id,label])=>'<option value="'+id+'">'+label+'</option>').join('')
    return `<details data-follow-up><summary>Delivery follow-up · optional</summary>${revision}
      <p>First ${state.windowDays} days after completion on ${esc(when(state.ended))}. Only record confirmed links. A new request does not count as a defect.</p>
      <label>Outcome<select name="kind"><option value="">Unknown</option>${choices}</select></label>
      <label>Observed at · local time, blank for now<input name="occurred" type="datetime-local"></label>
      <label>Evidence or issue link<textarea name="followEvidence" maxlength="1000" rows="2"></textarea></label>
      <label>Regression check for a confirmed miss<textarea name="control" maxlength="2000" rows="2" placeholder="How to reproduce it and what should happen"></textarea></label>
      </details>`
  }

  async function show(entry, id, initialVisit) {
    const repo = entry.repo.id, job = entry.job.id
    const dialog = document.createElement('dialog')
    dialog.className = 'skill-editor evaluation'
    dialog.setAttribute('aria-labelledby','eval-heading')
    dialog.innerHTML = `<header>${dialogHeading('Evaluate job','evaluate','eval-heading')}<button class="btn" data-dismiss>Close</button></header>
      <b>${esc(entry.job.title)}</b><p class="metric-note">Local checks and optional human ratings. No agent runs or workflow changes.</p>
      <div data-content></div><p role="status">Checking reports…</p>`
    document.body.append(dialog)
    dialog.onclose = () => dialog.remove()
    dialog.querySelector('[data-dismiss]').onclick = () => dialog.close()
    const content = dialog.querySelector('[data-content]'), status = dialog.querySelector('[role=status]')
    dialog.showModal()
    let state
    const drafts = new Map()
    const draw = (selected, visit = '') => {
      const {history, checks} = state
      const saved = history.find(e => e.id === selected)
      const visits = new Map(checks.filter(c => c.visit != null).map(c => [c.visit,visitName(c)]))
      const options = (values, current) => values.map(([key,label]) => `<option value="${esc(key)}" ${String(key) === current ? 'selected' : ''}>${esc(label)}</option>`).join('')
      content.innerHTML = `<form><fieldset>
        <label>Evaluation history<select name="history">${options([['','New evaluation'], ...history.filter(e => e.good == null).map(e => [e.id,when(e.saved)+' · '+scope(e)])],selected)}</select></label>
        ${saved ? `<h3>${esc(scope(saved))} · v${saved.version}</h3>` :
          `<label>Evaluate<select name="visit">${options([['','Whole job'], ...visits],visit)}</select></label>`}
        ${findings(saved?.checks || checks.filter(c => !visit || c.visit === Number(visit)), entry.job, saved && checks)}
        ${followUp(state, saved, visit)}
        ${discovery(saved)}
        ${ratings(saved)}
        <footer>${saved ? '<button type="button" class="btn" data-cancel>'+buttonLabel('close','Close')+'</button>' : cancelButton()}
        ${saved ? '<button type="button" class="btn danger" data-delete-eval>'+buttonLabel('trash','Delete evaluation')+'</button>' :
          '<button class="btn primary" type="submit">'+buttonLabel('save','Save evaluation')+'</button>'}</footer>
        </fieldset></form>`
      const form = content.querySelector('form')
      const plan = form.querySelector('[data-copy-plan]')
      if (plan) plan.onclick = ()=>once(plan,()=>copyToClipboard(form.querySelector('[data-revert-plan] p').textContent,plan))
      const prepare = form.querySelector('[data-prepare-revert]')
      if (prepare) prepare.onclick = () => {
        const draft = $('composer').elements
        if(draft.request.value.trim()) {
          status.textContent='Finish your current draft in New job first.'
          return
        }
        draft.request.value=form.querySelector('[data-revert-plan] p').textContent
        draft.tool.value=''
        updateStartLabel()
        dialog.close()
        if(open) closeDrawer()
        newCardFrom(repo)
      }
      const copy = form.querySelector('[data-copy-control]')
      if (copy) copy.onclick = () => once(copy, () => copyToClipboard(
        [entry.job.title, saved.delivery.pullRequest, saved.delivery.commit, saved.followUp.evidence, saved.followUp.control]
          .filter(Boolean).join('\n'), copy))
      const draft = drafts.get(visit)
      if (!saved && draft) {
        for (const key of [...Object.keys(criteria), 'reason', 'improvement', 'expected', 'excluded', 'candidates', 'kind', 'occurred', 'followEvidence', 'control'])
          if (form.elements.namedItem(key)) form.elements.namedItem(key).value = draft.get(key)
      }
      form.onchange = event => {
        if (event.target.name === 'history' || event.target.name === 'visit') {
          if (!saved) drafts.set(visit, new FormData(form))
          status.textContent = ''
          draw(form.elements.history.value, form.elements.visit?.value ?? visit)
          content.querySelector('form').elements.namedItem(event.target.name)?.focus({preventScroll:true})
        }
      }
      form.querySelector('[data-cancel]').onclick = () => dialog.close()
      async function store(change) { state = await request('/api/evaluation', {repo, job, revision:state.revision, ...change}) }
      function redraw(id, message) {
        invalidate()
        if (monitorView === 'insights') renderMonitor(visible())
        draw(id, visit)
        status.textContent = message
        content.before(status)
        dialog.scrollTop = 0
        content.querySelector('select').focus()
      }
      form.querySelector('[data-delete-eval]')?.addEventListener('click', async () => {
        if (await confirmAction({title:'Delete evaluation?', icon:'trash', action:'Delete evaluation',
          html:'<p>The evaluation and its ratings are deleted permanently. The job and its reports are kept.</p>',
          run:() => store({delete:saved.id})})) redraw('', 'Evaluation deleted.')
      })
      form.onsubmit = async event => {
        event.preventDefault()
        if (saved) return
        const values = new FormData(form)
        const scores = Object.fromEntries(Object.keys(criteria).map(key => [key, values.get(key) ? Number(values.get(key)) : null]))
        if (Object.values(scores).some(v => v != null) && !values.get('reason').trim()) {
          status.textContent = 'Explain your ratings before saving.'
          form.elements.reason.focus()
          return
        }
        const kind = values.get('kind')
        const followUp = kind ? {kind, evidence:values.get('followEvidence').trim(), control:values.get('control').trim(),
          occurred:kind==='clean'?null:new Date(values.get('occurred') || Date.now()).toISOString()} : null
        if (followUp && (!followUp.evidence || (!['clean','request'].includes(kind) && !followUp.control))) {
          status.textContent = 'Cite evidence and include a regression check for any confirmed miss.'
          return
        }
        status.textContent = 'Saving…'
        try {
          await once(form.querySelector('[type=submit]'), () => store({visit:visit ? Number(visit) : null, followUp, ratings:scores,
            expected:values.get('expected'), excluded:values.get('excluded'), candidates:values.get('candidates'), reason:values.get('reason'), improvement:values.get('improvement')}), form)
          drafts.delete(visit)
          redraw(state.history[0].id, 'Evaluation saved.')
        } catch (error) { status.textContent = error.message }
      }
    }
    dialog.addEventListener('toggle', async event => {
      const details = event.target
      if (!details.open || !details.dataset.evalSource) return
      const pre = details.querySelector('pre')
      pre.textContent = 'Loading…'
      pre.textContent = await readJobFile(repo, job, details.dataset.evalSource).catch(() => null) || 'Source unavailable.'
    },true)
    try {
      state = await request('/api/evaluation?' + new URLSearchParams({repo,job}))
      status.textContent = ''
      if (initialVisit && !state.checks.some(c => c.visit === Number(initialVisit))) {
        status.textContent = 'This visit is no longer available. Reopen the job to check its trace.'
        return
      }
      draw(id, initialVisit)
    } catch (error) { status.textContent = error.message }
  }

  document.addEventListener('click', event => {
    const target = event.target.closest('[data-evaluate]')
    if (!target) return
    const entry = locate({repo:target.dataset.repo, job:target.dataset.job})
    if (entry && eligible(entry)) show(entry, target.dataset.evaluate, target.dataset.evalVisit)
  })

  let cache, metric = 'match', visits = false, dimension = 'board'
  function invalidate() { cache = null }

  const metrics = {match:'Report match', completed:'Attempts completed', topOne:'First file match', topThree:'Top three file match', names:'Top three by name', ...criteria}
  const score = e => metric === 'match' ? ratio(e.matched,e.compared)
    : metric === 'topOne' || metric === 'topThree' ? ratio(e[metric],e.ranked)
    : metric === 'names' ? (e.namesRank == null ? null : Number(e.namesRank > 0))
    : metric === 'completed' ? ratio(e.completed,e.attempts) : e.ratings?.[metric]
  const mean = values => ratio(values.reduce((sum,n) => sum+n,0),values.length)
  function groups(rows,key) {
    const result = new Map()
    for (const row of rows) {
      const label = key(row)
      if (!result.has(label)) result.set(label,[])
      result.get(label).push(row)
    }
    return result
  }
  function bars(rows, key) {
    return [...groups(rows,key)].map(([label,group]) => {
      const measured = group.map(row => score(row.e)).filter(n => n != null)
      const value = mean(measured)
      return `<div class="eval-bar"><span>${esc(label)}</span><meter min="0" max="1" value="${value ?? 0}" aria-label="${esc(label)}" ${value == null ? 'hidden' : ''}></meter>
        <b>${percent(value)}</b><small>${measured.length} of ${group.length}</small></div>`
    }).join('')
  }
  function select(key,label,values,current) {
    return `<label>${label}<select data-eval-filter="${key}">${Object.entries(values).map(([id,name]) =>
      `<option value="${id}" ${id === current ? 'selected' : ''}>${name}</option>`).join('')}</select></label>`
  }
  document.addEventListener('change', event => {
    const key = event.target.dataset.evalFilter
    if (!key) return
    const value = event.target.value
    if (key === 'metric') metric = value
    if (key === 'scope') { visits = value === 'visit'; dimension = visits ? 'step' : 'board' }
    if (key === 'dimension') dimension = value
    renderMonitor(visible())
    document.querySelector(`[data-eval-filter="${key}"]`)?.focus({preventScroll:true})
  })

  function dimensionLabel({entry,e}) {
    if (dimension === 'version') return Object.entries(entry.job.boardVersions || {}).sort().map(v=>v.join(' ')).join(' · ') || 'Unknown'
    if (!visits) return entry.repo.workspaceName || entry.repo.workspaceId
    const runs = entry.job.steps.filter(run => run.workspaceRun?.visit === e.visit)
    const board = runs[0]?.workspaceRun?.workspace || entry.repo.workspaceId
    const names = values => [...new Set(values.filter(Boolean))].sort().join(' + ') || 'Unknown'
    if (dimension === 'step') return board + ' / ' + (runs[0]?.workspaceRun?.stepId || 'Unknown')
    if (dimension === 'model') return names(runs.flatMap(r => r.models || []))
    if (dimension === 'skill') return names(runs.flatMap(r => r.skills || []))
    if (dimension === 'member') return names(runs.map(r => r.step))
    return board
  }

  function load() {
    if (cache) return
    const current = cache = {}
    request('/api/evaluations').then(rows => current.rows = rows).catch(error => current.error = error.message)
      .finally(() => { if (cache === current && monitorView === 'insights' && ['evaluations','overview'].includes(insightsTab)) renderMonitor(visible()) })
  }

  // One outcome per merged revision: a confirmed miss wins over a clean check, and a revision nobody followed up stays unknown.
  function outcomes(finished, rows) {
    const cards = new Map(finished.map(entry => [JSON.stringify([entry.repo.id,entry.job.id]),entry]))
    const found = new Map()
    const deliveryKey = (entry,sha) => JSON.stringify([entry.repo.workspaceId,entry.job.repo || entry.repo.id,sha.toLowerCase()])
    for (const entry of finished) {
      const sha = entry.job.mergeCommit || entry.job.pullRequest?.mergeCommit
      if (sha && entry.job.ended) found.set(deliveryKey(entry,sha),'unknown')
    }
    for (const {repo,job,evaluation:e} of rows) {
      const entry = cards.get(JSON.stringify([repo,job]))
      if (!entry || e.visit != null || !e.followUpKind || e.ended !== entry.job.ended || !e.commit || !e.currentDelivery) continue
      const id = deliveryKey(entry,e.commit)
      if (e.confirmedMiss) found.set(id,'miss')
      else if (e.followUpKind==='clean' && found.get(id)!=='miss') found.set(id,'clean')
      else if (!found.has(id)) found.set(id,'unknown')
    }
    const values = [...found.values()], count = type => values.filter(v => v === type).length
    return {miss:count('miss'), clean:count('clean'), unknown:count('unknown'), total:values.length}
  }

  // Delivery follow-ups for Overview's change failure rate; null until the evaluations have loaded.
  function followUps(entries) {
    if (DEMO_MODE) return {miss:0, clean:0, unknown:0, total:0}
    load()
    if (cache.error) return {miss:0, clean:0, unknown:0, total:0}
    return cache.rows ? outcomes(entries.filter(eligible), cache.rows) : null
  }

  function insights(entries) {
    if (DEMO_MODE) return '<p class="lane-empty">Evaluations are available on saved jobs.</p>'
    const refresh = '<button class="btn" data-eval-refresh>Refresh evaluations</button>'
    load()
    if (cache.error) return `<p role="alert">${esc(cache.error)}</p>${refresh}`
    if (!cache.rows) return '<p role="status">Loading evaluations…</p>'
    const finished = entries.filter(eligible)
    if (!finished.length) return '<p class="lane-empty">No jobs in this selection are ready to evaluate. Evaluate job becomes available here once the job finishes, fails or stops.</p>'
    const key = (repo,job) => JSON.stringify([repo,job])
    const cards = new Map(finished.map(entry => [key(entry.repo.id,entry.job.id),entry]))
    const history = [], latest = new Map()
    for (const {repo,job,evaluation:e} of cache.rows) {
      const entry = cards.get(key(repo,job))
      if (!entry || e.good != null || (e.visit != null) !== visits) continue
      const row = {e,entry}
      history.push(row)
      const identity = JSON.stringify([repo,job,e.visit])
      if (!e.followUpOnly && e.version === 1 && e.ended === (entry.job.ended || entry.job.updated) && !latest.has(identity)) latest.set(identity,row)
    }
    const rows = [...latest.values()].sort((a,b) => Date.parse(a.e.ended)-Date.parse(b.e.ended))
    const known = rows.map(r => score(r.e)).filter(n => n != null)
    const possible = visits ? finished.reduce((n,{job}) => n+new Set(job.steps.map(r => r.workspaceRun?.visit).filter(v => v != null)).size,0) : finished.length
    const controls = `<div class="eval-controls">${select('scope','Scope',{job:'Whole jobs',visit:'Step visits'},visits?'visit':'job')}
      ${select('metric','Measure',metrics,metric)}${refresh}</div>`
    const breakdown = visits ? {board:'Board',step:'Step',member:'Member set',model:'Model set',skill:'Skill set',version:'Board version'} : {board:'Board',version:'Board version'}
    const charts = rows.length ? `<div class="metric-grid">
      ${tile(visits?'Evaluated visits':'Evaluated jobs',rows.length+' / '+possible,'Latest assessment per completion')}
      ${tile(metrics[metric],percent(mean(known)),known.length+' rated · '+(rows.length-known.length)+' unknown')}
      ${tile('Report mismatches',rows.reduce((n,r)=>n+r.e.compared-r.e.matched,0),rows.reduce((n,r)=>n+r.e.unknown,0)+' reports unverified')}
      </div>${panel(metrics[metric]+' over time','By completion day · UTC',bars(rows,r=>new Date(r.e.ended).toISOString().slice(0,10)),
        'Average per selected scope · v1. Counts show measured out of evaluated. Unknown scores are excluded.')}
      ${panel('Comparison',select('dimension','Group by',breakdown,dimension),bars(rows,dimensionLabel))}` :
      '<p class="lane-empty">No evaluations for this scope yet. Choose a finished job below to start.</p>'
    const list = history.sort((a,b)=>Date.parse(b.e.saved)-Date.parse(a.e.saved)).map(({entry,e}) =>
      `<tr><td>${jobLink(entry)}</td><td>${esc(when(e.saved))}</td><td>${e.visit == null?'Job':'Visit '+e.visit} · v${e.version}${e.followUpKind?' · '+esc(followLabels[e.followUpKind])+(e.currentDelivery?'':' (earlier delivery)'):''}</td>
      <td>${percent(score(e))}</td><td>${button(entry,'View',e.id)}</td></tr>`).join('')
    const saved = list ? panel('Evaluation history',history.length+' saved',`<div class="monitor-scroll"><table class="monitor-table"><thead><tr>
      <th>Job</th><th>Saved</th><th>Scope</th><th>${metrics[metric]}</th><th>Details</th></tr></thead><tbody>${list}</tbody></table></div>`) : ''
    const jobs = finished.map(entry => `<tr><td>${jobLink(entry)}</td><td>${esc(entry.job.stage)}</td><td>${button(entry)}</td></tr>`).join('')
    const results = outcomes(finished, cache.rows)
    const follow = !visits && results.total ? `<p data-delivery-follow-up>Delivery follow-up · ${results.miss} confirmed with a miss · ${results.clean} checked without a miss · ${results.unknown} unknown. Each identified revision counts once.</p>` : ''
    return controls + follow + charts + saved + panel('Finished jobs',finished.length+' jobs',jobs ?
      `<div class="monitor-scroll"><table class="monitor-table"><thead><tr><th>Job</th><th>Stage</th><th>Action</th></tr></thead><tbody>${jobs}</tbody></table></div>` : '<p>No finished jobs.</p>')
  }
  document.addEventListener('click', event => {
    if (event.target.closest('[data-eval-refresh]')) { invalidate(); renderMonitor(visible()) }
  })

  // The one question on a finished card. The answer and its text are what Kugg learns from.
  let verdict = null
  const answered = () => verdict.state.history.find(e => e.good != null && e.ended === verdict.state.ended)
  function showVerdict(entry) {
    const {job, repo, live} = entry, host = $('d-verdict')
    const key = !DEMO_MODE && job.ended && !live && !job.assignment ? JSON.stringify([repo.id, job.id, job.ended]) : null
    if (key === (verdict?.key ?? null)) return
    host.hidden = true
    host.innerHTML = ''
    verdict = key && {key, repo:repo.id, job:job.id}
    if (!verdict) return
    const current = verdict
    // Without an answer from the server there is nothing to ask. The card stays usable.
    request('/api/evaluation?' + new URLSearchParams({repo:repo.id, job:job.id}))
      .then(state => { if (verdict === current) { current.state = state; drawVerdict() } }, () => {})
  }
  function drawVerdict(editing = false, focus = false) {
    const host = $('d-verdict'), saved = answered()
    host.hidden = false
    if (saved && !editing) host.innerHTML = `<div class="verdict-line"><p>${saved.good ? 'This job turned out well.' : 'This job did not turn out well.'}</p>
        <button type="button" class="btn" data-verdict-edit>Change</button></div>${saved.improvement ? `<p class="verdict-note">${esc(saved.improvement)}</p>` : ''}`
    else host.innerHTML = `<form><div class="verdict-line"><p id="verdict-question">Did this job turn out well?</p>
        <div role="group" aria-labelledby="verdict-question"><button type="button" class="btn" data-verdict="yes" aria-pressed="${saved?.good === true}">Yes</button>
        <button type="button" class="btn" data-verdict="no" aria-pressed="${saved?.good === false}">No</button></div></div>
        <div data-verdict-why ${saved?.good === false ? '' : 'hidden'}><label for="verdict-why">What went wrong? <span>Optional</span></label>
        <textarea id="verdict-why" name="why" maxlength="2000" rows="2">${esc(saved?.improvement || '')}</textarea></div>
        <div class="verdict-actions" ${saved ? '' : 'hidden'}>${saved ? '<button type="button" class="btn danger" data-verdict-remove>Remove answer</button>' : ''}
        <button type="button" class="btn" data-verdict-cancel>Cancel</button><button type="submit" class="btn primary" ${saved?.good === false ? '' : 'hidden'}>Save</button></div>
        <p role="status"></p></form>`
    if (focus) host.querySelector('[data-verdict-edit],[data-verdict]').focus({preventScroll:true})
  }
  async function saveVerdict(change, button) {
    const current = verdict, host = $('d-verdict'), {repo, job} = current
    try {
      await once(button, async () => {
        // The job can have changed since the card was opened, for example when its pull request was merged.
        const {revision} = await request('/api/evaluation?' + new URLSearchParams({repo, job}))
        current.state = await request('/api/evaluation', {repo, job, revision, ...change})
      }, host.querySelector('form'))
      invalidate()
      if (verdict === current) drawVerdict(false, true)
    } catch (error) {
      if (verdict === current) host.querySelector('[role=status]').textContent = error.message
    }
  }
  document.addEventListener('click', event => {
    const button = event.target.closest('#d-verdict button'), host = $('d-verdict')
    if (!button) return
    if ('verdictEdit' in button.dataset) drawVerdict(true, true)
    else if ('verdictCancel' in button.dataset) drawVerdict(false, true)
    else if ('verdictRemove' in button.dataset) saveVerdict({delete:answered().id}, button)
    else if (button.dataset.verdict === 'yes') saveVerdict({good:true}, button)
    else if (button.dataset.verdict === 'no') {
      host.querySelectorAll('[data-verdict]').forEach(choice => choice.setAttribute('aria-pressed', choice === button))
      host.querySelectorAll('[data-verdict-why],.verdict-actions,[type=submit]').forEach(part => { part.hidden = false })
      host.querySelector('textarea').focus({preventScroll:true})
    }
  })
  document.addEventListener('submit', event => {
    if (!event.target.closest('#d-verdict')) return
    event.preventDefault()
    saveVerdict({good:false, improvement:event.target.elements.why.value}, event.target.querySelector('[type=submit]'))
  })

  return {button, visitButton, insights, followUps, invalidate, showVerdict}
})()
