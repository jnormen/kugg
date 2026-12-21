'use strict'

let monitorView = 'jobs', finishedLimit = 50, insightsPeriod = 'all'
const INSIGHT_TABS=[['overview','Overview'],['signals','Signals'],['spending','Spending'],['agents','Agents'],['quality','Quality'],['health','Code health'],['prs','Pull requests'],['evaluations','Evaluations'],['cards','Cards']]
let insightsTab = INSIGHT_TABS.some(([id]) => id === localStorage.getItem('factory.insightsTab')) ? localStorage.getItem('factory.insightsTab') : 'overview'
const JOB_KINDS = [['needs', 'Needs you', 'warn'], ['running', 'Running', 'run'], ['failed', 'Failed', 'stop'],
  ['rejected', 'Rejected', 'stop'], ['cancelled', 'Cancelled', 'quiet'], ['done', 'Done', 'done']]
// The jobs list opens on All: every job, newest first. The chips narrow it from there.
const jobsShown = new Set(JOB_KINDS.map(([key]) => key))
let jobsEnter = false
// The board shows every card; with one card picked, that card keeps its colour and the rest turn grey
// and faint, still in place and still seen working.
let boardFocus = null
let workspacesShown = '', workspaceRequest = 0

// Each destination has a single icon in the navigation rail. Keep the paint IDs local
// to this set and use the ordinary monochrome icons for controls inside a view.
const menuGradient = (name, start, middle, end) => `<defs>
  <linearGradient id="rail-${name}" x2=".35" y2="1">
    <stop stop-color="${start}"/><stop offset=".6" stop-color="${middle}"/><stop offset="1" stop-color="${end}"/>
  </linearGradient></defs>`
const MENU_ICON = {
  overview: menuGradient('home','#83deff','#4796f6','#5269dd') + `
    <path d="M4 10 12 3l8 7v9q0 2-2 2h-4v-7h-4v7H6q-2 0-2-2Z" fill="url(#rail-home)"/>
    <path d="m2 11 10-9 10 9" fill="none" stroke="#abdfff" stroke-linecap="round" stroke-linejoin="round" stroke-width="2.4"/>`,
  inbox: menuGradient('inbox','#ffcc7b','#f98e3b','#d75431') + `
    <path d="M2 12 5 4h14l3 8v7H2Z" fill="#fcce92"/>
    <path d="M2 12h6a4 4 0 0 0 8 0h6v6q0 3-3 3H5q-3 0-3-3Z" fill="url(#rail-inbox)"/>`,
  jobs: menuGradient('jobs', '#86ddff', '#2673ff', '#2743cc') + `
    <rect x="3" y="3" width="18" height="19" rx="4" fill="url(#rail-jobs)"/>
    <rect x="8" y="1" width="8" height="5" rx="2" fill="#b9eaff"/>
    <g stroke="white" fill="none" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round">
    <path d="m6.6 10 1.1 1.1 2-2.5m-3.1 7 1.1 1.1 2-2.5M13 10h4M13 15.6h4"/></g>`,
  boards: menuGradient('boards', '#6cffd1', '#00b9a1', '#087f96') + `
    <g fill="url(#rail-boards)">
    <rect x="1" y="2.5" width="6.1" height="19.5" rx="1.9"/>
    <rect x="8.95" y="2.5" width="6.1" height="12" rx="1.9"/>
    <rect x="16.9" y="2.5" width="6.1" height="16.5" rx="1.9"/></g>
    <path d="M3.3 6h1.5m6.45 0h1.5m6.5 0h1.5" stroke="#f4fffb" stroke-width="1.8" stroke-linecap="round"/>`,
  insights: menuGradient('insights', '#e9a1ff', '#aa65ff', '#5d38c8') + `
    <path d="M10.9 2.4A10 10 0 1 0 21.6 14H11Z" fill="url(#rail-insights)"/>
    <path d="M13 1v10.8h10A11 11 0 0 0 13 1" fill="#efa0fc"/>
    <path d="M11 14 5.2 20.7A10 10 0 0 0 21.6 14Z" fill="#7856ea"/>`,
  agents: menuGradient('agents', '#94f7fe', '#23b2ff', '#3e56da') + `
    <g fill="url(#rail-agents)">
    <rect x="0" y="10" width="24" height="7" rx="2.3"/>
    <rect x="2.3" y="5.8" width="19.4" height="15.3" rx="5.4"/></g>
    <path d="M12 6V3" stroke="#85defb" stroke-width="2"/>
    <circle cx="12" cy="2.5" r="2" fill="#bbfaff"/>
    <rect x="5" y="9" width="14" height="8" rx="3.5" fill="#12396a"/>
    <path d="M9 12v2m6-2v2" stroke="#9afffc" stroke-width="2" stroke-linecap="round"/>`,
  health: menuGradient('health','#96f1ca','#31c6ad','#127fa5') + `
    <path fill="url(#rail-health)" d="M12 22 3 13C-4 5 6-2 12 5 18-2 28 5 21 13Z"/>
    <path fill="none" stroke="#103b4c" stroke-width="1.8" stroke-linejoin="round" d="M3 11h5l2-4 3 9 2-5h6"/>`,
  runners: menuGradient('runners', '#99f3df', '#1ac6ae', '#087681') + `
    <g fill="url(#rail-runners)"><rect x="1" y="2" width="22" height="9" rx="3"/>
    <rect x="1" y="13" width="22" height="9" rx="3"/></g>
    <path d="M5 6.5h5M5 17.5h5" stroke="#075060" stroke-width="2" stroke-linecap="round"/>
    <g fill="#e1fff5"><circle cx="18" cy="6.5" r="1.5"/><circle cx="18" cy="17.5" r="1.5"/></g>`,
  skills: `
    <g stroke-linejoin="round" stroke-width="1.2">
    <path d="m2 17 10-5 10 5-10 5z" fill="#d74e40" stroke="#d74e40"/>
    <path d="m2 12 10-5 10 5-10 5z" stroke="#ff883a" fill="#ff883a"/>
    <path d="m2 7 10-5 10 5-10 5z" stroke="#ffbd58" fill="#ffcc72"/></g>
    <path d="m12 4 1 2 3 1-3 1-1 2-1-2-3-1 3-1Z" fill="white"/>`,
  memory: menuGradient('memory', '#ffb3da', '#ef5eaa', '#a72ec2') + `
    <path d="M11.25 5a4 4 0 0 0-7.8 1.5 5 5 0 0 0-.8 8.5 4.7 4.7 0 0 0 8.6 4ZM12.75 5a4 4 0 0 1 7.8 1.5 5 5 0 0 1 .8 8.5 4.7 4.7 0 0 1-8.6 4Z" fill="url(#rail-memory)"/>
    <path d="M4.6 6.3q0 3.5 3 3.5m-4 5.7q1-3 4-2m11.8-7.2q0 3.5-3 3.5m4 5.7q-1-3-4-2" stroke="#ffcfed" stroke-width="1.7" fill="none" stroke-linecap="round"/>`,
  connections: `
    <defs><linearGradient id="rail-connections" x2="0" y2="1"><stop stop-color="#65c6ff"/><stop offset="1" stop-color="#937bff"/></linearGradient></defs>
    <g transform="rotate(42 12 12)" fill="none" stroke-width="3.2" stroke-linecap="round">
    <path d="M7.5 10V6.6a4.5 4.5 0 1 1 9 0V10" stroke="#65c6ff"/>
    <path d="M7.5 14v3.4a4.5 4.5 0 1 0 9 0V14" stroke="#937bff"/>
    <path d="M12 8.8v6.4" stroke="url(#rail-connections)"/></g>`,
  triggers: menuGradient('triggers', '#fff598', '#ffc02f', '#ff702b') + `
    <path d="M12.5 1 3 12.5q-1.2 1.5.7 1.5h6.5L8 22q-.3 2 1.5.5L21 9q1-1.5-.8-1.5h-6L17 1z" fill="url(#rail-triggers)"/>
    <path d="M3.3 13.5h11.3L8.3 22 10 14Z" fill="#ff9928"/>`,
  guide: menuGradient('guide', '#9be8f9', '#419acb', '#5464ac') + `
    <path d="M2 5q5-2 9 0v16q-4-2-9 0zM22 5q-5-2-9 0v16q4-2 9 0Z" fill="url(#rail-guide)"/>
    <path d="M4 3q4-1.8 7 1v14q-3-2-7-1zM20 3q-4-1.8-7 1v14q3-2 7-1z" fill="#b4eafa"/>
    <path d="M16 2h3v7l-1.5-1.5L16 9z" fill="#3896d3"/>`,
  settings: menuGradient('settings', '#e3edf8', '#94a4bc', '#586881') + `
    <g fill="url(#rail-settings)" fill-rule="evenodd">
    <path d="M19.14 12.94a7.1 7.1 0 0 0 0-1.88l2.03-1.58a.5.5 0 0 0 .12-.61l-1.92-3.32a.5.5 0 0 0-.59-.22l-2.39.96a7 7 0 0 0-1.62-.94l-.36-2.54a.48.48 0 0 0-.48-.41h-3.84a.48.48 0 0 0-.47.41l-.36 2.54a7 7 0 0 0-1.62.94l-2.39-.96a.48.48 0 0 0-.59.22L2.74 8.87a.48.48 0 0 0 .12.61l2.03 1.58a7.1 7.1 0 0 0 0 1.88l-2.03 1.58a.5.5 0 0 0-.12.61l1.92 3.32a.5.5 0 0 0 .59.22l2.39-.96a7 7 0 0 0 1.62.94l.36 2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54a7 7 0 0 0 1.62-.94l2.39.96a.5.5 0 0 0 .59-.22l1.92-3.32a.5.5 0 0 0-.12-.61zM12 15.6a3.6 3.6 0 1 1 0-7.2 3.6 3.6 0 0 1 0 7.2z"/></g>
    <circle cx="12" cy="12" r="4.3" stroke="#717f9c" stroke-width="1.6" fill="none"/>`,
  widen: '<path d="M5.6 5.4 12.2 12l-6.6 6.6-1.6-1.6 5-5-5-5z"/><path d="M12.6 5.4 19.2 12l-6.6 6.6-1.6-1.6 5-5-5-5z"/>',
}
const menuIcon = name => '<svg viewBox="0 0 24 24" aria-hidden="true">' + MENU_ICON[name] + '</svg>'
const buttonLabel = (name, label) => actionIcon(name) + '<span>' + esc(label) + '</span>'

// Help opens outside the current editor. Only the workspace scope and a fixed handbook anchor travel.
const handbookTopics = {
  startCard: ['start-a-card-from-jobs', 'Start a card from Jobs'],
  connections: ['connections-and-external-trigger-previews', 'Set up a connection'],
  access: ['test-access-to-a-project', 'Test project access'],
  external: ['preview-external-triggers', 'Preview external triggers'],
  triggers: ['where-new-cards-come-in', 'Choose where cards enter'],
  triggerOverview: ['manage-workspace-triggers', 'Manage workspace triggers'],
  workspace: ['workspaces-own-the-boards', 'Choose workspace storage'],
  templates: ['templates-and-updates', 'Manage template updates'],
  repository: ['connect-a-repository', 'Connect a repository'],
  board: ['create-or-copy-a-board', 'Create a board'],
  agents: ['standalone-agents', 'Set up an agent'],
  skills: ['assign-skills-and-edit-their-source', 'Choose a skill and its scope'],
  quality: ['check-a-skill', 'Check a skill'],
  metrics: ['read-metrics', 'Read Insights and card metrics'],
  optimize: ['optimize-flows', 'Optimize a skill'],
  evaluate: ['evaluate-jobs', 'Interpret an evaluation'],
  memory: ['remember-a-decision', 'Save a board decision'],
  routes: ['route-and-approval-fields', 'Configure routes and approvals']
}
function handbookHelp(topic) {
  const [anchor, title] = handbookTopics[topic]
  const label = esc(title + ' · Open handbook in a new tab')
  const scope = activeWorkspace ? '?scope=' + encodeURIComponent(activeWorkspace) : ''
  return `<a class="handbook-help" href="/guide${scope}#${anchor}" target="_blank" rel="noopener noreferrer" aria-label="${label}" title="${label}">
    <svg aria-hidden="true" viewBox="0 0 24 24"><circle cx="12" cy="12" r="9.25"/><path d="M9.3 9a2.75 2.75 0 1 1 4.1 2.4c-.9.5-1.4 1-1.4 2.1M12 17v.1"/></svg></a>`
}
function dialogHeading(title, topic, id = '') {
  return `<div class="help-heading"><h2${id ? ' id="' + esc(id) + '"' : ''}>${esc(title)}</h2>${handbookHelp(topic)}</div>`
}

// One request per click: the button shows that it works and ignores further clicks until the
// request settles.
async function once(button, work, form = null) {
  if (button.getAttribute('aria-busy') === 'true') return
  // Commands that share a payload must not race each other or accept edits mid-save.
  const peers = form ? [...form.elements].filter(el => el !== button && !el.disabled) : []
  for (const control of peers) control.disabled = true
  button.setAttribute('aria-busy', 'true')
  button.disabled = true
  try { return await work() }
  finally {
    button.removeAttribute('aria-busy')
    button.disabled = false
    for (const control of peers) control.disabled = false
  }
}

// The one confirmation for every action that interrupts, removes or publishes something: what happens,
// then yes or no. The safe choice has the focus, and a double-click on the opening button cannot reach
// the yes button.
function confirmAction({title, html, yes, icon, no, tone = 'danger', match}) {
  return new Promise(resolve => {
    const dialog = document.createElement('dialog')
    dialog.className = 'skill-editor confirm'
    dialog.setAttribute('role', 'alertdialog')
    dialog.setAttribute('aria-labelledby', 'confirm-title')
    dialog.setAttribute('aria-describedby', 'confirm-body')
    dialog.innerHTML = '<form method="dialog"><h2 id="confirm-title"></h2><div id="confirm-body"></div><footer><button class="btn ' + tone + '" value="yes">'
      + buttonLabel(icon, yes) + '</button><button class="btn quiet" value="no">' + buttonLabel('close', no) + '</button></footer></form>'
    dialog.querySelector('h2').textContent = title
    dialog.querySelector('#confirm-body').innerHTML = html
    const form = dialog.querySelector('form'), confirm = form.querySelector('[value=yes]'), cancel = form.querySelector('[value=no]')
    let input, busy = false, ready = false
    const update = () => { confirm.disabled = busy || !ready || !!input && (!input.value || input.value !== match.value) }
    confirm.disabled = true
    if (match) {
      dialog.classList.add('confirm-removal')
      form.querySelector('footer').insertAdjacentHTML('beforebegin',
        '<label><span>Type <strong></strong> to confirm</span><input name="confirmation" autocapitalize="off" autocomplete="off" spellcheck="false"></label><div role="alert"></div>')
      form.querySelector('label strong').textContent = match.value
      input = form.elements.confirmation
      input.oninput = update
      dialog.oncancel = event => { if (busy) event.preventDefault() }
      form.onsubmit = async event => {
        if (event.submitter === cancel && !busy) return
        event.preventDefault()
        update()
        if (confirm.disabled) return
        busy = cancel.disabled = input.readOnly = true
        update()
        confirm.setAttribute('aria-busy','true')
        try {
          await match.send(input.value)
          dialog.close('yes')
        } catch (error) {
          form.querySelector('[role=alert]').textContent = error.message
          busy = cancel.disabled = input.readOnly = false
          confirm.removeAttribute('aria-busy')
          update()
        }
      }
    }
    const timer = setTimeout(() => { ready = true; update() }, 400)
    dialog.onclose = () => { clearTimeout(timer); dialog.remove(); resolve(dialog.returnValue === 'yes') }
    document.body.append(dialog)
    dialog.showModal()
    ;(input || cancel).focus()
  })
}

function confirmRemoval({noun, name, detail, effect, path, body, disconnect = false}) {
  const action = disconnect ? 'Disconnect' : 'Delete'
  return confirmAction({
    title: action + ' ' + noun + '?', icon: disconnect ? 'repo' : 'trash',
    yes: action + ' ' + noun, no: 'Keep ' + noun,
    html: '<p class="metric-note">' + esc(detail) + '</p><p>' + esc(effect) + '</p>',
    match: {value: name, send: async typed => {
      const result = await fetch(path, {method: 'POST', headers: {'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'},
        body: JSON.stringify({...body, name: typed})})
      if (!result.ok) throw Error(await result.text() || 'Could not ' + action.toLowerCase() + ' this ' + noun + '.')
    }}
  })
}

function initMonitor() {
  initQuickAccess()
  $('monitor-body').addEventListener('change',e=>{
    if(!e.target.matches('[data-history-window]')) return
    localStorage.setItem(historyKey(),e.target.value)
    finishedLimit=50
    renderMonitor(visible())
    document.querySelector('[data-history-window]')?.focus()
  })
  const rail = $('factory-rail'), slider = $('rail-slide')
  const views = [...document.querySelectorAll('[data-monitor]')].map(link => link.dataset.monitor)
  const settings = [...document.querySelectorAll('[data-setting]')].map(link => link.dataset.monitor)
  // Collapsed links retain both a tooltip and an accessible name.
  for (const link of rail.querySelectorAll('a')) {
    const label = link.textContent
    link.innerHTML = '<span class="rail-tile">' + menuIcon(link.dataset.monitor || link.dataset.icon) + '</span><span class="rail-name">' + esc(label) + '</span>'
    link.setAttribute('aria-label',label)
  }
  slider.querySelector('.rail-tile').innerHTML = menuIcon('widen')
  const slide = expanded => {
    document.body.classList.toggle('rail-wide', expanded)
    slider.setAttribute('aria-expanded', String(expanded))
    slider.title = expanded ? 'Collapse navigation' : 'Expand navigation'
    slider.setAttribute('aria-label',slider.title)
    slider.querySelector('.rail-name').textContent = expanded ? 'Collapse' : 'Expand'
  }
  const small = matchMedia('(max-width:650px)'), wide = matchMedia('(min-width:1200px)')
  const fitRail = () => {
    const preference = localStorage.getItem('factory.navigation')
    slide(!small.matches && (preference ? preference === 'wide' : wide.matches))
  }
  fitRail()
  small.addEventListener('change',fitRail)
  wide.addEventListener('change',fitRail)
  slider.onclick = () => {
    slide(!document.body.classList.contains('rail-wide'))
    if (innerWidth > 650) localStorage.setItem('factory.navigation', document.body.classList.contains('rail-wide') ? 'wide' : 'rail')
  }
  let currentHash = location.hash
  function navigate(focus) {
    if (!DashboardLibrary.canLeave()) {
      history.replaceState(null, '', currentHash)
      return
    }
    currentHash = location.hash
    // A settings poll still in flight no longer owns the shared page body.
    workspaceRequest++
    DashboardLibrary.leave()
    if (location.hash === '#view-signals') {
      insightsTab='signals'
      localStorage.setItem('factory.insightsTab', insightsTab)
      history.replaceState(null,'','#view-insights')
    }
    const [requested, query] = location.hash.slice(6).split('?')
    const previous = monitorView
    monitorView = location.hash.startsWith('#view-') && views.includes(requested) ? requested : activeWorkspace && !DEMO_MODE && !location.hash ? 'overview' : 'jobs'
    if (!activeWorkspace && !DEMO_MODE) {
      monitorView = 'home'
      document.body.classList.add('workspace-home','monitor-open')
      $('monitor-page').hidden = false
      $('monitor-title').textContent = 'Workspaces'
      $('composer').hidden = true
      if (loaded) renderWorkspaces(true)
      return
    }
    const params = new URLSearchParams(query)
    if (params.get('workspace') && params.get('workspace') !== activeWorkspace) {
      location.replace(workspaceLink(params.get('workspace'),monitorView))
      return
    }
    if(monitorView==='boards' && params.has('board')) {
      selectedWorkspace=params.get('board')
      selectedCardRepo=''
      boardFocus=null
    }
    editor.requested = monitorView === 'editor' && params.has('board') ? activeWorkspace + '/' + params.get('board') : ''
    editor.requestedColumn = editor.requested && params.get('column')
    editor.requestedTrigger = editor.requestedColumn && params.get('trigger')
    editor.requestedStep = editor.requested && params.get('step')
    // Each view draws the page body from scratch: what one view left there is never taken for another's.
    if (monitorView !== previous) {
      if(previous==='agents') FactoryAgents.leave()
      if(previous==='runners'||previous==='health') FactoryRunners.leave()
      if(previous==='insights') FactorySignals.closeGlobal()
      shown.delete($('monitor-body')); $('monitor-body').replaceChildren(); entering = true
    }
    // A job's page belongs to the view it was opened from: another view closes it.
    if (open) closeDrawer()
    document.body.classList.toggle('library-open', ['skills','memory','connections','triggers'].includes(monitorView))
    const inSettings = settings.includes(monitorView)
    document.body.classList.toggle('monitor-open',monitorView !== 'boards')
    document.body.classList.toggle('settings-open',inSettings)
    if (innerWidth <= 650) slide(false)
    for (const link of document.querySelectorAll('[data-monitor], [data-settings]')) {
      if (link.dataset.monitor === monitorView || ('settings' in link.dataset && inSettings)) link.setAttribute('aria-current','page')
      else link.removeAttribute('aria-current')
    }
    BoardControls.navigate(monitorView === 'boards', params)
    $('settings-tabs').hidden = !inSettings
    $('monitor-page').hidden = monitorView === 'boards'
    document.body.classList.toggle('daily-view',dailyView())
    document.body.classList.toggle('home-view',monitorView==='overview')
    $('composer').hidden = monitorView !== 'jobs' && monitorView !== 'overview'
    $('new-card').hidden = DEMO_MODE || monitorView === 'jobs' || dailyView() || !visibleSources().some(r => r.workspaceId && takesDashboardCards(r))
    const current = document.querySelector('[data-monitor][aria-current=page]')
    $('monitor-title').textContent = current.textContent
    if (monitorView === 'insights') $('monitor-title').insertAdjacentHTML('beforeend',handbookHelp('metrics'))
    workspacesShown = ''; finishedLimit = 50
    $('monitor-controls').inert=false
    $('monitor-controls').innerHTML = monitorView === 'insights' ? periodControl() + (DEMO_MODE ? '' : '<button type="button" class="btn" data-optimize>'+buttonLabel('optimize','Optimize')+'</button>') : ''
    renderMonitor(visible())
    playEntrance()
    if (focus && monitorView!=='boards') {
      const title=$('monitor-title')
      title.classList.toggle('keyboard-focus',document.activeElement?.matches(':focus-visible'))
      ;(inSettings ? current : title).focus()
    }
  }
  window.addEventListener('hashchange',()=>navigate(true))
  // The menu entry of the view a job's page was opened from leads back to that view.
  rail.addEventListener('click',e=>{
    if(e.target.closest('[data-monitor=boards]') && !e.metaKey && !e.ctrlKey && !e.shiftKey && !e.altKey) {
      selectedWorkspace = selectedCardRepo = ''
      boardFocus = lastBoard = null
      $('board-search').value = ''
      render()
    }
    if(open && e.target.closest('[data-monitor]')) closeDrawer()
  })
  $('monitor-controls').onclick = e => {
    const optimize = e.target.closest('[data-optimize]')
    if(optimize) return once(optimize, FactoryAgents.optimize)
    const period=e.target.closest('[data-period]')
    if(!period) return
    insightsPeriod=period.dataset.period
    for(const button of $('monitor-controls').querySelectorAll('[data-period]')) button.setAttribute('aria-pressed',String(button===period))
    renderMonitor(visible())
  }
  const pickTab=(id,focus)=>{
    entering=insightsTab!==id||entering
    insightsTab=id
    localStorage.setItem('factory.insightsTab',id)
    renderMonitor(visible())
    playEntrance()
    const selected=$('monitor-body').querySelector('[data-insights-tab="'+id+'"]')
    if(focus) selected?.focus({preventScroll:true})
    selected?.scrollIntoView({block:'nearest',inline:'nearest'})
  }
  // The tabs are one stop for the keyboard: the arrows, Home and End move between them.
  $('monitor-body').onkeydown = e => {
    const tab=e.target.closest('[data-insights-tab]'), ids=INSIGHT_TABS.map(([id])=>id)
    if(!tab || !['ArrowLeft','ArrowRight','Home','End'].includes(e.key)) return
    e.preventDefault()
    const at=ids.indexOf(tab.dataset.insightsTab)
    pickTab(ids[e.key==='Home'?0:e.key==='End'?ids.length-1:(at+(e.key==='ArrowRight'?1:ids.length-1))%ids.length],true)
  }
  $('monitor-body').onclick = e => {
    const tab=e.target.closest('[data-insights-tab]')
    if(tab) {pickTab(tab.dataset.insightsTab,false);return}
    // A whole row of the jobs list leads to the job; its title is the button the keyboard reaches.
    const link=e.target.closest('.monitor-open-job') || (!e.target.closest('a, button') && e.target.closest('.job-row')?.querySelector('.monitor-open-job'))
    if(link) showOnBoard(link.dataset.repo,link.dataset.job)
    const detail=e.target.closest('[data-job-detail]')
    if(detail) return openDrawer(detail.dataset.repo,detail.dataset.job,detail,null,detail.dataset.tab||null)
    const more=e.target.closest('[data-more-filters]')
    if(more) {
      moreFilters=!moreFilters
      renderMonitor(visible())
      $('monitor-body').querySelector('[data-more-filters]').focus()
      return
    }
    const filter=e.target.closest('[data-jobs-filter]')
    const all=e.target.closest('[data-jobs-all]')
    if(all||filter) {
      if(all) for (const [key] of JOB_KINDS) jobsShown.add(key); else pickKind(jobsShown,filter.dataset.jobsFilter)
      finishedLimit=50
      // The list the filter gives rises into place one row after another; a poll redraws it without that.
      jobsEnter=true; renderMonitor(visible()); jobsEnter=false
    }
    if(e.target.closest('.monitor-more')) {finishedLimit+=50;renderMonitor(visible())}
  }
  initComposer()
  navigate(false)
}

const dailyView = () => monitorView==='overview' || monitorView==='inbox'
function attentionRank({job,live,repo}) {
  if(job.stage==='needs-human' || prNeedsHuman(job)) return 0
  if(job.stage==='failed') return 1
  if(job.ended) return Infinity
  if(job.stage==='stopped' || needsYou({job,live}) || contactLost(job) ||
     (live && repo && nowState(job,repo,live)?.hung)) return 2
  return awaitingCli(job)?3:Infinity
}
const inInbox = entry => Number.isFinite(attentionRank(entry))
// A question counts from when it was asked; anything else from its last update.
const attentionAt = job => job.stage==='needs-human' ? waitingSince(job) : job.updated
const byUrgency = (a,b) => attentionRank(a)-attentionRank(b) || ms(attentionAt(a.job))-ms(attentionAt(b.job))

function dailyPage(jobs) {
  if(!loaded) return '<ul class="job-list" aria-busy="true">'+skeletonRows()+'</ul>'
  const sorted = jobs.slice().sort((a,b)=>ms(b.job.updated)-ms(a.job.updated))
  const waiting = sorted.filter(inInbox).sort(byUrgency)
  const section = (name,items,empty,href,limit=4) =>
    '<section class="daily-section"><div class="jobs-head"><h2>'+name+'</h2>'+
    (items.length>limit?'<a href="#view-'+href+'">View all '+items.length+'</a>':'')+'</div>'+
    (items.length?'<ul class="job-list">'+items.slice(0,limit).map(entry=>({entry,status:cardStatus(entry.job,entry.live)})).map(jobRow).join('')+'</ul>'
      :'<p class="note">'+empty+'</p>')+'</section>'
  if(monitorView==='inbox') return section('Needs you',waiting,'No unanswered questions, failed jobs or pending handoffs.','inbox',Infinity)
  return waiting.length?'<a class="needs-pill" href="#view-inbox">'+waiting.length+' need'+(waiting.length===1?'s':'')+' you</a>':''
}

function renderMonitor(jobs) {
  if(monitorView!=='insights' || insightsTab!=='evaluations') Evaluations.invalidate()
  if(monitorView==='home') return
  const scope=repoSources()
  const waiting=allJobs(scope).filter(inInbox).length
  const inboxLink=$('inbox-link')
  inboxLink.dataset.waiting=waiting || ''
  inboxLink.title=waiting?'Inbox ('+waiting+')':'Inbox'
  if(monitorView==='boards') return
  const sources=document.body.matches('.settings-open,.library-open') ? data.repos : dailyView()?scope:visibleSources()
  if(dailyView()) jobs=allJobs(scope)
  const repos=new Set(sources.map(ownerName)), boards=new Set(sources.map(r=>r.workspaceName).filter(Boolean))
  $('monitor-scope').textContent=!loaded?'Loading…':activeWorkspace
    ? (boards.size===1?[...boards][0]:boards.size+' boards')
    : [repos.size===1?[...repos][0]:repos.size+' workspaces', boards.size===1?[...boards][0]:boards.size+' boards'].join(' / ')
  if(monitorView==='connections' || monitorView==='triggers') { FactoryConnections.render(monitorView);return }
  if(monitorView==='health') { if(loaded) FactoryRunners.render(true);return }
  if(monitorView==='agents') { FactoryAgents.render();return }
  if(monitorView==='runners') { FactoryRunners.render();return }
  if(monitorView==='skills' || monitorView==='memory') {
    if (loaded) DashboardLibrary.render(data.repos.filter(r => r.workspaceId))
    return
  }
  if(monitorView==='editor' || monitorView==='cards') {renderBoardEditor();return}
  if(monitorView==='workspaces') {renderWorkspaces();return}
  const signals=monitorView==='insights' && insightsTab==='signals'
  $('monitor-controls').inert=signals
  if(signals){
    const host=$('monitor-body')
    if(!host.querySelector('[data-signal-network]'))
      setHtml(host,insightTabs()+'<section data-signal-network aria-label="Board network"></section>')
    FactorySignals.showGlobal(host.querySelector('[data-signal-network]'),sources,jobs,selectedRepo,selectedWorkspace,now(),DEMO_MODE)
    return
  }
  FactorySignals.closeGlobal()
  if(monitorView==='jobs') {
    offerBoards()
    FactoryRunners.control($('monitor-controls'))
    showComposer(jobs.length > 0)
  }
  const since=insightsPeriod==='all'?-Infinity:now()-Number(insightsPeriod)*86400000
  if(monitorView==='overview') offerBoards()
  const html=dailyView()?dailyPage(jobs):monitorView==='jobs'?jobsPage(jobs):insightsPage(jobs.filter(e=>Date.parse(e.job.created)>=since),jobs)
  const host=$('monitor-body')
  if(shown.get(host)===html) return
  const focused=host.contains(document.activeElement)?document.activeElement:null
  const opener=open?.returnFocus
  const archiveOpen=host.querySelector('[data-archive]')?.open
  const scroll=host.querySelector('.monitor-scroll')?.scrollLeft
  const tabScroll=host.querySelector('.insights-tabs')?.scrollLeft
  setHtml(host,html)
  if(archiveOpen) host.querySelector('[data-archive]')?.setAttribute('open','')
  tick()
  if(scroll && host.querySelector('.monitor-scroll')) host.querySelector('.monitor-scroll').scrollLeft=scroll
  const tabs=host.querySelector('.insights-tabs')
  if(tabs && tabScroll) tabs.scrollLeft=tabScroll
  // Match the action as well as the card. A row can have several buttons for the same job.
  function replacement(control) {
    const identity = [...control.attributes].filter(a => a.name.startsWith('data-') || a.name === 'href')
    if (!identity.length) return null
    const selector = control.matches('.monitor-open-job') ? '.monitor-open-job' : control.localName
    return host.querySelector(selector + identity.map(a => '[' + a.name + '="' + CSS.escape(a.value) + '"]').join(''))
  }
  if(focused) (replacement(focused)||host.querySelector('.monitor-more'))?.focus({preventScroll:true})
  if(opener && !opener.isConnected) open.returnFocus=replacement(opener) || opener
}

function jobLink({job,repo},text='#'+job.id.split('-')[0]+' · '+job.title) {
  return '<button class="monitor-open-job" data-repo="'+esc(repo.id)+'" data-job="'+esc(job.id)+'">'+esc(text)+'</button>'
}

// The jobs, newest first, in one list: those waiting for the owner on top, then the rest still going,
// then the finished ones when they are shown. Each kind has a toggle with its count. A row leads to
// the job's card on its board.
const jobKind = ([state, tone]) => tone === 'warn' ? 'needs' : tone === 'run' ? 'running' : state
// One chip per kind of job, each turned on and off by itself, and a way back to all of them when any is off.
// All comes first and is on while every kind is. With All on, picking a kind shows that kind alone;
// after that each kind turns on and off by itself, and turning the last one off shows all again.
let moreFilters = false
function filterChips(scope,shown,count,label) {
  const tick='<svg class="i tick" viewBox="0 0 24 24" aria-hidden="true"><path d="m5 12.5 4.5 4.5L19 7.5"/></svg>', all=shown.size===JOB_KINDS.length
  const chip=([key,name,tone])=>'<button type="button" class="job-chip tone-'+tone+'" data-'+scope+'-filter="'+key+'" aria-pressed="'+(!all&&shown.has(key))+'">'
    +(!all&&shown.has(key)?tick:'')+'<i></i>'+name+'<span class="count">'+count(key)+'</span></button>'
  const total=JOB_KINDS.reduce((n,[key])=>n+count(key),0)
  return '<div class="jobs-filter" role="group" aria-label="'+label+'"><button type="button" data-'+scope+'-all aria-pressed="'+all+'">'+(all?tick:'')+'All<span class="count">'+total+'</span></button>'
    +JOB_KINDS.map(chip).join('')
    +(scope==='jobs' ? `<button type="button" data-more-filters aria-expanded="${moreFilters}">${moreFilters?'Fewer':'More'} filters</button>` : '')+'</div>'
}
function pickKind(shown,key) {
  if (shown.size===JOB_KINDS.length) { shown.clear(); shown.add(key) }
  else if (shown.has(key)) { shown.delete(key); if (!shown.size) for (const [k] of JOB_KINDS) shown.add(k) }
  else shown.add(key)
}
// Whether the board draws a card in its colour: every card, or the one card picked.
const boardLit = (job, repo) => !boardFocus || boardFocus.repo===repo.id && boardFocus.job===job.id
const boardLitOnly = (job, repo) => !!boardFocus && boardLit(job, repo)
function clearBoardFilter() { boardFocus=null; render() }

// A what-if calculation over the current selection. Never write these rates to the card or budget.
function priceScenario(runs,tool,model,rates,hourly,extra={}) {
  const group = runs.filter(r=>r.tool===tool && r.models?.length===1 && r.models[0]===model)
  const keys = ['inputTokens','outputTokens','cacheReadTokens','cacheWriteTokens']
  const priced = group.filter(r=>usdOf(r)==null && r.estimatedCostUsd==null && r.tokensReported &&
    detailKnown(r,'cacheRead') && detailKnown(r,'cacheWrite') && keys.every(k=>Number.isFinite(r[k]) && r[k]>=0))
  const estimate = priced.reduce((sum,r)=>sum+keys.reduce((cost,key,i)=>cost+r[key]*rates[i],0),0)/1e6
  const timed = group.filter(r=>Number.isFinite(r.durationMs) && r.durationMs>=0)
  const runtime = timed.reduce((sum,r)=>sum+r.durationMs,0)*hourly/3600000
  const parts=[(priced.length?'$'+estimate.toFixed(4):'—')+' estimated token cost · '+priced.length+' of '+group.length+
    ' attempts without a price and with complete usage.',(timed.length?'$'+runtime.toFixed(4):'—')+
    ' runner time · '+timed.length+' timed attempts including concurrent work.']
  const known=n=>Number.isFinite(n) && n>=0
  if(known(extra.hours) && known(extra.rate)) parts.push('$'+(extra.hours*extra.rate).toFixed(4)+' reserved infrastructure (alternative to runner time).')
  if(known(extra.searches) && known(extra.perThousand)) parts.push('$'+(extra.searches*extra.perThousand/1000).toFixed(4)+' searches.')
  return parts.join('\n')
}
let scenarioRuns = []
document.addEventListener('click',e=>{
  if (!e.target.closest('[data-scenario]')) return
  const runs = scenarioRuns
  const choices = [...new Set(runs.filter(r=>r.tool && r.models?.length===1).map(r=>JSON.stringify([r.tool,r.models[0]])))]
  const dialog = document.createElement('dialog')
  dialog.className = 'price-scenario'
  dialog.setAttribute('aria-label','Estimate cost')
  dialog.innerHTML = '<form><h2>Estimate cost</h2><p>Use your rates for the selected period. Only attempts with one reported model qualify. Closing clears the rates. Budgets stay unchanged.</p>'+
    '<label>CLI and model<select>'+choices.map((key,i)=>'<option value="'+i+'">'+esc(JSON.parse(key).join(' / '))+'</option>').join('')+'</select></label>'+
    '<p>USD per million tokens</p>'+['Input','Output','Cache read','Cache write','Runner USD per attempt hour'].map(label=>
      '<label>'+label+'<input type="number" step="any" min="0" max="1000000" required></label>').join('')+
    '<details><summary>Reserved time and searches</summary><p>Enter measured quantities for this period. Include idle time only if billed. Each estimate stands alone.</p>'+
    [['hours','Reserved hours'],['rate','USD per reserved hour'],['searches','Billed searches'],['perThousand','USD per 1,000 searches']].map(([key,label])=>
      '<label>'+label+'<input name="'+key+'" type="number" step="'+(key==='searches'?'1':'any')+'" min="0" max="1000000000"></label>').join('')+'</details>'+
    '<output aria-live="polite"></output><button class="btn">Estimate</button> <button class="btn" type="button">Close</button></form>'
  const form = dialog.querySelector('form')
  form.onsubmit = event=>{
    event.preventDefault()
    const pair = JSON.parse(choices[form.querySelector('select').value])
    const rates = [...form.querySelectorAll('input')].map(field=>field.valueAsNumber)
    const extra=Object.fromEntries([...form.querySelectorAll('details input')].map(field=>[field.name,field.valueAsNumber]))
    if(Number.isFinite(extra.hours)!==Number.isFinite(extra.rate) || Number.isFinite(extra.searches)!==Number.isFinite(extra.perThousand)) {
      form.querySelector('details').open=true
      form.querySelector('output').textContent='Enter both quantity and rate for each option or clear both fields.'
      return
    }
    form.querySelector('output').textContent = priceScenario(runs,...pair,rates,rates[4],extra)
  }
  form.oninput = ()=>form.querySelector('output').textContent=''
  form.querySelector('select').onchange=()=>{
    for(const field of form.querySelectorAll('input')) field.value=''
    form.querySelector('output').textContent=''
  }
  form.querySelector('[type=button]').onclick = ()=>dialog.close()
  dialog.onclose = ()=>dialog.remove()
  document.body.append(dialog)
  dialog.showModal()
})
function cacheShare(runs) {
  let measured=0, prompt=0, cached=0
  for(const r of runs) {
    if(!r.tokensReported || !detailKnown(r,'cacheRead') || !detailKnown(r,'cacheWrite') ||
       ![r.inputTokens,r.cacheReadTokens,r.cacheWriteTokens].every(n=>Number.isFinite(n) && n>=0)) continue
    measured++
    prompt+=r.inputTokens+r.cacheReadTokens+r.cacheWriteTokens
    cached+=r.cacheReadTokens
  }
  return prompt?Math.round(100*cached/prompt)+'% of prompt tokens read from cache ('+measured+'/'+runs.length+' attempts)':'Cache share unknown'
}
function spendingDetail(entries,runs) {
  scenarioRuns = runs
  const simulate = runs.some(r=>r.tool && r.models?.length===1) ? '<button class="btn" data-scenario>Estimate cost</button>' : ''
  function count(label,read) {
    const values = runs.map(read).filter(Number.isFinite)
    return (values.length?values.reduce((sum,n)=>sum+n,0).toLocaleString():'—')+' '+label+' ('+values.length+'/'+runs.length+' attempts)'
  }
  const groups = new Map()
  for (const {job,repo} of entries) {
    const name = [ownerName(repo),repo.workspaceName,cardRepo(job)].filter(Boolean).join(' / ')
    if (!groups.has(name)) groups.set(name,[])
    for (const run of job.steps||[]) if (!isToolRun(run)) groups.get(name).push(run)
  }
  const share=cacheShare(runs)
  const interruptions=runs.filter(r=>FAILED_RUN.includes(r.status) || r.status==='stopped')
  const breakdown = source => [...source].map(([name,group])=>'<p><b>'+esc(name)+'</b> · '+esc(spendBreakdown(group)||'No agent runs')+'</p>')
  return '<section class="panel"><div class="panel-head"><h2>Usage by board and repository</h2>'+simulate+'</div><div class="usage-details">'+
    '<p>'+runs.length+' agent attempts · '+count('reported turns',r=>r.turns)+' · '+count('observed tool calls',r=>r.context?.activity?.calls)+'</p>'+
    '<p>'+count('tokens',tokensOf)+' · '+count('cache read tokens',r=>r.tokensReported && detailKnown(r,'cacheRead')?r.cacheReadTokens:null)+' · '+share+'</p>'+
    breakdown(groups).join('')+(interruptions.length?'<p>Interrupted attempts (included above) · '+esc(spendBreakdown(interruptions))+'</p>':'')+'<p class="note">Estimates are excluded from known cost. Usage alone does not establish a subscription price or infrastructure charge.</p></div></section>'
}

const historyKey=()=> 'factory.history.'+(activeWorkspace || 'demo')
function archived(job,days) {
  return days>0 && job.ended && job.stage!=='failed' && ms(job.ended)<now()-days*86400000
}
function jobsPage(jobs) {
  const days=Number(localStorage.getItem(historyKey()))||0
  const hidden=jobs.filter(e=>archived(e.job,days)).length
  const windowPicker='<label class="history-window">Finished jobs <select data-history-window>'+
    [0,30,90,365].map(n=>'<option value="'+n+'"'+(days===n?' selected':'')+'>'+(n?'Last '+n+' days':'All dates')+'</option>').join('')+
    '</select>'+(hidden?' · '+hidden+' archived in this view. Insights includes all dates.':'')+'</label>'
  // Put requests for attention first and keep each group newest first.
  const priority = row => Number(jobKind(row.status) === 'needs')
  const created=({entry:{job}})=>Date.parse(job.created)||0
  const rows=jobs.map(entry=>({entry,status:cardStatus(entry.job,entry.live)})).sort((a,b)=>priority(b)-priority(a)||created(b)-created(a)||(a.entry.job.id<b.entry.job.id?1:-1))
  const of=key=>rows.filter(row=>jobKind(row.status)===key)
  const finished=rows.filter(row=>jobsShown.has(jobKind(row.status)) && ['done','quiet'].includes(row.status[1]))
  const older=new Set(finished.filter(r=>archived(r.entry.job,days)))
  const archive=older.size?'<details data-archive><summary>Archived jobs ('+older.size+')</summary>'+
    '<p class="note">This filter only changes this view. Saved jobs and statistics are retained.</p>'+
    [...older].slice(0,finishedLimit).map(({entry})=>'<p>'+jobLink(entry)+' · '+esc(cardPlace(entry.repo,entry.job))+' · '+esc(new Date(entry.job.ended).toLocaleDateString())+'</p>').join('')+
    (older.size>finishedLimit?'<button type="button" class="btn monitor-more">Show older archived jobs</button>':'')+'</details>':''
  const recent=finished.filter(r=>!older.has(r))
  for(const row of recent.slice(finishedLimit)) older.add(row)
  const shown=rows.filter(row=>jobsShown.has(jobKind(row.status))&&!older.has(row))
  if(!loaded) return '<div class="jobs-head"><h2>Recent jobs</h2></div><ul class="job-list" aria-busy="true" aria-label="Loading jobs">'+skeletonRows()+'</ul>'
  if(!rows.length) return '<p class="lane-empty jobs-empty">Create your first card above.</p>'
  return '<div class="jobs-head"><h2>Recent jobs</h2>'+filterChips('jobs',jobsShown,key=>of(key).length,'Jobs to show')+'</div>'
    +windowPicker+(shown.length?'<ul class="job-list'+(jobsEnter?' enter':'')+'">'+shown.map(jobRow).join('')+'</ul>'
      :archive?'':'<p class="lane-empty jobs-empty">No job matches these filters.</p>')
    +(recent.length>finishedLimit?'<button type="button" class="btn monitor-more">Show older jobs</button>':'')+archive
}

// A job's status as a round badge at the head of its row, as build pipelines show a run (Azure DevOps,
// GitLab): filled while it runs, needs you or has ended; outlined grey while nothing happens to it.
// Each state has its own mark, so colour is never the only cue; the status chip beside it names it.
const STATUS_BADGE = {
  spin: ['Working', '<circle cx="12" cy="12" r="9" opacity=".25"/><path d="M12 3a9 9 0 0 1 9 9"/><circle cx="12" cy="12" r="2.6" class="fill"/>'],
  ask: ['Needs you', '<path d="M12 6.5v7"/><path d="M12 17.2v.3"/>'],
  wait: ['Waiting', '<path d="M12 7v5l3.2 2"/>'],
  done: ['Done', '<path d="m7.2 12.4 3.2 3.2 6.4-6.8"/>'],
  stop: ['Failed', '<path d="m8 8 8 8M16 8l-8 8"/>'],
  quiet: ['Stopped', '<path d="m7 17 10-10"/>'],
}
const statusBadge = (tone, running, state = '') => {
  const name = running ? 'spin' : state === 'waiting for CLI' ? 'wait' : tone === 'warn' ? 'ask' : tone === 'run' || tone === 'good' ? 'wait' : tone === 'done' ? 'done' : tone === 'stop' ? 'stop' : 'quiet'
  const [label, shape] = STATUS_BADGE[name]
  // The state's class has a prefix of its own: a bare 'spin' took the dashboard's button spinner rules.
  // The badge is the row's state: its shape and colour show it, its name is the state for a screen reader.
  return '<span class="jr-badge is-'+name+'" role="img" aria-label="'+esc(state||label)+'" title="'+esc(state||label)+'"><svg viewBox="0 0 24 24" aria-hidden="true">'+shape+'</svg></span>'
}

const TIME_ICON = {
  when: '<svg class="i" viewBox="0 0 24 24" aria-hidden="true"><rect x="4" y="5" width="16" height="15" rx="2"/><path d="M4 10h16M9 3v4M15 3v4"/></svg>',
  took: '<svg class="i" viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="13.5" r="7"/><path d="M12 10v3.5l2.2 1.6M10 3h4"/></svg>',
}
function jobAction({job,repo,live},tone) {
  if (data.runners && !live && job.actions?.some(a => a.id === 'resume'))
    return actionButton(job,repo,live,true,'Resume…') + FactoryRunners.cliButton(repo,job)
  if (data.runners && live && job.assignment?.runnerName)
    return '<button class="btn runner-detail" data-job-detail data-repo="'+esc(repo.id)+'" data-job="'+esc(job.id)+'" title="Runner status">'+esc(job.assignment.runnerName)+'</button>'
  if (tone !== 'warn' && tone !== 'stop') return ''
  if (awaitingCli(job)) return copyCliButton(repo.id,job.id,true)
  if (prNeedsHuman(job)) return pullRequestLink(job.pullRequest.url)
  if (job.actions?.some(a => a.id === 'answer'))
    return actionButton(job,repo,live,true,job.awaitingRepositoryAt ? 'Choose repository' : 'Respond')
  if (reviewable(job)) return reviewButton(job,repo,true)
  return `<button class="btn" data-job-detail data-repo="${esc(repo.id)}" data-job="${esc(job.id)}">Open card</button>`
}
function jobRow({entry,status:[state,tone]},index=0) {
  const {job,repo,live}=entry, finished=tone==='done'||tone==='quiet'
  const where=job.ended?'':job.workflow?.stepName||job.failedAt||''
  // When it finished (or started) and how long it took, as build pipelines show a run: the exact time is the tooltip.
  const asking=job.stage==='needs-human'
  const attention=dailyView() && inInbox(entry) && attentionAt(job)
  const at=attention||job.ended||job.created, exact=new Date(at).toLocaleString(undefined,{dateStyle:'medium',timeStyle:'short'})
  const duration=job.ended?'<span title="Time from start to finish">'+TIME_ICON.took+span(Date.parse(job.ended)-Date.parse(job.created))+'</span>':''
  const verb=attention?(asking?'asked ':'updated '):job.ended?'':'started '
  const times='<div class="jr-time"><span class="jr-when" title="'+(attention?(asking?'Asked ':'Updated '):job.ended?'Finished ':'Started ')+esc(exact)+'">'+TIME_ICON.when+verb+since(at)+' ago</span>'
    +duration+'</div>'
  const current=finished?null:nowState(job,repo,live), running=!!current?.last && live
  const [,kind,filterTone]=JOB_KINDS.find(([key])=>key===jobKind([state,tone]))
  const label=kind.toLowerCase()===state ? kind : kind+' · '+state[0].toUpperCase()+state.slice(1)
  const chip='<span class="job-chip c-state tone-'+filterTone+'"><i aria-hidden="true"></i>'+esc(label)+'</span>'
  const [number,...rest]=job.id.split('-'), slug=rest.join('-')
  const action = jobAction(entry,tone) || Evaluations.button(entry)
  const why=dailyView() && inInbox(entry) && (contactLost(job)||current?.hung) ? '<span class="jr-issue">'+esc(nextAction(entry))+'</span>' : ''
  // Active: an agent works on it, or it waits for the owner's answer to a question or an approval. A
  // stopped or failed job waits for nothing: it has no frame.
  const asks=!running&&tone==='warn'&&state!=='stopped'&&state!=='waiting for CLI'
  return '<li class="job-row tone-'+tone+(job.stage==='rejected'?' struck':'')+(running?' running':'')+(asks?' asks':'')+'" style="--i:'+Math.min(index,8)+';--tc:'+(Object.hasOwn(TYPES,job.type)?'var(--t-'+job.type+')':'var(--muted)')+';--run:'+(Object.hasOwn(TYPES,job.type)?'var(--t-'+job.type+')':'var(--accent)')+'">'+statusBadge(tone,running,state)
    +'<div class="jr-main"><div class="jr-id"><span class="jr-type" title="'+esc(typeName(job.type))+'">'+typeIcon(job.type)+'</span><b>#'+esc(number)+'</b>'+(slug?' '+esc(slug):'')+' · '+esc(cardPlace(repo,job))+'</div>'
    +jobLink(entry,job.title)
    +'<div class="jr-status">'+chip+startedBy(job)+(where?'<span class="jr-where">'+esc(where)+'</span>':'')+rowNow(current)+why+'</div></div>'
    +'<div class="jr-side">'+action+'</div>'+times+'</li>'
}

// Who started a job, as a tag with a person icon: empty when git had no user name.
function startedBy(job) {
  const creator = job.interactions?.find(a => a.action === 'created')?.actor
  const name = creator || job.startedBy
  const label = creator ? 'Started by ' : 'Runner owner · '
  return name ? '<span class="jr-by" title="'+label+esc(name)+'">'+icon('human')+esc(name)+'</span>' : ''
}

// A row's status in one short line: who runs and what they did last, or the start of the question.
// The model and how long ago the agent was heard from are left to the tooltip.
function rowNow(state) {
  if(!state) return ''
  if(state.question) return '<p class="jr-now" title="'+esc(state.question)+'">'+esc(state.question)+'</p>'
  const {live,last,names,model,what,hung}=state, who=names+(model?' · '+model:''), heard=last.lastEventAt||last.started
  // The tooltip's time is filled in by tick(), as the visible times are: the row's HTML stays the same between polls.
  const [shown,before,at,after]=!live?[' stopped '+since(heard)+' ago — last: '+esc(what),who+' stopped ',heard,' ago — last: '+what]
    :hung?[' — no output for '+since(hung.lastEventAt||hung.started)+': '+esc(what),who+' — no output for ',hung.lastEventAt||hung.started,': '+what]
    :[' — '+esc(what),who+' · active ',heard,' ago — '+what]
  return '<p class="jr-now'+(hung?' stall':'')+'" data-title-since="'+esc(at)+'" data-before="'+esc(before)+'" data-after="'+esc(after)+'"><b>'+esc(names)+'</b>'+shown+'</p>'
}

// Recorded wall time per card. Simultaneous agents occupy the same time.
function activeMillis(entry) {
  return occupiedMillis([entry],Date.parse(entry.job.created),Date.parse(entry.job.ended)||now())
}

function occupiedMillis(entries,start,end) {
  const periods=entries.flatMap(({job,live})=>(job.steps||[]).map(s=>[Date.parse(s.started),s.ended?Date.parse(s.ended):live && s.status==='running'?end:NaN]))
  const valid=periods.map(([a,b])=>[Math.max(a,start),Math.min(b,end)]).filter(([a,b])=>Number.isFinite(b-a)&&b>=a).sort((a,b)=>a[0]-b[0])
  if(!valid.length) return null
  let total=0, until=-Infinity
  for(const [a,b] of valid){total+=Math.max(0,b-Math.max(a,until));until=Math.max(b,until)}
  return total
}

// Insights uses the cards in view. Overview has the key figures, Spending what the CLIs
// reported per day and per model, Agents each agent's and tool's record, and Cards each card.
const PERIODS=[['7','7 days'],['14','14 days'],['30','30 days'],['all','All time']]
const periodControl=()=>'<span class="period-label" id="period-label">Cards created</span><span class="seg" role="group" aria-labelledby="period-label">'
  +PERIODS.map(([key,label])=>'<button type="button" data-period="'+key+'" aria-pressed="'+(insightsPeriod===key)+'">'+label+'</button>').join('')+'</span>'
// Who made the model a run used, read from the model's name, or from the CLI when the run named none.
// The marks are plain shapes of our own, not the companies' logos.
const OWNERS={
  anthropic:['Anthropic','<path d="M12 3v18M3 12h18M5.6 5.6l12.8 12.8M18.4 5.6 5.6 18.4" stroke-width="2.4"/>'],
  openai:['OpenAI','<path d="M12 2.5 20.2 7.25v9.5L12 21.5l-8.2-4.75v-9.5Z"/><path d="M12 7.5l3.9 2.25v4.5L12 16.5l-3.9-2.25v-4.5Z"/>'],
  google:['Google','<path d="M12 2c.6 5.2 4.8 9.4 10 10-5.2.6-9.4 4.8-10 10-.6-5.2-4.8-9.4-10-10 5.2-.6 9.4-4.8 10-10Z" fill="currentColor" stroke="none"/>'],
  other:['Another or unknown maker','<circle cx="12" cy="12" r="8"/><circle cx="12" cy="12" r="2.5" fill="currentColor" stroke="none"/>'],
  tool:['Tool, no model','<path d="M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z"/>'],
}
function ownerOf(run) {
  if(isToolRun(run)) return 'tool'
  const model=(run.models?.[0]||'').toLowerCase()
  if(/claude|opus|sonnet|haiku/.test(model)) return 'anthropic'
  if(/gpt|codex|^o\d/.test(model)) return 'openai'
  if(/gemini/.test(model)) return 'google'
  return 'other'
}
const ownerMark=owner=>'<span class="owner" data-owner="'+owner+'" role="img" title="'+OWNERS[owner][0]+'" aria-label="'+OWNERS[owner][0]+'"><svg viewBox="0 0 24 24" aria-hidden="true">'+OWNERS[owner][1]+'</svg></span>'
const usd=value=>value===null?'—':'$'+value.toFixed(2)
const notReported='<span class="unreported">not reported</span>'
const panel=(title,note,body,foot)=>'<section class="panel"><div class="panel-head"><h2>'+title+'</h2>'+(note?'<span class="panel-note">'+note+'</span>':'')+'</div>'+body+(foot?'<p class="metric-note">'+foot+'</p>':'')+'</section>'

// The days the charts cover: the period chosen, or the last thirty for all time. Today comes last.
function chartDays() {
  const count=insightsPeriod==='all'?30:Number(insightsPeriod), today=new Date(now())
  today.setHours(0,0,0,0)
  return Array.from({length:count},(_,i)=>{const day=new Date(today);day.setDate(today.getDate()-(count-1-i));return day})
}
function perDay(runs,days,value) {
  const sums=new Map(days.map(day=>[day.toDateString(),0]))
  for(const run of runs) {
    const key=new Date(run.started).toDateString(), amount=value(run)
    if(sums.has(key) && amount) sums.set(key,sums.get(key)+amount)
  }
  return [...sums.values()]
}
function sparkline(values) {
  if(!values.some(v=>v>0)) return ''
  const top=Math.max(...values), step=120/Math.max(1,values.length-1)
  const line=values.map((v,i)=>(i*step).toFixed(1)+','+(31-28*v/top).toFixed(1)).join(' ')
  return '<svg class="metric-spark" viewBox="0 0 120 34" preserveAspectRatio="none" aria-hidden="true"><polygon points="0,34 '+line+' 120,34" fill="currentColor" opacity=".14"/><polyline points="'+line+'" fill="none" stroke="currentColor" stroke-width="1.6" vector-effect="non-scaling-stroke"/></svg>'
}
const tile=(label,value,note,values)=>'<div class="metric"><span>'+label+'</span><div class="metric-top"><strong>'+value+'</strong>'+(values?sparkline(values):'')+'</div><small class="metric-note">'+note+'</small></div>'

function insightTabs(){
  return '<div class="d-tabs insights-tabs" role="tablist" aria-label="Insights">'+INSIGHT_TABS.map(([id,label])=>'<button type="button" class="d-tab" role="tab" data-insights-tab="'+id+'" aria-selected="'+(insightsTab===id)+'"'
    +(insightsTab===id?'':' tabindex="-1"')+'>'+label+'</button>').join('')+'</div>'
}

function insightsPage(entries,all=entries) {
  const rows=entries.map(entry=>{
    const {job}=entry, events=job.events||[], ended=Date.parse(job.ended), start=Date.parse(job.created)
    const elapsed=(ended||now())-start, active=activeMillis(entry)
    // A card logs every human pause, including the one an ESCALATE outcome leads to.
    const escalations=entry.quality?.questions ?? events.filter(e=>e.asksOwner).length
    const changes=entry.quality?.changes ?? events.filter(e=>e.outcome==='CHANGES' || e.text.startsWith('Human requested changes:')).length
    return {entry,ended,elapsed,active,escalations,changes,returns:stepReturns(job)}
  }).sort((a,b)=>b.elapsed-a.elapsed)
  const tabs=insightTabs()
  if(!loaded) return tabs+'<div aria-busy="true" aria-label="Loading insights">'+skeletonTiles()+'</div>'
  if(!rows.length) return tabs+'<p class="lane-empty">No cards match this repository, board and creation period.</p>'
  if(insightsTab==='evaluations') return tabs+Evaluations.insights(entries)
  if(insightsTab==='quality') return tabs+Quality.page(entries)
  const days=chartDays(), runs=entries.flatMap(e=>e.job.steps||[]), agentRuns=runs.filter(s=>!isToolRun(s))
  const closed=rows.filter(r=>Number.isFinite(r.ended)).map(r=>r.elapsed).sort((a,b)=>a-b)
  const timed=rows.filter(r=>r.active!==null), cost=money(runs)
  const delivered=rows.filter(r=>Number.isFinite(r.ended) && cardStatus(r.entry.job,r.entry.live)[0]==='done').length
  const reported=runs.filter(s=>s.tokensReported), count=key=>reported.reduce((sum,s)=>sum+Number(s[key]||0),0)
  const read=count('cacheReadTokens'), prompt=count('inputTokens')+read+count('cacheWriteTokens'), tokens=prompt+count('outputTokens')
  const cache=cacheShare(agentRuns)
  // What a finished card really costs: the cards that were cancelled or rejected on the way are paid for too.
  const finished=rows.filter(r=>Number.isFinite(r.ended) && r.entry.job.stage!=='rejected')
  const waits=entries.flatMap(humanWaits).sort((a,b)=>a-b), clean=finished.filter(r=>r.returns===0)
  const closedRuns=rows.filter(r=>Number.isFinite(r.ended)).flatMap(r=>r.entry.job.steps||[])
  const incomplete=closedRuns.some(r=>!isToolRun(r) && usdOf(r)===null)
  const closedCost=incomplete?null:money(closedRuns)
  const unpriced=agentRuns.filter(s=>usdOf(s)===null).length
  const spend=tile('Known cost',cost===null?'—':'$'+cost.toFixed(2)+(unpriced?'+':''),(agentRuns.length-unpriced)+' of '+agentRuns.length+' agent runs priced',perDay(runs,days,usdOf))
    +tile('Cost per finished card',closedCost===null||!finished.length?'—':'$'+(closedCost/finished.length).toFixed(2),incomplete?'Missing prices for closed jobs':finished.length+' finished · includes cancelled and rejected cards')
    +tile('Tokens',reported.length?compact(tokens):'—',reported.length+' of '+agentRuns.length+' agent runs · '+(reported.length?compact(prompt)+' in · '+compact(count('outputTokens'))+' out · '+cache:'no token data'),perDay(reported,days,tokensOf))
  if(insightsTab==='spending') return tabs+'<div class="metric-grid">'+spend+'</div>'+spendingDetail(entries,agentRuns)+spendChart(agentRuns,days)+modelsTable(agentRuns)
  if(insightsTab==='agents') return tabs+(membersTable(runs)||'<p class="lane-empty">No agent has run on these cards yet.</p>')
  if(insightsTab==='prs') return tabs+pullRequestsTable(entries)
  if(insightsTab==='health') return tabs+changeHistory(entries)
  if(insightsTab==='cards') return tabs+cardsTable(rows)
  let html=tabs+'<div class="metric-grid">'+spend+tile('Median wait for you',waits.length?span(median(waits)):'—',waits.length+' answered questions')+'</div>'
    +'<div class="metric-grid">'+tile('Cards',rows.length,rows.filter(r=>r.entry.job.type==='task').length+' tasks · '+closed.length+' closed',perDay(entries.map(e=>({started:e.job.created})),days,()=>1))
    +tile('Delivered',closed.length?Math.round(100*delivered/closed.length)+'%':'—',delivered+' of '+closed.length+' closed cards done')
    +tile('Median time to close',closed.length?span(median(closed)):'—','Creation to closure · '+closed.length+' cards')
    +tile('Recorded active time',timed.length?span(timed.reduce((s,r)=>s+r.active,0)):'—','Agent and tool time · '+timed.length+' cards')
    +tile('Finished without a return',finished.length?Math.round(100*clean.length/finished.length)+'%':'—',clean.length+' of '+finished.length+' never went back to an earlier step')
    +tile('Escalations',rows.reduce((s,r)=>s+r.escalations,0),'Times a card stopped for a human')
    +tile('Change requests',rows.reduce((s,r)=>s+r.changes,0),'Recorded requests for rework')+'</div>'+typesChart(all,days)
  const efforts=new Map()
  for(const {entry} of rows) for(const run of entry.job.steps||[]) {
    const name=run.workspaceRun?.stepName || run.step
    const end=Date.parse(run.ended) || (entry.live && run.status==='running' ? now() : NaN)
    const duration=end-Date.parse(run.started)
    if(duration>0) efforts.set(name,(efforts.get(name)||0)+duration)
  }
  const ranked=[...efforts].sort((a,b)=>b[1]-a[1]).slice(0,5)
  if(ranked.length) html+=panel('Where agents spent time','Top five by agent duration','<div class="effort-chart">'+ranked.map(([name,time])=>
    '<div class="effort-row"><span>'+esc(name)+'</span><i style="width:'+100*time/ranked[0][1]+'%"></i><b>'+span(time)+'</b></div>').join('')+'</div>',
    'Parallel agents each contribute their own time. Archived runs use their recorded role.')
  return html
}

// Which kinds of card the factory worked on, day by day: each type a layer in its own colour. A card
// counts on every day it was open, so one created and finished the same day counts too, and one
// created before the period still counts on the days it stayed open.
const CHART_TYPES=[['story','Stories'],['bug','Bugs'],['issue','Issues'],['task','Tasks'],['job','Other']]
const typeTone=type=>type==='job'?'var(--muted)':'var(--t-'+type+')'
function typesChart(entries,days) {
  // All time starts on the day of the first card, a week at least, rather than with empty weeks.
  if(insightsPeriod==='all' && entries.length) {
    const first=new Date(Math.min(...entries.map(e=>Date.parse(e.job.created)).filter(Number.isFinite)))
    first.setHours(0,0,0,0)
    const count=Math.max(7,Math.round((days.at(-1)-first)/86400000)+1)
    days=Array.from({length:count},(_,i)=>{const day=new Date(days.at(-1));day.setDate(day.getDate()-(count-1-i));return day})
  }
  const start=days[0].getTime(), dayEnd=day=>day.getTime()+86400000, open=[]
  for(const {job} of entries) {
    const created=Date.parse(job.created), ended=Date.parse(job.ended)||now()
    if(created<dayEnd(days.at(-1)) && ended>=start) open.push({type:Object.hasOwn(TYPES,job.type)?job.type:'job',created,ended})
  }
  if(!open.length) return panel('Cards by type','','<p class="lane-empty">No card was open in these days.</p>')
  const layers=CHART_TYPES.filter(([type])=>open.some(c=>c.type===type)).map(([type,label])=>({type,label,
    values:days.map(day=>open.filter(c=>c.type===type && c.created<dayEnd(day) && c.ended>=day.getTime()).length),cards:open.filter(c=>c.type===type).length}))
  const totals=days.map((_,i)=>layers.reduce((sum,l)=>sum+l.values[i],0)), highest=Math.max(...totals), peak=totals.indexOf(highest)
  // Room above the highest day for its label; the axis ends at a round whole number.
  const top=[1,10,100,1000,10000].flatMap(p=>[1,1.2,1.5,2,2.5,3,4,5,6,8].map(m=>m*p)).find(v=>Number.isInteger(v) && v>=Math.max(1,highest*1.15))||highest
  const date=day=>day.toLocaleDateString([],{day:'numeric',month:'short'}), every=Math.max(1,Math.ceil(days.length/7))
  const x=i=>(i+.5)*100/days.length, y=v=>(100-100*v/top).toFixed(2)
  // The first and last day reach the plot's edges, so each layer fills the whole width.
  const edge=values=>[[0,values[0]],...values.map((v,i)=>[x(i),v]),[100,values.at(-1)]]
  let below=days.map(()=>0)
  const shapes=layers.map(layer=>{
    const above=below.map((v,i)=>v+layer.values[i]), line=edge(above).map(([px,v])=>px.toFixed(2)+','+y(v)).join(' ')
    const base=edge(below).reverse().map(([px,v])=>px.toFixed(2)+','+y(v)).join(' ')
    below=above
    return '<g style="--tc:'+typeTone(layer.type)+'"><polygon points="'+line+' '+base+'"/><polyline points="'+line+'" vector-effect="non-scaling-stroke"/></g>'
  }).join('')
  const say=i=>date(days[i])+' · '+totals[i]+' open'+layers.filter(l=>l.values[i]).map(l=>', '+l.values[i]+' '+l.label.toLowerCase()).join('')
  const side=x(peak)<15?'start':x(peak)>85?'end':'mid'
  return panel('Cards by type','Open each day · '+(insightsPeriod==='all'?'since '+date(days[0]):'last '+days.length+' days'),
    '<div class="type-keys">'+layers.map(l=>'<span class="type-key" style="--tc:'+typeTone(l.type)+'"><i></i>'+l.label+' <b>'+l.cards+'</b></span>').join('')+'</div>'
    +'<div class="bars area" role="img" aria-label="'+esc('Open cards per day by type from '+date(days[0])+' to '+date(days.at(-1))+', at most '+highest+' on '+date(days[peak]))+'"><div class="bars-axis" aria-hidden="true"><span style="top:0">'+top+'</span>'
    +(top%2?'':'<span style="top:50%">'+top/2+'</span>')+'<span style="top:100%">0</span></div>'
    +'<div class="bars-plot"><svg viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true">'+shapes+'</svg>'
    +(highest?'<span class="area-peak '+side+'" style="left:'+x(peak)+'%;top:'+y(highest)+'%">'+highest+' · '+esc(date(days[peak]))+'</span>':'')
    +days.map((_,i)=>'<i class="area-day" title="'+esc(say(i))+'"></i>').join('')+'</div>'
    +'<div class="bars-days" aria-hidden="true">'+days.map((day,i)=>'<span>'+((days.length-1-i)%every?'':esc(date(day)))+'</span>').join('')+'</div></div>',
    'A card counts on every day it was open, also the day it was created or finished. The number by a type is how many of its cards were open in these days.')
}

// Each observation compares one pair of commits. Never add counts from different
// repositories or interpret an unavailable measurement as a zero.
function changeHistory(entries) {
  const columns={lines:'Lines',comments:'Comment lines',duplicates:'Duplicate windows',projects:'Projects',
    cycles:'Projects in cycles',boundaries:'Forbidden edges',fanin:'Max fan-in',fanout:'Max fan-out'}
  const samples=[]
  for(const entry of entries) for(const event of entry.job.events||[]) {
    if(typeof event.comparison!=='string' || event.comparison.length>1024) continue
    const [base,head,...pairs]=event.comparison.split(' ')
    if(![base,head].every(id=>/^[a-f0-9]{40}([a-f0-9]{24})?$/.test(id))) continue
    const counts=new Map()
    for(const pair of pairs) {
      const match=/^([a-z]+)=([0-9]{1,10}|\?)\/([0-9]{1,10}|\?)$/.exec(pair)
      if(match && Object.hasOwn(columns,match[1])) counts.set(match[1],match.slice(2))
    }
    if(counts.size) samples.push({entry,at:new Date(event.at),base,head,counts})
  }
  samples.sort((a,b)=>b.at-a.at)
  const measured=new Set(samples.map(s=>s.entry)).size
  const note=measured+' of '+entries.length+' cards reported · '+samples.length+' comparisons'
  if(!samples.length) return panel('Code health',note,'<p class="lane-empty">No code health comparisons reported for these cards.</p>')
  function cell(pair) {
    if(!pair) return '<td class="num">'+notReported+'</td>'
    const [a,b]=pair, delta=Number(b)-Number(a)
    const change=Number.isFinite(delta)?(delta>0?'+':'')+delta:'unmeasured'
    return '<td class="num">'+(a==='?'?'—':a)+' → '+(b==='?'?'—':b)+'<br><small>'+change+'</small></td>'
  }
  const header='<th>Card and revision</th>'+Object.values(columns).map(label=>'<th class="num">'+label+'</th>').join('')
  const body=samples.map(({entry,at,base,head,counts})=>'<tr><td>'+jobLink(entry)+'<br><small title="'+base+' → '+head+'">'
    +esc(at.toLocaleString())+' · '+base.slice(0,8)+' → '+head.slice(0,8)+'</small></td>'
    +Object.keys(columns).map(key=>cell(counts.get(key))).join('')+'</tr>').join('')
  return panel('Code health',note,'<div class="monitor-scroll"><table class="monitor-table"><thead><tr>'+header
    +'</tr></thead><tbody>'+body+'</tbody></table></div>',
    'Newest first · Base → checked commit, with change below. Reported counts from retained card events. Duplicate windows flag repeated text for review.')
}

// One row per provider URL across the selected cards. An update or re-review is still the same PR.
function pullRequestsTable(entries) {
  const groups=new Map()
  for(const entry of entries) for(const pr of entry.pullRequests||[]) {
    if(!/^https:\/\//i.test(pr.url)) continue
    const key=pr.url.toLowerCase()
    const group=groups.get(key)||{url:pr.url,entries:[],facts:[]}
    group.entries.push(entry)
    group.facts.push(pr)
    groups.set(key,group)
  }
  const prs=[...groups.values()].map(({url,entries,facts})=>{
    const human=facts.some(f=>f.review==='human'), automatic=facts.some(f=>f.review==='automatic')
    const mode=human?'Human':automatic?'Automatic':'Unknown'
    const state=facts.some(f=>f.state==='merged')?'merged':facts.some(f=>f.state==='closed')?'closed':'unconfirmed'
    const opened=Math.min(...facts.map(f=>Date.parse(f.openedAt)).filter(Number.isFinite))
    const ended=Math.max(...facts.filter(f=>f.state===state).map(f=>Date.parse(f.finishedAt)).filter(Number.isFinite))
    const elapsed=ended>=opened?ended-opened:null
    const active=elapsed===null?null:occupiedMillis(entries,opened,ended)
    return {url,entries,mode,state,opened,elapsed,active,created:facts.some(f=>f.created),changes:facts.some(f=>f.changesRequested)}
  }).sort((a,b)=>b.opened-a.opened)
  const timed=prs.filter(p=>p.elapsed!==null)
  const count=fn=>prs.filter(fn).length
  function duration(label,mode) {
    const times=timed.filter(p=>!mode||p.mode===mode).map(p=>p.elapsed).sort((a,b)=>a-b)
    return tile(label,times.length?span(median(times)):'—',times.length+' with both timestamps')
  }
  const summary=tile('PRs created',count(p=>p.created),prs.length+' distinct PRs reported')
    +tile('Human review required',count(p=>p.mode==='Human'),count(p=>p.changes)+' with requested changes')
    +tile('Automatic',count(p=>p.mode==='Automatic'),count(p=>p.mode==='Unknown')+' with unknown review mode')
    +duration('Median time to finish')+duration('Median · human review','Human')+duration('Median · automatic','Automatic')
  const rows=prs.map(p=>{
    const name=decodeURIForDisplay(p.url.slice(8))
    const when=Number.isFinite(p.opened)?esc(new Date(p.opened).toLocaleString()):'Opening time unknown'
    const link='<a href="'+esc(p.url)+'" target="_blank" rel="noopener noreferrer">'+esc(name)+' '+actionIcon('external')+'</a>'
    const time=ms=>'<td class="num">'+(ms===null?'—':span(ms))+'</td>'
    return '<tr><td>'+link+'<br><small>'+when+(p.created?' · created':' · linked')+'</small></td>'
      +'<td>'+p.mode+(p.changes?'<br><small>Changes requested</small>':'')+'</td><td>'+p.state+'</td>'
      +time(p.elapsed)+time(p.active)+time(p.active===null?null:p.elapsed-p.active)
      +'<td>'+p.entries.map(e=>jobLink(e)).join('<br>')+'</td></tr>'
  }).join('')
  const table='<div class="monitor-scroll"><table class="monitor-table"><thead><tr><th>Pull request</th><th>Review</th><th>Finish</th>'
    +'<th class="num">Elapsed</th><th class="num">Active</th><th class="num">Other time</th><th>Card</th></tr></thead><tbody>'+rows+'</tbody></table></div>'
  return '<div class="metric-grid">'+summary+'</div>'+panel('Pull requests',
    count(p=>p.state==='merged')+' merged · '+count(p=>p.state==='closed')+' closed without merge · '+count(p=>p.state==='unconfirmed')+' finish unconfirmed',
    rows?table:'<p class="lane-empty">No pull requests reported for these cards.</p>',
    'Selected by card creation date. Reported opening to merge or closure, including rework. Active counts overlapping runs once. Other time includes review, queues and gaps in recorded activity. Missing times are excluded from medians.')
}

function decodeURIForDisplay(url) {
  try {return decodeURI(url)} catch {return url}
}

// Every card in view, the longest first: how long it took, how much of that was work, and what it cost.
function cardsTable(rows) {
  let html='<div class="monitor-scroll"><table class="monitor-table"><thead><tr><th>Card</th><th class="num">Elapsed</th><th>Active</th><th class="num">Step visits</th>'
    +'<th class="num">Step returns</th><th class="num">Changes</th><th class="num">Cost</th>'+(DEMO_MODE?'':'<th>Learning report</th>')+'</tr></thead><tbody>'
  for(const r of rows) {
    const {job,repo}=r.entry, cost=money(job.steps||[]), type=Object.hasOwn(TYPES,job.type)?job.type:null
    const progress='<td class="num">'+esc(job.workflow?.visit||'—')+'</td>'
    html+='<tr><td><div class="who"><span class="agent-icon"'+(type?' style="color:var(--t-'+type+')"':'')+' title="'+esc(typeName(job.type))+'">'+icon(type||'job')+'</span>'+jobLink(r.entry)
      +'<small>'+esc(cardPlace(repo,job)+' · '+(job.decision==='cancelled'?'cancelled':job.stage))+'</small></div></td><td class="num">'+span(r.elapsed)+'</td><td>'
      +(r.active===null?'—':span(r.active)+'<span class="active-meter"><i style="width:'+Math.min(100,r.active/Math.max(1,r.elapsed)*100)+'%"></i></span>')+'</td>'+progress
      +'<td class="num">'+r.returns+'</td><td class="num">'+r.changes+'</td><td class="num">'+usd(cost)+'</td>'
      +(DEMO_MODE?'':'<td><a href="/api/learning?repo='+encodeURIComponent(repo.id)+'&amp;job='+encodeURIComponent(job.id)+'" download="learning-'+esc(job.id)+'.json" aria-label="Download learning report for '+esc(job.title)+'">JSON '+actionIcon('download')+'</a></td>')+'</tr>'
  }
  return panel('Cards',rows.length+' cards · longest first',html+'</tbody></table></div>',
    'Active time counts overlapping intervals once per card. Elapsed time includes waiting. Counts use retained events across each card’s journey.')
}

const median=sorted=>(sorted[Math.floor(sorted.length/2)]+sorted[Math.floor((sorted.length-1)/2)])/2

// How long each question waited: from the pause to the owner's answer, change request or cancellation.
function humanWaits({job}) {
  const waits=[]
  let asked=null
  for(const ev of job.events||[]) {
    if(ev.asksOwner) asked=Date.parse(ev.at)
    else if(asked!==null && /^(Human |Cancelled by user)/.test(ev.text)) {waits.push(Date.parse(ev.at)-asked);asked=null}
  }
  return waits
}

const outcomeTone=outcome=>/^(PASS|APPROVED?|MERGED|ACCEPT(ED)?|DONE|COMPLETED?|READY.*|OK)$/i.test(outcome)?'ok'
  :/CHANGES|BLOCKED|REJECT|NEEDS/i.test(outcome)?'warn':/ASK|ESCALATE|APPROVAL/i.test(outcome)?'ask':/FAIL|ERROR/i.test(outcome)?'stop':''

// One row per agent or tool across the cards in view: who made its models, what it costs, how long it
// takes, what it returns and how often it had to be stopped. The place to see which agent or skill set
// earns its cost.
function membersTable(runs) {
  const members=new Map()
  for(const run of runs.filter(r=>r.workspaceRun && !r.step.startsWith('consult-'))) {
    const key=(run.tool==='tool'?'tool ':'')+(run.agent||run.step)
    const row=members.get(key)||members.set(key,{name:run.agent||run.step,tool:run.tool==='tool',icon:run.workspaceRun.icon,runs:[],outcomes:new Map(),skills:new Set(),owners:new Set()}).get(key)
    row.runs.push(run)
    row.owners.add(ownerOf(run))
    if(run.outcome) row.outcomes.set(run.outcome,(row.outcomes.get(run.outcome)||0)+1)
    for(const skill of run.skills||[]) row.skills.add(skill)
  }
  if(!members.size) return ''
  const stopped=run=>['stalled','looping','timeout','error','stopped'].includes(run.status)
  const rows=[...members.values()].map(row=>{
    const times=row.runs.map(r=>r.durationMs).filter(Number.isFinite).sort((a,b)=>a-b), cost=money(row.runs)
    return {...row,cost,unpriced:row.tool?0:row.runs.filter(r=>usdOf(r)===null).length,time:times.length?median(times):null,stops:row.runs.filter(stopped).length}
  }).sort((a,b)=>(b.cost||0)-(a.cost||0) || b.runs.length-a.runs.length)
  const glyph=row=>configuredIcon(row.icon)||icon(Object.hasOwn(ICON,row.name)?row.name:row.tool?'gate':'reviewer')
  return panel('Agents','Which agent earns its cost','<div class="monitor-scroll"><table class="monitor-table"><thead><tr><th>Agent</th><th>Model makers</th><th class="num">Runs</th><th class="num">Cost</th><th class="num">Median time</th><th>Outcomes</th><th class="num">Stopped or failed</th></tr></thead><tbody>'
    +rows.map(row=>'<tr><td><div class="who"><span class="agent-icon">'+glyph(row)+'</span><span>'+esc(row.name)+'</span><small>'+esc(row.tool?'tool, no model':[...row.skills].join(', ')||'no skills assigned')+'</small></div></td>'
      +'<td><span class="owners">'+[...row.owners].map(ownerMark).join('')+'</span></td><td class="num">'+row.runs.length+'</td><td class="num">'
      +(row.tool?'—':row.cost===null?notReported:usd(row.cost)+(row.unpriced?'+':''))+'</td><td class="num">'+(row.time===null?'—':span(row.time))+'</td><td><span class="chips">'
      +([...row.outcomes].sort((a,b)=>b[1]-a[1]).map(([outcome,n])=>'<span class="tag '+outcomeTone(outcome)+'">'+esc(outcome)+' '+n+'</span>').join('')||'—')+'</span></td><td class="num">'+(row.stops||'—')+'</td></tr>').join('')
    +'</tbody></table></div>','Runs since outcomes were recorded per run show their outcome. Earlier runs count in cost and time only. Advice runs are left out.')
}

// What the CLIs reported per day over the chart's days, the days without any spend included.
function spendChart(runs,days) {
  const priced=runs.filter(r=>usdOf(r)!==null)
  if(!priced.length) return panel('Spend per day','','<p class="lane-empty">No prices reported for these runs.</p>')
  const values=perDay(priced,days,usdOf), total=values.reduce((sum,v)=>sum+v,0), highest=Math.max(...values)
  // The axis ends at a round amount above the highest day: 1, 2 or 5 times a power of ten.
  const power=highest>0?10**Math.floor(Math.log10(highest)):1, top=[1,2,5,10].map(m=>m*power).find(v=>v>=highest)
  const axis=v=>'$'+(Number.isInteger(v)?v:v.toFixed(2))
  const date=day=>day.toLocaleDateString([],{day:'numeric',month:'short'}), every=days.length<=7?1:days.length<=14?2:5
  const first=days[0].getTime(), unpriced=runs.filter(r=>usdOf(r)===null && Date.parse(r.started)>=first).length
  return panel('Spend per day','Last '+days.length+' days · <b>'+usd(total)+'</b>'+(unpriced?' · '+unpriced+' runs unreported':''),
    '<div class="bars" role="img" aria-label="'+esc('Spend per day over the last '+days.length+' days, '+usd(total)+' in total')+'"><div class="bars-axis" aria-hidden="true"><span style="top:0">'+axis(top)+'</span><span style="top:50%">'+axis(top/2)+'</span><span style="top:100%">$0</span></div>'
    +'<div class="bars-plot">'+values.map((v,i)=>'<div class="bar" title="'+esc(date(days[i])+' · '+usd(v))+'">'+(v?'<i style="height:'+100*v/top+'%"></i>':'')+'</div>').join('')+'</div>'
    +'<div class="bars-days" aria-hidden="true">'+days.map((day,i)=>'<span>'+((days.length-1-i)%every?'':esc(date(day)))+'</span>').join('')+'</div></div>',
    'By the day each run started. Excludes runs without prices.')
}

// One row per Adapter and model: who made it, how often it ran, what it read and wrote, what it cost and its
// share of the spend. The place to see whether a cheaper model would do.
function modelsTable(runs) {
  const name=run=>run.models?.length>1?'Multiple models':modelOf(run)
  const models=new Map()
  for(const run of runs) {
    const key=(run.tool||'')+'\n'+name(run)
    ;(models.get(key)||models.set(key,[]).get(key)).push(run)
  }
  if(!models.size) return ''
  const tokens=(list,key)=>list.length && (key!=='cacheReadTokens' || list.every(s=>detailKnown(s,'cacheRead')))?compact(list.reduce((sum,run)=>sum+Number(run[key]||0),0)):'—', all=money(runs)
  const rows=[...models.values()].map(list=>{
    const times=list.map(r=>r.durationMs).filter(Number.isFinite).sort((a,b)=>a-b), priced=list.filter(r=>usdOf(r)!==null), cost=money(list)
    return {run:list[0],list,reported:list.filter(r=>r.tokensReported),cost,unpriced:list.length-priced.length,perRun:cost===null?null:cost/priced.length,time:times.length?median(times):null}
  }).sort((a,b)=>(b.cost||0)-(a.cost||0) || b.list.length-a.list.length)
  return panel('Models','Spend by adapter and model','<div class="monitor-scroll"><table class="monitor-table"><thead><tr><th>Adapter and model</th><th class="num">Runs</th><th class="num">Tokens in</th><th class="num">Tokens out</th><th class="num">Cache reads</th><th class="num">Cost</th><th class="num">Per run</th><th class="num">Median time</th><th class="num">Share of spend</th></tr></thead><tbody>'
    +rows.map(row=>'<tr><td><div class="who">'+ownerMark(row.run.models?.length>1?'other':ownerOf(row.run))+'<code>'+esc(name(row.run))+'</code><small>'+esc(row.run.tool||'Adapter unknown')+'</small><small>'+esc(spendBreakdown(row.list))+'</small></div></td><td class="num">'+row.list.length+'</td><td class="num">'
      +tokens(row.reported,'inputTokens')+'</td><td class="num">'+tokens(row.reported,'outputTokens')+'</td><td class="num">'+tokens(row.reported,'cacheReadTokens')+'</td><td class="num">'
      +(row.cost===null?notReported:usd(row.cost)+(row.unpriced?'+<small>'+row.unpriced+' unreported</small>':''))+'</td><td class="num">'+usd(row.perRun)+'</td><td class="num">'+(row.time===null?'—':span(row.time))+'</td><td class="num">'
      +(row.cost===null||!all?'—':'<span class="share"><i><b style="width:'+100*row.cost/all+'%"></b></i>'+Math.round(100*row.cost/all)+'%</span>')+'</td></tr>').join('')
    +'</tbody></table></div>','A run with multiple models counts once. Its spend stays together. Token counts include reporting runs only. Requested models are unconfirmed.')
}

function stepReturns(job) {
  const seen=new Set()
  let board=job.workflow.workspace, returns=0, last=null, answered=false
  const start=job.steps?.find(s=>s.workspaceRun?.visit===1)?.workspaceRun
  if(start) {last=JSON.stringify([start.workspace||board,start.stepId]);seen.add(last)}
  for(const ev of job.events||[]) {
    if(ev.text.startsWith('Transferred from ')) board=ev.text.split(' ').at(-1)
    if(ev.text.startsWith('Human answered:')) answered=true
    if(!ev.text.startsWith('Entered ')) continue
    const key=JSON.stringify([ev.workspace||board,ev.stepId||ev.text.slice(8)])
    // A step that asked a question goes on where it stopped once it is answered.
    if(seen.has(key) && !((answered || ev.delayed) && key===last)) returns++
    seen.add(key);last=key;answered=false
  }
  return returns
}

// Each workspace and the repositories it works in. Every board of a workspace takes cards for its
// repositories. A repository belongs to one workspace: adding it to another moves it there.
const workspaceLink = (id,view='jobs') => '/?workspace='+encodeURIComponent(id)+'#view-'+view

function setWorkspaceName(name) {
  $('workspace-name').textContent=name
}

async function workspaceList() {
  const response=await fetch('/api/workspaces',{cache:'no-store'})
  if(!response.ok) throw Error(await response.text()||'unavailable')
  return response.json()
}

function workspaceOrigin(ws) {
  return ws.repositoryRoot
    ? `<span class="ws-origin repo" title="${esc(ws.workspaceFolder)}">REPO</span>`
    : '<span class="ws-origin" title="Stored in Kugg’s workspace folder">GLOBAL</span>'
}

function workspaceRemoveButton(ws, compact = false) {
  const action = ws.repositoryRoot ? 'Disconnect' : 'Delete'
  return `<button type="button" class="btn quiet ws-remove" data-ws-delete aria-label="${action} workspace ${esc(ws.name)}">
    ${buttonLabel(ws.repositoryRoot ? 'repo' : 'trash', compact ? action : action + ' workspace')}</button>`
}

async function removeWorkspace(ws) {
  const disconnect = !!ws.repositoryRoot
  const removed = await confirmRemoval({
    noun:'workspace', name:ws.name, disconnect,
    detail:disconnect ? ws.workspaceFolder : 'Global · ' + ws.id + ' · ' + ws.boards.length + (ws.boards.length === 1 ? ' board' : ' boards'),
    effect:disconnect
      ? 'This disconnects the workspace from this machine and pauses its schedules. All repository files stay in place. You can reopen it later.'
      : 'Kugg will archive this workspace, including its boards, cards, drafts and skills, and stop its schedules. Linked repositories stay on disk. You cannot undo this here.',
    path:'/api/workspaces/' + encodeURIComponent(ws.id) + '/delete', body:{repositoryRoot:ws.repositoryRoot}
  })
  if (removed) location.replace('/')
}

function workspaceProblem(ws) {
  if (!ws.loadError) return ''
  return `<div class="be-alert ws-problem" role="alert">
    <b>Workspace could not be loaded</b>
    <p>${esc(ws.loadError)}</p>
    <p>Check that the folder is accessible. For YAML errors, run <code>kugg lint .</code> in the workspace folder on the server. Fix the source and restart Kugg.</p>
    <a href="/guide/wiki/yaml">Check workspace YAML</a>
  </div>`
}

function workspaceRow(ws,view) {
  const jobs=allJobs(data.repos.filter(r=>r.teamId===ws.id))
  const waiting=jobs.filter(inInbox).length
  const running=jobs.filter(e=>jobKind(cardStatus(e.job,e.live))==='running').length
  return `<section class="skill-group ws-summary" data-workspace="${esc(ws.id)}">
    <h2><a class="ws-open" draggable="false" href="${workspaceLink(ws.id,view || (ws.boards.length?'overview':'workspaces'))}">${actionIcon('workspace')} ${esc(ws.name)}</a> ${workspaceOrigin(ws)}
    <small>${ws.repositoryRoot?esc(ws.repositories[0].name)+' · ':''}${ws.boards.length} ${ws.boards.length===1?'board':'boards'} · ${ws.repositories.length} ${ws.repositories.length===1?'repository':'repositories'} · ${esc(workspaceUpdateLabel(ws))}</small></h2>
    <div class="ws-counts">${waiting?`<span>${waiting} need${waiting===1?'s':''} you</span>`:''}<small>${running} running</small></div>
    <div class="ws-shortcuts">
      ${ws.boards.length ? `<a class="btn" href="${workspaceLink(ws.id)}">${actionIcon('jobs')} Jobs</a>
      <a class="btn" href="${workspaceLink(ws.id,'boards')}">${icon('board')} Boards</a>` :
      `<a class="btn primary" href="${workspaceLink(ws.id,'workspaces')}">${icon('board')} Set up a board</a>
      <a class="btn" href="${workspaceLink(ws.id,'health')}">${actionIcon('health')} Health</a>`}
      ${workspaceRemoveButton(ws,true)}
    </div><small role="status"></small>${workspaceProblem(ws)}</section>`
}

async function removeBoard(board, ws) {
  const inherited = ws.inheritedBoards?.includes(board.workspaceId)
  const effect = 'Kugg will archive this board, its cards and draft. Other boards and Git branches stay in place.'
    + (ws.repositoryRoot ? ' This edits the workspace YAML in your checkout.' : '')
    + (inherited ? ' Template updates will no longer restore this board.' : '')
  const removed = await confirmRemoval({
    noun:'board', name:board.workspaceName, detail:ws.name + ' · ' + board.id, effect,
    path:'/api/board-editor/delete', body:{id:board.id, repositoryRoot:ws.repositoryRoot}
  })
  if (removed) {
    if (monitorView === 'editor') location.replace('#view-workspaces')
    await pollLoop()
    await renderWorkspaces(true)
  }
}

function workspaceBoards(ws) {
  const boards=data.repos.filter(r=>r.teamId===ws.id)
  return `<h2>Boards <small>${loaded ? boards.length : 'Loading…'}</small></h2>
      <p class="ws-actions"><button type="button" class="btn" data-ws-board>${buttonLabel('plus','New board')}</button></p>
      ${boards.map(b=>`<div class="ws-row">${icon('board')}<span class="ws-name">${esc(b.workspaceName)}</span><small>${esc(b.workspaceId)}</small><span class="ws-link-state">${ws.inheritedBoards?.includes(b.workspaceId)?"Inherited":"Independent"}</span>
        <div class="ws-board-actions">
          <a class="btn" data-edit-board="${esc(b.id)}" href="#view-editor?board=${encodeURIComponent(b.workspaceId)}">${buttonLabel('edit','Edit board')}</a>
          <button type="button" class="btn ws-remove" data-delete-board="${esc(b.id)}" aria-label="Delete board ${esc(b.workspaceName)}">${buttonLabel('trash','Delete board')}</button>
        </div></div>`).join('')}`
}

function workspaceOverview(ws) {
  return `<section class="skill-group" data-workspace="${esc(ws.id)}">
    <h2>${actionIcon('workspace')} ${esc(ws.name)} ${workspaceOrigin(ws)}</h2>
    ${ws.workspaceFolder?'<p class="metric-note ws-path">'+esc(ws.workspaceFolder)+'</p>':''}
    ${workspaceProblem(ws)}
    <p class="metric-note">${esc(workspaceUpdateLabel(ws))}. ${ws.inheritedBoards?.length?'Only inherited boards receive future template updates.':'Your boards stay as you edit them.'}</p>
    <p class="ws-actions"><button type="button" class="btn" data-ws-rename="${esc(ws.id)}" data-name="${esc(ws.name)}">${buttonLabel('edit','Edit workspace')}</button>
      ${workspaceRemoveButton(ws)}</p>
    <p role="status" class="metric-note"></p></section>
    <section class="skill-group" id="ws-boards"></section>
    <section class="skill-group"><h2>Repositories <small>${ws.repositories.length}</small></h2>
      <p class="ws-actions" ${ws.repositoryRoot?'hidden':''}><button type="button" class="btn" data-repo-add="${esc(ws.id)}" data-name="${esc(ws.name)}">${buttonLabel('plus','Add repository')}</button></p>
      ${ws.repositories.map(r=>`<div class="ws-row">${actionIcon('repo')}<span class="ws-name" title="${esc(r.identity)}">${esc(r.name)}</span><small>${r.path?esc(r.path)+(r.present?'':' · not on this machine'):esc(r.identity)+' · runner'}</small>
        <button type="button" class="btn ws-remove" ${ws.repositoryRoot?'hidden':''} data-repo-remove="${esc(ws.id)}" data-path="${esc(r.path)}" data-identity="${esc(r.identity)}" data-name="${esc(r.name)}" title="Remove repository" aria-label="Remove ${esc(r.name)}">${buttonLabel('trash','Remove')}</button></div>`).join('') || '<p>No repository yet. A card that needs one waits until one is chosen.</p>'}
      <p role="status" class="metric-note"></p></section>`
}

async function renderWorkspaces(force=false) {
  const host=$('monitor-body'), home=monitorView==='home'
  if(DEMO_MODE){setHtml(host,'<p class="lane-empty">The demo has no workspaces to change.</p>');return}
  if(!home && monitorView!=='workspaces') return
  const request=++workspaceRequest
  let list
  try { list=await workspaceList() }
  catch(error) {
    if(request===workspaceRequest) {
      workspacesShown=''
      setHtml(host,'<p>Could not read the workspaces: '+esc(error.message)+'</p><button class="btn" data-ws-retry>Retry</button>')
      host.querySelector('[data-ws-retry]').onclick=()=>renderWorkspaces(true)
    }
    return
  }
  if(request!==workspaceRequest) return
  if(home) {
    const waiting=allJobs().filter(inInbox)
    const requested=location.hash.slice(6).split('?')[0]
    const view=[...document.querySelectorAll('[data-monitor]')].some(a=>a.dataset.monitor===requested)?requested:null
    const missing=new URLSearchParams(location.search).has('missing')
    const html=(missing?'<p role="alert">Workspace unavailable. Choose another workspace.</p>':'')
      +'<p class="metric-note">'+(list.length?'Choose a workspace to open Home and start a job.':'Create a workspace to set up your first board.')+'</p>'
      +list.map(ws=>workspaceRow(ws,view)).join('')
    const key=html+waiting.length
    if(key===workspacesShown && !force) return
    workspacesShown=key
    setHtml($('monitor-controls'),'<button type="button" class="btn" data-home-inbox>'+icon('intake')+' Inbox ('+waiting.length+')'+'</button><button type="button" class="btn" data-ws-new>'+buttonLabel('plus','New workspace')+'</button>')
    $('monitor-controls').querySelector('[data-ws-new]').onclick=event=>openNewWorkspaceDialog(event.currentTarget,list)
    setHtml(host,html)
    for(const row of host.querySelectorAll('[data-workspace]')) {
      row.draggable=list.length>1
      row.onclick=event=>{if(!event.target.closest('a,button,.ws-problem')) row.querySelector('.ws-open').click()}
      row.querySelector('[data-ws-delete]').onclick=()=>removeWorkspace(list.find(ws=>ws.id===row.dataset.workspace))
    }
    bindWorkspaceOrder(host)
    playEntrance()
    return
  }
  const ws=list.find(item=>item.id===activeWorkspace)
  if(!ws) {location.replace('/?missing='+encodeURIComponent(activeWorkspace));return}
  setWorkspaceName(ws.name)
  // Board data can arrive during an Edit workspace click. Keep the workspace
  // controls attached when only the board list changes.
  const html=workspaceOverview(ws), boards=workspaceBoards(ws)
  if(html+boards===workspacesShown && !force) return
  workspacesShown=html+boards
  setHtml(host,html)
  setHtml($('ws-boards'),boards)
  playEntrance()
  host.querySelector('[data-ws-board]').onclick=event=>openNewBoard(event.currentTarget)
  host.querySelector('[data-ws-delete]').onclick=()=>removeWorkspace(ws)
  for (const button of host.querySelectorAll('[data-delete-board]')) {
    const board = data.repos.find(b=>b.id===button.dataset.deleteBoard)
    button.onclick=()=>removeBoard(board,ws)
  }
  for(const add of host.querySelectorAll('[data-repo-add]')) add.onclick=()=>openRepositoryDialog(add,()=>renderWorkspaces(true))
  const rename=host.querySelector('[data-ws-rename]')
  rename.onclick=()=>openRenameDialog(rename,ws)
  for(const remove of host.querySelectorAll('[data-repo-remove]')) remove.onclick=()=>once(remove,async()=>{
    const sure=await confirmAction({title:'Remove this repository from the workspace?',icon:'trash',yes:'Yes, remove it',no:'No, keep it',
      html:'<p><b>'+esc(remove.dataset.name)+'</b> leaves the workspace. Its cards stay on the boards, and all checkout files stay in place.</p>'})
    if(!sure) return
    const result=await saveWorkspaceRepository({workspace:remove.dataset.repoRemove,path:remove.dataset.path,runnerRepository:remove.dataset.path?undefined:remove.dataset.identity,remove:true})
    if(!result.ok) {remove.closest('section').querySelector('[role=status]').textContent=await result.text();return}
    const section=remove.dataset.repoRemove
    await renderWorkspaces(true)
    $('monitor-body').querySelector('[data-repo-add="'+CSS.escape(section)+'"]')?.focus()
  })
}

function bindWorkspaceOrder(host) {
  const rows=[...host.querySelectorAll('[data-workspace]')]
  bindOrderedRows(rows,'[data-workspace][draggable=true]',async (row,target,after)=>{
    await moveInWorkspace({workspace:row.dataset.workspace,target:target.dataset.workspace,after})
    await renderWorkspaces(true)
  },row=>host.querySelector('[data-workspace="'+CSS.escape(row.dataset.workspace)+'"] .ws-open'))
}

async function moveInWorkspace(body) {
  const result=await fetch('/api/workspaces/move',{method:'POST',
    headers:{'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'},body:JSON.stringify(body)})
  if(!result.ok) throw Error(await result.text())
}

// Keep the panel under the pointer. A space of the same size moves through the list,
// so neighbouring panels can animate between their old and new layout positions.
function liftPanel(panel,event,items) {
  const box=panel.getBoundingClientRect(), offsetX=event.clientX-box.left, offsetY=event.clientY-box.top
  const space=document.createElement('div')
  space.className='sort-space'
  space.style.cssText=`width:${box.width}px;height:${box.height}px;margin:${getComputedStyle(panel).margin};flex:none`
  const originalStyle=panel.getAttribute('style')
  const animations=new Map()
  // The actual panel follows dragover events, including its frame, in place of the native drag image.
  event.dataTransfer.setDragImage(document.createElement('canvas'),0,0)
  function follow(e) {
    if(!panel.isConnected){finish();return}
    panel.style.left=(e.clientX-offsetX)+'px'
    panel.style.top=(e.clientY-offsetY)+'px'
  }
  panel.before(space)
  panel.classList.add('sort-lifted')
  Object.assign(panel.style,{width:box.width+'px',height:box.height+'px',left:box.left+'px',top:box.top+'px'})
  document.addEventListener('dragover',follow,true)
  function place(parent,before) {
    if(space.parentNode===parent && (space.nextSibling===before || space===before)) return
    const peers=items.filter(el=>el!==panel && el.isConnected)
    const old=peers.map(el=>el.getBoundingClientRect())
    for(const animation of animations.values()) animation.cancel()
    animations.clear()
    parent.insertBefore(space,before)
    if(matchMedia('(prefers-reduced-motion: reduce)').matches) return
    peers.forEach((el,i)=>{
      const rect=el.getBoundingClientRect(), dx=old[i].left-rect.left, dy=old[i].top-rect.top
      if(dx || dy) animations.set(el,el.animate([{translate:dx+'px '+dy+'px'},{translate:'0 0'}],{duration:180,easing:'ease-out'}))
    })
  }
  function finish(keep=false) {
    document.removeEventListener('dragover',follow,true)
    for(const animation of animations.values()) animation.cancel()
    if(keep && space.isConnected) space.before(panel)
    space.remove()
    panel.classList.remove('sort-lifted')
    if(originalStyle===null) panel.removeAttribute('style')
    else panel.setAttribute('style',originalStyle)
  }
  return {space,place,finish}
}

function bindOrderedRows(rows,handle,save,focusTarget) {
  if(rows.length<2) return
  const parent=rows[0].parentNode
  let dragged=null, lifted=null, destination=null, saving=false
  async function move(row,target,after) {
    if(saving || !target || target===row) return
    saving=true
    const focused=row.contains(document.activeElement)
    const status=row.querySelector('[role=status]')
    status.textContent=''
    try {
      await save(row,target,after)
    } catch(error) {
      const next=rows[rows.indexOf(row)+1]
      if(next) next.before(row)
      else rows.at(-2).after(row)
      status.textContent=error.message
    } finally {
      saving=false
      if(focused) focusTarget(row)?.focus()
    }
  }
  function finish(commit) {
    if(!lifted) return
    const row=dragged, to=destination
    lifted.finish(commit && !!to)
    dragged=lifted=destination=null
    if(commit && to) move(row,to.row,to.after)
  }
  // Delegate drops to the list: the pointer may be over the vacated space.
  parent.ondragover=event=>{
    if(!lifted) return
    const row=rows.find(item=>item.contains(event.target))
    if(!row && event.target!==lifted.space) return
    event.preventDefault()
    if(!row || row===dragged) return
    const box=row.getBoundingClientRect(), after=event.clientY>=box.top+box.height/2
    destination={row,after}
    lifted.place(parent,after ? row.nextSibling : row)
  }
  parent.ondrop=event=>{
    if(!lifted) return
    const inside=event.target===lifted.space || rows.some(row=>row.contains(event.target))
    event.preventDefault()
    finish(inside)
  }
  for(const [index,row] of rows.entries()) {
    let fromControl=false
    row.onpointerdown=event=>{fromControl=!!event.target.closest('button:not([draggable=true]),input,select,textarea,a:not(.ws-open)')}
    row.ondragstart=event=>{
      if(saving || fromControl || !event.target.closest(handle)){event.preventDefault();return}
      event.dataTransfer.effectAllowed='move'
      event.dataTransfer.setData('text/plain',row.dataset.board || row.dataset.workspace)
      dragged=row
      lifted=liftPanel(row,event,rows)
    }
    row.ondragend=()=>finish(false)
    row.onkeydown=event=>{
      if(!event.altKey || !['ArrowUp','ArrowDown'].includes(event.key)) return
      event.preventDefault()
      const down=event.key==='ArrowDown'
      move(row,rows[index+(down?1:-1)],down)
    }
  }
}

function workspaceTemplateName(id) {
  if (id==='github-factory') return 'GitHub Factory'
  return id.split('-').map(word=>word==='ux'?'UX':word.charAt(0).toUpperCase()+word.slice(1)).join(' ')
}

function workspaceUpdateLabel(ws) {
  if(ws.mode==='invalid') return 'Workspace settings unavailable'
  return ws.inheritedBoards?.length ? 'Inherits from '+ws.templates.map(workspaceTemplateName).join(', ') : 'Independent'
}

function workspaceTemplateOptions(ws,creation=false) {
  const sets=ws?.templateSets??{enterprise:['orchestrator','bug-factory','dark-factory','ux-factory']}
  return [...Object.keys(sets),...(ws?.availableTemplates??['dark-factory','github-factory','bug-factory','ux-factory'])].map(id=>{
    const count=sets[id]?.length||1
    return '<option value="'+esc(id)+'">'+esc(workspaceTemplateName(id))+(creation?' template':'')+' · '+count+(count===1?' board':' boards')+'</option>'
  }).join('')
}

function inheritanceControl() {
  return '<label class="ws-inherit"><input type="checkbox" name="inherit"><span><strong>Inherit template updates</strong><small data-inherit-hint></small></span></label>'
}

function updateInheritanceHint(form,repo) {
  form.querySelector('[data-inherit-hint]').textContent=form.elements.inherit.checked
    ? 'Apply the selected template now. Future updates can replace edits to inherited boards.'+(repo?' This updates files in your Git checkout.':'')
    : 'Keep an independent copy. Your edits are safe from template updates.'
}

function openNewWorkspaceDialog(trigger,list) {
  const dialog=document.createElement('dialog')
  dialog.className='skill-editor'
  dialog.setAttribute('aria-labelledby','ws-new-title')
  dialog.classList.add('ws-dialog')
  const copies=list.filter(ws=>ws.boards.length)
  dialog.innerHTML='<form>'+dialogHeading('New workspace','workspace','ws-new-title')
    +'<label><span>Name</span><input name="name" required maxlength="100" class="prose" placeholder="Workspace name"></label>'
    +'<label><span>Storage</span><select name="storage"><option value="global">Global · on this machine</option><option value="repo">Repo · create in a Git repository</option><option value="open">Repo · open existing workspace</option></select></label>'
    +'<label hidden><span data-folder-label>Repository folder</span><input name="repositoryFolder" class="mono" spellcheck="false"><small data-folder-hint></small></label>'
    +'<label><span>Start with</span><select name="from"><optgroup label="Templates">'+workspaceTemplateOptions(list[0],true)+'</optgroup><optgroup label="Without a template"><option value="#empty">Empty workspace</option>'
    +(copies.length?'<option value="#copy">Copy an existing workspace</option>':'')+'</optgroup></select></label>'
    +'<label hidden><span>Workspace to copy</span><select name="copyFrom">'+copies.map(ws=>'<option value="'+esc(ws.id)+'">'+esc(ws.name)+'</option>').join('')+'</select><small>Your copy is independent. Repositories stay with the original workspace.</small></label>'
    +'<div class="ws-template"><small data-preset></small>'+inheritanceControl()+'</div>'
    +'<p role="status"></p><footer><button type="submit" class="btn primary"></button><button type="button" class="btn quiet apart">' + buttonLabel('close','Cancel') + '</button></footer></form>'
  const form=dialog.querySelector('form'), status=form.querySelector('[role=status]'), save=form.querySelector('[type=submit]')
  const {storage,repositoryFolder,from,copyFrom,inherit}=form.elements
  const updateStorage=()=>{
    const repo=storage.value!=='global', open=storage.value==='open'
    repositoryFolder.closest('label').hidden=!repo
    repositoryFolder.required=repo
    repositoryFolder.placeholder=open?'~/src/orders/.kugg/workspaces/orders':'~/src/orders'
    form.querySelector('[data-folder-label]').textContent=open?'Workspace folder':'Repository folder'
    form.querySelector('[data-folder-hint]').textContent=open?'Select a trusted workspace under .kugg/workspaces/ on this machine.':'Choose the Git checkout root. Kugg saves definitions under .kugg/workspaces/ and locks this workspace to the repository.'
    form.elements.name.closest('label').hidden=from.closest('label').hidden=open
    form.elements.name.required=!open
    copyFrom.closest('label').hidden=open || from.value!=='#copy'
    form.querySelector('.ws-template').hidden=open || from.value.startsWith('#')
    form.querySelector('[data-preset]').textContent=({
      enterprise:'One intake for defects, designs and delivery. Dark Factory plans, builds and tests, opens the PR, reviews and merges.',
      'github-factory':'Checks CI before review and after merge. Requires strict branch protection and a personal runner with gh, KUGG_GITHUB_PR_REPOSITORY and KUGG_GITHUB_MERGE_REPOSITORY.',
      'bug-factory':'Reproduce the problem, fix the cause and verify the original case before delivery.',
      'ux-factory':'Compare design proposals, request changes and approve a brief for implementation.'
    })[from.value] ?? 'Advanced flow with separate preparation, checks and specialist reviews.'
    updateInheritanceHint(form,repo)
    save.innerHTML=open?buttonLabel('folder','Open workspace'):buttonLabel('plus','Create workspace')
    status.textContent=''
  }
  from.onchange=()=>{inherit.checked=false;updateStorage()}
  storage.onchange=inherit.onchange=updateStorage
  updateStorage()
  form.querySelector('footer [type=button]').onclick=()=>dialog.close()
  dialog.onclose=()=>{dialog.remove();if(trigger.isConnected)trigger.focus()}
  form.onsubmit=async event=>{
    event.preventDefault()
    await once(save,async()=>{
      const openExisting=storage.value==='open'
      const source=openExisting?'':from.value
      const usingTemplate=!openExisting && !source.startsWith('#')
      const payload={
        name:form.elements.name.value,
        repositoryFolder:storage.value==='global'?null:repositoryFolder.value.trim(),
        openExisting,
        copyFrom:source==='#copy'?copyFrom.value:null,
        template:usingTemplate?source:null,
        inherit:usingTemplate && inherit.checked,
        empty:source==='#empty'
      }
      status.textContent=openExisting?'Opening…':'Creating…'
      try {
        const result=await fetch('/api/workspaces/create',{method:'POST',headers:{'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'},body:JSON.stringify(payload)})
        if(!result.ok) throw Error(await result.text())
        const made=await result.json()
        dialog.close()
        await renderWorkspaces(true)
        $('monitor-body').querySelector('[data-workspace="'+CSS.escape(made.id)+'"] .ws-open')?.focus()
      } catch(error){status.textContent=error.message}
    })
  }
  document.body.append(dialog);dialog.showModal();form.elements.name.focus()
}

function openRenameDialog(trigger,ws) {
  const dialog=document.createElement('dialog')
  dialog.className='skill-editor'
  dialog.setAttribute('aria-labelledby','rename-dialog-title')
  dialog.classList.add('ws-dialog')
  const imports=ws.availableTemplates.filter(id=>!ws.boards.includes(id))
  dialog.innerHTML='<form>'+dialogHeading('Edit workspace','templates','rename-dialog-title')
    +'<label><span>Name</span><input name="name" required maxlength="100" class="prose"></label>'
    +'<div class="ws-template">'+inheritanceControl()
    +'<div data-links><label><span>Template</span><select name="template">'+workspaceTemplateOptions(ws)+'</select></label>'
    +'<fieldset><legend>Boards that receive updates</legend><div data-boards></div></fieldset>'
    +'<label class="check" hidden><input type="checkbox" name="replace"><span data-warning></span></label></div></div>'
    +'<label><span>Import board</span><select name="importBoard"><option value="">Keep current boards</option>'+imports.map(id=>'<option value="'+esc(id)+'">'+esc(workspaceTemplateName(id))+'</option>').join('')+'</select></label>'
    +'<p role="status"></p><footer><button type="submit" class="btn primary"></button><button type="button" class="btn quiet apart">' + buttonLabel('close','Cancel') + '</button></footer></form>'
  const form=dialog.querySelector('form'), status=form.querySelector('[role=status]'), save=form.querySelector('[type=submit]'), id=trigger.dataset.wsRename
  const {name,inherit,template,importBoard,replace}=form.elements
  name.value=trigger.dataset.name
  const current=ws.templates[0], linked=ws.inheritedBoards||[]
  inherit.checked=linked.length>0
  if(current) template.value=current
  const selected=()=>Array.from(form.querySelectorAll('[data-boards] input:checked'),el=>el.value)
  function checkSelection() {
    const boards=selected()
    const changed=boards.filter(key=>ws.boards.includes(key) && (template.value!==current || !linked.includes(key)))
    replace.checked=false
    replace.required=inherit.checked && changed.length>0
    replace.closest('label').hidden=!replace.required
    form.querySelector('[data-warning]').textContent='Replace my current board definitions when I save ('+changed.map(workspaceTemplateName).join(', ')+').'
    save.disabled=inherit.checked && !boards.length
    status.textContent=save.disabled?'Choose a board or turn off inheritance.':''
  }
  function showTemplate() {
    const keys=ws.templateSets?.[template.value]||[template.value]
    form.querySelector('[data-boards]').innerHTML=keys.map(key=>{
      const checked=current===template.value?linked.includes(key):true
      const required=checked && !ws.boards.includes(key)
      return '<label class="check"><input type="checkbox" value="'+esc(key)+'" '+(checked?'checked':'')+(required?' disabled':'')+'>'+esc(workspaceTemplateName(key))+(ws.boards.includes(key)?'':' · new')+'</label>'
    }).join('')
    checkSelection()
  }
  function updateMode() {
    form.querySelector('[data-links]').hidden=!inherit.checked
    importBoard.closest('label').hidden=inherit.checked || !imports.length
    updateInheritanceHint(form,!!ws.repositoryRoot)
    checkSelection()
  }
  form.querySelector('[data-boards]').onchange=checkSelection
  template.onchange=showTemplate
  inherit.onchange=updateMode
  showTemplate()
  updateMode()
  save.innerHTML=buttonLabel('save','Save workspace')
  form.querySelector('footer [type=button]').onclick=()=>dialog.close()
  dialog.onclose=()=>{dialog.remove();if(trigger.isConnected)trigger.focus()}
  form.onsubmit=async event=>{
    event.preventDefault()
    await once(save,async()=>{
      status.textContent='Saving…'
      try {
        const result=await fetch('/api/workspaces/rename',{method:'POST',headers:{'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'},body:JSON.stringify({workspace:id,name:form.elements.name.value,mode:inherit.checked?'follow-template':'local',
          templates:inherit.checked?[template.value]:[],inheritedBoards:inherit.checked?selected():[],importBoard:inherit.checked?null:importBoard.value})})
        if(!result.ok) throw Error(await result.text())
        dialog.close()
        await pollLoop()
        await renderWorkspaces(true)
        $('monitor-body').querySelector('[data-ws-rename="'+CSS.escape(id)+'"]')?.focus()
      } catch(error){status.textContent=error.message}
    })
  }
  document.body.append(dialog);dialog.showModal();form.elements.name.select()
}

const saveWorkspaceRepository=body=>fetch('/api/workspaces/repository',{method:'POST',headers:{'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'},body:JSON.stringify(body)})

function openRepositoryDialog(trigger,onAdded) {
  const dialog=document.createElement('dialog')
  dialog.className='skill-editor'
  dialog.setAttribute('aria-labelledby','repo-dialog-title')
  const runnerMode=!!data.runners
  dialog.innerHTML='<form>'+dialogHeading('Add a repository to '+trigger.dataset.name,'repository','repo-dialog-title')
    +(runnerMode?'<label><span>Location</span><select name="location"><option value="runner">Online runner</option><option value="server">Kugg server</option></select></label>':'')
    +'<label><span data-runner>Repository on an online runner <small>Enter the identity from kugg checkout. This links it to the workspace until removed.</small></span>'
    +'<span data-server>Folder on the Kugg server <small>Enter a Git checkout on the server. If another workspace has it, the link moves here.</small></span>'
    +'<input name="path" required class="mono" spellcheck="false"></label>'
    +'<p role="status"></p><footer><button type="submit" class="btn primary"></button><button type="button" class="btn quiet apart">' + buttonLabel('close','Cancel') + '</button></footer></form>'
  const form=dialog.querySelector('form'), status=form.querySelector('[role=status]'), save=form.querySelector('[type=submit]')
  const onRunner=()=>runnerMode && form.elements.location.value==='runner'
  function locationChanged() {
    form.querySelector('[data-runner]').hidden=!onRunner()
    form.querySelector('[data-server]').hidden=onRunner()
    form.elements.path.placeholder=onRunner()?'github.com/team/orders-api':'~/src/orders-api'
    form.elements.path.value=''
    status.textContent=''
  }
  if(runnerMode) form.elements.location.onchange=locationChanged
  locationChanged()
  save.innerHTML=buttonLabel('plus','Add repository')
  form.querySelector('footer [type=button]').onclick=()=>dialog.close()
  dialog.onclose=()=>{dialog.remove();if(trigger.isConnected)trigger.focus()}
  form.onsubmit=async event=>{
    event.preventDefault()
    await once(save,async()=>{
      status.textContent='Adding…'
      try {
        const value=form.elements.path.value.trim()
        const result=await saveWorkspaceRepository({workspace:trigger.dataset.repoAdd,...(onRunner()?{runnerRepository:value}:{path:value})})
        if(!result.ok) throw Error(await result.text())
        dialog.close()
        await onAdded()
      } catch(error){status.textContent=error.message}
    })
  }
  document.body.append(dialog);dialog.showModal();form.elements.path.focus()
}

// A personal CLI is opt-in. The default card waits for takeover.
// A new workspace starts with the form. When jobs exist, leave room for their questions.
let composing = false
function showComposer(hasJobs) {
  const form = $('composer'), controls = $('monitor-controls')
  let toggle = $('toggle-composer')
  if (!toggle) {
    toggle = document.createElement('button')
    toggle.id = 'toggle-composer'
    toggle.className = 'btn primary'
    toggle.setAttribute('aria-controls','composer')
    controls.append(toggle)
    toggle.onclick = () => {
      composing = form.hidden
      showComposer(true)
      if (composing) form.elements.request.focus()
    }
  }
  toggle.hidden = !hasJobs
  form.hidden = hasJobs && !composing
  toggle.setAttribute('aria-expanded',String(!form.hidden))
  toggle.innerHTML = form.hidden ? buttonLabel('plus','New card') : 'Hide form'
}

function initComposer() {
  const form=$('composer'), {request,board,reference,auto,repository}=form.elements, status=form.querySelector('[role=status]'), start=form.querySelector('[type=submit]')
  const options=$('job-options')
  options.onclick=()=>options.setAttribute('aria-expanded',String(options.getAttribute('aria-expanded')!=='true'))
  board.addEventListener('change',offerRepositories)
  form.elements.tool.onchange=updateStartLabel
  updateStartLabel()
  form.oninput=()=>{composing=true}
  const grow=()=>{request.style.height='';request.style.height=Math.min(request.scrollHeight+2,innerHeight*.5)+'px'}
  request.oninput=()=>{request.setCustomValidity('');status.textContent='';grow()}
  form.querySelector('.composer-box').onclick=e=>{if(!e.target.closest('select,button,input,label,textarea,a')) request.focus()}
  if(/Mac|iPhone|iPad/.test(navigator.platform)) start.title='⌘ + Enter'
  request.onkeydown=e=>{ if(e.key==='Enter' && (e.ctrlKey||e.metaKey)) {e.preventDefault();form.requestSubmit()} }
  form.onsubmit=async event=>{
    event.preventDefault()
    if(!request.value.trim()){request.setCustomValidity('Write what should be done.');request.reportValidity();return}
    composing=true
    const tool=form.elements.tool.value
    await once(start,async()=>{
      status.textContent='Creating…'
      try {
        const boardId=board.value
        const result=await fetch('/api/workspace/run',{method:'POST',headers:{'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'},
          body:JSON.stringify({workspace:boardId,tool:tool||undefined,request:request.value,auto:auto.checked,reference:reference.value.trim()||null,repository:repository.value||null})})
        if(!result.ok) {
          const message = (await result.text()).trim()
          if(result.status >= 500) throw Error()
          status.textContent = message || 'Could not create the card. Check the selected board and fields.'
          return
        }
        const cardId=(await result.text()).trim()
        request.value='';request.style.height='';reference.value='';auto.checked=false
        pick(form.querySelector('[data-clis]'),form.elements.tool,'')
        if(tool) status.textContent='Start requested with '+tool+'. Check Jobs for progress or a required repository.'
        else status.innerHTML='<span>Created. Run this command in your agent CLI to start.</span> '+copyCliButton(boardId,cardId,true)
        for(const key of ['needs','running','failed']) jobsShown.add(key)
        pollLoop()
      } catch {
        status.textContent='Creation could not be confirmed. Check the list before retrying.'
        const refresh=document.createElement('button')
        refresh.type='button'
        refresh.className='btn'
        refresh.textContent='Refresh jobs'
        refresh.onclick=()=>once(refresh,pollLoop)
        status.append(refresh)
      }
    })
  }
}

function canChooseRepository(board) {
  return Object.values(board?.stepDefinitions || {}).some(step => !step.disabled && step.repository !== 'none')
}

// Show the workspace boards that accept cards from the dashboard.
function offerBoards() {
  const form=$('composer'), {board}=form.elements, start=form.querySelector('[type=submit]')
  if(form.elements.auto.checked || form.elements.reference.value) $('job-options').setAttribute('aria-expanded','true')
  const sources=monitorView==='overview'?repoSources():visibleSources()
  const shown=sources.filter(r=>(r.workspaceId || (DEMO_MODE && r.boardId)) && !r.configurationError), boards=shown.filter(r=>DEMO_MODE || takesDashboardCards(r))
  const key=JSON.stringify([shown.length,...boards.map(r=>[r.id,r.teamName,r.workspaceName,canChooseRepository(r),r.repositoryLocked,r.repositories,r.columns?.find(c=>c.triggers?.some(t=>t.source==='dashboard'))?.name])])
  if(form.dataset.boards===key) return
  form.dataset.boards=key
  const kept=board.value
  board.replaceChildren(...boards.map(source=>new Option(activeWorkspace?source.workspaceName:boardTitle(source),source.id)))
  if(!DEMO_MODE && (boards.length>1 || (kept && boards.length && !boards.some(r=>r.id===kept)))) board.prepend(new Option('Choose board','',true,true))
  if(boards.some(r=>r.id===kept)) board.value=kept
  else if(boards.length===1) board.value=boards[0].id
  offerRepositories()
  start.disabled=DEMO_MODE || !boards.length
  board.disabled=DEMO_MODE || !boards.length
  form.querySelector('[role=status]').textContent=DEMO_MODE?'The demo starts no jobs.':boards.length?'':shown.length?'No board here takes cards from the dashboard. In Settings › Boards, select a column, check Dashboard under Triggers and publish.':'No board is selected. Make one in Settings › Boards.'
}

// Toggle chips that fill a hidden field: pressing the chosen chip again clears it.
function chips(host,input,items,locked=false) {
  host.replaceChildren(...items.map(({value,label,title})=>{
    const chip=document.createElement('button')
    chip.type='button'
    chip.className='chip'
    chip.dataset.value=value
    chip.textContent=label
    if(title) chip.title=title
    chip.disabled=locked
    chip.onclick=()=>pick(host,input,input.value===value?'':value)
    return chip
  }))
  pick(host,input,items.some(i=>i.value===input.value)?input.value:locked?items[0]?.value??'':'')
}
function pick(host,input,value) {
  input.value=value
  for(const chip of host.children) chip.setAttribute('aria-pressed',String(chip.dataset.value===value))
  input.dispatchEvent(new Event('change'))
}

function updateStartLabel() {
  const form=$('composer'), tool=form.elements.tool.value
  form.querySelector('[type=submit]').innerHTML=buttonLabel('plus',tool?'Create & start':'Create card')
}

// The CLIs a personal runner reports for this workspace. None chosen creates the card to start later from a CLI.
let discovery=0
async function startChoices(board) {
  const ticket=++discovery
  const form=$('composer'), host=form.querySelector('[data-clis]')
  chips(host,form.elements.tool,[])
  if(!board?.teamId || DEMO_MODE) return
  try {
    const response=await fetch('/api/agents?workspace='+encodeURIComponent(board.teamId)+'&setup=false',{cache:'no-store'})
    if(!response.ok) throw Error()
    const {personal}=await response.json()
    if(ticket!==discovery) return
    chips(host,form.elements.tool,[...new Set(personal.flatMap(machine=>machine.clis))].map(id=>({value:id,label:id,
      title:'Start on '+(personal.filter(m=>m.clis.includes(id)).map(m=>m.name).filter(Boolean).join(', ') || 'your personal runner')})))
  } catch {}
}

// A card works in one of the board's repositories: chosen here, or when a step needs one.
function offerRepositories() {
  const composer = $('composer')
  if (composer.dataset.destination !== composer.elements.board.value) {
    composer.elements.auto.checked = false
    composer.dataset.destination = composer.elements.board.value
    startChoices(data.repos.find(r=>r.id===composer.dataset.destination))
  }
  const {board,repository}=composer.elements
  const selected=data.repos.find(r=>r.id===board.value)
  const group=composer.querySelector('[data-repos]')
  const repos=canChooseRepository(selected) ? selected?.repositories || [] : []
  if(repository.dataset.board!==board.value) repository.value=''
  repository.dataset.board=board.value
  group.hidden=!repos.length
  chips(group.querySelector('.composer-chips'),repository,repos.map(r=>({value:r.identity,label:r.name})),!!selected?.repositoryLocked)
}

// A card added from a board is written where every job starts, with that board chosen.
function newCardFrom(board) {
  composing=true
  const prepare=()=>{
    const form=$('composer')
    if([...form.elements.board.options].some(o=>o.value===board)) form.elements.board.value=board
    offerRepositories()
    form.elements.request.focus()
  }
  if(monitorView==='jobs') {
    showComposer(visible().length>0)
    prepare()
    return
  }
  addEventListener('hashchange',prepare,{once:true})
  location.hash='#view-jobs'
}

// The readable log of one agent run: what it did, and why a failed run stopped.
function showRunText(trigger,title,load) {
  const dialog=document.createElement('dialog')
  dialog.className='skill-editor run-log'
  dialog.setAttribute('aria-labelledby','run-log-title')
  dialog.innerHTML='<form method="dialog"><h2 id="run-log-title"></h2><pre tabindex="0">Loading…</pre><footer><button type="submit" class="btn">Close</button></footer></form>'
  dialog.querySelector('h2').textContent=title
  dialog.onclose=()=>{dialog.remove();if(trigger.isConnected)trigger.focus()}
  document.body.append(dialog);dialog.showModal()
  const body=dialog.querySelector('pre')
  return load().then(text=>{body.textContent=text},()=>{body.textContent='Not available.'})
}

function openRunLog(trigger,repo,job,log,title) {
  return showRunText(trigger,title+' · log',async()=>{
    const res=await fetch('/api/file?'+new URLSearchParams({repo,path:job+'/'+log}),{cache:'no-store'})
    if(!res.ok) throw new Error(res.statusText)
    return await res.text()||'The log is empty.'
  }).then(()=>{const pre=document.querySelector('dialog.run-log pre');if(pre)pre.scrollTop=pre.scrollHeight})
}

const hasFiles = run => !!(run.promptFiles?.length || run.context?.saved || run.signals?.some(s=>s.path))
// Older cards and live signals can hold absolute or escaping paths. Show only paths inside the checkout.
const relativePath = path => {
  const clean=path.replaceAll('\\','/').replace(/^\.\//,'')
  return /^(?:\/|[a-z]:|~\/)/i.test(clean) || clean.split('/').includes('..') ? null : clean
}
const FILE_GROUPS = [['Read',['read','view']],['Written',['write','edit','file change']],['Searched',['search','grep','glob']]]

// The files an agent run was given or touched, from its saved context log or else its recent signals.
async function runFiles(repo,job,run) {
  let events=null
  if(run.context?.saved && run.context.events && run.log?.endsWith('.log'))
    try { events=JSON.parse(await readJobFile(repo,job,run.log.slice(0,-4)+'.context.log')) } catch { /* Fall back to signals. */ }
  if(!Array.isArray(events)) events=(run.signals||[]).map(s=>({path:s.path,operation:String(s.tool).toLowerCase()}))
  let withheld=0
  const groups=[['In prompt',run.promptFiles||[]],...FILE_GROUPS.map(([name,ops])=>
    [name,events.filter(e=>typeof e?.path==='string' && e.path && ops.includes(e.operation)).map(e=>e.path)])]
    .map(([name,paths])=>{
      const shown=paths.map(relativePath).filter(Boolean)
      withheld+=paths.length-shown.length
      return [name,shown]
    })
  const text=groups.filter(([,paths])=>paths.length).map(([name,paths])=>{
    const counts=new Map()
    for(const path of paths) counts.set(path,(counts.get(path)||0)+1)
    return name+'\n'+[...counts].map(([path,n])=>'  '+path+(n>1?' ×'+n:'')).join('\n')
  }).join('\n\n') || 'No files recorded for this run.'
  return withheld ? text+'\n\n'+withheld+(withheld===1?' path':' paths')+' outside the repository withheld.' : text
}

function openRunFiles(trigger,repo,job,run,title) {
  return showRunText(trigger,title+' · files',()=>runFiles(repo,job,run))
}

// A shortcut into existing views. No state-changing action runs from a search result.
function initQuickAccess() {
  const button = $('quick-open'), dialog = $('quick-access'), input = $('quick-query'), list = $('quick-list')
  if(/Mac|iPhone|iPad/.test(navigator.platform)) button.querySelector('kbd').textContent='⌘ K'
  let rows = [], index = 0, mode = '', skills = [], generation = 0
  const visit = view => () => { location.hash = '#view-'+view }
  const action = (label, detail, run, symbol='right', stay=false) => ({label,detail,run,symbol,stay})
  const choose = next => {
    if (!rows.length) return
    list.querySelector('[aria-selected=true]')?.setAttribute('aria-selected','false')
    index = (next+rows.length)%rows.length
    const option = $('quick-'+index)
    option.setAttribute('aria-selected','true')
    input.setAttribute('aria-activedescendant',option.id)
    option.scrollIntoView({block:'nearest'})
  }
  let capacity = '', changes=[]
  async function loadChanges(ticket) {
    try {
      const teams=await workspaceList()
      if(ticket!==generation || mode!=='Activity' || !dialog.open) return
      changes=teams.filter(ws=>!activeWorkspace || ws.id===activeWorkspace).flatMap(ws=>
        (ws.activity||[]).filter(event=>event?.at && event.action).map(event=>({
          ...action(event.action,event.target+' · '+ws.name,()=>{
            const page=event.action.split(' ')[0]
            const view={Agent:'agents',Connection:'connections',Trigger:'triggers'}[page] || 'workspaces'
            location.href='/?workspace='+encodeURIComponent(ws.id)+'#view-'+view
          },'settings'), at:event.at, group:'Configuration', keywords:'configuration'
        })))
      draw()
    } catch { /* Job events remain accessible if settings are unavailable. */ }
  }
  async function checkCapacity(ticket) {
    try {
      const status = await FactoryRunners.get('?workspace='+encodeURIComponent(activeWorkspace))
      if (ticket!==generation) return
      capacity = FactoryRunners.capacity(status.runners)+' · '+(status.waiting?.length || 0)+' queued · '+
        [...new Set(status.runners.filter(r=>r.online).flatMap(r=>r.clis))].join(', ')
    } catch {
      if (ticket!==generation) return
      capacity = 'Runner status unavailable'
    }
    if (dialog.open && mode==='Health') draw()
  }
  function show(view) {
    mode = view
    if(view==='Activity' && !DEMO_MODE) {
      changes=[]
      loadChanges(generation)
    }
    if (view==='Health' && !DEMO_MODE) {
      capacity = 'Checking runners…'
      checkCapacity(generation)
    }
    input.value = ''
    $('quick-back').hidden = !view
    $('quick-title').textContent = view || 'Search'
    input.placeholder = view ? 'Filter '+view.toLowerCase() : home()?'Search across workspaces':'Find jobs, boards, skills or commands'
    draw()
    input.focus()
  }
  const home = () => document.body.classList.contains('workspace-home')
  function draw() {
    const query = input.value.toLowerCase().trim()
    const sources = home() ? data.repos : repoSources()
    const jobs = allJobs(sources)
    const inbox = jobs.filter(inInbox)
    const target = ({repo,job})=>()=>openDrawer(repo.id,job.id,home()?document.querySelector('[data-home-inbox]'):button)
    const place = repo=>home()?boardTitle(repo):repo.workspaceName || repo.name
    const jobNumber = job=>'#'+job.id.split('-')[0]
    const openInbox = action('Inbox',inbox.length===1?'1 job needs you':inbox.length+' jobs need you',()=>show('Inbox'),'intake',true)
    let entries
    if(mode==='Activity') {
      entries=jobs.flatMap(entry=>(entry.job.events || []).map(event=>({
        ...action(event.text,'',target(entry),eventIcon(event,entry.repo)), at:event.at,
        group:[jobNumber(entry.job),entry.job.title,place(entry.repo)].filter(Boolean).join(' · '),
        job:entry.job, keywords:entry.job.id+' '+(/^(Human |Stopped by the owner|Resumed with instructions|Taken over\b|Repository: |Cancelled by user)/.test(event.text)?'decision':'execution')
      }))).concat(sources.filter(r=>r.configuredAt).map(r=>({
        ...action('Board configuration',place(r),()=>{location.href='/?workspace='+encodeURIComponent(r.teamId)+'#view-editor?board='+encodeURIComponent(r.workspaceId)},'board'),
        at:r.configuredAt, group:'Latest board files', keywords:'configuration'
      }))).concat(changes).sort((a,b)=>ms(b.at)-ms(a.at))
    } else if(mode==='Health') {
      entries=[
        action('Factory health','Harnesses, models and setup',visit('health'),'health'),
        action('Runners and agent tools',capacity || 'Demo · no live runners',visit('runners'),'health'),
        action('Connections','Project access and integrations',visit('connections'),'repo'),
        openInbox,
        ...sources.filter(r=>r.configurationError).map(r=>action(place(r),r.configurationError,visit('workspaces'),'issue'))
      ]
    } else {
      const items=(mode==='Inbox'?inbox:jobs).sort(mode==='Inbox'?byUrgency:(a,b)=>ms(b.job.updated)-ms(a.job.updated)).map(entry=>{
        const {repo,job,live}=entry
        const state=cardStatus(job,live)[0]
        const detail=[place(repo),jobNumber(job),job.reference,state,mode && job.note].filter(Boolean).join(' · ')
        return {...action(job.title || job.id,detail,target(entry),'job'),keywords:job.id,
          at:job.steps?.at(-1)?.lastEventAt || job.updated, group:mode?'':'Jobs'}
      })
      if(mode==='Inbox') entries=items
      else {
        const commands=[openInbox,action('Activity','Recent job events',()=>show('Activity'),'observability',true)]
        if(!home()) commands.push(action('Health','Runners, queue and connections',()=>show('Health'),'health',true))
        if(!DEMO_MODE && !home() && (monitorView==='overview' ? sources : visibleSources()).some(takesDashboardCards)) commands.unshift(action('New card','Choose a board and describe the job',()=>{
          if($('composer').hidden && monitorView!=='jobs') return newCardFrom()
          if(monitorView==='jobs') {composing=true; showComposer(visible().length>0)}
          $('job-request').focus()
        },'plus'))
        entries=[...commands.map(row=>({...row,group:'Shortcuts'})),...items.slice(0,query?items.length:5)]
        if(!home()) {
          for(const link of document.querySelectorAll('#factory-rail a[data-monitor]:not([data-monitor=inbox]),#factory-rail a[data-settings],#settings-tabs [data-monitor]'))
            entries.push({...action(link.hasAttribute('data-setting')?'Settings / '+link.textContent:link.getAttribute('aria-label'),'',()=>link.click()),group:'Pages'})
          if(query) entries.push(...skills)
        }
        const boards=sources.filter(r=>r.workspaceId && (!home() || r.teamId))
        const boardName=r=>r.workspaceName || r.name
        // Two boards can share a name: the board key tells them apart.
        const shared=r=>boards.some(other=>other!==r && boardName(other)===boardName(r))
        for(const r of boards) {
          entries.push({...action(boardName(r),[ownerName(r),shared(r)&&r.workspaceId].filter(Boolean).join(' · '),()=>{
            if(home()) {
              location.href=workspaceLink(r.teamId,'boards')+'?board='+encodeURIComponent(r.workspaceId)
              return
            }
            selectedWorkspace=r.workspaceId
            selectedCardRepo=''
            $('board-search').value=''
            boardFocus=null
            location.hash='#view-boards'
            render()
          },'board'),group:'Boards'})
        }
      }
    }
    const score = row => row.label.toLowerCase()===query?0:row.label.toLowerCase().startsWith(query)?1:2
    const terms=query.split(/\s+/)
    rows = query ? entries.filter(r=>{
      const haystack=[r.label,r.detail,r.keywords,r.group].join(' ').toLowerCase()
      return terms.every(t=>haystack.includes(t))
    }) : entries
    if (mode==='Activity') rows = rows.slice(0,100)
    else if(query && !mode) {
      // Rank groups by their strongest match, keeping exact destinations first.
      const groups=new Map()
      for(const row of rows.sort((a,b)=>score(a)-score(b))) {
        if(!groups.has(row.group)) groups.set(row.group,[])
        groups.get(row.group).push(row)
      }
      rows=[...groups.values()].flat()
    }
    input.removeAttribute('aria-activedescendant')
    list.innerHTML = rows.map((r,i)=>{
      const group = mode==='Activity' ? !i || r.job!==rows[i-1]?.job || r.group!==rows[i-1]?.group : r.group!==rows[i-1]?.group
      const heading = group && r.group ? '<div class="quick-group" role="presentation">'+esc(r.group)+'</div>' : ''
      const time = r.at?'<time datetime="'+esc(r.at)+'" title="'+esc(new Date(r.at).toLocaleString())+'">'+ago(r.at)+' ago</time>':''
      const detail = r.detail
      const symbol = Object.hasOwn(ACTION_ICON,r.symbol)?actionIcon(r.symbol):icon(r.symbol)
      return heading+'<div id="quick-'+i+'" role="option" aria-selected="false" data-at="'+i+'">'+symbol+
        '<div><strong>'+(r.job?'<span class="sr">'+esc(r.group)+' </span>':'')+esc(r.label)+'</strong>'+
        (detail?'<small>'+esc(detail)+'</small>':'')+'</div>'+time+'</div>'
    }).join('') || '<p class="note">'+(query?'No matches. Try a shorter search.':mode==='Activity'?'No job activity yet.':'Nothing needs your attention.')+'</p>'
    list.scrollTop=0
    choose(0)
  }
  function run(i) {
    const row = rows[i]
    if (!row) return
    if (!row.stay) dialog.close()
    row.run()
  }
  document.addEventListener('click',e=>{
    if (e.target.closest('[data-home-inbox]')) { dialog.showModal(); show('Inbox') }
  })
  button.onclick = async () => {
    const ticket = ++generation
    skills = []
    dialog.showModal()
    show('')
    if (!activeWorkspace || DEMO_MODE) return
    const params = new URLSearchParams({workspace:activeWorkspace})
    const board = repoSources().find(r=>r.workspaceId===selectedWorkspace)
    if (board) params.set('board',board.id)
    try {
      const response = await fetch('/api/skills?'+params,{cache:'no-store'})
      if (!response.ok) return
      const catalog = await response.json()
      if (!dialog.open || generation!==ticket) return
      const seen = new Set()
      for (const skill of [...catalog.board,...catalog.workspace,...catalog.global]) {
        if (seen.has(skill.id)) continue
        seen.add(skill.id)
        const dest = new URLSearchParams({skill:skill.id})
        if (board) dest.set('board',board.workspaceId)
        skills.push({...action(skill.name || skill.id,skill.id,visit('skills?'+dest),'details'),group:'Skills'})
      }
      if (!mode && input.value) draw()
    } catch { /* Navigation and local job search remain usable offline. */ }
  }
  input.oninput = draw
  input.onkeydown = e => {
    if (e.isComposing || !['ArrowUp','ArrowDown','Enter'].includes(e.key)) return
    e.preventDefault()
    if (e.key==='Enter') run(index)
    else choose(index+(e.key==='ArrowDown'?1:-1))
  }
  list.onclick = e => {
    const option = e.target.closest('[data-at]')
    if (option) run(Number(option.dataset.at))
  }
  $('quick-back').onclick = () => show('')
  $('quick-close').onclick = () => dialog.close()
  dialog.oncancel = () => { input.value = '' }
  document.addEventListener('keydown',e=>{
    if (!(e.metaKey || e.ctrlKey) || e.key.toLowerCase()!=='k' || e.altKey || e.shiftKey ||
        document.querySelector('dialog[open]') || open || reviewing || (!home() && !button.getClientRects().length)) return
    e.preventDefault()
    button.click()
  })
}
