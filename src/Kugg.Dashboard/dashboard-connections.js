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
  const editorLink = (board,column) => '#view-editor?' + new URLSearchParams({board,column})
  const triggerLink = id => '#view-triggers?' + new URLSearchParams({id})
  const connectionName = i => providerName(i.spec.provider) + ' · ' + i.spec.name + ' / ' + i.spec.project
  const filterSummary = filter => [filter?.issueType,filter?.status,filter?.label].filter(Boolean).join(' · ') || 'All project items'

  function editTrigger(catalog, item, refresh, code = false) {
    const initial = item?.definition
    const projects = catalog.connections.map(({definition:i}) => [i.id,connectionName(i)])
    const repos = catalog.repositories.map(name => [name,name])
    if (initial?.spec.repository && !catalog.repositories.includes(initial.spec.repository))
      repos.push([initial.spec.repository,'Unavailable · ' + initial.spec.repository])
    const {d,find,run} = dialog(item ? 'Edit trigger' : 'Add trigger', `
      <div class="seg"><button type="button" data-mode="form" aria-pressed="true">Form</button>
        <button type="button" data-mode="yaml" aria-pressed="false">YAML</button></div>
      <p class="ag-caption">Polling · Preview only. The interval is saved for future use.</p>
      <section data-fields>
        <div class="skill-row">
          <label>Trigger name<input data-name placeholder="POS bugs"></label>
          <label>Trigger ID<input data-id placeholder="pos-bugs" ${item ? 'readonly' : ''}></label>
        </div>
        <label>Connection<select data-connection>${options([['','Select a project'],...projects])}</select></label>
        <div class="skill-row">
          <label>Interval<input data-interval placeholder="5m or 1h"></label>
          <label>Issue or work item type<input data-issue-type placeholder="Any"></label>
        </div>
        <div class="skill-row">
          <label>Status or state<input data-state placeholder="Any"></label>
          <label>Label or tag<input data-label placeholder="Any"></label>
        </div>
        <small data-tag-note hidden>Azure tag previews use a contains filter. Check for similar tags.</small>
        <label>Target repository<select data-repo>${options([['','Ask before starting'],...repos])}</select></label>
      </section>
      <label data-code hidden>Trigger YAML<textarea spellcheck="false" rows="13"></textarea></label>
      ${item ? `<code class="lib-path">${esc(item.path)}</code>` : ''}
      ${catalog.canTest ? '<button type="button" class="btn" data-preview>Preview matches</button>' : '<p>Preview on a local Kugg server.</p>'}
      <p class="ag-caption">Save in ${esc(catalog.workspace)}. ${item ? 'Changes apply to every link immediately.' : 'Link it later from a board column.'} Keep credentials out of these fields and YAML.</p>`,
      'Save trigger', 'triggerOverview')
    const name = find('[data-name]'), id = find('[data-id]'), yaml = find('textarea')
    const connection = find('[data-connection]')
    connection.onchange = () => {
      const project = catalog.connections.find(i => i.definition.id === connection.value)
      find('[data-tag-note]').hidden = project?.definition.spec.provider !== 'azure-devops'
    }
    let autoId = !item
    name.oninput = () => { if (autoId) id.value = name.value.toLowerCase().replace(/[^a-z0-9]+/g,'-').replace(/^-|-$/g,'').slice(0,63) }
    id.oninput = () => { autoId = false }
    function fill(value) {
      const spec = value.spec
      if (item && value.id !== initial.id) throw Error('The trigger ID cannot change.')
      if (spec.connection && !projects.some(([key]) => key === spec.connection)) throw Error('Select a workspace connection.')
      if (spec.repository && !repos.some(([key]) => key === spec.repository)) throw Error('Select a workspace repository.')
      name.value = spec.name
      id.value = value.id
      connection.value = spec.connection
      connection.onchange()
      find('[data-interval]').value = spec.interval
      find('[data-state]').value = spec.filter?.status || ''
      find('[data-label]').value = spec.filter?.label || ''
      find('[data-issue-type]').value = spec.filter?.issueType || ''
      find('[data-repo]').value = spec.repository || ''
    }
    fill(initial || {id:'',spec:{name:'',interval:'5m',connection:projects.length === 1 ? projects[0][0] : ''}})
    function body() {
      const current = item ? ref(item) : {}
      if (find('[data-fields]').hidden) return {...current,yaml:yaml.value}
      const field = key => find('[data-' + key + ']').value.trim() || null
      const filter = {status:field('state'),label:field('label'),issueType:field('issue-type')}
      const spec = {type:'polling',name:name.value.trim(),connection:connection.value,interval:find('[data-interval]').value.trim(),
        filter:Object.values(filter).some(Boolean) ? filter : null,repository:field('repo')}
      return {...current,resource:{kind:'Trigger',id:id.value.trim(),spec}}
    }
    for (const button of d.querySelectorAll('[data-mode]')) button.onclick = () => run(button, async () => {
      if (button.getAttribute('aria-pressed') === 'true') return
      const result = await post('trigger-format', body())
      const showCode = button.dataset.mode === 'yaml'
      if (showCode) yaml.value = result.yaml
      else {
        const changedId = result.definition.id !== id.value
        fill(result.definition)
        if (changedId) autoId = false
      }
      find('[data-fields]').hidden = showCode
      find('[data-code]').hidden = !showCode
      for (const tab of d.querySelectorAll('[data-mode]')) tab.setAttribute('aria-pressed',String(tab === button))
    })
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

  // The receiving column stores only the ID. Check again at publication under the workspace lock.
  async function link(column) {
    const {d,find} = dialog('Link trigger',`
      <p class="ag-caption">${esc(editor.model.name)} → ${esc(column.name)}</p>
      <section data-choices>Reading workspace triggers…</section>
      <a href="#view-triggers">Manage triggers →</a>`, 'Link to draft', 'triggerOverview')
    find('a[href="#view-triggers"]').onclick = () => d.close()
    const submit = find('[type=submit]')
    submit.disabled = true
    try {
      const catalog = await post('list')
      const choices = catalog.triggers.map(({definition:t}) => {
        const local = editor.model.columns.find(c => c.triggers.some(r => r.source === 'trigger' && r.settings === t.id))
        const other = catalog.usages.find(u => u.triggerId === t.id && !u.draft && activeWorkspace + '/' + u.board !== editor.board)
        const owner = local?.name || (other && other.name + ' → ' + other.column)
        return `<option value="${esc(t.id)}" ${owner ? 'disabled' : ''}>${esc(t.spec.name)} · ${esc(t.id)}${owner ? ' · Linked to ' + esc(owner) : ''}</option>`
      })
      find('[data-choices]').innerHTML = choices.length
        ? `<label>Workspace trigger<select data-link-trigger>${choices.join('')}</select></label><p class="ag-caption" data-summary></p>`
        : '<p>Create a trigger under Triggers first. Then return to this column.</p>'
      if (!choices.length) return
      const select = find('[data-link-trigger]')
      select.onchange = () => {
        const spec = catalog.triggers.find(t => t.definition.id === select.value)?.definition.spec
        submit.disabled = !spec
        find('[data-summary]').textContent = spec
          ? [spec.connection,filterSummary(spec.filter),spec.interval,'Preview only'].join(' · ')
          : 'All triggers are linked. Remove an existing link before moving it.'
      }
      select.onchange()
      d.save = () => {
        if (!select.value || !editor.model.columns.includes(column)) return
        column.triggers.push({source:'trigger',settings:select.value})
        d.close()
        changed({inspector:true})
      }
    } catch (e) { find('[role=alert]').textContent = e.message }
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
        const items = catalog[view]
        selected = items.find(i => i.definition.id === id) || items[0]
        draw()
      } catch (e) {
        root.innerHTML = '<p class="ag-error" role="alert"></p>'
        error(e)
      }
    }
    function rows(list) {
      return list.map(t => {
        const detail = t.rule ? [providerName(t.source),filterSummary(t.rule),t.rule.repository].filter(Boolean).join(' · ') : ''
        const status = t.removed ? 'Removed in draft' : t.draft ? 'Draft' : 'Published'
        return `<div class="cx-entry"><a class="cx-row" href="${esc(editorLink(t.board,t.column))}">
          <strong class="cx-source">${esc(t.name)} → ${esc(t.column)}</strong>
          <small class="cx-target">${esc(detail || 'Open column')}</small>
          <span class="cx-mode">${status} ↗</span></a></div>`
      }).join('')
    }
    function drawTriggers(main) {
      const items = catalog.triggers
      const usedBy = id => catalog.usages.filter(row => row.triggerId === id)
      const project = t => catalog.connections.find(i => i.definition.id === t.spec.connection)
      const state = id => usedBy(id).some(row => !row.draft) ? 'Preview only' : usedBy(id).length ? 'Draft link' : 'Unlinked'
      const canAdd = catalog.connections.length > 0
      controls.innerHTML = handbookHelp('triggerOverview') + (canAdd
        ? `<button type="button" class="btn primary" data-add-trigger>${buttonLabel('plus','Add trigger')}</button>`
        : '<a class="btn primary" href="#view-connections">Set up a connection →</a>')
      if (canAdd) controls.querySelector('[data-add-trigger]').onclick = () => editTrigger(catalog,null,refresh)
      if (!selected) {
        main.innerHTML = `<section class="cx-panel"><h2>Which items should Kugg look for?</h2>
          <p>Save a reusable search for Jira Cloud or Azure DevOps. You can preview matches before choosing a board.</p>
          <p class="ag-caption">${canAdd ? 'Choose Add trigger to select a project, filters and a polling interval.' : 'First connect a project. Then return here to create your trigger.'}</p>
          <p class="ag-caption">Preview only. No automatic polling or job creation.</p></section>`
        return
      }
      const {id,spec} = selected.definition, connection = project(selected.definition)
      const linked = usedBy(id)
      const fields = [['Connection',connectionName(connection.definition)],['Polling interval',spec.interval + ' · Not running'],
        ['Issue or work item type',spec.filter?.issueType || 'Any'],['Status or state',spec.filter?.status || 'Any'],
        ['Label or tag',spec.filter?.label || 'Any'],['Target repository',spec.repository || 'Ask before starting']]
      main.innerHTML = `<div class="cx-layout"><div class="cx-list">${items.map(({definition:t},i) =>
        `<button data-index="${i}" aria-pressed="${t.id === id}">${badge(project(t).definition.spec.provider)}
          <span><strong>${esc(t.spec.name)}</strong><small>${esc(t.spec.connection)} · ${state(t.id)}</small></span></button>`).join('')}</div>
        <section class="cx-panel">
          <small>${esc(providerName(connection.definition.spec.provider))} · ${state(id)}</small>
          <h2>${esc(spec.name)}</h2>
          <p class="ag-caption">Preview matches manually. Kugg does not poll or create jobs automatically.</p>
          <div class="ag-actions">
            ${catalog.canTest ? '<button class="btn primary" data-preview>Preview matches</button>' : '<small>Preview on a local Kugg server.</small>'}
            <button class="btn" data-edit>Edit</button><button class="btn" data-yaml>YAML</button>
            <button class="btn quiet" data-delete-trigger>Delete</button>
          </div>
          <dl class="cx-facts">${fields.map(([label,value]) => `<dt>${label}</dt><dd>${esc(value)}</dd>`).join('')}</dl>
          <h3>Used by</h3>${rows(linked) || '<p class="ag-caption">No column linked. Open a board, select a column with steps and choose Link trigger.</p><a class="cx-link" href="#view-editor">Open board editor →</a>'}
          <h3>Workspace file</h3><small>ID · ${esc(id)}</small><code class="lib-path">${esc(selected.path)}</code>
        </section></div>`
      for (const button of root.querySelectorAll('[data-index]')) button.onclick = () => { selected = items[button.dataset.index]; draw() }
      if (catalog.canTest) find('[data-preview]').onclick = () => test(connection,{connection:spec.connection,...spec.filter,repository:spec.repository})
      find('[data-edit]').onclick = () => editTrigger(catalog,selected,refresh)
      find('[data-yaml]').onclick = () => editTrigger(catalog,selected,refresh,true)
      find('[data-delete-trigger]').onclick = async () => {
        if (!await confirmAction({title:'Delete ' + spec.name + '?',icon:'trash',yes:'Delete trigger',no:'Cancel',
          html:`<p>Delete this trigger from ${esc(catalog.workspace)}. Its connection and external items stay unchanged. Remove all links from published boards and drafts first.</p>`})) return
        try { await post('trigger-delete',{...ref(selected),name:spec.name}); await refresh() } catch (e) { error(e) }
      }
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
          <p class="ag-caption">Save a project, then create a reusable rule under Triggers. Credentials stay out of workspace files.</p>
          <div class="cx-pair">${providers.map(([key,title]) => `<button type="button" class="cx-panel" data-provider="${key}">
          ${badge(key)}<strong>${title}</strong><small>${key === 'jira' ? 'Issues by status and label' : 'Work items by state and tag'}</small>
          <span>+ Add connection</span></button>`).join('')}</div>`
        for (const b of root.querySelectorAll('[data-provider]')) b.onclick = () => add(b.dataset.provider)
        return
      }
      const {id,spec} = selected.definition
      const used = catalog.usages.filter(t => t.rule?.connection === id)
      const definitions = triggers.filter(t => t.definition.spec.connection === id)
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
          <h3>Used by</h3>
          ${definitions.map(({definition:t}) => `<div class="cx-entry"><a class="cx-row" href="${esc(triggerLink(t.id))}"><strong>${esc(t.spec.name)}</strong><span class="cx-mode">Trigger ↗</span></a></div>`).join('')}
          ${rows(used)}${!definitions.length && !used.length ? '<p class="ag-caption">No triggers yet.</p>' : ''}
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
    refresh(view === 'triggers' ? new URLSearchParams(location.hash.split('?')[1]).get('id') : null)
  }

  // Older inline rules remain editable. New links always point to workspace definitions.
  async function configure(column, original) {
    const {d,find,run} = dialog('Edit inline rule', `
      <p class="ag-caption">${esc(editor.model.name)} → ${esc(column.name)} · Preview only. No polling or automatic starts.</p>
      <section data-rule-fields>Loading connections…</section>`, 'Update trigger', 'external')
    const submit = find('[type=submit]')
    submit.disabled = true
    try {
      const catalog = await post('list')
      const current = (await post('decode',{trigger:original})).rule
      if (!current) {
        find('[data-rule-fields]').textContent = 'This rule uses custom settings. Edit it in the board YAML to preserve its fields.'
        return
      }
      const items = catalog.connections.filter(i => i.definition.spec.provider === original.source)
      if (!items.length) {
        find('[data-rule-fields]').innerHTML = '<p>Add a matching workspace connection before configuring a rule.</p><a class="cx-link" href="#view-connections">Open Connections →</a>'
        find('a[href="#view-connections"]').onclick = () => d.close()
        return
      }
      const repos = catalog.repositories.map(name => [name,name])
      if (current?.repository && !repos.some(([id]) => id === current.repository)) repos.push([current.repository,'Unavailable · ' + current.repository])
      find('[data-rule-fields]').innerHTML = `<label>Connection<select data-connection>${options([['','Select a project'],...items.map(({definition:i}) =>
        [i.id,providerName(i.spec.provider) + ' · ' + i.spec.name + ' / ' + i.spec.project])], current.connection)}</select></label>
        ${current.issueType ? `<p>Item type · ${esc(current.issueType)}</p>` : ''}
        <div class="skill-row"><label>Status or state<input data-state value="${esc(current?.status || '')}" placeholder="Any"></label>
          <label>Label or tag<input data-label value="${esc(current?.label || '')}" placeholder="Any"></label></div>
        ${editor.model.repository === 'none' ? '<p>No repository required.</p>' : `<label>Target repository<select data-repo>${options([['','Ask before starting'],...repos],current?.repository)}</select></label>`}
        <p class="ag-caption">Leave filters empty to match the project. Classification follows the board’s steps.</p>
        ${catalog.canTest ? '<button type="button" class="btn" data-preview>Preview matches</button>' : '<p>Preview on a local Kugg server.</p>'}`
      const read = () => {
        const connection = find('[data-connection]').value
        const item = items.find(i => i.definition.id === connection)
        if (!item) throw Error('Choose a project.')
        const rule = {connection,issueType:current.issueType,status:find('[data-state]').value.trim() || null,label:find('[data-label]').value.trim() || null,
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
        Object.assign(original,trigger)
        d.close()
        changed({inspector:true})
      }
      submit.disabled = false
    } catch (e) { find('[data-rule-fields]').textContent = e.message }
  }
  return {render, configure, link, triggerLink}
})()
