// Optional path through New workspace. The ordinary form stays intact while the owner explores.
const WorkspaceGuide = (() => {
  const hint = text => `<small>${esc(text)}</small>`
  const button = (key, glyph, label, primary = false) =>
    `<button type="button" class="btn${primary ? ' primary' : ''}" data-guide="${key}">${buttonLabel(glyph, label)}</button>`
  const choice = (name, value, title, detail, checked, type = 'radio') =>
    `<label class="wg-choice"><input type="${type}" name="${name}" value="${esc(value)}"${checked ? ' checked' : ''}>
      <span><strong>${esc(title)}</strong>${hint(detail)}</span></label>`
  const row = (glyph, title, detail, tone = '') =>
    `<div class="wg-row ${tone}">${Object.hasOwn(ACTION_ICON, glyph) ? actionIcon(glyph) : icon(glyph)}
      <div><strong>${esc(title)}</strong>${hint(detail)}</div></div>`
  const descriptions = {
    'ux-factory': 'Design and approve a proposal.',
    'bug-factory': 'Fix, test and review bugs on this board.',
    'dark-factory': 'Build, review and deliver changes.',
    'github-factory': 'Deliver to a protected GitHub repository.'
  }
  const endings = {
    'ux-factory':'An approved proposal ends here.',
    'bug-factory':'Includes its own pull request and review.'
  }
  async function create(payload) {
    const response = await fetch('/api/workspaces/create', {
      method: 'POST', headers: {'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'}, body: JSON.stringify(payload)
    })
    if (!response.ok) throw Error(await response.text())
    return response.json()
  }

  function handoffs(links, overview = false) {
    const labels = {DIRECT_BUILD:'Ready to build', BUG:'Bug', ISSUE:'Issue', UX:'Design work', STORY:'Story', TASK:'Task',
      PASS:'Verified', READY:'After approval'}
    const groups = new Map()
    for (const link of links) {
      if (overview && links.some(other => other.target === link.board)) continue
      const key = JSON.stringify([link.board, link.step, link.target, link.destination])
      if (!groups.has(key)) groups.set(key, {...link, outcomes:[]})
      groups.get(key).outcomes.push(labels[link.outcome] || link.outcome)
    }
    if (overview) return '<h3>How a card moves</h3>' + [...groups.values()].map(link =>
      `<div class="wg-link"><span>${esc(link.outcomes.join(' or '))}</span>${actionIcon('right')}<span>${esc(workspaceTemplateName(link.target))}</span></div>`).join('')
    return [...groups.values()].map(link =>
      `<div class="wg-link"><span>${esc(workspaceTemplateName(link.board))}${hint(link.outcomes.join(' or '))}</span>
      ${actionIcon('right')}<span>${esc(workspaceTemplateName(link.target))}${hint(link.destination)}</span></div>`).join('')
  }

  function attach(dialog, catalog, updateStorage) {
    const manual = dialog.querySelector('form'), fields = manual.elements
    const help = manual.querySelector('.handbook-help')
    help.insertAdjacentHTML('beforebegin', button('start', 'advice', 'Guide me'))
    const launch = manual.querySelector('[data-guide=start]')
    const guide = document.createElement('form')
    guide.className = 'wg'
    const sets = catalog?.templateSets ?? {enterprise:['orchestrator','ux-factory','bug-factory','dark-factory']}
    const availableTemplates = catalog?.availableTemplates ?? Object.keys(descriptions)
    const singles = [...new Set([...Object.keys(descriptions), ...availableTemplates])].filter(id => availableTemplates.includes(id))
    let name, storage, folder, path, set, selected, inherit, page, submitting = false

    const previews = new Map()
    function preview(id) {
      if (!previews.has(id)) previews.set(id, fetch('/api/workspaces/templates/' + encodeURIComponent(id) + '/handoffs')
        .then(async response => {
          if (!response.ok) throw Error(await response.text())
          return response.json()
        }).catch(error => { previews.delete(id); throw error }))
      return previews.get(id)
    }
    function start() {
      name = fields.name.value
      storage = fields.storage.value
      folder = fields.repositoryFolder.value
      path = fields.from.value === '#empty' ? 'empty' : 'templates'
      set = Object.hasOwn(sets, fields.from.value) ? fields.from.value : ''
      selected = singles.includes(fields.from.value) ? [fields.from.value] : []
      inherit = fields.inherit.checked
      manual.replaceWith(guide)
      show('workspace')
    }
    function back() {
      if (page === 'workspace') {
        guide.replaceWith(manual)
        fields.name.value = name
        fields.storage.value = storage
        fields.repositoryFolder.value = folder
        updateStorage()
        launch.focus()
      } else show(page === 'review' ? 'factories' : 'workspace')
    }
    function locationFields() {
      return `<label>Name<input name="name" required maxlength="100" class="prose" placeholder="Workspace name" value="${esc(name)}"></label>
        <label>Storage<select name="storage"><option value="global">On this machine</option><option value="repo">In a Git repository</option></select></label>
        <label data-folder>Repository folder<input name="folder" class="mono" placeholder="~/src/orders" value="${esc(folder)}">
        ${hint('Use a checkout on the Kugg server. This workspace can only use that repository.')}</label>`
    }
    function syncStorage() {
      const repo = storage === 'repo'
      guide.querySelector('[data-folder]').hidden = !repo
      guide.elements.folder.required = repo
      if (guide.elements.inherit) updateInheritanceHint(guide, repo)
    }
    function show(next) {
      page = next
      const first = next === 'workspace', pick = next === 'factories'
      const title = first ? 'Workspace guide' : pick ? 'Choose factories' : 'Review workspace'
      let body = first || (!pick && !set) ? locationFields() : hint(name + ' · ' + (storage === 'repo' ? folder : 'On this machine'))
      if (first) {
        body += `<fieldset><legend>How do you want to start?</legend>
          ${choice('path','templates','Use templates','Choose a set or combine individual factories.',path === 'templates')}
          ${choice('path','own','Build my own factory','Open New board with one editable step.',path === 'own')}
          ${choice('path','empty','Empty workspace','Add factories whenever you want.',path === 'empty')}</fieldset>`
      } else if (pick) {
        body += '<fieldset><legend class="sr">Factory setup</legend>'
          + Object.entries(sets).map(([id, boards]) => choice('set', id, workspaceTemplateName(id) + ' · ' + boards.length + ' linked boards',
            id === 'enterprise' ? 'New jobs start in Orchestrator.' : boards.map(workspaceTemplateName).join(', '), set === id)).join('')
          + choice('set', '', 'Choose individual factories', 'Each board can receive its own jobs.', !set)
          + '</fieldset><fieldset data-singles><legend class="sr">Individual factories</legend>'
          + singles.map(id => choice('factory', id, workspaceTemplateName(id), descriptions[id] || '', selected.includes(id), 'checkbox')).join('')
          + '</fieldset><div data-summary></div>'
      } else {
        body += set ? `<h3>${esc(workspaceTemplateName(set))} handoffs</h3><div data-handoffs></div>`
          : '<h3>' + (selected.length === 1 ? 'One board' : selected.length + ' independent boards') + '</h3>'
            + selected.map(id => row('board', workspaceTemplateName(id), endings[id] || descriptions[id] || '')).join('')
        body += inheritanceControl() + hint('No jobs start when you create the workspace.')
      }
      guide.innerHTML = dialogHeading(title, first ? 'workspace' : 'templates', 'ws-new-title') + body +
        '<p role="status"></p><footer>' + button('back','left',first ? 'Back to form' : 'Back') +
        '<button type="submit" class="btn primary"></button></footer>'
      if (guide.elements.inherit) {
        guide.elements.inherit.checked = inherit
        updateInheritanceHint(guide, storage === 'repo')
      }
      if (guide.elements.storage) {
        guide.elements.storage.value = storage
        syncStorage()
      }
      refresh()
      guide.querySelector('[data-guide=back]').onclick = back
      const heading = guide.querySelector('h2')
      heading.tabIndex = -1
      heading.focus({preventScroll:true})
      dialog.scrollTop = 0
    }

    function refresh() {
      const submit = guide.querySelector('[type=submit]')
      const pick = page === 'factories', templates = page === 'workspace' && path === 'templates'
      submit.innerHTML = pick || templates ? buttonLabel('right',pick ? 'Review setup' : 'Choose factories') : buttonLabel('plus','Create workspace')
      if (!pick) return
      guide.querySelector('[data-singles]').hidden = !!set
      submit.disabled = !set && !selected.length
      const summary = guide.querySelector('[data-summary]')
      if (!set) {
        summary.innerHTML = hint(!selected.length ? 'Choose at least one factory.' : selected.length === 1
          ? 'One independent board.' : selected.length + ' independent boards. No handoffs between them.')
        return
      }
      const id = set
      summary.innerHTML = hint('Checking handoffs…')
      preview(id).then(links => {
        if (set === id) summary.innerHTML = handoffs(links, true) +
          hint(id === 'enterprise' ? 'Approved designs and verified fixes continue in Dark Factory.' : 'Review the handoffs before creating the workspace.')
      }).catch(() => { if (set === id) summary.innerHTML = hint('Preview unavailable. Choose Review setup to try again.') })
    }

    guide.oninput = event => {
      if (!['name','folder'].includes(event.target.name)) return
      name = guide.elements.name.value
      folder = guide.elements.folder.value
    }
    guide.onchange = event => {
      const target = event.target
      if (target.name === 'name' || target.name === 'folder') return
      if (target.name === 'path') path = target.value
      if (target.name === 'storage') storage = target.value
      if (target.name === 'inherit') inherit = target.checked
      if (target.name === 'set' || target.name === 'factory') {
        set = guide.elements.set.value
        selected = [...guide.querySelectorAll('[name=factory]:checked')].map(input => input.value)
        inherit = false
      }
      if (guide.elements.storage) syncStorage()
      else if (target.name === 'inherit') updateInheritanceHint(guide, storage === 'repo')
      refresh()
    }
    guide.onsubmit = async event => {
      event.preventDefault()
      if (submitting) return
      const submit = guide.querySelector('[type=submit]'), status = guide.querySelector('[role=status]')
      if (page === 'workspace' && path === 'templates') return show('factories')
      if (page === 'factories' && !set) {
        if (selected.length) show('review')
        return
      }
      submitting = true
      await once(submit, async () => {
        try {
          if (page === 'factories') {
            status.textContent = 'Checking handoffs…'
            const links = await preview(set)
            if (!dialog.open) return
            show('review')
            guide.querySelector('[data-handoffs]').innerHTML = handoffs(links)
            return
          }
          status.textContent = 'Creating…'
          const made = await create({name, repositoryFolder:storage === 'repo' ? folder.trim() : null,
            empty:path !== 'templates', templates:path === 'templates' ? (set ? [set] : selected) : null,
            inherit:path === 'templates' && inherit})
          dialog.close()
          location.href = workspaceLink(made.id,'workspaces') + (path === 'empty' ? '' : '?setup=' + path)
        } catch (error) { status.textContent = error.message }
        finally { submitting = false }
      }, guide)
    }
    dialog.addEventListener('cancel', event => { if (submitting) event.preventDefault() })
    launch.onclick = start
    const available = () => { launch.hidden = fields.storage.value === 'open' || fields.from.value === '#copy' }
    available()
    manual.addEventListener('change', available)
  }

  // Use the same personal runners and enabled harnesses as New job. Presence alone
  // says nothing about sign-in, and no check here starts a job or a provider CLI.
  async function availability(id) {
    const [response, added] = await Promise.all([
      fetch('/api/workspaces/' + encodeURIComponent(id) + '/setup', {cache:'no-store'}),
      FactoryHarnesses.list()
    ])
    if (!response.ok || !added) throw Error('Could not check the runner or harnesses.')
    const {personal, external} = await response.json()
    const tools = personal.flatMap(machine => machine.clis
      .filter(id => !FactoryHarnesses.known(id) || added.some(h => h.id === id))
      .map(id => ({id, machine:machine.name, repositories:machine.repositories, signedIn:machine.signedIn?.[id]})))
    return {personal, tools, external}
  }

  function checks(ws, machines) {
    const tools = machines?.tools ?? []
    const signedIn = tools.filter(tool => tool.signedIn === true)
    const boards = data.repos.filter(board => board.teamId === ws.id)
    let needsRepo = false, canStart = false, ready = !!ws.boards.length && !ws.loadError
    const details = ws.boards.map(key => {
      const board = boards.find(b => b.workspaceId === key)
      const name = board?.workspaceName || key
      const issue = (what, why) => { ready = false; return row('advice', name + ' ' + what, why, 'warn') }
      if (!board?.stepDefinitions || board.configurationError)
        return issue('needs attention', board?.configurationError || 'Board settings unavailable. Check again.')
      if (takesDashboardCards(board)) canStart = true
      const steps = Object.values(board.stepDefinitions).filter(step => !step.disabled)
      const required = steps.some(step => step.repository === 'required')
      if (required && !board.repositories?.length) {
        needsRepo = true
        return issue('needs a repository', 'Connect the code you want to work on.')
      }
      const eligible = required && machines?.external ? signedIn.filter(tool => tool.repositories?.length) : signedIn
      if (signedIn.length && !eligible.length)
        return issue('needs a runner', 'Sign in on a runner with a connected repository.')
      const missing = steps.flatMap(step => step.harnesses || []).find(id => !eligible.some(tool => tool.id === id))
      if (missing) return issue('needs ' + harnessName(missing), 'Check this harness on a connected runner.')
      const source = board.columns?.find(column => column.triggers?.some(t => t.source === 'dashboard'))
      const entry = board.stepDefinitions[source?.steps?.[0]]?.name
      const repo = required ? (board.repositories.length === 1 ? 'Repository connected.' : board.repositories.length + ' repositories connected.') : 'No repository required.'
      if (!source && !boards.some(other => other.handoffs?.includes(key)))
        return issue('has no Dashboard entry', 'Check the column triggers if you want to start here.')
      const how = source ? 'Starts in ' + (entry || source.name) + '. ' : 'Receives handoffs. '
      const known = eligible.length > 0
      return row(known ? 'save' : 'board', name, how + repo, known ? 'ok' : '')
    }).join('')
    const runner = !machines ? row('server','Runner status unknown','Check again to see available tools.')
      : !machines.personal.length ? row('server','No personal runner online','Open Runners to connect a computer.','warn')
      : machines.personal.map(machine => row('save','Runner online',machine.name,'ok')).join('')
    const harnesses = !machines?.personal.length ? row('bot','Agent tools not checked','Check the runner first.')
      : !tools.length ? row('bot','No harness available','Check which tools are installed and enabled.','warn')
      : tools.map(tool => row(tool.signedIn ? 'save' : 'bot',
          harnessName(tool.id) + (tool.signedIn ? ' signed in' : tool.signedIn === false ? ' signed out' : ' · sign-in unknown'),
          tool.machine, tool.signedIn ? 'ok' : 'warn')).join('')
    const add = !ws.repositoryRoot && (needsRepo || boards.some(canChooseRepository))
    const primary = needsRepo && add ? 'repo' : !machines?.personal.length ? 'runners'
      : needsRepo || !ready ? 'boards'
      : !signedIn.length ? 'harnesses' : canStart ? 'job' : 'boards'
    return {ready:ready && canStart && !!signedIn.length, html:
      hint(ws.name + ' · ' + ws.boards.length + (ws.boards.length === 1 ? ' board' : ' boards')) +
      (ws.loadError ? row('advice','Workspace needs attention',ws.loadError,'warn') : '') + details +
      '<h3>Available for these boards</h3>' + runner + harnesses +
      (ws.repositories.length ? '<h3>Repositories</h3>' + ws.repositories.map(repo =>
        row('repo',repo.name,repo.path ? repo.present ? repo.path : 'Not found on this machine' : repo.identity)).join('') : '') +
      hint('Repository access and permissions are checked when you run a job.' + (canStart ? ' New job opens the form. You choose when to submit it.' : '')) +
      '<div class="wg-actions">' + button('refresh','retry','Check again') +
      (add && primary !== 'repo' ? button('repo','plus','Add repository') : '') +
      (canStart && primary !== 'job' ? button('job','plus','New job') : '') + '</div>' +
      '<footer>' + button('close','close',ready && signedIn.length ? 'Close' : 'Later') +
      ({repo:button('repo','plus','Add repository',true), runners:button('runners','right','Open Runners',true),
        harnesses:button('harnesses','right','Open Harnesses',true), boards:button('boards','board','Open boards',true),
        job:button('job','plus','New job',true)})[primary] + '</footer>'}
  }

  function setup(ws, trigger, created) {
    const dialog = document.createElement('dialog')
    dialog.className = 'skill-editor ws-dialog wg'
    dialog.setAttribute('aria-labelledby','wg-title')
    dialog.onclose = () => { dialog.remove(); if (trigger.isConnected) trigger.focus() }
    document.body.append(dialog)
    dialog.showModal()
    let personal = []
    async function refresh(reload) {
      dialog.innerHTML = dialogHeading('Workspace guide','workspace','wg-title') + '<p role="status">Checking setup…</p>'
      try {
        if (reload) {
          await pollLoop()
          const latest = (await workspaceList()).find(item => item.id === ws.id)
          if (!latest) throw Error('Workspace unavailable.')
          ws = latest
        }
        const status = await availability(ws.id).catch(() => null)
        if (!dialog.open) return
        personal = status?.personal ?? []
        const result = checks(ws, status)
        const title = result.ready ? 'Workspace ready' : created ? 'Workspace created'
          : status?.personal.length === 0 ? 'Set up a runner' : 'Workspace guide'
        dialog.innerHTML = dialogHeading(title,'workspace','wg-title') + result.html
      } catch (error) {
        dialog.innerHTML = dialogHeading('Workspace guide','workspace','wg-title') + hint(error.message) +
          '<footer>' + button('close','close','Close') + button('refresh','retry','Check again') + '</footer>'
      }
      const heading = dialog.querySelector('h2')
      heading.tabIndex = -1
      heading.focus()
      dialog.scrollTop = 0
    }
    dialog.onclick = event => {
      const control = event.target.closest('[data-guide]')
      if (!control) return
      const key = control.dataset.guide
      if (key === 'refresh') return refresh(true)
      if (key === 'repo') {
        control.dataset.repoAdd = ws.id
        control.dataset.name = ws.name
        return openRepositoryDialog(control, () => refresh(true), {personal, repositories:ws.repositories})
      }
      dialog.close()
      if (key === 'job') newCardFromView()
      else if (key !== 'close') location.hash = 'view-' + (key === 'boards' ? 'editor' : key)
    }
    refresh(false)
  }

  function overview(ws, main, side) {
    const launch = main.querySelector('[data-ws-guide]')
    if (!launch) return
    const newBoard = side.querySelector('[data-ws-board]')
    launch.onclick = () => ws.boards.length ? setup(ws, launch, false) : openNewBoard(newBoard)
    const request = new URLSearchParams(location.hash.split('?')[1]).get('setup')
    if (!loaded || !['templates','own'].includes(request)) return
    history.replaceState(null,'','#view-workspaces')
    if (request === 'own') openNewBoard(newBoard)
    else setup(ws, launch, true)
  }
  return {attach, create, overview}
})()
