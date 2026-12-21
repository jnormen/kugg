'use strict'

// One library per visit. Dashboard polls must not replace a search, a selection or an unsaved edit.
const DashboardLibrary = (() => {
  let visit = null
  const scopes = {workspace:'Workspace', board:'Board', global:'Global'}
  const title = item => item.title || item.name || item.id
  const options = (values, current) => values.map(([key, name]) =>
    `<option value="${esc(key)}" ${key === current ? 'selected' : ''}>${esc(name)}</option>`).join('')
  const mainFile = 'SKILL.md'
  const guideFile = 'GUIDE.md'
  const noteTemplate = id => `---\ndate: ${new Date().toISOString().slice(0,10)}\n---\n## ${id || 'Short title'}\n\nDecided:\n`
  const skillTemplate = id => `---\nname: ${id || 'my-skill'}\ndescription: Describe when to use this skill.\n---\n\n`
  async function get(path, params, text = false) {
    const response = await fetch(path + '?' + new URLSearchParams(params), {cache:'no-store'})
    if (!response.ok) throw Error(await response.text() || 'Could not load this item.')
    return text ? response.text() : response.json()
  }
  async function post(url, payload, signal) {
    const response = await fetch(url, {signal,method:'POST', headers:{'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'}, body:JSON.stringify(payload)})
    if (!response.ok) throw Error(await response.text() || 'Could not save this change.')
    return response
  }
  function canLeave() {
    return !visit || (!visit.busy && (!visit.dirty || confirm('Discard your unsaved changes?')))
  }
  window.addEventListener('beforeunload', event => {
    if (visit?.dirty || visit?.busy) { event.preventDefault(); event.returnValue = true }
  })

  // A short skill name is valid only when it resolves unambiguously on this board.
  function resolveId(id, entries) {
    if (entries.has(id) || id.includes('/')) return id
    const matches = [...entries.values()].filter(s => s.name === id)
    return matches.length === 1 ? matches[0].id : id
  }
  function usages(maps, item, board) {
    const rows = [], unavailable = []
    for (const {source, map} of maps) {
      if (item.scope === 'board' && source.id !== board.id) continue
      if (!map?.skillDetails) { unavailable.push(source.workspaceName); continue }
      const entries = new Map(map.skillDetails.map(s => [s.id, s]))
      if (entries.get(item.id)?.scope !== item.scope) continue
      for (const step of map.steps) for (const agent of step.agents) {
        const matches = id => id && resolveId(id, entries) === item.id
        const role = matches(agent.skill) ? 'Primary' : agent.skills?.some(matches) ? 'Supporting' : agent.references?.some(matches) ? 'Referenced' : ''
        if (role) rows.push({source, step, agent, role})
      }
    }
    return {rows, unavailable}
  }
  function render(boards) {
    const host = $('monitor-body')
    if (DEMO_MODE) return setHtml(host, '<p class="lane-empty">Open a workspace to manage skills and decisions.</p>')
    const key = JSON.stringify(boards.map(b => [b.id, b.workspaceName]))
    if (visit && (visit.key === key || visit.editing || visit.busy || visit.dialog?.open || visit.scan)) return
    const state = visit = {key}
    const memory = monitorView === 'memory', noun = memory ? 'decision' : 'skill'
    const params = new URLSearchParams(location.hash.split('?')[1])
    const requested = params.get('board')
    let board = boards.find(b => b.workspaceId === requested) || boards.find(b => b.workspaceId === selectedWorkspace)
      || boards.find(b => b.id === editor.board) || boards[0]
    const controls = $('monitor-controls')
    const initial = board
    let catalog, maps, items, versions, selected, file, tab, source, request = 0
    const active = () => visit === state
    const target = scope => scope === 'board' ? {scope, board:board.id} : scope === 'workspace' ? {scope, workspace:catalog.workspaceId} : {scope}
    const detailUrl = (b, step) => '#view-editor?' + new URLSearchParams({board:b.workspaceId, step})
    const scopeName = scope => scope === 'board' ? 'Board · ' + board.workspaceName : scope === 'workspace' ? 'Workspace · ' + (catalog.workspaceName || activeWorkspace) : 'Global · All workspaces'
    const availableScopes = Object.entries(scopes).filter(([scope]) => board || scope !== 'board')
    const skillPath = (scope, id, name) => [catalog.roots[scope], id, name].filter(Boolean).join('/')
    const sourcePath = path => {
      const start = path.lastIndexOf('/workspaces/')
      if (start < 0 || path.length < 62) return pathLine(path)
      return `<details class="skill-path"><summary>${esc(path.slice(start+1))}</summary>${pathLine(path)}</details>`
    }
    const pathLine = path => `<code class="lib-path">${esc(path)}</code>`
    function impact(scope, id, name) {
      const note = scope === 'board' ? 'Only this board uses this copy.'
        : scope === 'workspace' ? 'Shared by boards in this workspace unless they have their own copy.'
        : 'Changes apply wherever this global version is active.'
      const inherited = scope === 'workspace' && catalog.workspaceTemplateFiles.includes(id + '/' + name)
      const local = scope === 'board' && catalog.generatedInRepository
      const current = versions.get(id)?.[0].scope
      const overridden = board && (current === 'board' && scope !== 'board' || current === 'workspace' && scope === 'global')
      return `<div class="lib-impact">${overridden ? `<strong>${esc(board.workspaceName)} uses the ${current} copy.</strong>` : ''}${esc(note)}
        ${inherited ? '<strong>Template updates keep local edits. Merge future changes to an edited file yourself.</strong>' : ''}
        ${local ? '<strong>This board folder is excluded from Git by default.</strong>' : ''}</div>`
    }
    const skillId = params.get('skill')
    const back = skillId && params.has('step') && initial?.workspaceId === requested
      ? `<a class="btn quiet" href="${esc(detailUrl(initial, params.get('step')))}">${buttonLabel('left','Back to step')}</a>` : ''
    controls.innerHTML = back + (boards.length > 1 ? `<label class="repo-select">Board<select id="lib-board">${options(boards.map(b => [b.id,b.workspaceName]), board.id)}</select></label>` : '')
      + (memory ? (board ? `<button type="button" class="btn primary" data-create="${esc(board.id)}">${buttonLabel('plus','New decision')}</button>` : '')
        : `<button type="button" class="btn" data-skill-upload>${buttonLabel('upload','Upload files')}</button>
           <button type="button" class="btn primary" data-skill-new>${buttonLabel('plus','New skill')}</button>`)
    host.innerHTML = `<div class="lib">
      <section class="lib-browser" aria-label="${memory ? 'Decisions' : 'Skills'}">
        <div class="lib-find">
          <label class="lib-search"><svg class="i" aria-hidden="true" viewBox="0 0 24 24"><circle cx="10" cy="10" r="6.5"/><path d="m15 15 6 6"/></svg>
          <input type="search" aria-label="Search ${noun}s" placeholder="Search ${noun}s…" autocomplete="off"></label>
          ${memory ? '' : `<select aria-label="Filter by source">${options([['','Active skills'], ...availableScopes],'')}</select>`}
        </div>
        <div class="lib-list"></div>
      </section>
      <article class="lib-detail" aria-label="${memory ? 'Decision' : 'Skill'} details"></article>
    </div>`
    const root = host.firstElementChild, browser = root.querySelector('.lib-browser'), list = root.querySelector('.lib-list')
    const search = browser.querySelector('input'), filter = browser.querySelector('select'), pane = root.querySelector('article')
    const find = selector => pane.querySelector(selector)
    function lock(locked) {
      controls.inert = browser.inert = locked
    }
    function failure(error, retry) {
      pane.innerHTML = `<p role="alert">${esc(error.message)}</p><button class="btn">${buttonLabel('retry','Retry')}</button>`
      find('button').onclick = retry
    }
    async function load(id, scope, nextFile, message = '') {
      const current = ++request
      lock(true)
      list.replaceChildren()
      pane.innerHTML = '<p class="metric-note">Loading…</p>'
      try {
        if (memory) {
          const notes = board ? (await get('/guide/map', {id:board.id,view:'memory'})).memory : []
          items = notes.sort((a,b) => (b.date || '').localeCompare(a.date || ''))
        } else {
          const context = {workspace:activeWorkspace}
          if (board) context.board = board.id
          const [library, structures] = await Promise.all([
            get('/api/skills', context),
            Promise.all(boards.map(async source => ({source, map:await get('/guide/map', {id:source.id,view:'structure'}).catch(() => null)})))
          ])
          if (!active() || current !== request) return
          catalog = library
          runners = catalog.scanRunners || []
          scanner = runners.find(m => m.id === scanner?.id) || runners[0]
          filter.innerHTML = options([['',board ? 'Active · ' + board.workspaceName : 'Active skills'],
            ...availableScopes.map(([key]) => [key,scopeName(key)])], filter.value)
          maps = structures
          versions = new Map()
          for (const skill of [...catalog.board, ...catalog.workspace, ...catalog.global]) {
            if (!versions.has(skill.id)) versions.set(skill.id, [])
            versions.get(skill.id).push(skill)
          }
          if (id) id = resolveId(id, new Map([...versions].map(([key, copies]) => [key, copies[0]])))
          if (scope && id) filter.value = versions.get(id)?.[0].scope === scope ? '' : scope
        }
        if (!active() || current !== request) return
        lock(false)
        showList(id, nextFile, message, true)
      } catch (error) {
        if (active() && current === request) {
          failure(error, () => load(id, scope, nextFile))
        }
      }
    }
    function showList(id, nextFile, message, loading = false) {
      const query = search.value.toLowerCase().trim()
      if (!memory) items = filter.value ? catalog[filter.value] : [...versions.values()].map(v => v[0])
      const results = items.filter(s => [s.id, title(s), s.description, s.asked, s.step, s.card, s.date, ...(s.files || [])].some(v => v?.toLowerCase().includes(query)))
      if (!memory) results.sort((a,b) => (a.folder || '').localeCompare(b.folder || '') || title(a).localeCompare(title(b)))
      let folder = null
      list.innerHTML = results.map(item => {
        let heading = ''
        if (!memory && folder !== (item.folder || '')) {
          folder = item.folder || ''
          heading = `<div class="lib-folder">${actionIcon('folder')}${esc(folder || 'Other')}</div>`
        }
        return heading + `<button type="button" class="lib-item" data-id="${esc(item.id)}"
          ${memory ? `data-item="${esc(item.id)}"` : `data-skill-id="${esc(item.id)}" data-skill-scope="${item.scope}" data-skill-ws="${esc(activeWorkspace)}"`}>
          <span>${esc(title(item))}</span>${memory ? `<small>${esc(item.date || 'Manual entry')}</small>`
            : !filter.value ? `<small>${scopes[item.scope]}</small>` : ''}</button>`
      }).join('') || `<p class="metric-note">${query ? 'No matches' : 'No ' + noun + 's here yet'}</p>`
      const match = results.find(item => item.id === id)
      if (loading && !message && id && !match && !query && id === skillId) {
        ++request
        selected = null
        pane.innerHTML = `<p role="status">Skill <code>${esc(id)}</code> is unavailable on this board.</p>`
        return
      }
      const pick = match || results[0]
      if (!pick) {
        ++request
        selected = null
        pane.innerHTML = `<div class="lib-empty"><h2>${query ? 'No matches' : memory ? 'No decisions yet' : 'No skills here yet'}</h2>
          <p>${query ? 'Try another name or ID.' : memory ? board ? 'Choose New decision or use Remember when answering a card.' : 'Create a board to start recording decisions.' : 'Choose New skill or upload Markdown files.'}</p></div>`
        return
      }
      if (!loading && pick === selected) markSelection()
      else select(pick, nextFile, message)
      if (match) {
        const row = list.querySelector('[aria-current=true]')
        if (row.offsetTop < list.scrollTop || row.offsetTop + row.offsetHeight > list.scrollTop + list.clientHeight)
          list.scrollTop = row.offsetTop - list.clientHeight / 2
      }
      else list.scrollTop = 0
    }
    function markSelection() {
      for (const row of list.querySelectorAll('button')) row.setAttribute('aria-current', String(row.dataset.id === selected.id))
    }
    function select(item, nextFile, message) {
      selected = item
      markSelection()
      tab = nextFile ? 'Files' : tab === 'Quality' && !message ? 'Quality'
        : tab === 'Guide' && item.files?.includes(guideFile) ? 'Guide' : 'Overview'
      file = nextFile || (tab === 'Guide' ? guideFile : mainFile)
      read(message)
    }
    async function read(message) {
      const current = ++request
      pane.scrollTop = 0
      pane.innerHTML = '<p class="metric-note">Reading…</p>'
      try {
        const text = memory ? await get('/guide/map',{id:board.id, memory:selected.id},true)
          : await get('/api/skills/file',{...target(selected.scope),id:selected.id,file},true)
        if (!active() || current !== request) return
        source = text
        draw(message)
      } catch (error) {
        if (active() && current === request) failure(error, () => read())
      }
    }
    // Keep progress visible while the user reads another skill. Requests capture the
    // board and scope at the start, even if the board picker changes during a batch.
    const activity = document.createElement('div')
    activity.className = 'lib-activity'
    activity.hidden = true
    host.prepend(activity)
    let runners = [], scanner
    const scanTarget = item => ({...target(item.scope), workspace:catalog.workspaceId, id:item.id, runner:scanner?.id})
    function scanRequest(input, run, signal) {
      return post('/api/skills/scan',{...input,run},signal).then(response => response.json())
    }
    function scanOutput(report) {
      const states = {
        unavailable:'SkillSpector is unavailable on this server.',
        unscanned:'No scan yet.', stale:'Files or scanner changed. Scan again.',
        partial:'Incomplete scan. Some content could not be inspected.',
        complete:report.total ? 'Scan complete.' : 'No findings in this static scan.'
      }
      const findings = report.findings || []
      const date = ['partial','complete'].includes(report.state) ? ' · ' + new Date(report.scanned).toLocaleString() : ''
      return `<p class="${report.state === 'complete' && !report.total ? 'lib-success' : ''}">${esc(states[report.state])}${esc(date)}</p>`
        + (report.total ? `<strong>${report.total} finding${report.total === 1 ? '' : 's'}${report.total > findings.length ? ' · first '+findings.length+' shown' : ''}</strong>` : '')
        + findings.map(f => `<div class="lib-finding"><strong>${esc(f.severity)} ${esc(f.rule)}</strong> <code>${esc(f.file)}${f.line ? ' · line '+esc(f.line) : ''}</code>
            <p>${esc(f.explanation || f.finding)}</p>${f.recommendation ? `<p class="metric-note">${esc(f.recommendation)}</p>` : ''}</div>`).join('')
    }
    async function showReport() {
      const output = find('[data-report]')
      if (!output) return
      const id = ++reportRequest
      try {
        const report = await scanRequest(scanTarget(selected),false)
        if (id === reportRequest && output.isConnected) output.innerHTML = scanOutput(report)
      } catch (e) { if (id === reportRequest) output.textContent = e.message }
    }
    let reportRequest = 0
    async function scanBatch(entries) {
      const queue = entries.map(scanTarget)
      if (scanner && !await confirmAction({title:'Send skills for scanning?',html:`Send all files in ${entries.length} skill folder(s) to your runner <strong>${esc(scanner.name)}</strong> for a static scan. Dependency names and versions may be sent to OSV.dev.`,yes:'Scan',no:'Cancel',icon:'check'})) return
      const controller = new AbortController()
      state.scan = controller
      let done = 0, findings = 0, incomplete = 0
      const notes = []
      activity.hidden = false
      activity.innerHTML = '<span role="status"></span><button class="btn quiet">Cancel scan</button>'
      activity.querySelector('button').onclick = () => controller.abort()
      function toggle() {
        for (const button of document.querySelectorAll('.lib [data-scan],.lib [data-scan-all],.lib [data-upload],#monitor-controls [data-skill-upload]')) button.disabled = !!state.scan
      }
      toggle()
      for (const input of queue) {
        activity.querySelector('span').textContent = `Scanning ${done+1} of ${queue.length} · ${input.id}`
        try {
          const result = await scanRequest(input,true,controller.signal)
          if (result.state !== 'complete') incomplete++
          findings += result.total || 0
          if (result.state !== 'complete' || result.total) notes.push(`${input.id} · ${result.state} · ${result.total || 0} findings`)
        } catch (error) {
          if (controller.signal.aborted) break
          incomplete++
          notes.push(input.id + ' · ' + error.message)
        }
        done++
        if (done < queue.length && selected?.scope === input.scope && selected.id === input.id) showReport()
      }
      if (!active()) return
      state.scan = null
      toggle()
      const summary = (controller.signal.aborted ? 'Scan cancelled · ' : '') + `${done} of ${queue.length} processed · ${incomplete ? incomplete+' incomplete · ' : ''}${findings} finding${findings === 1 ? '' : 's'}`
      activity.innerHTML = (notes.length ? `<details ${queue.length === 1 ? 'open' : ''}><summary>${esc(summary)} · Review results</summary>
        ${notes.map(n => `<p>${esc(n)}</p>`).join('')}</details>` : `<span role="status">${esc(summary)}</span>`)
        + '<button class="btn quiet">Dismiss</button>'
      activity.querySelector('button').onclick = () => { activity.hidden = true }
      showReport()
    }
    function quality(item, use, copies) {
      const {errors,suggestions,estimatedTokens} = item.quality
      const advice = [...suggestions]
      if (!use.rows.length && !use.unavailable.length) advice.push('No assignments found on published boards in this workspace.')
      const issues = (label,values) => values.length ? `<div class="lib-issues"><strong>${label}</strong>
        <ul>${values.map(v => '<li>'+esc(v)+'</li>').join('')}</ul></div>` : ''
      const blocked = item.scope === 'board' ? 'Optimization supports workspace and global skills. This board copy is separate.'
        : item.scope === 'global' && copies.some(s=>s.scope === 'workspace') ? 'Select the workspace copy to optimize this skill.'
        : item.headerError ? 'Repair the skill header before optimizing.' : ''
      const disabled = state.scan ? 'disabled' : ''
      return `<section class="lib-check"><div><h3>Validation</h3><span>≈ ${estimatedTokens.toLocaleString()} tokens · instructions only</span></div>
        ${errors.length ? issues('Needs attention',errors) : '<p class="lib-success">No header or reference errors found.</p>'}
        ${issues('Suggestions',advice)}</section>
        <section class="lib-check"><div><h3>Security</h3>${handbookHelp('quality')}${catalog.scanner ? `<button class="btn" data-scan ${disabled}>Scan</button><button class="btn quiet" data-scan-all title="Scan every skill in the selected source, including hidden search results" ${disabled}>Scan all (${items.length})</button>` : ''}</div>
        ${scanner?`<label>Personal runner<select data-scan-machine>${runners.map(m=>`<option value="${esc(m.id)}" ${scanner.id===m.id?'selected':''}>${esc(m.name)}</option>`).join('')}</select></label>`:''}
        <p class="metric-note">SkillSpector ${esc(catalog.scannerVersion)} · No model calls. Dependency names and versions may be sent to OSV.dev.</p>
        ${catalog.scanner ? '<div data-report role="status">Reading last scan…</div>' :
          catalog.shared ? '<p>Scanner unavailable. Connect a personal runner with SkillSpector or ask the server administrator to configure it.</p>' :
          '<details><summary>Scanner not installed · Setup</summary><p>On the dashboard host, run <code>kugg skillspector install</code> and reopen Skills. Requires Git and either uv or Python 3.10+. Use <code>kugg skillspector check</code> to verify or <code>kugg skillspector remove</code> to uninstall.</p></details>'}</section>
        <section class="lib-check"><div><h3>Optimization</h3><button class="btn" data-optimize-skill ${blocked ? 'disabled' : ''}>Optimize</button></div>
        <p class="metric-note">${blocked || 'Use matching cards and evaluations or opt into CLI sessions with SkillOpt. Model calls may incur charges. Review proposals in Agents → History before applying.'}</p></section>`
    }
    function draw(message = '') {
      const item = selected, companion = file !== mainFile
      const use = memory ? null : usages(maps, item, board)
      const copies = memory ? [] : versions.get(item.id)
      const sourcePicker = copies.length > 1
        ? `<label>Source <select aria-label="Skill version">${options(copies.map((s,i) => [s.scope,scopeName(s.scope) + (i ? ' · Overridden' : ' · Active')]),item.scope)}</select></label>`
        : esc(memory ? board.workspaceName : scopeName(item.scope))
      const tabs = memory ? '' : `<div class="lib-tabs" role="group" aria-label="Skill details">
        ${['Overview',...(item.files.includes(guideFile) ? ['Guide'] : []),'Files','Used in','Quality'].map(name => `<button data-section="${name}" aria-pressed="${tab === name}">${name}${name === 'Quality' && item.quality.errors.length ? ' ('+item.quality.errors.length+')' : ''}</button>`).join('')}</div>`
      pane.innerHTML = `<div class="lib-head"><div class="lib-title"><h2 tabindex="-1">${esc(title(item))}</h2>
        <button class="btn" data-edit>${buttonLabel('edit',companion ? 'Edit file' : 'Edit ' + noun)}</button></div>
        <div class="lib-meta">${memory ? `<code>${esc(item.id)}</code>` : ''}${sourcePicker}</div>
        ${memory ? '' : sourcePath(skillPath(item.scope,item.id,file))}
        ${memory ? '' : impact(item.scope,item.id,file)}
        ${item.description ? `<p>${esc(item.description)}</p>` : ''}
        ${message ? `<div class="lib-success" role="status">${esc(message)}</div>` : ''}${tabs}</div>
        <div class="lib-content"></div>`
      const fields = pairs => `<dl>${pairs.filter(([,v]) => v).map(([k,v]) => `<div><dt>${esc(k)}</dt><dd>${esc(v)}</dd></div>`).join('')}</dl>`
      let content
      const del = `<button class="btn quiet lib-delete" data-remove>${buttonLabel('trash',companion ? 'Delete file' : 'Delete ' + noun)}</button>`
      if (tab === 'Files') {
        content = `<div class="lib-actions"><button class="btn" data-upload>${buttonLabel('upload','Upload file')}</button>${del}</div>
          <div class="skill-files">${[mainFile,...item.files].map(name => `<button class="btn quiet" aria-pressed="${file === name}" data-file="${esc(name)}">${esc(name)}</button>`).join('')}</div>
          <pre class="lib-code">${esc(source)}</pre>`
      } else if (tab === 'Guide') {
        content = `<div class="md skill-guide">${markdown(source,true)}</div>`
      } else if (tab === 'Quality') {
        content = quality(item,use,copies)
      } else if (tab === 'Used in') {
        content = `<h3>Published boards in this workspace</h3>` + (use.rows.map(({source:b,step,agent,role}) =>
          `<a class="lib-use" href="${esc(detailUrl(b,step.id))}"><span><small>${esc(b.workspaceName)} / ${esc(step.name)}</small>${esc(agent.name || agent.id)}</span><small>${role}</small>${actionIcon('right')}</a>`).join('')
          || '<p class="metric-note">No matching assignments found on the boards we could read.</p>')
          + (use.unavailable.length ? `<p role="alert">Usage unavailable for ${esc(use.unavailable.join(', '))}.</p>` : '')
      } else {
        const body = source.replace(/\r/g,'').replace(/^---[ \t]*\n[\s\S]*?\n---[ \t]*(?:\n|$)/,'').trim()
        const lines = body.split('\n')
        if (lines[0].replace(/^#+\s+/,'') === title(item) && lines[0].startsWith('#')) lines.shift()
        content = memory ? fields([['Date',item.date],['From card',item.card],['Step',item.step],['Question',item.asked]])
          + '<p class="metric-note">Every agent on this board follows this decision.</p>'
          : fields([['Access',item.access || 'Default'],['Models',item.models?.join(' → ')],['Tools',item.tools?.join(', ')],
              ['Skills',item.skills?.join(', ')],['Used in',[...new Set(use.rows.map(u => u.step.name))].join(', ')]])
          + (item.folder === 'experts' ? '<p class="metric-note">Active experts appear under Needs you → Get advice.</p>' : '')
        content += `<div class="md">${markdown(lines.join('\n'),true)}</div><div class="lib-actions">${del}</div>`
      }
      find('.lib-content').innerHTML = content
      pane.scrollTop = 0
      const picker = find('select')
      if (picker) picker.onchange = () => {
        filter.value = picker.value === copies[0].scope ? '' : picker.value
        search.value = ''
        const version = copies.find(s => s.scope === picker.value)
        showList(item.id, tab === 'Files' ? (version.files.includes(file) ? file : mainFile) : null)
      }
      find('[data-edit]').onclick = () => edit(false)
      if (tab === 'Quality') {
        showReport()
        if (catalog.scanner) {
          if (scanner) find('[data-scan-machine]').onchange = e => {
            scanner = runners.find(m => m.id === e.target.value)
            draw()
          }
          find('[data-scan]').onclick = e => once(e.currentTarget, () => scanBatch([item]))
          find('[data-scan-all]').onclick = e => once(e.currentTarget, () => scanBatch(items))
        }
        find('[data-optimize-skill]').onclick = e => once(e.currentTarget,()=>FactoryAgents.optimizeSkill(item))
      }
      if (find('[data-remove]')) find('[data-remove]').onclick = e => once(e.currentTarget, remove)
      if (find('[data-upload]')) {
        find('[data-upload]').disabled = !!state.scan
        find('[data-upload]').onclick = () => upload(item)
      }
      for (const button of pane.querySelectorAll('[data-section]')) button.onclick = () => {
        tab = button.dataset.section
        const nextFile = tab === 'Guide' ? guideFile : mainFile
        if (file !== nextFile) { file = nextFile; read() }
        else { draw(); find('[aria-pressed=true]').focus({preventScroll:true}) }
      }
      for (const button of pane.querySelectorAll('[data-file]')) button.onclick = () => { file = button.dataset.file; read() }
    }
    function destination(scope) {
      return `<label>Save to<select name="scope">${options(availableScopes.map(([key]) => [key,scopeName(key)]), scope)}</select></label>
        <label>Folder<select name="folder">${options([['','Top level'],...catalog.folders.map(f => [f,f+'/']),['+custom','New folder…']],'')}</select></label>
        <label hidden>New folder name<input name="customFolder" pattern="[A-Za-z][A-Za-z0-9_\\-]*" maxlength="60"></label>`
    }
    function bindFolder(form) {
      const {folder, customFolder} = form.elements
      if (!folder) return
      folder.onchange = () => {
        customFolder.required = folder.value === '+custom'
        customFolder.parentElement.hidden = !customFolder.required
      }
    }
    function folderOf(form) {
      return form.elements.folder.value === '+custom' ? form.elements.customFolder.value : form.elements.folder.value
    }
    function refresh(id, scope, nextFile, message) {
      if (!active()) return
      state.busy = state.dirty = state.editing = false
      if (!memory) editor.skillsChanged = true
      search.value = ''
      if (filter && !scope) filter.value = ''
      load(id,scope,nextFile,message)
    }
    function edit(create) {
      ++request
      lock(true)
      state.editing = true
      const what = create || file === mainFile ? noun : 'file'
      const template = memory ? noteTemplate : skillTemplate
      const original = create ? null : source
      const destinations = memory || create ? [] : availableScopes.filter(([scope]) =>
        scope === selected.scope || (!versions.get(selected.id).some(s => s.scope === scope)
          && (scope === 'board' || (scope === 'workspace' && selected.scope === 'global'))))
      const saveOptions = destinations.map(([key]) => [key, (key === selected.scope ? 'Edit ' : 'New copy · ') + scopeName(key)])
      const chosen = !memory && !create && selected.scope === 'global' && destinations.some(([key]) => key === 'workspace')
        ? 'workspace' : selected?.scope
      pane.innerHTML = `<form class="lib-editor"><div class="lib-title"><h2>${create ? 'New' : 'Edit'} ${what}</h2>${handbookHelp(memory ? 'memory' : 'skills')}</div>
        ${memory ? `<p class="metric-note">${esc(board.workspaceName)}</p>` : create ? '' :
          destinations.length > 1 ? `<label>Save to<select name="scope">${options(saveOptions,chosen)}</select></label>`
          : `<b>${esc(scopeName(selected.scope))}</b>`}
        ${create ? `<div class="lib-dest">${memory ? '' : destination(filter.value || 'workspace')}
          <label>${memory ? 'Decision' : 'Skill'} ID<input name="name" required pattern="[A-Za-z][A-Za-z0-9_\\-]*" maxlength="${memory ? 100 : 80}" autocomplete="off"></label></div>` : ''}
        ${memory ? '' : '<div class="lib-target" aria-live="polite"></div>'}
        <label class="lib-body">${memory ? 'Decision' : esc(create ? mainFile : file)}
          <textarea name="body" required spellcheck="false" rows="16"></textarea></label>
        <div role="alert"></div>
        <footer class="lib-actions"><button type="submit" class="btn primary">${buttonLabel('save','Save '+what)}</button>
          <button type="button" class="btn quiet apart">${buttonLabel('close','Cancel')}</button></footer></form>`
      pane.scrollTop = 0
      const form = find('form'), body = form.elements.body, status = find('[role=alert]')
      let suggested = template('')
      body.value = original ?? suggested
      bindFolder(form)
      if (create) form.elements.name.oninput = () => {
        if (body.value === suggested) { suggested = template(form.elements.name.value); body.value = suggested }
      }
      const saveScope = () => memory ? null : form.elements.scope?.value || selected.scope
      const saveId = () => create ? [!memory && folderOf(form), form.elements.name.value].filter(Boolean).join('/') : selected.id
      function preview() {
        if (memory) return
        const scope = saveScope(), id = saveId(), name = create ? mainFile : file
        const copy = !create && scope !== selected.scope
        find('.lib-target').innerHTML = (copy ? `<div>Copy all files from ${esc(scopeName(selected.scope))}. The original stays unchanged.</div>` : '')
          + pathLine(skillPath(scope,create && !form.elements.name.value ? [id,'<skill-id>'].filter(Boolean).join('/') : id,name))
          + impact(scope,id,name)
        find('[type=submit]').innerHTML = buttonLabel('save',copy ? 'Save copy' : scope === 'global' ? 'Save global ' + what : 'Save ' + what)
      }
      preview()
      form.oninput = event => { state.dirty = true; if (event.target !== body) preview() }
      find('[type=button]').onclick = () => {
        state.dirty = state.editing = false
        lock(false)
        if (selected) read()
        else showList()
      }
      form.onsubmit = async event => {
        event.preventDefault()
        if (state.busy) return
        return once(form.querySelector('[type=submit]'), async () => {
          const id = saveId(), scope = saveScope()
          const copyFrom = !memory && !create && scope !== selected.scope ? selected.scope : null
          const content = body.value
          state.busy = form.inert = true
          status.textContent = ''
          try {
            if (memory) await post('/api/workspace/memory',{workspace:board.id,name:id,content,original})
            else await post('/api/skills/save',{...target(scope),id,file:create ? mainFile : file,content,original,copyFrom})
            refresh(id,scope,!create && tab === 'Files' ? file : null, copyFrom ? 'Saved copy to ' + scopeName(scope) : 'Saved')
          } catch (error) {
            state.busy = form.inert = false
            status.textContent = error.message
            status.scrollIntoView({block:'nearest'})
          }
        })
      }
      const firstField = create ? form.elements.name : body
      firstField.focus()
    }
    async function remove() {
      const item = selected, companion = file !== mainFile
      const name = companion ? item.id + '/' + file : item.id
      const what = companion ? 'file' : noun
      const where = memory ? board.workspaceName : scopeName(item.scope)
      const effect = memory ? 'Agents stop following this decision on their next run.'
        : companion ? 'Instructions referencing this file may stop working.' : 'This also deletes its files. Boards using it may fall back to another version or lose the skill.'
      const fallback = !memory && !companion && versions.get(item.id)[0] === item && versions.get(item.id)[1]
      if (!await confirmAction({title:'Delete this '+what+'?',icon:'trash',yes:'Yes, delete it',no:'No, keep it',
        html:`<p>Delete <b>${esc(name)}</b> from ${esc(where)}?</p>${memory ? '' : pathLine(skillPath(item.scope,item.id,companion ? file : null))}
          <p>${effect} This cannot be undone here.</p>${fallback ? `<p>This board will use ${esc(scopeName(fallback.scope))}.</p>` : ''}`}) || !active()) return
      state.busy = root.inert = controls.inert = true
      try {
        if (memory) await post('/api/workspace/memory',{workspace:board.id,name:item.id,original:source,content:'',delete:true})
        else await post('/api/skills/delete',{...target(item.scope),id:item.id,file:companion ? file : null})
        root.inert = false
        // Keep the ID selected so removing an override reveals the active version.
        if (companion) refresh(item.id,item.scope,mainFile,'Deleted ' + file)
        else if (memory) refresh(null,null,null,'Deleted ' + name)
        else refresh(item.id,null,null,scopes[item.scope] + ' version of ' + name + ' deleted')
      } catch (error) {
        state.busy = root.inert = controls.inert = false
        find('.lib-actions [role=alert]')?.remove()
        find('[data-remove]').insertAdjacentHTML('beforebegin',`<p role="alert">${esc(error.message)}</p>`)
      }
    }
    function upload(item) {
      const dialog = document.createElement('dialog')
      dialog.className = 'skill-editor'
      dialog.setAttribute('aria-labelledby','lib-upload-title')
      dialog.innerHTML = `<form>${dialogHeading(item ? 'Upload files to '+item.id : 'Upload skills','skills','lib-upload-title')}
        ${item ? `<p>${esc(scopeName(item.scope))}</p>` : destination(filter.value || 'workspace')}
        <div class="lib-target" aria-live="polite"></div>
        <p class="metric-note">${item ? 'Upload SKILL.md or companion files.' : 'Each Markdown file becomes a skill in this folder.'} Matching files will be replaced.</p>
        <p class="metric-note">${scanner ? 'After uploading, choose Scan in Quality to send files to your runner.' : catalog.scanner ? 'Uploads are scanned without model calls. Package names and versions may be sent to OSV.dev.' : 'Security scanner unavailable. See Quality for setup.'}</p>
        <label>Files<input type="file" name="files" multiple required accept="${item ? '.md,.txt,.json,.yaml,.yml,.sh,.ps1,.cs,.ts,.js,.py' : '.md'}"></label>
        <p role="alert"></p><footer><button type="submit" class="btn primary">${buttonLabel('upload','Upload')}</button>
        <button type="button" class="btn quiet apart">${buttonLabel('close','Cancel')}</button></footer></form>`
      const form = dialog.querySelector('form')
      bindFolder(form)
      function previewUpload() {
        const scope = item ? item.scope : form.elements.scope.value
        const names = [...form.elements.files.files].map(f => f.name)
        form.querySelector('.lib-target').innerHTML = (item && names.length
          ? names.map(name => pathLine(skillPath(scope,item.id,name))).join('')
          : pathLine(skillPath(scope,item ? item.id : folderOf(form)) + '/'))
          + impact(scope,item?.id,mainFile)
      }
      previewUpload()
      form.oninput = previewUpload
      dialog.onclose = () => dialog.remove()
      dialog.oncancel = event => { if (state.busy) event.preventDefault() }
      form.querySelector('[type=button]').onclick = () => dialog.close()
      form.onsubmit = async event => {
        event.preventDefault()
        if (state.busy || !active()) return
        return once(form.querySelector('[type=submit]'), async () => {
          const scope = item ? item.scope : form.elements.scope.value
          state.busy = form.inert = true
          try {
            const files = await Promise.all([...form.elements.files.files].map(async f => ({name:f.name,content:await f.text()})))
            const response = await post('/api/skills/upload',{...target(scope),folder:item ? null : folderOf(form) || null,skill:item?.id || null,files})
            const {uploaded} = await response.json()
            dialog.close()
            if (catalog.scanner && !scanner) scanBatch([...new Set(uploaded.map(f => f.id))].map(id => ({scope,id})))
            refresh(uploaded[0].id,scope,item ? uploaded[0].file : null,'Uploaded')
          } catch (error) {
            state.busy = form.inert = false
            dialog.querySelector('[role=alert]').textContent = error.message
          }
        })
      }
      document.body.append(dialog)
      dialog.showModal()
      state.dialog = dialog
    }

    list.onclick = event => {
      const button = event.target.closest('button')
      if (!button) return
      select(items.find(i => i.id === button.dataset.id))
      if (matchMedia('(max-width:760px)').matches) pane.scrollIntoView({block:'start'})
    }
    search.oninput = () => showList(selected?.id)
    if (filter) filter.onchange = () => showList(selected?.id)
    if ($('lib-board')) $('lib-board').onchange = e => {
      board = boards.find(b => b.id === e.target.value)
      if (filter) filter.value = ''
      search.value = ''
      if (memory) controls.querySelector('[data-create]').dataset.create = board.id
      load(memory ? null : selected?.id)
    }
    const add = controls.querySelector('[data-create],[data-skill-new]')
    if (add) add.onclick = () => edit(true)
    if (!memory) controls.querySelector('[data-skill-upload]').onclick = () => upload()
    load(skillId)
  }
  return {render, canLeave, leave() { visit?.scan?.abort(); visit?.dialog?.close(); visit = null }}
})()
