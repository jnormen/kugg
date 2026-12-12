'use strict'

// One library per visit. Dashboard polls must not replace a search, a selection or an unsaved edit.
const DashboardLibrary = (() => {
  let visit = null
  const scopes = {workspace:'Workspace', board:'Board', global:'Global'}
  const title = item => item.title || item.name || item.id
  const options = (values, current) => values.map(([key, name]) =>
    `<option value="${esc(key)}" ${key === current ? 'selected' : ''}>${esc(name)}</option>`).join('')
  const mainFile = 'SKILL.md'
  const noteTemplate = id => `---\ndate: ${new Date().toISOString().slice(0,10)}\n---\n## ${id || 'Short title'}\n\nDecided:\n`
  const skillTemplate = id => `---\nname: ${id || 'my-skill'}\ndescription: Describe when to use this skill.\n---\n\n`
  async function get(path, params, text = false) {
    const response = await fetch(path + '?' + new URLSearchParams(params), {cache:'no-store'})
    if (!response.ok) throw Error(await response.text() || 'Could not load this item.')
    return text ? response.text() : response.json()
  }
  async function post(url, payload) {
    const response = await fetch(url, {method:'POST', headers:{'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'}, body:JSON.stringify(payload)})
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
    if (visit && (visit.key === key || visit.editing || visit.busy || visit.dialog?.open)) return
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
    const target = scope => scope === 'board' ? {scope, board:board.id} : scope === 'workspace' ? {scope, workspace:activeWorkspace} : {scope}
    const detailUrl = (b, step) => '#view-editor?' + new URLSearchParams({board:b.workspaceId, step})
    const scopeName = scope => scope === 'board' ? 'Board · ' + board.workspaceName : scope === 'workspace' ? 'Workspace · ' + (catalog.workspaceName || activeWorkspace) : 'Global · All workspaces'
    const availableScopes = Object.entries(scopes).filter(([scope]) => board || scope !== 'board')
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
          catalog = library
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
          <span>${esc(title(item))}</span>${memory ? `<small>${esc(item.date || 'Manual entry')}</small>` : ''}</button>`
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
      file = nextFile || mainFile
      tab = nextFile ? 'Files' : 'Overview'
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
    function draw(message = '') {
      const item = selected, companion = file !== mainFile
      const use = memory ? null : usages(maps, item, board)
      const copies = memory ? [] : versions.get(item.id)
      const sourcePicker = copies.length > 1
        ? `<label>Source <select aria-label="Skill version">${options(copies.map((s,i) => [s.scope,scopes[s.scope] + (i ? ' · Overridden' : ' · Active')]),item.scope)}</select></label>`
        : esc(memory ? board.workspaceName : scopes[item.scope])
      const tabs = memory ? '' : `<div class="lib-tabs" role="group" aria-label="Skill details">
        ${['Overview','Files','Used in'].map(name => `<button data-section="${name}" aria-pressed="${tab === name}">${name}</button>`).join('')}</div>`
      pane.innerHTML = `<div class="lib-head"><div class="lib-meta"><code>${esc(item.id)}</code>${sourcePicker}</div>
        <div class="lib-title"><h2 tabindex="-1">${esc(title(item))}</h2>
        <button class="btn" data-edit>${buttonLabel('edit',companion ? 'Edit file' : 'Edit ' + noun)}</button></div>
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
          : fields([['Access',item.access || 'Default'],['Models',item.models?.join(' → ')],['Effort',item.effort],['Tools',item.tools?.join(', ')],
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
        showList(item.id)
      }
      find('[data-edit]').onclick = () => edit(false)
      if (find('[data-remove]')) find('[data-remove]').onclick = remove
      if (find('[data-upload]')) find('[data-upload]').onclick = () => upload(item)
      for (const button of pane.querySelectorAll('[data-section]')) button.onclick = () => {
        tab = button.dataset.section
        if (companion) { file = mainFile; read() }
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
      const where = memory ? board.workspaceName : create ? '' : scopeName(selected.scope)
      pane.innerHTML = `<form class="lib-editor"><div class="lib-title"><h2>${create ? 'New' : 'Edit'} ${what}</h2></div>
        ${where ? `<p class="metric-note">${esc(where)}${!create && !memory && selected.scope === 'global' ? ' · Changes apply wherever this global version is active.' : ''}</p>` : ''}
        ${create ? `<div class="lib-dest">${memory ? '' : destination(filter.value || 'workspace')}
          <label>${memory ? 'Decision' : 'Skill'} ID<input name="name" required pattern="[A-Za-z][A-Za-z0-9_\\-]*" maxlength="${memory ? 100 : 80}" autocomplete="off"></label></div>` : ''}
        <label class="lib-body">${memory ? 'Decision' : esc((create ? '' : selected.id + '/') + (create ? mainFile : file))}
          <textarea name="body" required spellcheck="false" rows="16"></textarea></label>
        <div role="alert"></div>
        <footer class="lib-actions"><button type="submit" class="btn primary">${buttonLabel('save','Save '+what)}</button>
          <button type="button" class="btn">Cancel</button></footer></form>`
      pane.scrollTop = 0
      const form = find('form'), body = form.elements.body, status = find('[role=alert]')
      let suggested = template('')
      body.value = original ?? suggested
      bindFolder(form)
      if (create) form.elements.name.oninput = () => {
        if (body.value === suggested) { suggested = template(form.elements.name.value); body.value = suggested }
      }
      form.oninput = () => { state.dirty = true }
      find('[type=button]').onclick = () => {
        state.dirty = state.editing = false
        lock(false)
        if (selected) read()
        else showList()
      }
      form.onsubmit = async event => {
        event.preventDefault()
        if (state.busy) return
        const folder = create && !memory && folderOf(form)
        const id = create ? (folder ? folder + '/' : '') + form.elements.name.value : selected.id
        const scope = memory ? null : create ? form.elements.scope.value : selected.scope
        const content = body.value
        state.busy = form.inert = true
        status.textContent = ''
        try {
          if (memory) await post('/api/workspace/memory',{workspace:board.id,name:id,content,original})
          else await post('/api/skills/save',{...target(scope),id,file:create ? mainFile : file,content,original})
          refresh(id,scope,!create && tab === 'Files' ? file : null,'Saved')
        } catch (error) {
          state.busy = form.inert = false
          status.textContent = error.message
          status.scrollIntoView({block:'nearest'})
        }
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
      if (!await confirmAction({title:'Delete this '+what+'?',icon:'trash',yes:'Yes, delete it',no:'No, keep it',
        html:`<p>Delete <b>${esc(name)}</b> from ${esc(where)}?</p><p>${effect} This cannot be undone here.</p>`}) || !active()) return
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
      dialog.innerHTML = `<form><h2 id="lib-upload-title">${item ? 'Upload files to '+esc(item.id) : 'Upload skills'}</h2>
        ${item ? `<p>${esc(scopeName(item.scope))}</p>` : destination(filter.value || 'workspace')}
        <p class="metric-note">${item ? 'Upload SKILL.md or companion files.' : 'Each Markdown file becomes a skill in this folder.'} Matching files will be replaced.</p>
        <label>Files<input type="file" name="files" multiple required accept="${item ? '.md,.txt,.json,.yaml,.yml,.sh,.ps1,.cs,.ts,.js,.py' : '.md'}"></label>
        <p role="alert"></p><footer><button type="submit" class="btn primary">${buttonLabel('upload','Upload')}</button>
        <button type="button" class="btn">Cancel</button></footer></form>`
      const form = dialog.querySelector('form')
      bindFolder(form)
      dialog.onclose = () => dialog.remove()
      dialog.oncancel = event => { if (state.busy) event.preventDefault() }
      form.querySelector('[type=button]').onclick = () => dialog.close()
      form.onsubmit = async event => {
        event.preventDefault()
        if (state.busy || !active()) return
        const scope = item ? item.scope : form.elements.scope.value
        state.busy = form.inert = true
        try {
          const files = await Promise.all([...form.elements.files.files].map(async f => ({name:f.name,content:await f.text()})))
          const response = await post('/api/skills/upload',{...target(scope),folder:item ? null : folderOf(form) || null,skill:item?.id || null,files})
          const {uploaded} = await response.json()
          dialog.close()
          refresh(uploaded[0].id,scope,item ? uploaded[0].file : null,'Uploaded')
        } catch (error) {
          state.busy = form.inert = false
          dialog.querySelector('[role=alert]').textContent = error.message
        }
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
  return {render, canLeave, leave() { visit?.dialog?.close(); visit = null }}
})()
