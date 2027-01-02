'use strict'

// Workspace definitions and draft rules are portable. A sign-in stays with this Kugg and never in the workspace.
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
      <footer>${cancelButton()}${label ? `<button class="btn primary" type="submit">${buttonLabel('save',label)}</button>` : ''}</footer></form>`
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
      const submit = find('[type=submit]')
      if (submit && !submit.disabled && d.save) run(submit, () => d.save(controller.signal))
    }
    document.body.append(d)
    d.showModal()
    return {d, find, run}
  }

  // The provider decides which fields a sign-in needs. The page only shows them.
  const signInFields = methods => `
      <label>Authentication<select data-method>${options(methods.map(m => [m.id,m.label]))}</select></label>
      <label data-client><span data-client-label></span><input autocomplete="off" spellcheck="false"></label>
      <label><span data-secret-label></span><input data-secret type="password" autocomplete="new-password" required></label>
      <p class="ag-caption" data-method-help></p>`
  function bindSignIn(find, methods, changed) {
    const method = find('[data-method]'), client = find('[data-client] input'), secret = find('[data-secret]')
    method.onchange = () => {
      const chosen = methods.find(m => m.id === method.value)
      find('[data-client]').hidden = !chosen.account
      client.required = !!chosen.account
      secret.value = client.value = ''
      find('[data-client-label]').textContent = chosen.account || ''
      find('[data-secret-label]').textContent = chosen.secret
      find('[data-method-help]').textContent = chosen.help
      changed?.()
    }
    method.onchange()
    return () => {
      const body = {method:method.value, clientId:client.value.trim() || null, secret:secret.value.trim()}
      secret.value = ''
      return body
    }
  }

  function signIn(item, refresh) {
    const {definition:{id,spec}, methods} = item
    const {d,find} = dialog('Sign in', `
      <strong>${esc(spec.name)} · ${esc(providerName(spec.provider))} · ${esc(spec.project)}</strong>
      <p class="ag-notice">Kugg reads the project once to check the sign-in, then keeps it encrypted in its own folder on this computer. It is never saved in the workspace.</p>
      ${signInFields(methods)}`, 'Sign in', 'connections')
    const read = bindSignIn(find, methods)
    d.save = async signal => {
      await post('sign-in', {...ref(item), ...read()}, signal)
      d.close()
      await refresh(id)
    }
  }

  function test(item, rule, offerDraft = false) {
    const spec = item.definition.spec
    const {d,find} = dialog(rule ? 'Preview matching items' : 'Test access', `
      <strong>${esc(item.definition.spec.name)} · ${esc(providerName(spec.provider))} · ${esc(spec.project)}</strong>
      <p class="ag-caption">${esc(destination(spec))}</p>
      <p class="ag-notice">Read up to 10 IDs${rule ? ' with the selected filters' : ''}. No jobs will be created. ${item.signedIn ? 'Kugg uses the saved sign-in.' : 'Kugg uses your credential for this request only and does not save it.'}</p>
      ${item.signedIn ? '' : signInFields(item.methods)}
      <div role="status" class="cx-result"></div>`, rule ? 'Preview' : 'Test access', 'access')
    const read = item.signedIn ? () => ({}) : bindSignIn(find, item.methods, () => { find('[role=status]').textContent = '' })
    d.save = async signal => {
      const result = find('[role=status]')
      result.textContent = ''
      const {matches, tags} = await post('test', {...ref(item), rule, ...read()}, signal)
      result.textContent = matches.length ? 'Read succeeded · ' + matches.join(' · ') : 'Read succeeded. No visible items match.'
      if (offerDraft && !signal.aborted) {
        for (const id of new Set(matches)) {
          if (!/^[a-z0-9._:/#@+~-]{1,200}$/i.test(id)) continue
          const draft = document.createElement('button')
          draft.type = 'button'
          draft.className = 'btn'
          draft.textContent = 'Draft job for '+id
          draft.onclick = () => {
            const form = $('composer')
            if (form.elements.request.value.trim()) {
              find('[role=alert]').textContent = 'Finish your current draft in New job first.'
              return
            }
            d.close()
            form.dataset.reference = id
            form.elements.request.value = id + ': '
            form.dataset.tags = JSON.stringify(tags?.[id] || [])
            newCardFrom()
          }
          result.append(document.createElement('br'),draft)
        }
      }
      find('[data-cancel]').innerHTML = buttonLabel('close','Close')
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

  function autoName(name,id,enabled) {
    name.oninput = () => { if (enabled) id.value = name.value.toLowerCase().replace(/[^a-z0-9]+/g,'-').replace(/^-|-$/g,'').slice(0,63) }
    id.oninput = () => { enabled = false }
  }

  function bindViews({d,find,run},action,body,fill) {
    let displayed
    const yaml = find('textarea')
    for (const button of d.querySelectorAll('[data-mode]')) button.onclick = () => run(button, async () => {
      if (button.getAttribute('aria-pressed') === 'true') return
      const code = button.dataset.mode === 'yaml'
      if (code) {
        displayed = (await post(action,body())).yaml
        yaml.value = displayed
      } else if (yaml.value !== displayed) {
        const {definition} = await post(action,body())
        const id = find('[data-id]'), old = id.value
        fill(definition)
        if (id.value !== old) id.oninput()
      }
      find('[data-fields]').hidden = code
      find('[data-code]').hidden = !code
      for (const mode of d.querySelectorAll('[data-mode]')) mode.setAttribute('aria-pressed',String(mode === button))
    })
  }

  function edit(item, refresh) {
    const {d,find,run} = dialog(item ? 'Edit connection' : 'Add connection', `
      <div class="seg"><button type="button" data-mode="form" aria-pressed="true">Form</button>
        <button type="button" data-mode="yaml" aria-pressed="false">YAML</button></div>
      <p class="ag-caption">These settings are saved in the workspace. Keep all credentials out of these fields and YAML. Sign in after saving.</p>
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
    autoName(name,id,!item)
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
    fill(item?.definition || {id:'',spec:{name:'',provider:'jira',project:''}})
    function body(saving = false) {
      if (saving && link.value.trim()) throw Error('Choose Use link or clear the link in Form before saving.')
      if (find('[data-fields]').hidden) return {yaml:yaml.value}
      const spec = {name:name.value.trim(), provider:provider.value, project:project.value.trim()}
      if (spec.provider === 'jira') spec.cloudId = cloud.value.trim()
      else spec.organization = org.value.trim()
      return {definition:{kind:'Connection',id:id.value.trim(),spec}}
    }
    bindViews({d,find,run},'format',body,definition => {
      const pendingLink = definition.spec.provider === provider.value ? link.value : ''
      fill(definition)
      link.value = pendingLink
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
        const detail = t.rule ? [providerName(t.source),filterSummary(t.rule)].filter(Boolean).join(' · ') : ''
        const status = t.removed ? 'Removed in draft' : t.draft ? 'Draft' : 'Published'
        return `<div class="cx-entry"><a class="cx-row" href="${esc(editorLink(t.board,t.column))}">
          <strong class="cx-source">${esc(t.name)} → ${esc(t.column)}</strong>
          <small class="cx-target">${esc(detail || 'Open column')}</small>
          <span class="cx-mode">${status} ${actionIcon('right')}</span></a></div>`
      }).join('')
    }
    function draw() {
      const items = catalog.connections, triggers = catalog.triggers
      root.innerHTML = '<p role="alert" class="ag-error"></p><div data-content></div>'
      const main = find('[data-content]')
      if (view === 'triggers') return FactoryTriggers.draw({main, controls, catalog, selected, rows, refresh, error,
        select: item => { selected = item; draw() }})
      controls.innerHTML = handbookHelp('connections') + '<button type="button" class="btn primary" data-cx-add>' + buttonLabel('plus','Add connection') + '</button>'
      controls.querySelector('button').onclick = () => edit(null,refresh)
      if (!selected) {
        main.innerHTML = `<section class="cx-panel"><h2>No connections yet</h2>
          <p>Choose <strong>Add connection</strong> to connect a Jira Cloud or Azure DevOps project.</p>
          <p class="ag-caption">One connection can serve several triggers. You sign in after adding it.</p></section>`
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
            ${!catalog.canTest ? '<small>Sign in and test access on a local Kugg server.</small>'
              : selected.signedIn ? '<button class="btn primary" data-test>Test access</button><button class="btn" data-sign-out>Sign out</button>'
              : '<button class="btn primary" data-sign-in>Sign in</button><button class="btn" data-test>Test access</button>'}
            <button class="btn" data-edit>Edit</button><button class="btn" data-yaml>YAML</button>
            <button class="btn danger" data-disconnect>${buttonLabel('trash','Disconnect')}</button>
          </div>
          ${catalog.canTest ? `<p data-sign-in-state>${selected.signedIn ? 'Signed in' + (selected.account ? ' as ' + esc(selected.account) : '') + '. Published triggers are checked while Kugg runs.'
            : 'Not signed in. Sign in to let Kugg check for matching tickets by itself.'}</p>` : ''}
          <p class="ag-caption">ID · ${esc(id)}</p><code class="lib-path">${esc(selected.path)}</code>
          <h3>Used by</h3>
          ${definitions.map(({definition:t}) => `<div class="cx-entry"><a class="cx-row" href="${esc(triggerLink(t.id))}"><strong>${esc(t.spec.name)}</strong><span class="cx-mode">Trigger ${actionIcon('right')}</span></a></div>`).join('')}
          ${rows(used)}${!definitions.length && !used.length ? '<p class="ag-caption">No triggers yet.</p>' : ''}
          <a class="cx-link" href="#view-triggers">Manage triggers ${actionIcon('right')}</a>
        </section></div>`
      for (const button of root.querySelectorAll('[data-index]')) button.onclick = () => { selected = items[button.dataset.index]; draw() }
      if (catalog.canTest) find('[data-test]').onclick = () => test(selected)
      if (find('[data-sign-in]')) find('[data-sign-in]').onclick = () => signIn(selected, refresh)
      if (find('[data-sign-out]')) find('[data-sign-out]').onclick = e => once(e.currentTarget, async () => {
        if (!await confirmAction({title:'Sign out of ' + spec.name + '?', icon:'trash', action:'Sign out',
          run:() => post('sign-out',ref(selected)),
          html:'<p>Kugg forgets the saved sign-in and stops checking for tickets. Existing jobs stay. The token still works until you revoke it with the provider.</p>'})) return
        try { await refresh(id) } catch (e) { error(e) }
      })
      find('[data-edit]').onclick = () => edit(selected, refresh)
      find('[data-yaml]').onclick = () => {
        edit(selected, refresh)
        document.querySelector('.cx-dialog[open] [data-mode=yaml]').click()
      }
      find('[data-disconnect]').onclick = e => once(e.currentTarget, async () => {
        if (!await confirmAction({title:'Disconnect ' + spec.name + '?', icon:'trash', action:'Disconnect',
          run:() => post('disconnect',{...ref(selected),name:spec.name}),
          html:`<p>Remove the connection definition from ${esc(catalog.workspace)}. A saved sign-in is removed. The provider and project stay unchanged. Remove any linked triggers first.</p>`})) return
        try { await refresh() } catch (e) { error(e) }
      })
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
        find('[data-rule-fields]').innerHTML = '<p>Add a matching workspace connection before configuring a rule.</p><a class="cx-link" href="#view-connections">Open Connections ' + actionIcon('right') + '</a>'
        find('a[href="#view-connections"]').onclick = () => d.close()
        return
      }
      find('[data-rule-fields]').innerHTML = `<label>Connection<select data-connection>${options([['','Select a project'],...items.map(({definition:i}) =>
        [i.id,providerName(i.spec.provider) + ' · ' + i.spec.name + ' / ' + i.spec.project])], current.connection)}</select></label>
        ${current.issueType ? `<p>Item type · ${esc(current.issueType)}</p>` : ''}
        <div class="skill-row"><label>Status or state<input data-state value="${esc(current?.status || '')}" placeholder="Any"></label>
          <label>Label or tag<input data-label value="${esc(current?.label || '')}" placeholder="Any"></label></div>
        <p class="ag-caption">Leave filters empty to match the project. Classification follows the board’s steps.</p>
        ${catalog.canTest ? '<button type="button" class="btn" data-preview>Preview matches</button>' : '<p>Preview on a local Kugg server.</p>'}`
      const read = () => {
        const connection = find('[data-connection]').value
        const item = items.find(i => i.definition.id === connection)
        if (!item) throw Error('Choose a project.')
        const rule = {connection,issueType:current.issueType,status:find('[data-state]').value.trim() || null,label:find('[data-label]').value.trim() || null}
        return {item,rule}
      }
      if (catalog.canTest) find('[data-preview]').onclick = e => run(e.currentTarget, () => {
        const {item,rule} = read()
        test(item, rule)
      })
      d.save = async signal => {
        const {item,rule} = read()
        const trigger = await post('encode',{...ref(item),rule,trigger:original},signal)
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
  return {render, configure, triggerLink, edit, test, dialog, post, options, providerName, badge, ref, connectionName, autoName, bindViews}
})()
