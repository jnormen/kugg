'use strict'

// Built-ins are per-board entry points. External triggers are named workspace resources.
// Keep their identities separate even when someone calls a custom trigger "dashboard".
const FactoryTriggers = (() => {
  const {post,dialog,ref,options,providerName,badge,connectionName,test,bindViews,autoName} = FactoryConnections
  const builtIns = [
    {source:'dashboard', name:'Dashboard', icon:'board', description:'Start a job with New job in the menu, on Jobs or on a board.'},
    {source:'mcp', name:'CLI / MCP', icon:'bot', description:'Start a job with kugg run or create_card from an MCP client.'}
  ]

  function create(catalog, refresh, column) {
    const {d,find,run} = dialog('Add trigger', `
      <p class="ag-caption">What should start a job?</p>
      <div class="cx-types">
        <button type="button" data-issue-trigger><strong>When an issue matches</strong>
          <small>Jira Cloud or Azure DevOps</small></button>
        <button type="button" disabled><strong>When a webhook is received</strong><small>Planned</small></button>
        <button type="button" disabled><strong>On a schedule</strong><small>Planned</small></button>
      </div>`, null, 'triggerOverview')
    const choose = find('[data-issue-trigger]')
    choose.onclick = () => {
      if (!catalog.connections.length) {
        find('.ag-caption').textContent = 'This trigger needs a project. Set up a connection to continue here.'
        choose.innerHTML = '<strong>Set up a connection ' + actionIcon('right') + '</strong><small>Jira Cloud or Azure DevOps</small>'
        choose.onclick = () => FactoryConnections.edit(null, id => run(choose, async () => {
          // Keep the new project available if the user cancels the next dialog and starts again.
          catalog.connections = (await post('list')).connections
          if (!d.open) return
          d.close()
          editTrigger(catalog,null,refresh,{column,connectionId:id})
        }))
        return
      }
      d.close()
      editTrigger(catalog,null,refresh,{column})
    }
  }

  function editTrigger(catalog, item, refresh, {code = false,column,connectionId} = {}) {
    const initial = item?.definition
    const projects = catalog.connections.map(({definition:i}) => [i.id,connectionName(i)])
    const {d,find,run} = dialog(item ? 'Edit trigger' : 'When an issue matches', `
      <div class="seg"><button type="button" data-mode="form" aria-pressed="true">Form</button>
        <button type="button" data-mode="yaml" aria-pressed="false">YAML</button></div>
      <p class="ag-caption">While Kugg runs, it checks for matches at this interval. Each match becomes a job that waits for you to start it. This needs a signed-in connection and a published column.</p>
      <section data-fields>
        <div class="skill-row">
          <label>Trigger name<input data-name placeholder="POS bugs"></label>
          <label>Trigger ID<input data-id placeholder="pos-bugs" ${item ? 'readonly' : ''}></label>
        </div>
        <label>Connection<select data-connection>${options([['','Select a project'],...projects])}</select></label>
        <div class="skill-row">
          <label>Check every<input data-interval placeholder="5m or 1h"><small>Use m for minutes or h for hours.</small></label>
          <label>Issue or work item type<input data-issue-type placeholder="Any"></label>
        </div>
        <div class="skill-row">
          <label>Status or state<input data-state placeholder="Any"></label>
          <label>Label or tag<input data-label placeholder="Any"></label>
        </div>
        <small data-tag-note hidden>Azure tag previews use a contains filter. Check for similar tags.</small>
      </section>
      <label data-code hidden>Trigger YAML<textarea spellcheck="false" rows="13"></textarea></label>
      ${item ? `<code class="lib-path">${esc(item.path)}</code>` : ''}
      ${catalog.canTest ? '<button type="button" class="btn" data-preview>Preview matches</button>' : '<p>Preview on a local Kugg server.</p>'}
      <p class="ag-caption">Save in ${esc(catalog.workspace)}. ${item ? 'Changes apply to linked columns immediately.' : column ? 'Link to the draft of ' + esc(column.name) + '. Discarding the draft keeps the trigger.' : 'Link it later from a board column.'} Keep credentials out of these fields and YAML.</p>`,
      column ? 'Save and link to draft' : 'Save trigger', 'triggerOverview')
    const name = find('[data-name]'), id = find('[data-id]'), yaml = find('textarea')
    const connection = find('[data-connection]')
    connection.onchange = () => {
      const project = catalog.connections.find(i => i.definition.id === connection.value)
      find('[data-tag-note]').hidden = project?.definition.spec.provider !== 'azure-devops'
    }
    autoName(name,id,!item)
    function fill(value) {
      const spec = value.spec
      if (item && value.id !== initial.id) throw Error('The trigger ID cannot change.')
      if (spec.connection && !projects.some(([key]) => key === spec.connection)) throw Error('Select a workspace connection.')
      name.value = spec.name
      id.value = value.id
      connection.value = spec.connection
      connection.onchange()
      find('[data-interval]').value = spec.interval
      find('[data-state]').value = spec.filter?.status || ''
      find('[data-label]').value = spec.filter?.label || ''
      find('[data-issue-type]').value = spec.filter?.issueType || ''
    }
    fill(initial || {id:'',spec:{name:'',interval:'5m',connection:connectionId || (projects.length === 1 ? projects[0][0] : '')}})
    function body() {
      const current = item ? ref(item) : {}
      if (find('[data-fields]').hidden) return {...current,yaml:yaml.value}
      const field = key => find('[data-' + key + ']').value.trim() || null
      const filter = {status:field('state'),label:field('label'),issueType:field('issue-type')}
      const spec = {event:'issue-matched',name:name.value.trim(),connection:connection.value,interval:find('[data-interval]').value.trim(),
        filter:Object.values(filter).some(Boolean) ? filter : null}
      return {...current,resource:{kind:'Trigger',id:id.value.trim(),spec}}
    }
    bindViews({d,find,run},'trigger-format',body,fill)
    if (code) find('[data-mode=yaml]').click()
    if (catalog.canTest) find('[data-preview]').onclick = e => run(e.currentTarget, async () => {
      const {rule} = await post('trigger-check',body())
      const project = catalog.connections.find(i => i.definition.id === rule.connection)
      if (!project) throw Error('Project changed. Reload before continuing.')
      if (d.open) test(project,rule)
    })
    d.save = async signal => {
      const saved = await post('trigger-save',body(),signal)
      d.close()
      await refresh(saved.id)
    }
  }

  // Opening a link may select a draft field. Only a deliberate checkbox change edits it.
  function chooseReceiver(trigger) {
    const boards = editableBoards()
    const {d,find,run} = dialog('Link ' + trigger.spec.name, `
      <label>Board<select data-board-choice>${options(boards.map(b => [b.id,b.workspaceName]))}</select></label>
      <label>Receiving column<select data-column-choice></select></label>
      <p class="ag-caption">Check the highlighted trigger in the draft, then publish the board. Kugg starts checking for matches when it is published.</p>`,
      'Show in draft', 'triggerOverview')
    const board = find('[data-board-choice]'), column = find('[data-column-choice]'), submit = find('[type=submit]')
    board.onchange = () => run(board, async () => {
      submit.disabled = true
      column.replaceChildren()
      const target = boards.find(b => b.id === board.value)
      if (!target) throw Error('Create a board with a step first.')
      const response = await fetch('/api/board-editor?' + new URLSearchParams({id:target.id}), {cache:'no-store'})
      if (!response.ok) throw Error('Could not read the draft. Check this board in Settings.')
      const {state} = await response.json()
      const choices = state.model?.columns.filter(c => c.steps.length && !c.states.length && c.name) || []
      if (!choices.length) throw Error('Add a step to a named column on this board first.')
      column.replaceChildren(...choices.map(c => new Option(c.name,c.name)))
      submit.disabled = false
    })
    d.save = () => {
      const target = boards.find(b => b.id === board.value)
      if (!target || !column.value) return
      d.close()
      location.hash = '#view-editor?' + new URLSearchParams({board:target.workspaceId,column:column.value,trigger:trigger.id})
    }
    board.onchange()
  }

  const lastCheck = check => !check ? 'Not yet'
    : new Date(check.at).toLocaleTimeString([], {hour:'2-digit',minute:'2-digit'}) + ' · ' + (check.error || (check.matches === 1 ? '1 match' : check.matches + ' matches'))

  function draw({main, controls, catalog, selected, rows, refresh, error, select}) {
    const items = [...builtIns,...catalog.triggers]
    selected ||= builtIns[0]
    const usedBy = id => catalog.usages.filter(row => row.triggerId === id)
    const project = t => catalog.connections.find(i => i.definition.id === t.spec.connection)
    const state = id => {
      if (!usedBy(id).some(row => !row.draft)) return usedBy(id).length ? 'Draft link' : 'Unlinked'
      const t = catalog.triggers.find(i => i.definition.id === id).definition
      return project(t).signedIn ? 'Checks every ' + t.spec.interval : 'Sign-in needed'
    }
    controls.innerHTML = handbookHelp('triggerOverview') +
      `<button type="button" class="btn primary" data-add-trigger>${buttonLabel('plus','Add trigger')}</button>`
    controls.querySelector('[data-add-trigger]').onclick = () => create(catalog,refresh)
    main.innerHTML = `<div class="cx-layout"><div class="cx-list">
      ${items.map((item,i) => {
        const t = item.definition
        const title = t ? t.spec.name : item.name
        const subtitle = t ? providerName(project(t).definition.spec.provider) + ' · ' + state(t.id) : 'Manual · Built-in'
        const image = t ? badge(project(t).definition.spec.provider) : `<span class="cx-badge">${triggerIcon(item.source)}</span>`
        return `<button data-index="${i}" aria-pressed="${selected === item}">${image}
          <span><strong>${esc(title)}</strong><small>${esc(subtitle)}</small></span></button>`
      }).join('')}</div><section class="cx-panel"></section></div>`
    for (const button of main.querySelectorAll('[data-index]')) button.onclick = () => select(items[button.dataset.index])
    const panel = main.querySelector('.cx-panel'), find = css => panel.querySelector(css)
    if (selected.source) {
      const usages = catalog.usages.filter(u => u.source === selected.source)
      panel.innerHTML = `<small>Manual · Built-in</small><h2>${selected.name}</h2>
        <p>${selected.description}</p>
        <p class="ag-caption">Each board can receive this source in one column. Select it in the column’s Triggers list and publish the board.</p>
        <h3>Used by</h3>${rows(usages) || '<p class="ag-caption">No column linked.</p>'}
        <a class="cx-link" href="#view-editor">Open board editor ${actionIcon('right')}</a>`
      return
    }
    const {id,spec} = selected.definition, connection = project(selected.definition)
    const linked = usedBy(id)
    const published = linked.find(row=>!row.draft)
    const method = connection.definition.spec.provider==='azure-devops' ? 'pat' : 'bearer'
    const fields = [['Connection',connectionName(connection.definition)],['Check every',spec.interval],['Last check',lastCheck(catalog.checks?.[id])],
      ['Issue or work item type',spec.filter?.issueType || 'Any'],['Status or state',spec.filter?.status || 'Any'],
      ['Label or tag',spec.filter?.label || 'Any']]
    panel.innerHTML = `<small>${esc(providerName(connection.definition.spec.provider))} · ${state(id)}</small>
        <h2>${esc(spec.name)}</h2>
        <p class="ag-caption">${!published ? 'Link the trigger to a column and publish the board to start checking.'
          : connection.signedIn ? 'Kugg checks for matches while it runs. Each match becomes a job that waits for you to start it.'
          : 'Kugg cannot check for matches yet. <a class="cx-link" href="#view-connections">Sign in to the connection ' + actionIcon('right') + '</a>'}</p>
        ${published && catalog.canTest ? `<details><summary>Receive from a local terminal</summary>
          <p>Pipe a ${method==='pat'?'personal access token':'bearer token'} on standard input. This command only previews matching IDs.</p>
          <code class="lib-path" data-receive>kugg receive ${esc(activeWorkspace)} ${esc(published.board)} --trigger ${esc(id)} --method ${method}</code>
          <p>Append <code>--accept</code> to queue matches once for manual takeover. Use your own scheduler to repeat.</p></details>` : ''}

        <div class="ag-actions">
          ${catalog.canTest ? '<button class="btn primary" data-preview>Preview matches</button>' : '<small>Preview on a local Kugg server.</small>'}
          <button class="btn" data-edit>Edit</button><button class="btn" data-yaml>YAML</button>
          <button class="btn danger" data-delete-trigger>${buttonLabel('trash','Delete')}</button>
        </div>
        <dl class="cx-facts">${fields.map(([label,value]) => `<dt>${label}</dt><dd>${esc(value)}</dd>`).join('')}</dl>
        <h3>Used by</h3>${rows(linked) || '<p class="ag-caption">No column linked.</p><button class="btn" data-link-column>Link to column</button>'}
        <h3>Workspace file</h3><small>ID · ${esc(id)}</small><code class="lib-path">${esc(selected.path)}</code>
    `
    if (!linked.length) find('[data-link-column]').onclick = () => chooseReceiver(selected.definition)
    if (catalog.canTest) find('[data-preview]').onclick = () => test(connection,{connection:spec.connection,...spec.filter},true)
    find('[data-edit]').onclick = () => editTrigger(catalog,selected,refresh)
    find('[data-yaml]').onclick = () => editTrigger(catalog,selected,refresh,{code:true})
    find('[data-delete-trigger]').onclick = e => once(e.currentTarget, async () => {
      if (!await confirmAction({title:'Delete ' + spec.name + '?',icon:'trash',action:'Delete trigger',
        run:() => post('trigger-delete',{...ref(selected),name:spec.name}),
        html:`<p>Delete this trigger from ${esc(catalog.workspace)}. Its connection and external items stay unchanged. Remove all links from published boards and drafts first.</p>`})) return
      try { await refresh() } catch (e) { error(e) }
    })
  }

  // Reuse a single request while the inspector redraws. Leaving the editor or opening
  // a different board starts fresh. Publish always checks the latest workspace files.
  const catalogs = new WeakMap()
  async function boardCatalog(root, model, reload) {
    let cached = catalogs.get(root)
    if (reload || cached?.model !== model) {
      cached = {model, request:post('list')}
      catalogs.set(root,cached)
    }
    try { return await cached.request }
    catch (error) {
      if (catalogs.get(root) === cached) catalogs.delete(root)
      throw error
    }
  }

  // A column edits links in the local draft. Publishing rechecks ownership under the workspace lock.
  async function mount(host, column, requested) {
    if (!host) return
    const list = host.querySelector('[data-sources]'), add = host.querySelector('[data-new-trigger]')
    const info = host.querySelector('[role=alert]')
    const current = () => host.isConnected && editor.model?.columns.includes(column)
    let catalog
    const entries = () => {
      const known = (catalog?.triggers || []).map(({definition:t}) => ({
        source:'trigger',id:t.id,name:t.spec.name,managed:true,hint:t.spec.connection + ' · Every ' + t.spec.interval
      }))
      // A broken link must still be removable when the definition is missing.
      for (const t of column.triggers)
        if (t.source === 'trigger' && !known.some(entry => entry.id === t.settings))
          known.push({source:'trigger',id:t.settings,name:t.settings,hint:catalog ? 'Missing trigger' : 'Workspace trigger'})
      return [...builtIns,...known]
    }
    const matches = (entry,t) => entry.source === t.source && (entry.source !== 'trigger' || entry.id === t.settings)
    const ownerOf = entry => {
      const linked = c => c.triggers?.some(t => matches(entry,t))
      return linked(column) ? column : editor.model.columns.find(linked)
    }
    function paint() {
      const choices = entries()
      list.innerHTML = choices.map((entry,i) => {
        const owner = ownerOf(entry)
        const other = entry.id && catalog?.usages.find(u => u.triggerId === entry.id && !u.draft && activeWorkspace + '/' + u.board !== editor.board)
        const hint = other ? 'Linked to ' + other.name + ' → ' + other.column
          : owner && owner !== column ? 'Move from ' + owner.name : entry.hint || 'Built-in'
        return `<div class="cx-choice"><label>
          <input type="checkbox" data-choice="${i}" aria-label="${esc(entry.name)}" ${owner === column ? 'checked' : ''} ${other && owner !== column ? 'disabled' : ''}>
          <span>${esc(entry.name)}<small>${esc(hint)}</small></span></label>
          ${entry.managed ? `<a href="${esc(FactoryConnections.triggerLink(entry.id))}" aria-label="Manage ${esc(entry.name)}">Manage</a>` : ''}
        </div>`
      }).join('')
      for (const box of list.querySelectorAll('input')) box.onchange = async () => {
        const entry = choices[box.dataset.choice], checked = box.checked
        const owner = ownerOf(entry)
        if (owner) {
          box.checked = !checked
          const ok = await confirmAction({title:(checked ? 'Move ' : 'Remove ') + entry.name + '?',
            icon:checked ? 'save' : 'trash',tone:checked ? 'primary' : 'danger',action:checked ? 'Move trigger' : 'Remove trigger',
            html:`<p>${checked ? 'Move from ' + esc(owner.name) + ' to ' + esc(column.name) : 'Remove this link from ' + esc(column.name)} in the draft. Publish to apply the change. The trigger and existing jobs stay unchanged.</p>`})
          if (!ok || !current()) return
          owner.triggers = owner.triggers.filter(t => !matches(entry,t))
        }
        if (checked) column.triggers.push({source:entry.source,settings:entry.id || null})
        changed()
        paint()
        list.querySelectorAll('input')[box.dataset.choice]?.focus({preventScroll:true})
      }
    }
    async function load(reload = false) {
      try {
        const result = await boardCatalog($('be-root'),editor.model,reload)
        if (!current()) return
        catalog = result
        paint()
        add.disabled = false
        if (requested) {
          const index = entries().findIndex(entry => entry.id === requested)
          const box = list.querySelector('[data-choice="' + index + '"]')
          if (box) {
            box.closest('.cx-choice').classList.add('cx-targeted')
            box.focus({preventScroll:true})
            box.scrollIntoView({block:'center'})
          } else info.textContent = 'This trigger is no longer available. Check Triggers.'
          requested = ''
        }
      } catch (e) { info.textContent = e.message }
    }
    add.onclick = () => create(catalog, async id => {
      if (!current()) return
      column.triggers.push({source:'trigger',settings:id})
      changed()
      await load(true)
    },column)
    paint()
    if (!DEMO_MODE) await load()
  }

  return {draw, mount, builtIns}
})()
