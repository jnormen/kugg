'use strict'

let monitorView = 'jobs', finishedLimit = 50, insightsPeriod = 'all'
const INSIGHT_TABS=[['overview','Overview'],['improvements','Improvements'],['signals','Signals'],['spending','Spending'],['agents','Agents'],['evaluations','Evaluations'],['cards','Cards']]
let insightsTab = INSIGHT_TABS.some(([id]) => id === localStorage.getItem('factory.insightsTab')) ? localStorage.getItem('factory.insightsTab') : 'overview'
const JOB_KINDS = [['needs', 'Needs you', 'warn'], ['running', 'Running', 'run'], ['failed', 'Failed', 'stop'],
  ['rejected', 'Rejected', 'stop'], ['cancelled', 'Cancelled', 'quiet'], ['done', 'Done', 'done']]
// The jobs list opens on All: every job, newest first. The chips narrow it from there.
const jobsShown = new Set(JOB_KINDS.map(([key]) => key))
let jobsEnter = false, showArchived = false
// The board shows every card; with one card picked, that card keeps its colour and the rest turn grey
// and faint, still in place and still seen working.
let boardFocus = null
let workspacesShown = '', workspaceRequest = 0

// Each destination is one silhouette in the colour of its label. Colour in Kugg says that something
// works, waits or failed, so the menu stays out of it. Holes are cut with a mask, not painted over.
const silhouette = (name, shape, holes) => `<mask id="rail-${name}" maskUnits="userSpaceOnUse" x="0" y="0" width="24" height="24">
    <rect width="24" height="24" fill="white"/><g fill="none" stroke="black" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${holes}</g></mask>
  <g mask="url(#rail-${name})">${shape}</g>`
const MENU_ICON = {
  // The one filled tile: New job starts something, the others are places to go.
  overview: `<rect x="1" y="1" width="22" height="22" rx="7" fill="#f4f6f9"/>
    <path d="M12 6.5v11M6.5 12h11" stroke="#14171b" stroke-width="2.4" stroke-linecap="round"/>`,
  inbox: `<path fill-rule="evenodd" d="M5 4h14l3 8v6q0 3-3 3H5q-3 0-3-3v-6ZM6.5 6 4.3 12H8a4 4 0 0 0 8 0h3.7L17.5 6Z"/>`,
  jobs: '<g stroke="none" fill="currentColor"><rect x="8" y="1" width="8" height="4" rx="1.6"/><path fill-rule="evenodd" d="M6.5 3.5V4Q6.5 6.5 9 6.5H15Q17.5 6.5 17.5 4V3.5H18Q21.5 3.5 21.5 7V19Q21.5 22.5 18 22.5H6Q2.5 22.5 2.5 19V7Q2.5 3.5 6 3.5ZM5 11l2.6 2.6 4-4.1-1.4-1.4-2.6 2.7-1.2-1.2Zm0 6 2.6 2.6 4-4.1-1.4-1.4-2.6 2.7-1.2-1.2ZM13 10h5v2h-5ZM13 16h5v2h-5Z"/></g>',
  boards: ICON.board,
  insights: '<path d="M10.9 2.4A10 10 0 1 0 21.6 14H11Z"/><path d="M13 1v10.8h10A11 11 0 0 0 13 1"/>',
  agents: silhouette('agents', `<rect x="0" y="10" width="24" height="7" rx="2.3"/><rect x="2.3" y="5.8" width="19.4" height="15.3" rx="5.4"/>
    <path d="M11 3h2v4h-2z"/><circle cx="12" cy="2.5" r="2"/>`, '<path stroke-width="2.6" d="M8.6 12v2.6m6.8-2.6v2.6"/>'),
  health: silhouette('health', '<path d="M12 22 3 13C-4 5 6-2 12 5 18-2 28 5 21 13Z"/>', '<path d="M1 11h7l2-4 3 9 2-5h8"/>'),
  runners: silhouette('runners', '<rect x="1" y="2" width="22" height="9" rx="3"/><rect x="1" y="13" width="22" height="9" rx="3"/>',
    '<path d="M5.5 6.5h5m-5 11h5M18 6.5h.01M18 17.5h.01"/>'),
  harnesses: '<path d="M5.8 2.6a1.2 1.2 0 0 1 2.4 0V6h7.6V2.6a1.2 1.2 0 0 1 2.4 0V6h2.3v5.5a8.5 8.5 0 0 1-7.2 8.4v2.8a1.3 1.3 0 0 1-2.6 0v-2.8a8.5 8.5 0 0 1-7.2-8.4V6h2.3Z"/>',
  skills: '<path d="m12 1.6 10.4 5.2L12 12 1.6 6.8Z"/><path d="m4.4 10.4 7.6 3.8 7.6-3.8 2.8 1.4L12 17 1.6 11.8Z"/><path d="m4.4 15.4 7.6 3.8 7.6-3.8 2.8 1.4L12 22 1.6 16.8Z"/>',
  memory: silhouette('memory', '<path d="M11.25 5a4 4 0 0 0-7.8 1.5 5 5 0 0 0-.8 8.5 4.7 4.7 0 0 0 8.6 4ZM12.75 5a4 4 0 0 1 7.8 1.5 5 5 0 0 1 .8 8.5 4.7 4.7 0 0 1-8.6 4Z"/>',
    '<path stroke-width="1.6" d="M4.6 6.3q0 3.5 3 3.5m-4 5.7q1-3 4-2m11.8-7.2q0 3.5-3 3.5m4 5.7q-1-3-4-2"/>'),
  connections: `<g transform="rotate(42 12 12)" fill="none" stroke="currentColor" stroke-width="3" stroke-linecap="round">
    <path d="M7.5 10V6.6a4.5 4.5 0 1 1 9 0V10M7.5 14v3.4a4.5 4.5 0 1 0 9 0V14M12 8.8v6.4"/></g>`,
  triggers: '<path d="M12.5 1 3 12.5q-1.2 1.5.7 1.5h6.5L8 22q-.3 2 1.5.5L21 9q1-1.5-.8-1.5h-6L17 1z"/>',
  guide: '<path d="M2 4.6q5-2 9.2.4v16q-4.200-2.400-9.200-.4zM22 4.600q-5-2-9.200.4v16q4.200-2.400 9.200-.4z"/>',
  settings: '<path d="M19.14 12.94a7.1 7.1 0 0 0 0-1.88l2.03-1.58a.5.5 0 0 0 .12-.61l-1.92-3.32a.5.5 0 0 0-.59-.22l-2.39.96a7 7 0 0 0-1.62-.94l-.36-2.54a.48.48 0 0 0-.48-.41h-3.84a.48.48 0 0 0-.47.41l-.36 2.54a7 7 0 0 0-1.62.94l-2.39-.96a.48.48 0 0 0-.59.22L2.74 8.87a.48.48 0 0 0 .12.61l2.03 1.58a7.1 7.1 0 0 0 0 1.88l-2.03 1.58a.5.5 0 0 0-.12.61l1.92 3.32a.5.5 0 0 0 .59.22l2.39-.96a7 7 0 0 0 1.62.94l.36 2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54a7 7 0 0 0 1.62-.94l2.39.96a.5.5 0 0 0 .59-.22l1.92-3.32a.5.5 0 0 0-.12-.61zM12 15.6a3.6 3.6 0 1 1 0-7.2 3.6 3.6 0 0 1 0 7.2z"/>',
  widen: '<path d="M5.6 5.4 12.2 12l-6.6 6.6-1.6-1.6 5-5-5-5z"/><path d="M12.6 5.4 19.2 12l-6.6 6.6-1.6-1.6 5-5-5-5z"/>',
}
const menuIcon = name => '<svg viewBox="0 0 24 24" aria-hidden="true">' + MENU_ICON[name] + '</svg>'
const buttonLabel = (name, label) => actionIcon(name) + '<span>' + esc(label) + '</span>'
// Every dialog ends the same way: Cancel, then the button that acts, side by side to the right.
const cancelButton = () => '<button type="button" class="btn" data-cancel>' + buttonLabel('close', 'Cancel') + '</button>'

// Help opens outside the current editor. Only the workspace scope and a fixed handbook anchor travel.
const handbookTopics = {
  health: ['read-workspace-health', 'Understand workspace health'],
  queue: ['diagnose-a-queued-step', 'Diagnose a queued step'],
  runnerOverview: ['understand-runners', 'Understand and connect runners'],
  runners: ['check-runner-availability', 'Check runner availability'],
  healthHarnesses: ['check-harness-access', 'Check harness access'],
  models: ['check-model-requests', 'Check model requests'],
  healthBoards: ['check-board-configuration', 'Check board configuration'],
  attempts: ['read-agent-run-history', 'Read agent run history'],
  startCard: ['start-a-job', 'Start a job'],
  connections: ['connections-and-external-trigger-previews', 'Set up a connection'],
  access: ['test-access-to-a-project', 'Test project access'],
  external: ['preview-external-triggers', 'Preview external triggers'],
  triggers: ['where-new-cards-come-in', 'Choose where jobs come in'],
  triggerOverview: ['manage-workspace-triggers', 'Manage workspace triggers'],
  workspace: ['workspaces-own-the-boards', 'Choose workspace storage'],
  templates: ['templates-and-updates', 'Manage template updates'],
  repository: ['connect-a-repository', 'Connect a repository'],
  ignoreFile: ['keep-files-out-of-git', 'Keep files out of Git'],
  board: ['create-or-copy-a-board', 'Create a board'],
  agents: ['standalone-agents', 'Set up an agent'],
  skills: ['assign-skills-and-edit-their-source', 'Choose a skill and its scope'],
  quality: ['check-a-skill', 'Check a skill'],
  metrics: ['read-metrics', 'Read Insights and job metrics'],
  optimize: ['optimize-flows', 'Optimize a skill'],
  evaluate: ['evaluate-jobs', 'Interpret an evaluation'],
  memory: ['remember-a-decision', 'Save a board decision'],
  harnesses: ['set-up-harnesses', 'Set up harnesses'],
  stepAgents: ['step-and-agent-fields', 'Configure agents and parallel work'],
  stepHarness: ['choose-a-harness-per-step', 'How inheritance and Automatic work'],
  routes: ['route-and-approval-fields', 'Configure routes and approvals'],
  attachments: ['attach-files-to-a-job', 'Attach files to a job']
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

// The one dialog for every action that interrupts, removes or publishes something: what happens, then
// Cancel and the action. Cancel has the focus, and a double-click on the opening button cannot reach the
// action. With run, the dialog stays open and locked until the work is done and shows why it failed.
// Without an action it only explains. A button with data-pick in html closes it and gives its value.
function confirmAction({title, html, action, icon, cancel = action ? 'Cancel' : 'Close', tone = 'danger', match, run}) {
  return new Promise(resolve => {
    const dialog = document.createElement('dialog')
    dialog.className = 'skill-editor confirm'
    dialog.setAttribute('role', 'alertdialog')
    dialog.setAttribute('aria-labelledby', 'confirm-title')
    dialog.setAttribute('aria-describedby', 'confirm-body')
    dialog.innerHTML = '<form><h2 id="confirm-title"></h2><div id="confirm-body"></div>'
      + (match ? '<label><span>Type <strong></strong> to confirm</span><input name="confirmation" autocapitalize="off" autocomplete="off" spellcheck="false"></label>' : '')
      + '<div role="alert"></div><footer><button type="button" class="btn" value="no">' + buttonLabel('close', cancel) + '</button>'
      + (action ? '<button type="submit" class="btn ' + tone + '" value="yes">' + buttonLabel(icon, action) + '</button>' : '') + '</footer></form>'
    dialog.querySelector('h2').textContent = title
    dialog.querySelector('#confirm-body').innerHTML = html
    const form = dialog.querySelector('form'), confirm = form.querySelector('[value=yes]'), close = form.querySelector('[value=no]')
    const input = form.elements.confirmation, problem = form.querySelector('[role=alert]')
    let picked, ready = false
    const working = () => confirm?.getAttribute('aria-busy') === 'true'
    const update = () => { if (confirm && !working()) confirm.disabled = !ready || !!input && (!input.value || input.value !== match) }
    update()
    if (match) {
      dialog.classList.add('confirm-removal')
      form.querySelector('label strong').textContent = match
      input.oninput = update
    }
    close.onclick = () => dialog.close('no')
    dialog.oncancel = event => { if (working()) event.preventDefault() }
    form.onsubmit = async event => {
      event.preventDefault()
      if (!confirm || confirm.disabled) return
      if (!run) return dialog.close('yes')
      const typed = input?.value
      problem.textContent = ''
      try {
        await once(confirm, () => run(typed), form)
        dialog.close('yes')
      } catch (error) {
        problem.textContent = error.message
        update()
        ;(input || confirm).focus()
      }
    }
    dialog.querySelector('#confirm-body').onclick = event => {
      const choice = event.target.closest('[data-pick]')
      if (choice && !working()) { picked = choice.dataset.pick; dialog.close('no') }
    }
    const timer = setTimeout(() => { ready = true; update() }, 400)
    dialog.onclose = () => { clearTimeout(timer); dialog.remove(); resolve(picked ?? dialog.returnValue === 'yes') }
    document.body.append(dialog)
    dialog.showModal()
    ;(input || close).focus()
  })
}

function confirmRemoval({noun, name, detail, effect, path, body, disconnect = false}) {
  const action = disconnect ? 'Disconnect' : 'Delete'
  return confirmAction({
    title: action + ' ' + noun + '?', icon: disconnect ? 'repo' : 'trash', action: action + ' ' + noun, match: name,
    html: '<p class="metric-note">' + esc(detail) + '</p><p>' + esc(effect) + '</p>',
    run: async typed => {
      const result = await fetch(path, {method: 'POST', headers: {'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'},
        body: JSON.stringify({...body, name: typed})})
      if (!result.ok) throw Error(await result.text() || 'Could not ' + action.toLowerCase() + ' this ' + noun + '.')
    }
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
    $('composer').hidden = monitorView !== 'overview'
    const current = document.querySelector('[data-monitor][aria-current=page]')
    $('monitor-title').textContent = current.textContent
    if (monitorView === 'runners') $('monitor-title').insertAdjacentHTML('beforeend',handbookHelp('runnerOverview'))
    if (monitorView === 'insights') $('monitor-title').insertAdjacentHTML('beforeend',handbookHelp('metrics'))
    workspacesShown = ''; finishedLimit = 50
    $('monitor-controls').inert=false
    $('monitor-controls').innerHTML = monitorView === 'insights' ? periodControl()
      : monitorView === 'jobs' ? '<button type="button" class="btn primary" data-new-job>'+buttonLabel('plus','New job')+'</button>' : ''
    if (loaded) render()
    else renderMonitor(visible())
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
      BoardControls.showAll()
      render()
    }
    if(open && e.target.closest('[data-monitor]')) closeDrawer()
  })
  $('monitor-controls').onclick = e => {
    if(e.target.closest('[data-new-job]')) return newCardFromView()
    const period=e.target.closest('[data-period]')
    if(!period) return
    insightsPeriod=period.dataset.period
    for(const button of $('monitor-controls').querySelectorAll('[data-period]')) button.setAttribute('aria-pressed',String(button===period))
    renderMonitor(visible())
  }
  const pickTab=(id,focus)=>{
    if(insightsTab!==id) Evaluations.invalidate()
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
  // A press is lost when the page draws the tabs again before the release. The tab under the pointer is still the one meant.
  let pressedTab=null
  $('monitor-body').onpointerdown = e => { pressedTab=e.target.closest('[data-insights-tab]') }
  $('monitor-body').onpointerup = e => {
    const id=pressedTab?.dataset.insightsTab, redrawn=pressedTab && !pressedTab.isConnected
    pressedTab=null
    if(redrawn && e.target.closest('[data-insights-tab]')?.dataset.insightsTab===id) pickTab(id,false)
  }
  $('monitor-body').onclick = e => {
    const tab=e.target.closest('[data-insights-tab]')
    if(tab) {pickTab(tab.dataset.insightsTab,false);return}
    // A whole row of the jobs list leads to the job; its title is the button the keyboard reaches.
    const link=e.target.closest('.monitor-open-job') || (!e.target.closest('a, button') && e.target.closest('.job-row')?.querySelector('.monitor-open-job'))
    if(link) showOnBoard(link.dataset.repo,link.dataset.job,link)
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
    const archivedChip=e.target.closest('[data-jobs-archived]')
    if(archivedChip) toggleArchived(archivedChip)
    if(all||filter) {
      if(showArchived) { showArchived=false; for (const [key] of JOB_KINDS) jobsShown.add(key) }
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

// The list in view stays until the archived jobs are here to replace it.
async function toggleArchived(button) {
  if(!showArchived && !archiveReady()) await once(button,loadArchive)
  if(monitorView!=='jobs') return
  showArchived=!showArchived
  finishedLimit=50
  jobsEnter=true; renderMonitor(visible()); jobsEnter=false
  $('monitor-body').querySelector('[data-jobs-archived]').focus()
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
  if(monitorView!=='inbox') return ''
  if(!loaded) return loadingRows()
  const waiting = jobs.filter(inInbox).sort(byUrgency)
  return waiting.length?jobGroup('Needs you','needs',waiting.map(entry=>({entry,status:cardStatus(entry.job,entry.live)})),'h2')
    :'<div class="jobs-head"><h2>Needs you</h2></div><p class="note">No unanswered questions, failed jobs or pending handoffs.</p>'
}

function renderMonitor(jobs) {
  // Overview shows the follow-ups. Dropping them on each drawing there would read them again without end.
  if(monitorView!=='insights' || !['evaluations','overview'].includes(insightsTab)) Evaluations.invalidate()
  // Improvements asks for its own period when it searches. The control above filters by creation and would change nothing there.
  const improving=monitorView==='insights' && insightsTab==='improvements'
  if(!improving) Improvements.leave()
  $('monitor-controls').hidden=improving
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
  if(monitorView==='harnesses') { FactoryHarnesses.render();return }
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
    FactorySignals.showGlobal(host.querySelector('[data-signal-network]'),sources,jobs,selectedRepo,now(),DEMO_MODE)
    return
  }
  FactorySignals.closeGlobal()
  const length=Number(insightsPeriod)*86400000, since=insightsPeriod==='all'?-Infinity:now()-length
  // Totals without the archived jobs would be wrong. Show that they load until they are here.
  const loading=showsArchive() && !archiveReady(), archived=loading?null:archivedJobs(sources)
  if(loading) requestArchive()
  const insightJobs=monitorView==='insights' && archived?[...jobs,...archived]:jobs
  const within=(field,from,to)=>insightJobs.filter(e=>{const at=Date.parse(e.job[field]);return at>=from && at<to})
  if(monitorView==='overview') offerBoards()
  const html=dailyView()?dailyPage(jobs):monitorView==='jobs'?jobsPage(jobs,archived,archivedCount(sources)):loading?insightsLoading():insightsPeriod==='all'?insightsPage(within('created',since,Infinity),null)
    :insightsPage(within('created',since,Infinity),within('created',since-length,since),within('ended',since,Infinity),within('ended',since-length,since))
  const host=$('monitor-body')
  if(shown.get(host)===html) return
  const focused=host.contains(document.activeElement)?document.activeElement:null
  const opener=open?.returnFocus
  const hiddenOpen=host.querySelector('[data-hidden-jobs]')?.open
  const scroll=host.querySelector('.monitor-scroll')?.scrollLeft
  const tabScroll=host.querySelector('.insights-tabs')?.scrollLeft
  setHtml(host,html)
  if(hiddenOpen) host.querySelector('[data-hidden-jobs]')?.setAttribute('open','')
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
function filterChips(scope,shown,count,label,archived) {
  const tick='<svg class="i tick" viewBox="0 0 24 24" aria-hidden="true"><path d="m5 12.5 4.5 4.5L19 7.5"/></svg>', inArchive=scope==='jobs'&&showArchived, every=shown.size===JOB_KINDS.length, all=every&&!inArchive
  const on=key=>!every&&!inArchive&&shown.has(key)
  const chip=([key,name,tone])=>'<button type="button" class="job-chip tone-'+tone+'" data-'+scope+'-filter="'+key+'" aria-pressed="'+on(key)+'">'
    +'<span class="mark">'+(on(key)?tick:'<i></i>')+'</span>'+name+'<span class="count">'+count(key)+'</span></button>'
  const total=JOB_KINDS.reduce((n,[key])=>n+count(key),0)
  return '<div class="jobs-filter" role="group" aria-label="'+label+'"><button type="button" data-'+scope+'-all aria-pressed="'+all+'"><span class="mark">'+(all?tick:'<i></i>')+'</span>All<span class="count">'+total+'</span></button>'
    +JOB_KINDS.map(chip).join('')
    +(archived===undefined?'':'<button type="button" class="job-chip tone-quiet" data-'+scope+'-archived aria-pressed="'+inArchive+'"><span class="mark">'+(inArchive?tick:'<i></i>')+'</span>Archived<span class="count">'+archived+'</span></button>')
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
    '<output aria-live="polite"></output><footer><button class="btn" type="button">'+buttonLabel('close','Close')+'</button><button class="btn primary">'+buttonLabel('save','Estimate')+'</button></footer></form>'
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
// One row per board and repository, the most expensive first: what a job there costs and how long it works.
function spendingDetail(entries,runs) {
  scenarioRuns = runs
  const simulate = runs.some(r=>r.tool && r.models?.length===1) ? '<button class="btn" data-scenario>'+'Estimate cost'+'</button>' : ''
  const groups = new Map()
  for (const entry of entries) {
    const {job,repo} = entry, key = JSON.stringify([repo.id,cardRepo(job)])
    if (!groups.has(key)) groups.set(key,{board:repo.workspaceName||repo.name||'',repo:cardRepo(job),entries:[]})
    groups.get(key).entries.push(entry)
  }
  const rows = [...groups.values()].map(group=>{
    const agents = group.entries.flatMap(({job})=>(job.steps||[]).filter(run=>!isToolRun(run)))
    const unpriced = agents.filter(run=>usdOf(run)===null), times = group.entries.map(activeMillis).filter(Number.isFinite)
    const cost = money(agents), jobs = group.entries.length
    return {...group,jobs,runs:agents.length,cost,unpriced,perJob:cost===null?null:cost/jobs,time:times.length?times.reduce((sum,t)=>sum+t,0)/times.length:null}
  }).sort((a,b)=>(b.cost||0)-(a.cost||0) || b.runs-a.runs)
  const all = money(runs), interruptions = runs.filter(r=>FAILED_RUN.includes(r.status) || r.status==='stopped')
  const table = '<div class="monitor-scroll"><table class="monitor-table"><thead><tr><th>Board and repository</th><th class="num">Jobs</th><th class="num">Agent runs</th><th class="num">Cost</th><th class="num">Share of spend</th><th class="num">Cost per job</th><th class="num">Active time per job</th></tr></thead><tbody>'
    + rows.map(row=>'<tr><td>'+esc(row.board)+'<small title="'+esc(row.repo)+'">'+esc(repoName(row.repo).replace(/\.git$/,''))+'</small></td><td class="num">'+row.jobs+'</td><td class="num">'+row.runs+'</td><td class="num">'
      + (row.cost===null?(row.runs?notReported:'—'):usd(row.cost)+(row.unpriced.length?'+':''))+(row.cost!==null && row.unpriced.length?'<small>'+esc(spendBreakdown(row.unpriced))+'</small>':'')+'</td><td class="num">'+shareOf(row.cost,all)+'</td><td class="num">'
      + (row.perJob===null?'—':usd(row.perJob)+(row.unpriced.length?'+':''))+'</td><td class="num">'+(row.time===null?'—':span(row.time))+'</td></tr>').join('')+'</tbody></table></div>'
  return '<section class="panel"><div class="panel-head"><h2>By board and repository</h2>'+simulate+'</div>'+(rows.length?table:'')
    + (interruptions.length?'<p class="metric-note">Runs that failed or were stopped cost '+usd(money(interruptions))+' of this.</p>':'')+'</section>'
}

const historyKey=()=> 'factory.history.'+(activeWorkspace || 'demo')
function outsideWindow(job,days) {
  return days>0 && job.ended && job.stage!=='failed' && ms(job.ended)<now()-days*86400000
}
function jobsPage(jobs,archive,archiveSize=archive.length) {
  const days=Number(localStorage.getItem(historyKey()))||0
  const hidden=jobs.filter(e=>outsideWindow(e.job,days)).length
  const windowPicker='<label class="history-window">Finished jobs <select data-history-window>'+
    [0,30,90,365].map(n=>'<option value="'+n+'"'+(days===n?' selected':'')+'>'+(n?'Last '+n+' days':'All dates')+'</option>').join('')+
    '</select>'+(hidden?' · '+hidden+' hidden in this view. Insights includes all dates.':'')+'</label>'
  // Put requests for attention first and keep each group newest first.
  const priority = row => Number(jobKind(row.status) === 'needs')
  const created=({entry:{job}})=>Date.parse(job.created)||0
  const rows=jobs.map(entry=>({entry,status:cardStatus(entry.job,entry.live)})).sort((a,b)=>priority(b)-priority(a)||created(b)-created(a)||(a.entry.job.id<b.entry.job.id?1:-1))
  const of=key=>rows.filter(row=>jobKind(row.status)===key)
  const finished=rows.filter(row=>jobsShown.has(jobKind(row.status)) && ['done','quiet'].includes(row.status[1]))
  const older=new Set(finished.filter(r=>outsideWindow(r.entry.job,days)))
  const hiddenJobs=older.size?'<details data-hidden-jobs><summary>Hidden jobs ('+older.size+')</summary>'+
    '<p class="note">This filter only changes this view. Saved jobs and statistics are retained.</p>'+
    [...older].slice(0,finishedLimit).map(({entry})=>'<p>'+jobLink(entry)+' · '+esc(cardPlace(entry.repo,entry.job))+' · '+esc(new Date(entry.job.ended).toLocaleDateString())+'</p>').join('')+
    (older.size>finishedLimit?'<button type="button" class="btn monitor-more">Show older hidden jobs</button>':'')+'</details>':''
  const recent=finished.filter(r=>!older.has(r))
  for(const row of recent.slice(finishedLimit)) older.add(row)
  const shown=rows.filter(row=>jobsShown.has(jobKind(row.status))&&!older.has(row))
  if(!loaded) return '<div class="jobs-head"><h2 class="sr">Recent jobs</h2></div>'+loadingRows()
  if(!rows.length&&!archiveSize) return '<p class="lane-empty jobs-empty">No jobs yet. Choose New job to start one.</p>'
  const head='<div class="jobs-head"><h2 class="sr">'+(showArchived?'Archived jobs':'Recent jobs')+'</h2>'+filterChips('jobs',jobsShown,key=>of(key).length,'Jobs to show',archiveSize)+(showArchived?'':windowPicker)+'</div>'
  if(showArchived) {
    if(!archive) return head+loadingRows()
    const old=archive.map(entry=>({entry,status:cardStatus(entry.job,entry.live)})).sort((a,b)=>created(b)-created(a))
    return head+(old.length?jobGroup('','archived',old.slice(0,finishedLimit))
      :'<p class="lane-empty jobs-empty">No archived jobs. A job you archive leaves its board and can still be read here.</p>')
      +(old.length>finishedLimit?'<button type="button" class="btn monitor-more">Show older jobs</button>':'')
  }
  return head
    +(shown.length?JOB_GROUPS.map(([key,title,kinds])=>{
      const group=shown.filter(row=>kinds.includes(jobKind(row.status)))
      return group.length?jobGroup(title,key,group,'h3',key==='finished'?recent.length:group.length):''
    }).join('')
      :hiddenJobs?'':'<p class="lane-empty jobs-empty">No job matches these filters.</p>')
    +(recent.length>finishedLimit?'<button type="button" class="btn monitor-more">Show older jobs</button>':'')+hiddenJobs
}

// The list reads as one panel per situation. Failed jobs have their own, so each heading counts what its filter counts.
const JOB_GROUPS = [['needs','Needs you',['needs']],['failed','Failed',['failed']],['running','Running',['running']],['finished','Finished',['done','rejected','cancelled']]]
const loadingRows = () => '<div class="job-group"><ul class="job-list" aria-busy="true" aria-label="Loading jobs">'+skeletonRows()+'</ul></div>'
function jobGroup(title,key,rows,level='h3',count=rows.length) {
  // The scope above the list names a single board. Rows from several boards name their own.
  const several=new Set(rows.map(({entry:{repo,job}})=>cardPlace(repo,job))).size>1 || visibleSources().filter(r=>r.workspaceId||r.columns).length>1
  return '<section class="job-group is-'+key+'">'
    +(title?'<'+level+' class="job-group-head"><i aria-hidden="true"></i>'+title+' <b>'+count+'</b></'+level+'>':'')
    +'<ul class="job-list'+(jobsEnter?' enter':'')+'">'+rows.map((row,i)=>jobRow(row,i,title,several)).join('')+'</ul></section>'
}

// Where the job is among the board's work columns, with the step's own name below.
function jobTrack({job,repo}) {
  if(job.ended) return ''
  const id=job.awaitingRepositoryAt||(working(job)?job.stage:job.failedAt||job.workflow?.pausedAt||job.stage)
  const where=job.workflow?.stepName||repo.stepDefinitions?.[id]?.name||job.failedAt||''
  const columns=workspaceLanes(repo).filter(lane=>lane.column.steps.length), at=columns.findIndex(lane=>lane.column.steps.includes(id))
  const marks=at<0||columns.length<2?'':'<span class="jr-marks" role="img" aria-label="'+esc(columns[at].label+', column '+(at+1)+' of '+columns.length)+'">'
    +columns.map((_,i)=>'<i'+(i===at?' class="on"':'')+'></i>').join('')+'</span>'
  return marks+(where?'<span class="jr-where">'+esc(where)+'</span>':'')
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
function jobRow({entry,status:[state,tone]},index,group,several) {
  const {job,repo,live}=entry, finished=tone==='done'||tone==='quiet'
  // When it finished (or started) and how long it took: the exact time is the tooltip.
  const asking=job.stage==='needs-human'
  const attention=dailyView() && inInbox(entry) && attentionAt(job)
  const at=attention||job.ended||job.created, exact=new Date(at).toLocaleString(undefined,{dateStyle:'medium',timeStyle:'short'})
  const duration=job.ended?'<span title="Time from start to finish">took '+span(Date.parse(job.ended)-Date.parse(job.created))+'</span>':''
  const work=workStrip(entry), worked=!work && !job.ended && activeMillis(entry)
  const verb=attention?(asking?'asked ':'updated '):job.ended?'':'started '
  const times='<div class="jr-time"><span class="jr-when" title="'+(attention?(asking?'Asked ':'Updated '):job.ended?'Finished ':'Started ')+esc(exact)+'">'+verb+since(at)+' ago</span>'
    +duration+(worked?'<span class="jr-worked" title="Time agents have worked on this job, without waiting">worked '+span(worked)+'</span>':'')+'</div>'
  const current=finished?null:nowState(job,repo,live)
  // The heading or the line about the agent already says it for most rows. Name the state when neither does.
  const label=state[0].toUpperCase()+state.slice(1), named=label===group || group==='Finished' && state==='done'
  const chip=named || state==='stopped' && current?'':'<span class="job-chip c-state tone-'+tone+'"><i aria-hidden="true"></i>'+esc(label)+'</span>'
  const [number,...rest]=job.id.split('-'), slug=rest.join('-')
  const action = jobAction(entry,tone)
  const why=dailyView() && inInbox(entry) && (contactLost(job)||current?.hung) ? '<span class="jr-issue">'+esc(nextAction(entry))+'</span>' : ''
  const place=several?'<span class="jr-place">'+esc(cardPlace(repo,job))+'</span>':''
  return '<li class="job-row tone-'+tone+(job.stage==='rejected'?' struck':'')+(work?' running':'')+(work && isSilent(job,repo,live)?' silent':'')+'" style="--i:'+Math.min(index,8)+';--tc:'+(Object.hasOwn(TYPES,job.type)?'var(--t-'+job.type+')':'var(--muted)')+'">'
    +'<span class="jr-type" role="img" aria-label="'+esc(typeName(job.type))+'" title="'+esc(typeName(job.type))+'">'+typeIcon(job.type)+'</span>'
    +'<div class="jr-main"><div class="jr-title">'+jobLink(entry,job.title)+'<span class="jr-id"'+(slug?' title="'+esc(slug)+'"':'')+'>#'+esc(number)+'</span></div>'
    +rowNow(current)+(chip||place||why?'<div class="jr-status">'+chip+place+why+'</div>':'')+'</div>'
    +'<div class="jr-track">'+jobTrack(entry)+'</div><div class="jr-side">'+work+action+'</div>'+times+'</li>'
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
const periodControl=()=>'<span class="period-label" id="period-label">Jobs created</span><span class="seg" role="group" aria-labelledby="period-label">'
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
const shareOf=(cost,all)=>cost===null||!all?'—':'<span class="share"><i><b style="width:'+100*cost/all+'%"></b></i>'+'<em>'+Math.round(100*cost/all)+'%</em></span>'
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
const tile=(label,value,note,values,change='')=>'<div class="metric"><span>'+label+'</span><div class="metric-top"><strong>'+value+change+'</strong>'+(values?sparkline(values):'')+'</div><small class="metric-note">'+note+'</small></div>'

function insightTabs(){
  return '<div class="d-tabs insights-tabs" role="tablist" aria-label="Insights">'+INSIGHT_TABS.map(([id,label])=>'<button type="button" class="d-tab" role="tab" data-insights-tab="'+id+'" aria-selected="'+(insightsTab===id)+'"'
    +(insightsTab===id?'':' tabindex="-1"')+'>'+label+'</button>').join('')+'</div>'
}

const delivered=r=>Number.isFinite(r.ended) && cardStatus(r.entry.job,r.entry.live)[0]==='done'
const wasted=job=>job.decision==='cancelled' || job.stage==='rejected'
function cardRows(entries) {
  return entries.map(entry=>{
    const {job}=entry, events=job.events||[], ended=Date.parse(job.ended), start=Date.parse(job.created)
    const elapsed=(ended||now())-start, active=activeMillis(entry)
    const changes=entry.quality?.changes ?? events.filter(e=>e.outcome==='CHANGES' || e.text.startsWith('Human requested changes:')).length
    return {entry,ended,elapsed,active,changes,returns:stepReturns(job)}
  }).sort((a,b)=>b.elapsed-a.elapsed)
}

// The eight measures on Overview for one set of cards. Null means the cards say nothing about it.
// Deliveries, lead time and bugs fixed read ended, the cards that closed in the period: of the cards
// created in it, the newest are still open, so counting those would always show a decline.
function flowMeasures(entries,days,ended=entries) {
  const outcomes=cardRows(ended).filter(r=>Number.isFinite(r.ended)), deliveries=outcomes.filter(delivered)
  const isBug=e=>e.job.type==='bug', bugs=new Set([...entries,...ended].filter(isBug))
  const rows=cardRows(entries), closed=rows.filter(r=>Number.isFinite(r.ended)), done=closed.filter(delivered)
  const finished=closed.filter(r=>r.entry.job.stage!=='rejected'), clean=finished.filter(r=>r.returns===0)
  const closedRuns=closed.flatMap(r=>r.entry.job.steps||[]), priced=!closedRuns.some(r=>!isToolRun(r) && usdOf(r)===null)
  const waits=entries.flatMap(humanWaits).sort((a,b)=>a-b)
  const merged=new Set(ended.flatMap(e=>(e.pullRequests||[]).filter(pr=>pr.state==='merged').map(pr=>pr.url.toLowerCase()))).size
  const follow=Evaluations.followUps(entries), checked=follow?follow.miss+follow.clean:0
  const changes=rows.reduce((sum,r)=>sum+r.changes,0)
  return {rows,deliveries,merged,finished:finished.length,clean:clean.length,waits:waits.length,changes,bugs:bugs.size,follow,
    perWeek:deliveries.length/(days/7),
    lead:outcomes.length?median(outcomes.map(r=>r.elapsed).sort((a,b)=>a-b)):null,
    failure:checked?follow.miss/checked:null,
    cost:priced && done.length?money(closedRuns)/done.length:null, priced,
    firstPass:finished.length?clean.length/finished.length:null,
    wait:waits.length?median(waits):null,
    rework:rows.length?changes/rows.length:null,
    bugsFixed:deliveries.filter(r=>isBug(r.entry)).length}
}

// The change against the previous period of the same length. Rates move in points, the rest in percent.
function trend(value,before,lowerIsBetter,points) {
  if(value===null || before===null || before===undefined || insightsPeriod==='all') return ''
  const change=points?Math.round(100*(value-before)):before?Math.round(100*(value-before)/before):null
  if(change===null) return ''
  const tone=!change?'flat':(change<0)===lowerIsBetter?'good':'bad'
  const text=(change>0?'↑ ':change<0?'↓ ':'± ')+Math.abs(change)+(points?' pts':'%')
  return '<em class="trend '+tone+'" title="Against the previous '+insightsPeriod+' days">'+text+'</em>'
}

function overviewPage(entries,previous,days,ended,endedBefore) {
  const m=flowMeasures(entries,days,ended), p=previous?flowMeasures(previous,days,endedBefore):{}
  const pct=n=>n===null?'—':Math.round(100*n)+'%'
  const deliveries=m.deliveries.map(r=>({started:r.entry.job.ended}))
  const followed=m.follow?m.follow.miss+m.follow.clean:0
  const flow=tile('Deliveries per week',m.perWeek.toFixed(1),m.deliveries.length+' delivered · '+m.merged+' merged PRs',perDay(deliveries,chartDays(),()=>1),trend(m.perWeek,p.perWeek,false))
    +tile('Lead time',m.lead===null?'—':span(m.lead),'Median, created to closed',null,trend(m.lead,p.lead,true))
    +tile('Change failure rate',pct(m.failure),m.follow===null?'Loading follow-ups':followed?m.follow.miss+' of '+followed+' followed-up deliveries failed':'No delivery follow-ups yet',null,trend(m.failure,p.failure,true,true))
    +tile('Cost per delivery',m.cost===null?'—':'$'+m.cost.toFixed(2),m.priced?'Includes cancelled and rejected work':'Missing prices for closed jobs',null,trend(m.cost,p.cost,true))
  const quality=tile('First-pass yield',pct(m.firstPass),m.clean+' of '+m.finished+' without rework',null,trend(m.firstPass,p.firstPass,false,true))
    +tile('Wait for you',m.wait===null?'—':span(m.wait),'Median per question · '+m.waits+' answered',null,trend(m.wait,p.wait,true))
    +tile('Rework',m.rework===null?'—':m.rework.toFixed(1),m.changes+' change request'+(m.changes===1?'':'s')+' · per job',null,trend(m.rework,p.rework,true))
    +tile('Bugs fixed',m.bugsFixed,'of '+m.bugs+' bug jobs',null,trend(m.bugsFixed,p.bugsFixed,false))
  return '<h2 class="metric-group">Delivery</h2><div class="metric-grid four">'+flow+'</div><h2 class="metric-group">Quality</h2><div class="metric-grid four">'+quality+'</div>'
    +'<div class="overview-panels">'+effortPanel(m.rows)+wastePanel(m.rows,entries)+'</div>'
}

function effortPanel(rows) {
  const efforts=new Map()
  for(const {entry} of rows) for(const run of entry.job.steps||[]) {
    const name=run.workspaceRun?.stepName || run.step
    const end=Date.parse(run.ended) || (entry.live && run.status==='running' ? now() : NaN)
    const duration=end-Date.parse(run.started)
    if(duration>0) efforts.set(name,(efforts.get(name)||0)+duration)
  }
  const ranked=[...efforts].sort((a,b)=>b[1]-a[1]).slice(0,5)
  return ranked.length?panel('Where agents spent time','Top five steps','<div class="effort-chart">'+ranked.map(([name,time])=>
    '<div class="effort-row"><span>'+esc(name)+'</span><i style="width:'+100*time/ranked[0][1]+'%"></i><b>'+span(time)+'</b></div>').join('')+'</div>'):''
}

// What cancelled and rejected cards cost: spend that delivered nothing.
function wastePanel(rows,entries) {
  const lost=rows.filter(r=>wasted(r.entry.job)).map(r=>({r,cost:money(r.entry.job.steps||[])})).filter(w=>w.cost).sort((a,b)=>b.cost-a.cost)
  const total=lost.reduce((sum,w)=>sum+w.cost,0), all=money(entries.flatMap(e=>e.job.steps||[]))
  const note=total?usd(total)+(all?' · '+Math.round(100*total/all)+'% of known cost':''):''
  return panel('Wasted spend',note,lost.length?'<div class="effort-chart">'+lost.slice(0,5).map(({r,cost})=>
    '<div class="effort-row"><span>'+jobLink(r.entry)+'</span><i style="width:'+100*cost/lost[0].cost+'%"></i><b>'+usd(cost)+'</b></div>').join('')+'</div>'
    :'<p class="lane-empty">No cancelled or rejected job has a known cost.</p>')
}

const insightsLoading=()=>insightTabs()+'<div aria-busy="true" aria-label="Loading insights">'+skeletonTiles()+'</div>'
function insightsPage(entries,previous,ended,endedBefore) {
  const tabs=insightTabs()
  if(!loaded) return insightsLoading()
  if(insightsTab==='improvements') return tabs+Improvements.page()
  if(!entries.length && !(insightsTab==='overview' && ended?.length)) return tabs+'<p class="lane-empty">No jobs match this repository, board and creation period.</p>'
  if(insightsTab==='evaluations') return tabs+Evaluations.insights(entries)
  const days=chartDays(), runs=entries.flatMap(e=>e.job.steps||[]), agentRuns=runs.filter(s=>!isToolRun(s))
  if(insightsTab==='agents') return tabs+(membersTable(runs)||'<p class="lane-empty">No agent has run in these jobs yet.</p>')
  if(insightsTab==='cards') return tabs+cardsTable(cardRows(entries))
  if(insightsTab==='spending') {
    const cost=money(runs), unpriced=agentRuns.filter(s=>usdOf(s)===null).length
    const reported=runs.filter(s=>s.tokensReported), count=key=>reported.reduce((sum,s)=>sum+Number(s[key]||0),0)
    const prompt=count('inputTokens')+count('cacheReadTokens')+count('cacheWriteTokens'), tokens=prompt+count('outputTokens')
    const tiles=tile('Known cost',cost===null?'—':'$'+cost.toFixed(2)+(unpriced?'+':''),(agentRuns.length-unpriced)+' of '+agentRuns.length+' agent runs priced',perDay(runs,days,usdOf))
      +tile('Tokens',reported.length?compact(tokens):'—',reported.length?compact(prompt)+' in · '+compact(count('outputTokens'))+' out · '+cacheShare(agentRuns):'No token data',perDay(reported,days,tokensOf))
    return tabs+'<div class="metric-grid">'+tiles+'</div>'+spendingDetail(entries,agentRuns)+spendChart(agentRuns,days)+modelsTable(agentRuns)
  }
  const first=Math.min(...entries.map(e=>Date.parse(e.job.created)).filter(Number.isFinite))
  const length=insightsPeriod==='all'?Math.max(1,(now()-first)/86400000):Number(insightsPeriod)
  return tabs+overviewPage(entries,previous,length,ended,endedBefore)
}

// Where a job is, in the owner's words: its step while it is under way, otherwise how it ended or what it waits for.
function stageName({job,repo,live}) {
  if(working(job)) return job.workflow?.stepName||repo.stepDefinitions?.[job.stage]?.name||job.stage
  const [state]=cardStatus(job,live)
  return state[0].toUpperCase()+state.slice(1)
}

// Every card in view, the longest first: how long it took, how much of that was work, and what it cost.
function cardsTable(rows) {
  let html='<div class="monitor-scroll"><table class="monitor-table"><thead><tr><th>Card</th><th class="num">Elapsed</th><th>Active</th><th class="num">Step visits</th>'
    +'<th class="num">Step returns</th><th class="num">Changes</th><th class="num">Cost</th>'+(DEMO_MODE?'':'<th>Learning report</th>')+'</tr></thead><tbody>'
  for(const r of rows) {
    const {job,repo}=r.entry, cost=money(job.steps||[]), type=Object.hasOwn(TYPES,job.type)?job.type:null
    const progress='<td class="num">'+esc(job.workflow?.visit||'—')+'</td>'
    html+='<tr><td><div class="who"><span class="agent-icon"'+(type?' style="color:var(--t-'+type+')"':'')+' title="'+esc(typeName(job.type))+'">'+icon(type||'job')+'</span>'+jobLink(r.entry)
      +'<small>'+esc(cardPlace(repo,job)+' · '+stageName(r.entry))+'</small></div></td><td class="num">'+span(r.elapsed)+'</td><td>'
      +(r.active===null?'—':span(r.active)+'<span class="active-meter"><i style="width:'+Math.min(100,r.active/Math.max(1,r.elapsed)*100)+'%"></i></span>')+'</td>'+progress
      +'<td class="num">'+r.returns+'</td><td class="num">'+r.changes+'</td><td class="num">'+usd(cost)+'</td>'
      +(DEMO_MODE?'':'<td><a href="/api/learning?repo='+encodeURIComponent(repo.id)+'&amp;job='+encodeURIComponent(job.id)+'" download="learning-'+esc(job.id)+'.json" aria-label="Download learning report for '+esc(job.title)+'">JSON '+actionIcon('download')+'</a></td>')+'</tr>'
  }
  return panel('Cards',rows.length+' jobs · longest first',html+'</tbody></table></div>')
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

// An agent's skills as a count that opens the list. An agent with only its own skill needs neither.
function agentSkills({name,skills}) {
  const list=[...skills].sort()
  if(!list.length || (list.length===1 && list[0].split('/').pop()===name)) return ''
  return '<button type="button" class="agent-skills" data-agent-skills="'+esc(JSON.stringify(list))+'" data-agent="'+esc(name)+'">'+list.length+(list.length===1?' skill':' skills')+'</button>'
}
document.addEventListener('click',event=>{
  const button=event.target.closest('[data-agent-skills]')
  if(!button) return
  const groups=new Map()
  for(const skill of JSON.parse(button.dataset.agentSkills)) {
    const cut=skill.lastIndexOf('/'), folder=cut<0?'Other':skill.slice(0,cut)
    if(!groups.has(folder)) groups.set(folder,[])
    groups.get(folder).push(skill.slice(cut+1))
  }
  confirmAction({title:button.dataset.agent+' · '+button.textContent,html:'<div class="skill-list">'+[...groups].map(([folder,names])=>
    '<h3>'+esc(folder[0].toUpperCase()+folder.slice(1))+'</h3><ul>'+names.map(name=>'<li>'+esc(name)+'</li>').join('')+'</ul>').join('')+'</div>'})
})

// One row per agent or tool across the cards in view: the steps it ran in, what it costs, how long it
// takes, what it returns and how often it had to be stopped. The place to see which agent or skill set
// earns its cost.
function membersTable(runs) {
  const members=new Map()
  for(const run of runs.filter(r=>r.workspaceRun && !r.step.startsWith('consult-'))) {
    const key=(run.tool==='tool'?'tool ':'')+(run.agent||run.step)
    const row=members.get(key)||members.set(key,{name:run.agent||run.step,tool:run.tool==='tool',icon:run.workspaceRun.icon,runs:[],outcomes:new Map(),skills:new Set(),steps:new Set()}).get(key)
    row.runs.push(run)
    row.steps.add(run.workspaceRun.stepName||run.workspaceRun.stepId)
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
  return panel('Agents',rows.length+' agents','<div class="monitor-scroll"><table class="monitor-table"><thead><tr><th>Agent</th><th>Runs in step</th><th class="num">Runs</th><th class="num">Cost</th><th class="num">Median time</th><th>Outcomes</th><th class="num">Stopped or failed</th></tr></thead><tbody>'
    +rows.map(row=>'<tr><td><div class="who"><span class="agent-icon">'+glyph(row)+'</span><span>'+esc(row.name)+'</span>'+(row.tool?'<small>tool, no model</small>':agentSkills(row))+'</div></td>'
      +'<td>'+esc([...row.steps].join(', '))+'</td><td class="num">'+row.runs.length+'</td><td class="num">'
      +(row.tool?'—':row.cost===null?notReported:usd(row.cost)+(row.unpriced?'+':''))+'</td><td class="num">'+(row.time===null?'—':span(row.time))+'</td><td><span class="chips">'
      +([...row.outcomes].sort((a,b)=>b[1]-a[1]).map(([outcome,n])=>'<span class="tag '+outcomeTone(outcome)+'">'+esc(outcome)+' '+n+'</span>').join('')||'—')+'</span></td><td class="num">'+(row.stops||'—')+'</td></tr>').join('')
    +'</tbody></table></div>')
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
    +'<div class="bars-days" aria-hidden="true">'+days.map((day,i)=>'<span>'+((days.length-1-i)%every?'':esc(date(day)))+'</span>').join('')+'</div></div>')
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
  return panel('Models','','<div class="monitor-scroll"><table class="monitor-table"><thead><tr><th>Adapter and model</th><th class="num">Runs</th><th class="num">Tokens in</th><th class="num">Tokens out</th><th class="num">Cache reads</th><th class="num">Cost</th><th class="num">Per run</th><th class="num">Median time</th><th class="num">Share of spend</th></tr></thead><tbody>'
    +rows.map(row=>'<tr><td><div class="who">'+ownerMark(row.run.models?.length>1?'other':ownerOf(row.run))+'<code>'+esc(name(row.run))+'</code><small>'+esc(row.run.tool||'Adapter unknown')+'</small><small>'+esc(spendBreakdown(row.list))+'</small></div></td><td class="num">'+row.list.length+'</td><td class="num">'
      +tokens(row.reported,'inputTokens')+'</td><td class="num">'+tokens(row.reported,'outputTokens')+'</td><td class="num">'+tokens(row.reported,'cacheReadTokens')+'</td><td class="num">'
      +(row.cost===null?notReported:usd(row.cost)+(row.unpriced?'+<small>'+row.unpriced+' unreported</small>':''))+'</td><td class="num">'+usd(row.perRun)+'</td><td class="num">'+(row.time===null?'—':span(row.time))+'</td><td class="num">'
      +shareOf(row.cost,all)+'</td></tr>').join('')
    +'</tbody></table></div>')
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
  return `<button type="button" class="btn danger" data-ws-delete aria-label="${action} workspace ${esc(ws.name)}">
    ${buttonLabel(ws.repositoryRoot ? 'repo' : 'trash', compact ? action : action + ' workspace')}</button>`
}

async function removeWorkspace(ws) {
  const disconnect = !!ws.repositoryRoot
  const removed = await confirmRemoval({
    noun:'workspace', name:ws.name, disconnect,
    detail:disconnect ? ws.workspaceFolder : 'Global · ' + ws.id + ' · ' + ws.boards.length + (ws.boards.length === 1 ? ' board' : ' boards'),
    effect:disconnect
      ? 'This disconnects the workspace from this machine and pauses its schedules. All repository files stay in place. You can reopen it later.'
      : 'Kugg will archive this workspace, including its boards, jobs, drafts and skills, and stop its schedules. Linked repositories stay on disk. You cannot undo this here.',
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
  const running=jobs.filter(e=>isWorking(e.job,e.live)).length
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
  const effect = 'Kugg will archive this board, its jobs and draft. Other boards and Git branches stay in place.'
    + (ws.repositoryRoot ? ' This edits the workspace YAML in your checkout.' : '')
    + (inherited ? ' Template updates will no longer restore this board.' : '')
  const removed = await confirmRemoval({
    noun:'board', name:board.workspaceName, detail:ws.name + ' · ' + board.id, effect,
    path:'/api/board-editor/delete', body:{id:board.id, repositoryRoot:ws.repositoryRoot}
  })
  if (removed) {
    if (monitorView === 'editor') location.replace('#view-workspaces')
    else history.replaceState(null, '', '#view-workspaces')
    await pollLoop()
    await renderWorkspaces(true)
  }
}

async function renderWorkspaces(force=false) {
  const host=$('monitor-body'), home=monitorView==='home'
  if(DEMO_MODE){setHtml(host,'<p class="lane-empty">The demo has no workspaces to change.</p>');return}
  if(!home && monitorView!=='workspaces') return
  const request=++workspaceRequest
  let list
  try {
    list=await workspaceList()
    // The read takes time: a press that began meanwhile must still find its link.
    await released
  }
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
      +'<p class="metric-note">'+(list.length?'Choose a workspace to start a job.':'Create a workspace to set up your first board.')+'</p>'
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
  const {side,main}=WorkspacePage.show(host,ws,force)
  playEntrance()
  side.querySelector('[data-ws-board]').onclick=event=>openNewBoard(event.currentTarget)
  WorkspaceGuide.overview(ws, main, side)
  for(const button of main.querySelectorAll('[data-ws-delete]')) button.onclick=()=>removeWorkspace(ws)
  for(const button of main.querySelectorAll('[data-delete-board]')) button.onclick=()=>removeBoard(data.repos.find(b=>b.id===button.dataset.deleteBoard),ws)
  for(const add of side.querySelectorAll('[data-repo-add]')) add.onclick=()=>openRepositoryDialog(add,async()=>{
    await renderWorkspaces(true)
    side.querySelector('[data-repo-add]')?.focus()
  })
  for(const rename of main.querySelectorAll('[data-ws-rename]')) rename.onclick=()=>openRenameDialog(rename,ws)
  for(const remove of main.querySelectorAll('[data-repo-remove]')) remove.onclick=()=>once(remove,async()=>{
    const sure=await confirmAction({title:'Remove this repository from the workspace?',icon:'trash',action:'Remove repository',
      html:'<p><b>'+esc(remove.dataset.name)+'</b> leaves the workspace. Its jobs stay on the boards, and all checkout files stay in place.</p>',
      run:async()=>{
        const result=await saveWorkspaceRepository({workspace:remove.dataset.repoRemove,path:remove.dataset.path,runnerRepository:remove.dataset.path?undefined:remove.dataset.identity,remove:true})
        if(!result.ok) throw Error(await result.text())
      }})
    if(!sure) return
    history.replaceState(null,'','#view-workspaces')
    await renderWorkspaces(true)
    $('monitor-body').querySelector('[data-repo-add]')?.focus()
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
    +'<p role="status"></p><footer>' + cancelButton() + '<button type="submit" class="btn primary"></button></footer></form>'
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
  WorkspaceGuide.attach(dialog, list[0], updateStorage)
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
        const made=await WorkspaceGuide.create(payload)
        dialog.close()
        await renderWorkspaces(true)
        $('monitor-body').querySelector('[data-workspace="'+CSS.escape(made.id)+'"] .ws-open')?.focus()
      } catch(error){status.textContent=error.message}
    },form)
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
    +'<p role="status"></p><footer>' + cancelButton() + '<button type="submit" class="btn primary"></button></footer></form>'
  const form=dialog.querySelector('form'), status=form.querySelector('[role=status]'), save=form.querySelector('[type=submit]'), id=trigger.dataset.wsRename
  const {name,inherit,template,importBoard,replace}=form.elements
  name.value=trigger.dataset.name
  // Keep the entire selection on a rename, including separately inherited standalone boards.
  const multiple=ws.templates.length>1
  if(multiple) template.prepend(new Option(ws.templates.map(workspaceTemplateName).join(' + '),'#current'))
  const current=multiple?'#current':ws.templates[0], linked=ws.inheritedBoards||[]
  const chosenTemplates=()=>template.value==='#current'?ws.templates:[template.value]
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
    const keys=chosenTemplates().flatMap(id=>ws.templateSets?.[id]||[id])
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
          templates:inherit.checked?chosenTemplates():[],inheritedBoards:inherit.checked?selected():[],importBoard:inherit.checked?null:importBoard.value})})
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

function openRepositoryDialog(trigger,onAdded,guide) {
  const dialog=document.createElement('dialog')
  dialog.className='skill-editor'
  dialog.setAttribute('aria-labelledby','repo-dialog-title')
  const runnerMode=!!data.runners
  dialog.innerHTML='<form>'+dialogHeading('Add a repository to '+trigger.dataset.name,'repository','repo-dialog-title')
    +(runnerMode?'<label><span>Location</span><select name="location"><option value="runner">Online runner</option><option value="server">Kugg server</option></select></label>':'')
    +(runnerMode && guide?.personal.length ? '<label data-machine>Runner<select name="runnerId"><option value="">Any online runner</option>'
      +guide.personal.map(machine=>`<option value="${esc(machine.id)}">${esc(machine.name)}</option>`).join('')
      +'</select><small>Check the checkout here. Jobs can still use other eligible runners.</small></label>':'')
    +'<label><span data-runner>Repository on an online runner <small>Enter the identity from kugg checkout. This links it to the workspace until removed.</small></span>'
    +'<span data-server>Folder on the Kugg server <small>Enter a Git checkout on the server. If another workspace has it, the link moves here.</small></span>'
    +'<input name="path" required class="mono" spellcheck="false"></label>'
    +(guide?.repositories.length ? '<strong>Already connected</strong>'+guide.repositories.map(repo=>'<small>'+esc(repo.identity || repo.name)+'</small>').join(''):'')
    +'<p role="status"></p><footer>' + cancelButton() + '<button type="submit" class="btn primary"></button></footer></form>'
  const form=dialog.querySelector('form'), status=form.querySelector('[role=status]'), save=form.querySelector('[type=submit]')
  const onRunner=()=>runnerMode && form.elements.location.value==='runner'
  function locationChanged() {
    form.querySelector('[data-runner]').hidden=!onRunner()
    form.querySelector('[data-server]').hidden=onRunner()
    if(form.elements.runnerId) form.querySelector('[data-machine]').hidden=!onRunner()
    form.elements.path.placeholder=onRunner()?'github.com/team/orders-api':'~/src/orders-api'
    form.elements.path.value=''
    status.textContent=''
  }
  if(runnerMode) form.elements.location.onchange=locationChanged
  if(form.elements.runnerId) form.elements.runnerId.onchange=()=>{status.textContent=''}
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
        const result=await saveWorkspaceRepository({workspace:trigger.dataset.repoAdd,...(onRunner()?{runnerRepository:value,runnerId:form.elements.runnerId?.value||undefined}:{path:value})})
        if(!result.ok) throw Error(await result.text())
        dialog.close()
        await onAdded()
      } catch(error){status.textContent=error.message}
    })
  }
  document.body.append(dialog);dialog.showModal();form.elements.path.focus()
}

// A job drafted from a trigger's match belongs to that item for as long as the text names it.
const draftedReference = form => form.dataset.reference && form.elements.request.value.includes(form.dataset.reference) ? form.dataset.reference : null

// A personal CLI is opt-in. The default card waits for takeover.
function initComposer() {
  const form=$('composer'), {request,board,repository}=form.elements, status=form.querySelector('[role=status]'), start=form.querySelector('[type=submit]')
  board.addEventListener('change',offerRepositories)
  form.elements.tool.onchange=()=>{offerModels();updateStartLabel()}
  form.elements.model.onfocus=()=>refreshModels(discovery)
  updateStartLabel()
  Attachments.init()
  const grow=()=>{request.style.height='';request.style.height=Math.min(request.scrollHeight+2,innerHeight*.5)+'px'}
  request.oninput=()=>{request.setCustomValidity('');status.textContent='';grow()}
  form.querySelector('[data-starters]').onclick=e=>{
    const starter=e.target.closest('[data-starter]')?.dataset.starter
    if(starter==null) return
    // Insert through the browser so that Undo takes the starter away and leaves the owner's text.
    request.focus()
    const caret=request.selectionEnd
    request.setSelectionRange(caret,caret)
    const lead=caret && !/\s$/.test(request.value.slice(0,caret)) ? '\n' : ''
    document.execCommand('insertText',false,lead+starter)
    const blank=/\[[^\]]*\]/.exec(starter), from=caret+lead.length
    if(blank) request.setSelectionRange(from+blank.index,from+blank.index+blank[0].length)
  }
  form.querySelector('.composer-box').onclick=e=>{if(!e.target.closest('select,button,input,label,textarea,a')) request.focus()}
  request.onkeydown=e=>{ if(e.key==='Enter' && (e.ctrlKey||e.metaKey)) {e.preventDefault();form.requestSubmit()} }
  form.onsubmit=async event=>{
    event.preventDefault()
    if(!request.value.trim()){request.setCustomValidity('Write what should be done.');request.reportValidity();return}
    if(!board.value || DEMO_MODE) return
    if(Attachments.uploading){status.textContent='Wait until the files are uploaded.';return}
    const tool=form.elements.tool.value, model=tool?form.elements.model.value:''
    await once(start,async()=>{
      status.textContent='Creating…'
      try {
        const boardId=board.value
        const result=await fetch('/api/workspace/run',{method:'POST',headers:{'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'},
          body:JSON.stringify({workspace:boardId,tool:tool||undefined,model:model||undefined,request:request.value,reference:draftedReference(form),tags:draftedReference(form) ? JSON.parse(form.dataset.tags || '[]') : [],repository:repository.value||null,otherRepositories:markedRepositories().slice(1),attachments:Attachments.ids})})
        if(!result.ok) {
          const message = (await result.text()).trim()
          if(result.status >= 500) throw Error()
          status.textContent = message || 'Could not create the job. Check the selected board and fields.'
          return
        }
        const cardId=(await result.text()).trim()
        Attachments.clear()
        request.value='';request.style.height='';delete form.dataset.tags;delete form.dataset.reference
        pick(form.querySelector('[data-clis]'),form.elements.tool,'')
        status.textContent=''
        showCreatedJob(cardId)
      } catch {
        status.innerHTML='<span>Creation could not be confirmed. Check Jobs before retrying.</span> <a class="btn" href="#view-jobs">Open Jobs</a>'
        pollLoop()
      }
    })
  }
}

// A status filter left from earlier browsing must not hide the job that was just created.
async function showCreatedJob(cardId) {
  for(const key of ['needs','running','failed']) jobsShown.add(key)
  if(monitorView==='overview') location.hash='#view-jobs'
  await pollLoop()
  if(monitorView==='jobs' && document.activeElement===$('monitor-title'))
    $('monitor-body').querySelector('.monitor-open-job[data-job="'+CSS.escape(cardId)+'"]')?.focus()
}

function canChooseRepository(board) {
  return Object.values(board?.stepDefinitions || {}).some(step => !step.disabled && step.repository !== 'none')
}

// Show the workspace boards that accept cards from the dashboard.
function offerBoards() {
  const form=$('composer'), {board}=form.elements
  form.querySelector('[data-greeting]').textContent=greeting(new Date().getHours())
  const shown=repoSources().filter(r=>(r.workspaceId || (DEMO_MODE && r.boardId)) && !r.configurationError), boards=shown.filter(r=>DEMO_MODE || takesDashboardCards(r))
  const key=JSON.stringify([shown.length,...boards.map(r=>[r.id,r.teamName,r.workspaceName,canChooseRepository(r),r.repositoryLocked,r.repositories,r.cardTypes,r.columns?.find(c=>c.triggers?.some(t=>t.source==='dashboard'))?.name])])
  if(form.dataset.boards===key) return
  form.dataset.boards=key
  const kept=board.value
  board.replaceChildren(...boards.map(source=>new Option(activeWorkspace?source.workspaceName:boardTitle(source),source.id)))
  if(!DEMO_MODE && (boards.length>1 || (kept && boards.length && !boards.some(r=>r.id===kept)))) board.prepend(new Option('Choose board','',true,true))
  if(boards.some(r=>r.id===kept)) board.value=kept
  else if(boards.length===1) board.value=boards[0].id
  const choose=boards.length>1
  const targets=form.querySelector('[data-boards]')
  targets.hidden=!choose || DEMO_MODE
  board.disabled=DEMO_MODE || !boards.length
  if(!targets.hidden) chips(targets.querySelector('.composer-chips'),board,
    [...board.options].filter(o=>o.value).map(o=>({value:o.value,label:o.text})))
  else offerRepositories()
  const note=DEMO_MODE?'The demo starts no jobs.':boards.length?'':shown.length?'No board here takes jobs from the dashboard. In Settings › Boards, select a column, check Dashboard under Triggers and publish.':'No board is selected. Make one in Settings › Boards.'
  // The line also tells which file was refused. Replace only what was written here.
  const status=form.querySelector('[role=status]')
  if(note || status.textContent===form.dataset.boardNote) status.textContent=note
  form.dataset.boardNote=note
}

// Toggle chips that fill a hidden field: pressing the chosen chip again clears it.
function chips(host,input,items,locked=false) {
  host.replaceChildren(...items.map(({value,label,title})=>{
    const chip=document.createElement('button')
    chip.type='button'
    chip.className='chip'
    chip.dataset.value=value
    chip.append(label)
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

function greeting(hour) {
  return hour<5 || hour>=18 ? 'Good evening' : hour<12 ? 'Good morning' : 'Good afternoon'
}

function updateStartLabel() {
  const form=$('composer'), tool=form.elements.tool.value, send=form.querySelector('[type=submit]')
  const label=tool?'Create & start':'Create job'
  send.innerHTML=actionIcon('up')+'<span class="sr">'+esc(label)+'</span>'
  send.title=label+' · '+(/Mac|iPhone|iPad/.test(navigator.platform)?'⌘':'Ctrl')+' + Enter'
}

// The harnesses a personal runner reports for this workspace, without those removed in Harnesses.
// None chosen creates the card to start later from a CLI.
let discovery=0, harnessOffer=[]
async function startChoices(board) {
  const ticket=++discovery
  const form=$('composer'), host=form.querySelector('[data-clis]')
  chips(host,form.elements.tool,[])
  if(!board?.teamId && !DEMO_MODE) return
  try {
    let personal=[{name:'This computer',clis:['claude','codex']}]
    if(!DEMO_MODE) {
      const response=await fetch('/api/agents?workspace='+encodeURIComponent(board.teamId)+'&setup=false',{cache:'no-store'})
      if(!response.ok) throw Error()
      personal=(await response.json()).personal
    }
    if(ticket!==discovery) return
    const added=await FactoryHarnesses.list()
    if(ticket!==discovery) return
    harnessOffer=added || []
    const removed=id=>added && FactoryHarnesses.known(id) && !added.some(h=>h.id===id)
    chips(host,form.elements.tool,[...new Set(personal.flatMap(machine=>machine.clis))].filter(id=>!removed(id)).map(id=>({value:id,
      label:harnessOffer.find(h=>h.id===id)?.label || id,
      title:'Start on '+(personal.filter(m=>m.clis.includes(id)).map(m=>m.name).filter(Boolean).join(', ') || 'your personal runner')})))
  } catch {}
}

// Keep the default usable while the personal runner is still probing its CLIs.
let modelTimer
function composerModels(offers,tool) {
  const harness=offers.find(h=>h.id===tool)
  return (harness?.modelChoices ?? harness?.models ?? []).filter(m=>m!=='automatic')
}

// Keep the exact CLI id as the submitted value, even when two versions share a family.
function modelLabel(tool,id) {
  if(tool!=='claude') return id
  const match=/^claude-([a-z]+)-(\d+)-(\d+)$/.exec(id)
  return match ? match[1][0].toUpperCase()+match[1].slice(1)+' '+match[2]+'.'+match[3] : id
}

function offerModels() {
  clearTimeout(modelTimer)
  const form=$('composer'), tool=form.elements.tool.value, {model}=form.elements
  const models=composerModels(harnessOffer,tool)
  const kept=model.dataset.tool===tool?model.value:''
  model.dataset.tool=tool
  model.replaceChildren(new Option('Default model',''),...models.map(m=>new Option(modelLabel(tool,m),m)))
  model.value=models.includes(kept)?kept:''
  form.querySelector('[data-model]').hidden=!tool
  if(!models.length && FactoryHarnesses.known(tool) && !DEMO_MODE)
    modelTimer=setTimeout(refreshModels,2000,discovery)
}

async function refreshModels(ticket,delay=2000) {
  const form=$('composer'), {tool,model}=form.elements
  if(ticket!==discovery || form.hidden || !FactoryHarnesses.known(tool.value) || DEMO_MODE || model.options.length>1) return
  const selected=tool.value
  clearTimeout(modelTimer)
  const added=await FactoryHarnesses.list()
  if(ticket!==discovery || tool.value!==selected || form.hidden || model.options.length>1) return
  clearTimeout(modelTimer)
  if(added && composerModels(added,selected).length) {
    harnessOffer=added
    offerModels()
  } else if(delay<=16000) modelTimer=setTimeout(refreshModels,delay,ticket,delay*2)
}

// Each card type may offer a starting text. Brackets mark what to fill in.
function offerStarters(board) {
  const host=$('composer').querySelector('[data-starters]')
  const labels={bug:'Fix a bug',issue:'Resolve an issue',story:'Build a feature',task:'Complete a task'}
  const label=type=>Object.hasOwn(labels,type.id) && type.name.toLowerCase()===type.id ? labels[type.id] : type.name
  host.innerHTML=(board?.cardTypes || []).filter(type=>type.starter).map(type=>
    '<button type="button" class="starter" data-starter="'+esc(type.starter)+'" title="'+esc(type.starter)+'">'+
    (Object.hasOwn(ICON,type.id) ? icon(type.id) : '')+esc(label(type))+'</button>').join('')
  host.hidden=!host.children.length
}

// The repositories marked for the new job, in the order they were marked. The first is the job's own.
const markedRepositories=()=>JSON.parse($('composer').elements.repository.dataset.marked || '[]')

// How many repositories fit beside each other as chips. With more, a list with a search holds them.
const REPOSITORY_CHIPS=5

// A checkbox per repository, with All when there is more than one. The only repository starts chosen.
function repositoryChips(group,input,repos,locked) {
  const host=group.querySelector('.composer-chips'), hint=group.querySelector('[data-repo-hint]'), list=group.querySelector('[data-repo-list]')
  const all=repos.map(r=>r.identity), many=repos.length>REPOSITORY_CHIPS
  const chip=(label,toggle)=>{
    const button=document.createElement('button')
    button.type='button';button.className='chip';button.disabled=locked
    button.innerHTML='<span class="box">'+TICK+'</span>'
    button.append(label)
    button.onclick=toggle
    return button
  }
  const toggle=id=>{
    const marked=markedRepositories()
    mark(marked.includes(id)?marked.filter(other=>other!==id):[...marked,id])
  }
  const items=repos.map(r=>{
    const item=chip(r.name,()=>{toggle(r.identity);if(many) open.focus()})
    item.dataset.value=r.identity
    return item
  })
  if(repos.length>1 && !many && !locked) {
    const every=chip('All',()=>{
      const marked=markedRepositories()
      mark(marked.length===all.length?[]:[...marked,...all.filter(id=>!marked.includes(id))])
    })
    every.dataset.all=''
    items.unshift(every)
  }
  const open=document.createElement('button')
  open.type='button';open.className='chip';open.dataset.repoPick=''
  open.setAttribute('aria-haspopup','dialog')
  open.setAttribute('aria-controls',list.id)
  const mark=marked=>{
    input.dataset.marked=JSON.stringify(marked)
    input.value=marked[0] || ''
    for(const item of items) item.setAttribute('aria-pressed',String('all' in item.dataset ? marked.length===all.length : marked.includes(item.dataset.value)))
    if(many) repositoryList.show(marked)
    // The row waits until the list closes, so that nothing moves under the pointer. Only the hint fades, and keeps its place.
    hint.style.visibility=marked.length?'hidden':''
    if(list.hidden) showRow(marked)
  }
  const showRow=marked=>{
    hint.hidden=locked || !repos.length || marked.length>0
    if(!many) return
    const row=marked.length>REPOSITORY_CHIPS
    open.innerHTML='<span>'+(row?marked.length+' selected':'Choose repositories')+'</span>'+CHEVRON
    open.classList.toggle('chosen',row)
    host.replaceChildren(...(row?[]:marked.map(id=>items.find(item=>item.dataset.value===id))),open)
  }
  const repositoryList=many?listRepositories(list,open,repos,mark,toggle,()=>showRow(markedRepositories())):null
  if(!many) {list.hidden=true;host.replaceChildren(...items)}
  const offered=JSON.stringify([input.dataset.board,all]), first=input.dataset.offered!==offered
  input.dataset.offered=offered
  const kept=markedRepositories().filter(id=>all.includes(id))
  mark(locked || (first && repos.length===1)?all.slice(0,1):kept)
}

const TICK='<svg class="i" viewBox="0 0 24 24" aria-hidden="true"><path d="m5 12.5 4.5 4.5L19 7.5"/></svg>'
const CHEVRON='<svg class="i" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6"/></svg>'

// The list behind Choose repositories. It closes with Escape or a press outside, and keeps what was chosen.
function listRepositories(list,open,repos,mark,toggle,closed) {
  const find=list.querySelector('input[type=search]'), rows=list.querySelector('ul'), empty=list.querySelector('[data-repo-none]')
  const [selectAll,clear]=list.querySelectorAll('footer button')
  const matches=()=>{
    const words=find.value.trim().toLowerCase()
    return repos.filter(r=>(r.name+' '+r.identity).toLowerCase().includes(words))
  }
  const show=marked=>{
    for(const box of rows.querySelectorAll('input')) box.checked=marked.includes(box.value)
    list.querySelector('[data-repo-count]').textContent=marked.length+' of '+repos.length+' selected'
    clear.disabled=!marked.length
  }
  const draw=()=>{
    const found=matches()
    rows.replaceChildren(...found.map(r=>{
      const row=document.createElement('li'), label=document.createElement('label'), box=document.createElement('input')
      box.type='checkbox';box.value=r.identity
      box.onchange=()=>toggle(r.identity)
      label.title=r.identity
      label.append(box,r.name)
      row.append(label)
      return row
    }))
    empty.hidden=found.length>0
    selectAll.disabled=!found.length
    selectAll.textContent=find.value.trim()?'Select shown':'Select all'
    show(markedRepositories())
  }
  const outside=e=>{if(!list.contains(e.target) && !open.contains(e.target)) set(false)}
  const set=visible=>{
    list.hidden=!visible
    open.setAttribute('aria-expanded',String(visible))
    document.removeEventListener('pointerdown',list.outside)
    if(!visible) return closed()
    list.outside=outside
    document.addEventListener('pointerdown',outside)
    list.style.height=''
    find.value='';draw()
    // A search that finds less keeps the height, so the page does not jump.
    list.style.height=list.offsetHeight+'px'
    find.focus({preventScroll:true});list.scrollIntoView({block:'nearest'})
  }
  find.oninput=draw
  list.onkeydown=e=>{
    if(e.key==='Enter' && e.target===find) e.preventDefault()
    if(e.key!=='Escape') return
    e.preventDefault();e.stopPropagation();set(false);open.focus()
  }
  list.onfocusout=e=>{if(e.relatedTarget && !list.contains(e.relatedTarget) && e.relatedTarget!==open) set(false)}
  selectAll.onclick=()=>{const marked=markedRepositories();mark([...marked,...matches().map(r=>r.identity).filter(id=>!marked.includes(id))])}
  clear.onclick=()=>{mark([]);find.focus()}
  open.onclick=()=>set(list.hidden)
  set(false);draw()
  return {show}
}

// A card works in the board's repositories chosen here, or in the one chosen when a step needs it.
function offerRepositories() {
  const composer = $('composer')
  composer.querySelector('[type=submit]').disabled=DEMO_MODE || !composer.elements.board.value
  if (composer.dataset.destination !== composer.elements.board.value) {
    composer.dataset.destination = composer.elements.board.value
    startChoices(data.repos.find(r=>r.id===composer.dataset.destination))
  }
  const {board,repository}=composer.elements
  const selected=data.repos.find(r=>r.id===board.value)
  const group=composer.querySelector('[data-repos]')
  const repos=canChooseRepository(selected) ? selected?.repositories || [] : []
  if(repository.dataset.board!==board.value) repository.dataset.marked='[]'
  repository.dataset.board=board.value
  const missing=!DEMO_MODE && !repos.length && !!selected?.teamId && canChooseRepository(selected)
  group.hidden=!repos.length && !missing
  group.querySelector('[data-repo-label]').textContent=missing?'No repository is connected. The job works with files, and asks if a step needs a repository.':repos.length>1?'Repositories':'Repository'
  const add=group.querySelector('[data-connect-repo]')
  add.hidden=!missing
  if(missing) Object.assign(add.dataset,{repoAdd:selected.teamId,name:selected.teamName || ''})
  else delete add.dataset.repoAdd
  add.onclick=()=>openRepositoryDialog(add,pollLoop)
  repositoryChips(group,repository,repos,!!selected?.repositoryLocked)
  offerStarters(selected)
}

// Every New job button leads to the one page where jobs are written, with the board chosen when it is known.
function newCardFrom(board) {
  const prepare=()=>{
    const form=$('composer'), field=form.elements.board
    if([...field.options].some(o=>o.value===board)) pick(form.querySelector('[data-boards] .composer-chips'),field,board)
    else offerRepositories()
    form.elements.request.focus()
  }
  if(monitorView==='overview') return prepare()
  addEventListener('hashchange',prepare,{once:true})
  location.hash='#view-overview'
}
const newCardFromView = () => newCardFrom(monitorView === 'boards' && visibleSources().find(r => r.workspaceId && r.workspaceId === selectedWorkspace && takesDashboardCards(r))?.id)

// The readable log of one agent run: what it did, and why a failed run stopped.
async function openRunLog(trigger,repo,job,log,title) {
  const dialog=document.createElement('dialog')
  dialog.className='skill-editor run-log'
  dialog.setAttribute('aria-labelledby','run-log-title')
  dialog.innerHTML='<form method="dialog"><h2 id="run-log-title"></h2><pre tabindex="0">Loading…</pre><footer><button type="submit" class="btn">'+buttonLabel('close','Close')+'</button></footer></form>'
  dialog.querySelector('h2').textContent=title+' · log'
  dialog.onclose=()=>{dialog.remove();if(trigger.isConnected)trigger.focus()}
  document.body.append(dialog);dialog.showModal()
  const body=dialog.querySelector('pre')
  try {
    const res=await fetch('/api/file?'+new URLSearchParams({repo,path:job+'/'+log}),{cache:'no-store'})
    body.textContent=res.ok?await res.text()||'The log is empty.':'This log is not available.'
    body.scrollTop=body.scrollHeight
  } catch {body.textContent='This log is not available.'}
}

// A shortcut into existing views. No state-changing action runs from a search result.
function initQuickAccess() {
  const button = $('quick-open'), dialog = $('quick-access'), input = $('quick-query'), list = $('quick-list')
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
      capacity = [FactoryRunners.capacity(status.runners), (status.waiting?.length || 0)+' queued',
        [...new Set(status.runners.filter(r=>r.online).flatMap(r=>r.clis))].join(', ')].filter(Boolean).join(' · ')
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
        const offersNew=!DEMO_MODE && !home() && sources.some(takesDashboardCards)
        if(offersNew) commands.unshift(action('New job','Choose a board and describe the job',newCardFromView,'plus'))
        entries=[...commands.map(row=>({...row,group:'Shortcuts'})),...items.slice(0,query?items.length:5)]
        if(!home()) {
          for(const link of document.querySelectorAll('#factory-rail a[data-monitor]:not([data-monitor=inbox]),#factory-rail a[data-settings],#settings-tabs [data-monitor]'))
            if(!offersNew || link.dataset.monitor!=='overview') entries.push({...action(link.hasAttribute('data-setting')?'Settings / '+link.textContent:link.getAttribute('aria-label'),'',()=>link.click()),group:'Pages'})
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
            BoardControls.showAll()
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
    const board = monitorView==='boards' && repoSources().find(r=>r.workspaceId===selectedWorkspace)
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
}
