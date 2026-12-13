'use strict'

// Workspace definitions and draft rules are portable. Authentication is a separate, one-shot operation.
const FactoryConnections = (() => {
  const providers = [['jira','Jira Cloud'],['azure-devops','Azure DevOps']]
  const providerName = key => providers.find(([id]) => id === key)?.[1] || triggerLabel(key)
  const badge = key => `<span class="cx-badge" aria-hidden="true">${key === 'jira' ? 'J' : key === 'azure-devops' ? 'Az' : icon('trigger')}</span>`
  const destination = spec => spec.cloudId ? 'api.atlassian.com · ' + spec.cloudId : 'dev.azure.com/' + spec.organization
  const ref = item => ({id:item.definition.id, revision:item.revision})
  const options = (values, selected) => values.map(([key,label]) =>
    `<option value="${esc(key)}" ${key === selected ? 'selected' : ''}>${esc(label)}</option>`).join('')
  async function post(action, body = {}, signal) {
    const response = await fetch('/api/connections/' + action, {method:'POST', cache:'no-store', signal,
      headers:{'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'},
      body:JSON.stringify({workspace:activeWorkspace, ...body})})
    if (!response.ok) throw Error(await response.text() || 'Could not complete the request.')
    return response.json()
  }
  function dialog(title, html, label, topic) {
    const d = document.createElement('dialog')
    d.className = 'skill-editor ag-dialog cx-dialog'
    d.setAttribute('aria-label', title)
    d.innerHTML = `<form autocomplete="off">${dialogHeading(title, topic)}${html}
      <p class="ag-error" role="alert"></p>
      <footer><button class="btn primary" type="submit">${esc(label)}</button>
        <button class="btn" type="button" data-cancel>Cancel</button></footer></form>`
    const find = css => d.querySelector(css)
    const controller = new AbortController()
    d.onclose = () => { controller.abort(); d.remove() }
    find('[data-cancel]').onclick = () => d.close()
    const run = (button, work) => once(button, async () => {
      find('[role=alert]').textContent = ''
      try { await work() } catch (error) { find('[role=alert]').textContent = error.message }
    })
    find('form').onsubmit = e => {
      e.preventDefault()
      run(find('[type=submit]'), () => d.save(controller.signal))
    }
    document.body.append(d)
    d.showModal()
    return {d, find, run}
  }

  function test(item, rule) {
    const spec = item.definition.spec, jira = spec.provider === 'jira'
    const methods = jira ? [['service-account','OAuth 2.0 · Service account'],['bearer','OAuth access token']]
      : [['pat','Personal access token (PAT)'],['bearer','Microsoft Entra access token']]
    const {d,find} = dialog(rule ? 'Preview matching items' : 'Test access', `
      <strong>${esc(item.definition.spec.name)} · ${esc(providerName(spec.provider))} · ${esc(spec.project)}</strong>
      <p class="ag-caption">${esc(destination(spec))}</p>
      <p class="ag-notice">Read up to 10 IDs${rule ? ' with the selected filters' : ''}. No cards will be created. Kugg uses your credential for this request only and does not save it.</p>
      <label>Authentication<select data-method>${options(methods)}</select></label>
      <label data-client>Client ID<input autocomplete="off"></label>
      <label><span data-secret-label></span><input data-secret type="password" autocomplete="new-password" required></label>
      <p class="ag-caption">${jira ? 'Use read:jira-work. Service credentials are exchanged at auth.atlassian.com. Personal Jira API tokens are not supported.' : 'Use a short-lived token scoped to this organization with Work Items (Read).'}</p>
      <div role="status" class="cx-result"></div>`, rule ? 'Preview' : 'Test access', 'access')
    const method = find('[data-method]'), client = find('[data-client] input'), secret = find('[data-secret]')
    method.onchange = () => {
      const service = method.value === 'service-account'
      find('[data-client]').hidden = !service
      client.required = service
      secret.value = client.value = ''
      find('[data-secret-label]').textContent = service ? 'Client secret' : method.value === 'pat' ? 'Personal access token' : 'Access token'
      find('[role=status]').textContent = ''
    }
    method.onchange()
    d.save = async signal => {
      const result = find('[role=status]')
      result.textContent = ''
      const pending = post('test', {...ref(item), rule, method:method.value, clientId:client.value.trim(), secret:secret.value}, signal)
      secret.value = ''
      const {matches} = await pending
      result.textContent = matches.length ? 'Read succeeded · ' + matches.join(' · ') : 'Read succeeded. No visible items match.'
      find('[data-cancel]').textContent = 'Close'
    }
  }

  // Extract only the workspace coordinates. Never forward a pasted query, fragment or work item URL.
  function projectLink(input, jira) {
    let url
    try { url = new URL(input.includes('://') ? input : 'https://' + input) }
    catch { throw Error('Enter a valid project URL.') }
    if (url.protocol !== 'https:' || url.username || url.password || url.port)
      throw Error('Use an HTTPS link without credentials or a custom port.')
    const site = url.hostname
    if (jira) {
      if (!/^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.atlassian\.net$/.test(site))
        throw Error('Use your atlassian.net site or enter the Cloud ID manually. Jira Data Center is not supported.')
      const key = url.pathname.match(/\/(?:projects?|browse)\/([A-Z][A-Z0-9_]*)(?:-\d+)?(?:\/|$)/i)?.[1]
      return {site, project:key?.toUpperCase() || '', company:site.split('.')[0]}
    }
    const parts = url.pathname.split('/').slice(1)
    const company = site === 'dev.azure.com' ? parts.shift() : site.match(/^([a-z0-9-]+)\.visualstudio\.com$/)?.[1]
    if (!company || !/^[a-z0-9][a-z0-9-]{0,49}$/i.test(company))
      throw Error('Use a project URL from dev.azure.com or visualstudio.com.')
    if (site !== 'dev.azure.com' && parts[0]?.toLowerCase() === 'defaultcollection') parts.shift()
    const project = parts[0] && !parts[0].startsWith('_') ? decodeURIComponent(parts[0]) : ''
    return {company, project}
  }

  function edit(item, refresh, initialProvider = 'jira') {
    const {d,find,run} = dialog(item ? 'Edit connection' : 'Add connection', `
      <div class="seg"><button type="button" data-mode="form" aria-pressed="true">Form</button>
        <button type="button" data-mode="yaml" aria-pressed="false">YAML</button></div>
      <p class="ag-caption">These settings are saved in the workspace. Keep all credentials out of these fields and YAML. Use Test access after saving.</p>
      <section data-fields>
        <label>Provider<select data-provider ${item ? 'disabled' : ''}>${options(providers)}</select></label>
        <label>Site or project link (optional)
          <span class="cx-link-field"><input data-project-link autocomplete="off" spellcheck="false"><button type="button" class="btn" data-use-link>Use link</button></span>
          <small data-link-hint></small></label>
        <div class="skill-row"><label>Connection name<input data-name placeholder="Store Development"></label>
        <label>Connection ID<input data-id placeholder="store" ${item ? 'readonly' : ''}></label></div>
        <label data-jira>Cloud ID<input data-cloud placeholder="xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx">
          <small>Open /_edge/tenant_info on your Jira Cloud site and copy cloudId.</small></label>
        <label data-azure>Organization<input data-org placeholder="Organization name only"></label>
        <label><span data-project-label></span><input data-project></label>
      </section>
      <label hidden data-code>Connection YAML<textarea spellcheck="false" rows="11"></textarea></label>
      ${item ? `<code class="lib-path">${esc(item.path)}</code>` : ''}`, 'Save connection', 'connections')
    const provider = find('[data-provider]'), name = find('[data-name]'), id = find('[data-id]'), yaml = find('textarea')
    const project = find('[data-project]'), cloud = find('[data-cloud]'), org = find('[data-org]')
    const link = find('[data-project-link]'), use = find('[data-use-link]')
    let autoId = !item
    name.oninput = () => { if (autoId) id.value = name.value.toLowerCase().replace(/[^a-z0-9]+/g,'-').replace(/^-|-$/g,'').slice(0,63) }
    id.oninput = () => { autoId = false }
    provider.onchange = () => {
      const jira = provider.value === 'jira'
      link.value = ''
      link.placeholder = jira ? 'https://example.atlassian.net/browse/SD-42' : 'https://dev.azure.com/example/Store'
      find('[data-link-hint]').textContent = jira
        ? 'Use link looks up the Cloud ID on your Jira site without credentials. A project or issue link can also fill the project key.'
        : 'Use link fills in the organization and project locally.'
      find('[data-jira]').hidden = !jira
      find('[data-azure]').hidden = jira
      find('[data-project-label]').textContent = jira ? 'Project key' : 'Project name'
      project.placeholder = jira ? 'SD' : 'Store Development'
    }
    use.onclick = () => run(use, async () => {
      const jira = provider.value === 'jira'
      if (!link.value.trim()) throw Error('Paste a link first, or enter the details below.')
      const {site,company,project:key} = projectLink(link.value.trim(), jira)
      const pasted = link.value
      const result = jira ? await post('lookup', {site}) : null
      if (!d.open || link.value !== pasted || jira !== (provider.value === 'jira')) return
      if (jira) cloud.value = result.cloudId
      else org.value = company
      project.value = key
      if (!name.value.trim()) {
        name.value = [company,key].filter(Boolean).join(' · ')
        name.oninput()
      }
      link.value = ''
      find('[data-link-hint]').textContent = 'Filled from ' + (site || 'dev.azure.com/' + company) + '. Check the details below.'
      if (!key) project.focus()
    })
    function fill(value) {
      id.value = value.id
      name.value = value.spec.name
      provider.value = value.spec.provider
      project.value = value.spec.project
      cloud.value = value.spec.cloudId || ''
      org.value = value.spec.organization || ''
      provider.onchange()
    }
    fill(item?.definition || {id:'',spec:{name:'',provider:initialProvider,project:''}})
    function body(saving = false) {
      if (saving && link.value.trim()) throw Error('Choose Use link or clear the link in Form before saving.')
      if (find('[data-fields]').hidden) return {yaml:yaml.value}
      const spec = {name:name.value.trim(), provider:provider.value, project:project.value.trim()}
      if (spec.provider === 'jira') spec.cloudId = cloud.value.trim()
      else spec.organization = org.value.trim()
      return {definition:{kind:'Connection',id:id.value.trim(),spec}}
    }
    let displayedYaml
    for (const button of d.querySelectorAll('[data-mode]')) button.onclick = () => run(button, async () => {
      if (button.getAttribute('aria-pressed') === 'true') return
      const code = button.dataset.mode === 'yaml'
      if (code) {
        yaml.value = (await post('format',body())).yaml
        displayedYaml = yaml.value
      } else if (yaml.value !== displayedYaml) {
        const {definition} = await post('format',body())
        const pendingLink = definition.spec.provider === provider.value ? link.value : ''
        if (definition.id !== id.value) autoId = false
        fill(definition)
        link.value = pendingLink
      }
      find('[data-fields]').hidden = code
      find('[data-code]').hidden = !code
      for (const mode of d.querySelectorAll('[data-mode]')) mode.setAttribute('aria-pressed',String(mode === button))
    })
    d.save = async () => {
      const {id} = await post('save',{...(item ? ref(item) : {}), ...body(true)})
      d.close()
      await refresh(id)
    }
  }
  const sourceName = key => ({dashboard:'Dashboard',mcp:'Agent CLI (MCP)'})[key] || providerName(key)
  const editorLink = (board,column) => '#view-editor?' + new URLSearchParams({board,column})
  // Only a click in this page can request a dialog. Following a URL just opens the column.
  function openColumn(board, column, open) {
    editor.triggerAction = {id:activeWorkspace + '/' + board, column, open}
    location.hash = editorLink(board,column)
  }

  function addTrigger(catalog, filter) {
    const boards = catalog.destinations.filter(b => b.columns.length)
    const {d,find} = dialog('Add trigger', `
      <label>Board<select data-board>${options(boards.map(b => [b.board,b.name]),filter)}</select></label>
      <label>Entry column<select data-column></select></label>
      <label>Source<select data-source required></select></label>
      <p class="ag-caption" data-hint></p>
      <p class="ag-caption">Review the rule in the board editor. Publish the draft to apply your changes.</p>
      <a href="#view-connections">Manage connections →</a>`, 'Continue in editor', 'triggerOverview')
    const board = find('[data-board]'), column = find('[data-column]'), source = find('[data-source]')
    find('a[href="#view-connections"]').onclick = () => d.close()
    const sources = () => {
      const current = catalog.triggers.filter(t => t.board === board.value && !t.removed)
      const choices = catalog.connections.map(({definition:i}) =>
        ['connection/' + i.id, providerName(i.spec.provider) + ' · ' + i.spec.name + ' / ' + i.spec.project])
      for (const [key] of triggerSources) {
        const owner = current.find(t => t.source === key)
        if (owner?.column !== column.value)
          choices.push([key,sourceName(key) + (owner ? ' · Move from ' + owner.column : '')])
      }
      source.innerHTML = options([['','Choose a source'],...choices])
      find('[type=submit]').disabled = !choices.length
      find('[data-hint]').textContent = !choices.length ? 'Both built-in sources already enter here. Add a connection to preview external items.'
        : 'Each built-in source enters one column per board. Jira and Azure DevOps are preview only.'
    }
    board.onchange = () => {
      column.innerHTML = options(boards.find(b => b.board === board.value).columns.map(c => [c,c]))
      sources()
    }
    column.onchange = sources
    board.onchange()
    d.save = () => {
      const key = source.value
      d.close()
      openColumn(board.value, column.value, target => {
        if (key.startsWith('connection/')) configure(target,null,key.slice('connection/'.length))
        else addBuiltIn(target,key)
      })
    }
  }

  async function addBuiltIn(column, source) {
    const owner = editor.model.columns.find(c => c.triggers.some(t => t.source === source))
    if (owner === column) return
    const effect = owner ? 'Move it from ' + owner.name + ' to ' + column.name : 'Add it to ' + column.name
    if (!await confirmAction({title:(owner ? 'Move ' : 'Add ') + sourceName(source) + '?', icon:'save', tone:'primary',
      yes:owner ? 'Move in draft' : 'Add to draft', no:'Cancel',
      html:`<p>${esc(effect)} on ${esc(editor.model.name)}. Only new cards after publication are affected.</p>`})) return
    if (monitorView !== 'editor' || !editor.model.columns.includes(column)) return
    addTriggerSource(column,source)
  }

  async function removeTrigger(column, row) {
    // Match the current draft by value. A list index can point to another rule after an edit.
    try {
      for (const trigger of column.triggers.filter(t => t.source === row.source)) {
        if (row.rule && JSON.stringify((await post('decode',{trigger})).rule) !== JSON.stringify(row.rule)) continue
        if (monitorView !== 'editor' || !editor.model.columns.includes(column)) return
        const details = [row.rule?.connection,row.rule?.status,row.rule?.label,row.rule?.repository].filter(Boolean).join(' · ')
        if (!await confirmAction({title:'Remove ' + sourceName(row.source) + '?',icon:'trash',yes:'Remove trigger',no:'Cancel',
          html:`<p>${esc(row.name)} → ${esc(row.column)}</p><p>${esc(details)}</p>
            <p>Remove this trigger from the draft. Publish to apply the change. Existing cards, connections and external items stay unchanged.</p>`})) return
        if (monitorView !== 'editor' || !editor.model.columns.includes(column) || !column.triggers.includes(trigger)) return
        column.triggers.splice(column.triggers.indexOf(trigger),1)
        changed({inspector:true})
        return
      }
      throw Error('This rule has changed. Check the current column before removing a trigger.')
    } catch (e) {
      if ($('be-check')) $('be-check').innerHTML = `<p class="be-alert" role="alert">${esc(e.message)}</p>`
    }
  }

  function render(view) {
    if ($('cx-view')) return
    const host = $('monitor-body')
    if (DEMO_MODE) return setHtml(host,'<p class="lane-empty">Open a workspace to configure ' + view + '.</p>')
    host.innerHTML = '<section id="cx-view">Reading ' + view + '…</section>'
    const root = $('cx-view')
    let catalog, selected
    const controls = $('monitor-controls')
    const find = css => root.querySelector(css)
    const error = e => { if (root.isConnected) find('[role=alert]').textContent = e.message }
    const add = provider => edit(null, refresh, provider)
    async function refresh(id) {
      try {
        // Include edits made just before navigating away from a column.
        if (pendingEdits()) {
          clearTimeout(editor.timer)
          await editor.saving
          if (editor.edits !== (editor.state?.savedEdits ?? 0)) await saveDraft()
          if (editor.error) throw Error(editor.error)
        }
        catalog = await post('list')
        if (!root.isConnected) return
        selected = catalog.connections.find(i => i.definition.id === id) || catalog.connections[0]
        draw()
      } catch (e) {
        root.innerHTML = '<p class="ag-error" role="alert"></p>'
        error(e)
      }
    }
    function rows(list) {
      return list.map((t,i) => {
        const linked = catalog.connections.find(item => item.definition.id === t.rule?.connection)
        const detail = t.rule ? [linked?.definition.spec.name || 'Missing connection',t.rule.status,t.rule.label,t.rule.repository].filter(Boolean).join(' · ') : ''
        const builtIn = triggerSources.some(([key]) => key === t.source)
        const mode = builtIn ? (t.draft ? 'Draft' : 'Active') : t.rule ? 'Preview only' : 'Reserved'
        const status = (t.draft && !builtIn ? 'Draft · ' : '') + mode + (t.removed ? ' · Removed in draft' : '')
        const remove = view === 'triggers' && !t.removed && (builtIn || t.rule)
        return `<div class="cx-entry">
          <a class="cx-row" href="${esc(editorLink(t.board,t.column))}">
            <span class="cx-source"><strong>${esc(sourceName(t.source))}</strong>${detail ? `<small>${esc(detail)}</small>` : ''}</span>
            <span class="cx-target">${esc(t.name)} → ${esc(t.column)}</span>
            <span class="cx-mode ${mode === 'Active' ? 'cx-active' : ''}">${status}</span>
          </a>
          ${remove ? `<button class="btn quiet" data-remove-trigger="${i}" aria-label="Remove ${esc(sourceName(t.source))} from ${esc(t.name)} · ${esc(t.column)}">${buttonLabel('trash','Remove')}</button>` : ''}
        </div>`
      }).join('') || '<p class="ag-caption">No linked triggers.</p>'
    }
    function drawTriggers(main) {
      const boards = catalog.destinations, available = boards.some(b => b.columns.length)
      controls.innerHTML = handbookHelp('triggerOverview') + (available
        ? `<button type="button" class="btn primary" data-add-trigger>${buttonLabel('plus','Add trigger')}</button>`
        : '<a class="btn" href="#view-editor">Open board editor →</a>')
      main.innerHTML = `<section class="cx-panel cx-triggers">
        <div class="cx-toolbar"><h2>Card sources</h2>
          <label ${boards.length < 2 ? 'hidden' : ''}>Board <select data-board-filter>${options([['','All boards'],...boards.map(b => [b.board,b.name])])}</select></label>
        </div>
        <p class="ag-caption">${available ? 'Select a source to edit its column. Jira and Azure DevOps only preview matches.' : 'Create a board with a column that has steps before adding a trigger.'}</p>
        <div data-rows></div></section>`
      const filter = find('[data-board-filter]')
      if (available) controls.querySelector('[data-add-trigger]').onclick = () => addTrigger(catalog,filter.value)
      filter.onchange = () => {
        const list = catalog.triggers.filter(t => !filter.value || filter.value === t.board)
        find('[data-rows]').innerHTML = rows(list)
        for (const button of root.querySelectorAll('[data-remove-trigger]')) button.onclick = () => {
          const t = list[button.dataset.removeTrigger]
          openColumn(t.board,t.column,column => removeTrigger(column,t))
        }
      }
      filter.onchange()
    }
    function draw() {
      const items = catalog.connections, triggers = catalog.triggers
      root.innerHTML = '<p role="alert" class="ag-error"></p><div data-content></div>'
      const main = find('[data-content]')
      if (view === 'triggers') return drawTriggers(main)
      controls.innerHTML = handbookHelp('connections') + '<button type="button" class="btn primary" data-cx-add>' + buttonLabel('plus','Add connection') + '</button>'
      controls.querySelector('button').onclick = () => add()
      if (!selected) {
        main.innerHTML = `<h2>Choose a project to read from</h2>
          <p class="ag-caption">Save a project, then preview its issues from a board column. Credentials stay out of workspace files.</p>
          <div class="cx-pair">${providers.map(([key,title]) => `<button type="button" class="cx-panel" data-provider="${key}">
          ${badge(key)}<strong>${title}</strong><small>${key === 'jira' ? 'Issues by status and label' : 'Work items by state and tag'}</small>
          <span>+ Add connection</span></button>`).join('')}</div>`
        for (const b of root.querySelectorAll('[data-provider]')) b.onclick = () => add(b.dataset.provider)
        return
      }
      const {id,spec} = selected.definition
      const used = triggers.filter(t => t.rule?.connection === id)
      main.innerHTML = `<div class="cx-layout"><div class="cx-list">${items.map(({definition:v},i) =>
        `<button data-index="${i}" aria-pressed="${v.id === id}">${badge(v.spec.provider)}
          <span><strong>${esc(v.spec.name)}</strong><small>${esc(providerName(v.spec.provider))} · ${esc(v.spec.project)}</small></span></button>`).join('')}</div>
        <section class="cx-panel">
          <small>${esc(providerName(spec.provider))} · Read only</small><h2>${esc(spec.name)}</h2>
          <p>${esc(spec.project)} · ${esc(destination(spec))}</p>
          <div class="ag-actions">
            ${catalog.canTest ? '<button class="btn primary" data-test>Test access</button>' : '<small>Test access on a local Kugg server.</small>'}
            <button class="btn" data-edit>Edit</button><button class="btn" data-yaml>YAML</button>
            <button class="btn quiet" data-disconnect>Disconnect</button>
          </div>
          <p class="ag-caption">ID · ${esc(id)}</p><code class="lib-path">${esc(selected.path)}</code>
          <h3>Used by</h3>${rows(used)}
          <a class="cx-link" href="#view-triggers">Manage triggers →</a>
        </section></div>`
      for (const button of root.querySelectorAll('[data-index]')) button.onclick = () => { selected = items[button.dataset.index]; draw() }
      if (catalog.canTest) find('[data-test]').onclick = () => test(selected)
      find('[data-edit]').onclick = () => edit(selected, refresh)
      find('[data-yaml]').onclick = () => {
        edit(selected, refresh)
        document.querySelector('.cx-dialog[open] [data-mode=yaml]').click()
      }
      find('[data-disconnect]').onclick = async () => {
        if (!await confirmAction({title:'Disconnect ' + spec.name + '?', icon:'trash', yes:'Disconnect', no:'Cancel',
          html:`<p>Remove the connection definition from ${esc(catalog.workspace)}. The provider, project and credentials stay unchanged. Remove any linked triggers first.</p>`})) return
        try { await post('disconnect',{...ref(selected),name:spec.name}); await refresh() } catch (e) { error(e) }
      }
    }
    refresh()
  }

  async function configure(column, original, preferred) {
    const {d,find,run} = dialog(original ? 'Edit external trigger' : 'Add external trigger', `
      <p class="ag-caption">${esc(editor.model.name)} → ${esc(column.name)} · Preview only. No polling or automatic starts.</p>
      <section data-rule-fields>Loading connections…</section>`, original ? 'Update trigger' : 'Add to draft', 'external')
    const submit = find('[type=submit]')
    submit.disabled = true
    try {
      const catalog = await post('list')
      const current = original && (await post('decode',{trigger:original})).rule
      if (original && !current) {
        find('[data-rule-fields]').textContent = 'This rule uses custom settings. Edit it in the board YAML to preserve its fields.'
        return
      }
      const items = catalog.connections.filter(i => !original || i.definition.spec.provider === original.source)
      if (!items.length) {
        find('[data-rule-fields]').innerHTML = '<p>Add a matching workspace connection before configuring a rule.</p><a class="cx-link" href="#view-connections">Open Connections →</a>'
        find('a[href="#view-connections"]').onclick = () => d.close()
        return
      }
      const repos = catalog.repositories.map(name => [name,name])
      if (current?.repository && !repos.some(([id]) => id === current.repository)) repos.push([current.repository,'Unavailable · ' + current.repository])
      find('[data-rule-fields]').innerHTML = `<label>Connection<select data-connection>${options([['','Select a project'],...items.map(({definition:i}) =>
        [i.id,providerName(i.spec.provider) + ' · ' + i.spec.name + ' / ' + i.spec.project])], current?.connection || preferred || (items.length === 1 ? items[0].definition.id : ''))}</select></label>
        <div class="skill-row"><label>Status or state<input data-state value="${esc(current?.status || '')}" placeholder="Any"></label>
          <label>Label or tag<input data-label value="${esc(current?.label || '')}" placeholder="Any"></label></div>
        ${editor.model.repository === 'none' ? '<p>No repository required.</p>' : `<label>Target repository<select data-repo>${options([['','Ask before starting'],...repos],current?.repository)}</select></label>`}
        <p class="ag-caption">Leave filters empty to match the project. Classification follows the board’s steps.</p>
        ${catalog.canTest ? '<button type="button" class="btn" data-preview>Preview matches</button>' : '<p>Preview on a local Kugg server.</p>'}`
      const read = () => {
        const connection = find('[data-connection]').value
        const item = items.find(i => i.definition.id === connection)
        if (!item) throw Error('Choose a project.')
        const rule = {connection,status:find('[data-state]').value.trim() || null,label:find('[data-label]').value.trim() || null,
          repository:find('[data-repo]')?.value || null}
        return {item,rule}
      }
      if (catalog.canTest) find('[data-preview]').onclick = e => run(e.currentTarget, () => {
        const {item,rule} = read()
        test(item, rule)
      })
      d.save = async signal => {
        const {item,rule} = read()
        const trigger = await post('encode',{...ref(item),rule},signal)
        if (!d.open || !editor.model.columns.includes(column)) return
        if (editor.model.columns.some(c => c.triggers?.some(t => t !== original && t.source === trigger.source && t.settings === trigger.settings)))
          throw Error('This rule already exists on the board.')
        if (original) Object.assign(original,trigger)
        else column.triggers.push(trigger)
        d.close()
        changed({inspector:true})
      }
      submit.disabled = false
    } catch (e) { find('[data-rule-fields]').textContent = e.message }
  }
  return {render, configure}
})()
