'use strict'

let monitorView = 'jobs', finishedLimit = 50, insightsPeriod = 'all'
const INSIGHT_TABS=[['overview','Overview'],['signals','Signals'],['spending','Spending'],['agents','Agents'],['cards','Cards']]
let insightsTab = INSIGHT_TABS.some(([id]) => id === localStorage.getItem('factory.insightsTab')) ? localStorage.getItem('factory.insightsTab') : 'overview'
const JOB_KINDS = [['needs', 'Needs you', 'warn'], ['running', 'Running', 'run'], ['failed', 'Failed', 'stop'],
  ['rejected', 'Rejected', 'stop'], ['cancelled', 'Cancelled', 'quiet'], ['done', 'Done', 'done']]
// The jobs list opens on All: every job, newest first. The chips narrow it from there.
const jobsShown = new Set(JOB_KINDS.map(([key]) => key))
let signalBoard = ''
let jobsEnter = false
// The board shows every card; with one card picked, that card keeps its colour and the rest turn grey
// and faint, still in place and still seen working.
let boardFocus = null
let skillScope = '', skillRequest = 0, workspacesShown = '', workspaceRequest = 0

// Icons for buttons, on the same 24px grid as the board icons. Kept apart from ICON, which is the
// catalogue a board picks its column icons from.
const ACTION_ICON = {
  repo: '<circle cx="6" cy="5" r="2"/><circle cx="6" cy="19" r="2"/><circle cx="18" cy="8" r="2"/><path d="M6 7v10M18 10c0 4-6 3-11 7"/>',
  send: '<path d="M22 2 11 13"/><path d="M22 2 15 22l-4-9-9-4z"/>',
  rework: '<path d="M9 14 4 9l5-5"/><path d="M4 9h10a6 6 0 0 1 0 12h-3"/>',
  resume: '<path d="M7 4v16l13-8z"/>',
  edit: '<path d="M12 20h9"/><path d="M16.5 3.5a2.1 2.1 0 0 1 3 3L7 19l-4 1 1-4z"/>',
  stop: '<rect x="6" y="6" width="12" height="12" rx="2"/>',
  cancel: '<circle cx="12" cy="12" r="9"/><path d="m15 9-6 6M9 9l6 6"/>',
  advice: '<path d="M9 18h6M10 21h4"/><path d="M12 3a6 6 0 0 0-4 10.5c.7.7 1 1.5 1 2.5h6c0-1 .3-1.8 1-2.5A6 6 0 0 0 12 3z"/>',
  details: '<path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5"/><path d="M9 13h6M9 17h4"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  save: '<path d="m5 12 5 5 9-10"/>',
  trash: '<path d="M4 7h16M10 11v6M14 11v6"/><path d="m6 7 1 13h10l1-13M9 7V4h6v3"/>',
  retry: '<path d="M20 11a8 8 0 1 0-2 6"/><path d="M20 4v7h-7"/>',
  close: '<path d="m6 6 12 12M18 6 6 18"/>',
  up: '<path d="M12 19V5M6 11l6-6 6 6"/>',
  down: '<path d="M12 5v14M6 13l6 6 6-6"/>',
  left: '<path d="M19 12H5M11 6l-6 6 6 6"/>',
  right: '<path d="M5 12h14M13 6l6 6-6 6"/>',
  sound: '<path d="M3 9h4l5-5v16l-5-5H3zM16 8q4 4 0 8M19 5q7 7 0 14"/>',
  muted: '<path d="M3 9h4l5-5v16l-5-5H3zM16 9l6 6M22 9l-6 6"/>',
  upload: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><path d="M17 8l-5-5-5 5"/><path d="M12 3v12"/>',
  folder: '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>',
  copy: '<rect x="9" y="9" width="13" height="13" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/>',
}
const actionIcon = name => '<svg class="i" viewBox="0 0 24 24" aria-hidden="true">' + ACTION_ICON[name] + '</svg>'

// Filled icons for the menu tiles, on the same 24px grid. Kept apart from ICON for the same reason.
const MENU_ICON = {
  boards: '<rect x="3" y="3" width="5" height="18" rx="1.5"/><rect x="9.5" y="3" width="5" height="12" rx="1.5"/><rect x="16" y="3" width="5" height="15" rx="1.5"/>',
  jobs: '<rect x="3" y="4" width="4" height="4" rx="1"/><rect x="9" y="4" width="12" height="4" rx="1"/><rect x="3" y="10" width="4" height="4" rx="1"/>'
    + '<rect x="9" y="10" width="12" height="4" rx="1"/><rect x="3" y="16" width="4" height="4" rx="1"/><rect x="9" y="16" width="8" height="4" rx="1"/>',
  insights: '<path d="M11 3.05A9 9 0 1 0 20.95 13H11z"/><path d="M13 1.05V11h9.95A10 10 0 0 0 13 1.05z"/>',
  agents: '<path d="M12 3v4M9 3h6M2 12v4m20-4v4"/><rect x="5" y="7" width="14" height="13" rx="4"/><path d="M9 12v2m6-2v2"/>',
  settings: '<path d="M19.14 12.94a7.1 7.1 0 0 0 0-1.88l2.03-1.58a.5.5 0 0 0 .12-.61l-1.92-3.32a.5.5 0 0 0-.59-.22l-2.39.96a7 7 0 0 0-1.62-.94l-.36-2.54a.48.48 0 0 0-.48-.41h-3.84a.48.48 0 0 0-.47.41l-.36 2.54a7 7 0 0 0-1.62.94l-2.39-.96a.48.48 0 0 0-.59.22L2.74 8.87a.48.48 0 0 0 .12.61l2.03 1.58a7.1 7.1 0 0 0 0 1.88l-2.03 1.58a.5.5 0 0 0-.12.61l1.92 3.32a.5.5 0 0 0 .59.22l2.39-.96a7 7 0 0 0 1.62.94l.36 2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54a7 7 0 0 0 1.62-.94l2.39.96a.5.5 0 0 0 .59-.22l1.92-3.32a.5.5 0 0 0-.12-.61zM12 15.6a3.6 3.6 0 1 1 0-7.2 3.6 3.6 0 0 1 0 7.2z"/>',
  guide: '<path d="M2 5.2C4.8 4 8.3 4.1 11 5.8v14.7c-2.7-1.5-6.2-1.6-9-.5z"/><path d="M22 5.2c-2.8-1.2-6.3-1.1-9 .6v14.7c2.7-1.5 6.2-1.6 9-.5z"/>',
  widen: '<path d="M5.6 5.4 12.2 12l-6.6 6.6-1.6-1.6 5-5-5-5z"/><path d="M12.6 5.4 19.2 12l-6.6 6.6-1.6-1.6 5-5-5-5z"/>',
}
const menuIcon = name => '<svg viewBox="0 0 24 24" aria-hidden="true">' + MENU_ICON[name] + '</svg>'
const buttonLabel = (name, label) => actionIcon(name) + '<span>' + esc(label) + '</span>'

// One request per click: the button shows that it works and ignores further clicks until the
// request settles.
async function once(button, work) {
  if (button.getAttribute('aria-busy') === 'true') return
  button.setAttribute('aria-busy', 'true')
  button.disabled = true
  try { return await work() }
  finally { button.removeAttribute('aria-busy'); button.disabled = false }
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
      + buttonLabel(icon, yes) + '</button><button class="btn" value="no">' + esc(no) + '</button></footer></form>'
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
  const rail = $('factory-rail'), slider = $('rail-slide')
  const views = [...document.querySelectorAll('[data-monitor]')].map(link => link.dataset.monitor)
  const settings = [...document.querySelectorAll('[data-setting]')].map(link => link.dataset.monitor)
  // Collapsed, a tile shows no name: its name is its tooltip and its accessible name.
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
  slide(localStorage.getItem('factory.navigation') === 'wide' && innerWidth > 650)
  slider.onclick = () => {
    slide(!document.body.classList.contains('rail-wide'))
    localStorage.setItem('factory.navigation', document.body.classList.contains('rail-wide') ? 'wide' : 'rail')
  }
  function navigate(focus) {
    if (location.hash === '#view-signals') {
      insightsTab='signals'
      localStorage.setItem('factory.insightsTab', insightsTab)
      history.replaceState(null,'','#view-insights')
    }
    const [requested, query] = location.hash.slice(6).split('?')
    const previous = monitorView
    monitorView = location.hash.startsWith('#view-') && views.includes(requested) ? requested : 'jobs'
    if (!activeWorkspace && !DEMO_MODE) {
      monitorView = 'home'
      document.body.classList.add('workspace-home','monitor-open')
      $('monitor-page').hidden = false
      $('monitor-title').textContent = 'Workspaces'
      if (loaded) renderWorkspaces(true)
      return
    }
    const params = new URLSearchParams(query)
    if (params.get('workspace') && params.get('workspace') !== activeWorkspace) {
      location.replace(workspaceLink(params.get('workspace'),monitorView))
      return
    }
    editor.requested = monitorView === 'editor' && params.has('board') ? activeWorkspace + '/' + params.get('board') : ''
    // Each view draws the page body from scratch: what one view left there is never taken for another's.
    if (monitorView !== previous) {
      if(previous==='agents') FactoryAgents.leave()
      if(previous==='insights') FactorySignals.closeGlobal()
      shown.delete($('monitor-body')); $('monitor-body').replaceChildren(); entering = true
    }
    // A job's page belongs to the view it was opened from: another view closes it.
    if (open) closeDrawer()
    // Boards, agents, skills and memory are settings: they open under the gear at the foot of the menu.
    const inSettings = settings.includes(monitorView)
    document.body.classList.toggle('monitor-open',monitorView !== 'boards')
    document.body.classList.toggle('settings-open',inSettings)
    if (innerWidth <= 650) slide(false)
    for (const link of document.querySelectorAll('[data-monitor], [data-settings]')) {
      if (link.dataset.monitor === monitorView || ('settings' in link.dataset && inSettings)) link.setAttribute('aria-current','page')
      else link.removeAttribute('aria-current')
    }
    $('settings-tabs').hidden = !inSettings
    $('monitor-page').hidden = monitorView === 'boards'
    $('composer').hidden = monitorView !== 'jobs'
    $('new-card').hidden = DEMO_MODE || monitorView === 'jobs' || !visibleSources().some(r => r.workspaceId && takesDashboardCards(r))
    const current = document.querySelector('[data-monitor][aria-current=page]')
    $('monitor-title').textContent = current.textContent
    skillScope = ''; workspacesShown = ''; skillRequest++; finishedLimit = 50
    $('monitor-controls').inert=false
    $('monitor-controls').innerHTML = monitorView === 'insights' ? periodControl() + (DEMO_MODE ? '' : '<button type="button" class="btn" data-optimize>Optimize</button>') : ''
    renderMonitor(visible())
    playEntrance()
    if (focus && monitorView!=='boards') (inSettings ? current : $('monitor-title')).focus()
  }
  window.addEventListener('hashchange',()=>navigate(true))
  // The menu entry of the view a job's page was opened from leads back to that view.
  rail.addEventListener('click',e=>{ if(open && e.target.closest('[data-monitor]')) closeDrawer() })
  $('monitor-controls').onclick = e => {
    if(e.target.closest('[data-optimize]')) { FactoryAgents.optimize();return }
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
    if(focus) $('monitor-body').querySelector('[data-insights-tab="'+id+'"]')?.focus()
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
    const filter=e.target.closest('[data-jobs-filter]')
    const all=e.target.closest('[data-jobs-all]')
    if(all||filter) {
      if(all) for (const [key] of JOB_KINDS) jobsShown.add(key); else pickKind(jobsShown,filter.dataset.jobsFilter)
      finishedLimit=50
      // The list the filter gives rises into place one row after another; a poll redraws it without that.
      jobsEnter=true; renderMonitor(visible()); jobsEnter=false
    }
    if(e.target.closest('.monitor-more')) {finishedLimit+=50;renderMonitor(visible())}
    if(e.target.closest('[data-skills-retry]')) {skillScope='';renderMonitor(visible())}
  }
  initComposer()
  navigate(false)
}

function renderMonitor(jobs) {
  if(monitorView==='boards') return
  if(monitorView==='home') return
  const sources=document.body.classList.contains('settings-open') ? data.repos : visibleSources()
  const repos=new Set(sources.map(ownerName)), boards=new Set(sources.map(r=>r.workspaceName).filter(Boolean))
  $('monitor-scope').textContent=!loaded?'Loading…':activeWorkspace
    ? (boards.size===1?[...boards][0]:boards.size+' boards')
    : [repos.size===1?[...repos][0]:repos.size+' workspaces', boards.size===1?[...boards][0]:boards.size+' boards'].join(' / ')
  if(monitorView==='agents') { FactoryAgents.render();return }
  if(monitorView==='skills') {renderSkills(sources.filter(r=>r.workspaceId));return}
  if(LIBRARY[monitorView]) {renderLibrary(sources.filter(r=>r.workspaceId));return}
  if(monitorView==='editor' || monitorView==='cards') {renderBoardEditor();return}
  if(monitorView==='workspaces') {renderWorkspaces();return}
  const signals=monitorView==='insights' && insightsTab==='signals'
  $('monitor-controls').inert=signals
  if(signals){
    const host=$('monitor-body')
    if(!host.querySelector('[data-signal-network]')) {
      setHtml(host,insightTabs()+'<label class="repo-select signal-picker"><span>Signal map</span>'
        +'<select id="signal-board"></select></label><section data-signal-network aria-label="Board network"></section>')
      $('signal-board').onchange=event=>{signalBoard=event.target.value;renderMonitor(visible())}
    }
    const maps=sources.filter(r=>r.workspaceId || (DEMO_MODE && r.boardId))
    if(!maps.some(r=>r.id===signalBoard)) signalBoard=''
    setHtml($('signal-board'),'<option value="">All boards</option>'+maps.map(r=>
      '<option value="'+esc(r.id)+'">'+esc(ownerName(r)+' / '+(r.workspaceName||r.workspaceId||r.boardId))+'</option>').join(''))
    $('signal-board').value=signalBoard
    FactorySignals.showGlobal(host.querySelector('[data-signal-network]'),maps.filter(r=>!signalBoard || r.id===signalBoard),
      jobs,selectedRepo,signalBoard||selectedWorkspace,now(),DEMO_MODE)
    return
  }
  FactorySignals.closeGlobal()
  if(monitorView==='jobs') offerBoards()
  const since=insightsPeriod==='all'?-Infinity:now()-Number(insightsPeriod)*86400000
  const html=monitorView==='jobs'?jobsPage(jobs):insightsPage(jobs.filter(e=>Date.parse(e.job.created)>=since),jobs)
  const host=$('monitor-body')
  if(shown.get(host)===html) return
  const focused=host.contains(document.activeElement)?document.activeElement:null
  const opener=open?.returnFocus
  const scroll=host.querySelector('.monitor-scroll')?.scrollLeft
  setHtml(host,html)
  tick()
  if(scroll && host.querySelector('.monitor-scroll')) host.querySelector('.monitor-scroll').scrollLeft=scroll
  // The control that had the focus gets it back after the redraw: a job's link, or the filter chip pressed.
  const replacement=button=>button?.matches('[data-jobs-filter]') ? host.querySelector('[data-jobs-filter="'+button.dataset.jobsFilter+'"]')
    : button?.matches('[data-jobs-all]') ? host.querySelector('[data-jobs-all]')
    : button?.matches('[data-insights-tab]') ? host.querySelector('[data-insights-tab="'+button.dataset.insightsTab+'"]')
    : button?.matches('.monitor-open-job') && [...host.querySelectorAll('.monitor-open-job')].find(b=>
    b.dataset.repo===button.dataset.repo && b.dataset.job===button.dataset.job)
  if(focused) (replacement(focused)||host.querySelector('.monitor-more'))?.focus({preventScroll:true})
  if(opener && !opener.isConnected && replacement(opener)) open.returnFocus=replacement(opener)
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
function filterChips(scope,shown,count,label) {
  const tick='<svg class="i tick" viewBox="0 0 24 24" aria-hidden="true"><path d="m5 12.5 4.5 4.5L19 7.5"/></svg>', all=shown.size===JOB_KINDS.length
  const chip=([key,name,tone])=>'<button type="button" class="job-chip tone-'+tone+'" data-'+scope+'-filter="'+key+'" aria-pressed="'+(!all&&shown.has(key))+'">'
    +(!all&&shown.has(key)?tick:'')+'<i></i>'+name+'<span class="count">'+count(key)+'</span></button>'
  const total=JOB_KINDS.reduce((n,[key])=>n+count(key),0)
  return '<div class="jobs-filter" role="group" aria-label="'+label+'"><button type="button" data-'+scope+'-all aria-pressed="'+all+'">'+(all?tick:'')+'All<span class="count">'+total+'</span></button>'
    +JOB_KINDS.map(chip).join('')+'</div>'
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

function jobsPage(jobs) {
  // Newest first, whatever their state: the job started last is always on top. The frame and the
  // badge say which ones work or wait for you. Finished jobs beyond the limit wait behind Show older jobs.
  const created=({entry:{job}})=>Date.parse(job.created)||0
  const rows=jobs.map(entry=>({entry,status:cardStatus(entry.job,entry.live)})).sort((a,b)=>created(b)-created(a)||(a.entry.job.id<b.entry.job.id?1:-1))
  const of=key=>rows.filter(row=>jobKind(row.status)===key)
  const finished=rows.filter(row=>jobsShown.has(jobKind(row.status)) && ['done','quiet'].includes(row.status[1]))
  const older=new Set(finished.slice(finishedLimit))
  const shown=rows.filter(row=>jobsShown.has(jobKind(row.status))&&!older.has(row))
  if(!loaded) return '<div class="jobs-head"><h2>Recent jobs</h2></div><ul class="job-list" aria-busy="true" aria-label="Loading jobs">'+skeletonRows()+'</ul>'
  return '<div class="jobs-head"><h2>Recent jobs</h2>'+filterChips('jobs',jobsShown,key=>of(key).length,'Jobs to show')+'</div>'
    +(shown.length?'<ul class="job-list'+(jobsEnter?' enter':'')+'">'+shown.map(jobRow).join('')+'</ul>'
      :'<p class="lane-empty">'+(rows.length?'No job matches these filters.':'No jobs yet. Describe one above to start it.')+'</p>')
    +(finished.length>finishedLimit?'<button type="button" class="btn monitor-more">Show older jobs</button>':'')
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
function jobRow({entry,status:[state,tone]},index=0) {
  const {job,repo,live}=entry, cost=costOf(job), finished=tone==='done'||tone==='quiet'
  const path=cardPath(job,repo,live)
  // One mark per step, in the order the card reached them, with how the latest visit ended.
  const latest=new Map(path.visits.map(v=>[v.stepId,v]))
  const marks=[...latest.values()].map(v=>pathMark('visit',v.icon,v.tone,v.title)).concat(path.ahead.map(s=>pathMark('visit',s.icon,'todo',s.title)))
  const where=job.ended?'':job.workflow?.stepName||job.failedAt||''
  // When it finished (or started) and how long it took, as build pipelines show a run: the exact time is the tooltip.
  const at=job.ended||job.created, exact=new Date(at).toLocaleString(undefined,{dateStyle:'medium',timeStyle:'short'})
  const took=job.ended?span(Date.parse(job.ended)-Date.parse(job.created)):since(job.created)
  const times='<div class="jr-time"><span class="jr-when" title="'+(job.ended?'Finished ':'Started ')+esc(exact)+'">'+TIME_ICON.when+(job.ended?'':'started ')+since(at)+' ago</span>'
    +'<span title="'+(job.ended?'Took ':'Running for ')+'from start to '+(job.ended?'finish':'now')+'">'+TIME_ICON.took+took+'</span></div>'
  const current=finished?null:nowState(job,repo,live), running=!!current?.last && live
  const [,kind,filterTone]=JOB_KINDS.find(([key])=>key===jobKind([state,tone]))
  const label=kind.toLowerCase()===state ? kind : kind+' · '+state[0].toUpperCase()+state.slice(1)
  const chip='<span class="job-chip c-state tone-'+filterTone+'"><i aria-hidden="true"></i>'+esc(label)+'</span>'
  const [number,...rest]=job.id.split('-'), slug=rest.join('-')
  // Active: an agent works on it, or it waits for the owner's answer to a question or an approval. A
  // stopped or failed job waits for nothing: it has no frame.
  const asks=!running&&tone==='warn'&&state!=='stopped'&&state!=='waiting for CLI'
  return '<li class="job-row tone-'+tone+(job.stage==='rejected'?' struck':'')+(running?' running':'')+(asks?' asks':'')+'" style="--i:'+Math.min(index,8)+';--tc:'+(TYPES[job.type]?'var(--t-'+job.type+')':'var(--muted)')+';--run:'+(TYPES[job.type]?'var(--t-'+job.type+')':'var(--accent)')+'">'+statusBadge(tone,running,state)
    +'<div class="jr-main"><div class="jr-id"><span class="jr-type" title="'+esc(TYPES[job.type]||'Job')+'">'+icon(job.type||'job')+'</span><b>#'+esc(number)+'</b>'+(slug?' '+esc(slug):'')+' · '+esc(cardPlace(repo,job))+'</div>'
    +jobLink(entry,job.title)
    +'<div class="jr-status">'+chip+startedBy(job)+(where?'<span class="jr-where">'+esc(where)+'</span>':'')+rowNow(current)+'</div></div>'
    +'<div class="jr-side">'+(marks.length?'<div class="c-path" role="img" aria-label="'+esc(pathLabel(path))+'"><div class="row">'+marks.join('')+'</div></div>':'')
    +'<small>'+(cost?'<span class="cost">'+esc(cost)+'</span>':'')+agentOf(job)+'</small></div>'+times+'</li>'
}

// Who started a job, as a tag with a person icon: empty when git had no user name.
function startedBy(job, cls='jr-by') {
  return job.startedBy ? '<span class="'+cls+'" title="Started by '+esc(job.startedBy)+'">'+icon('human')+esc(job.startedBy)+'</span>' : ''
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
function activeMillis({job,live}) {
  const end=Date.parse(job.ended)||now(), start=Date.parse(job.created)
  const periods=(job.steps||[]).map(s=>[Date.parse(s.started),s.ended?Date.parse(s.ended):live && s.status==='running'?end:NaN])
  const valid=periods.map(([a,b])=>[Math.max(a,start),Math.min(b,end)]).filter(([a,b])=>Number.isFinite(b-a)&&b>=a).sort((a,b)=>a[0]-b[0])
  if(!valid.length) return null
  let total=0, until=-Infinity
  for(const [a,b] of valid){total+=Math.max(0,b-Math.max(a,until));until=Math.max(b,until)}
  return total
}

// Insights has four tabs over the cards in view. Overview has the key figures, Spending what the CLIs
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
  return model ? 'other' : ({claude:'anthropic',codex:'openai',gemini:'google'})[run.tool] || 'other'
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
    const escalations=events.filter(e=>e.text.startsWith('Waiting for a response:')).length
    const changes=events.filter(e=>e.outcome==='CHANGES' || e.text.startsWith('Human requested changes:')).length
    return {entry,ended,elapsed,active,escalations,changes,returns:stepReturns(job)}
  }).sort((a,b)=>b.elapsed-a.elapsed)
  const tabs=insightTabs()
  if(!loaded) return tabs+'<div aria-busy="true" aria-label="Loading insights">'+skeletonTiles()+'</div>'
  if(!rows.length) return tabs+'<p class="lane-empty">No cards match this repository, board and creation period.</p>'
  const days=chartDays(), runs=entries.flatMap(e=>e.job.steps||[]), agentRuns=runs.filter(s=>!isToolRun(s))
  const closed=rows.filter(r=>Number.isFinite(r.ended)).map(r=>r.elapsed).sort((a,b)=>a-b)
  const timed=rows.filter(r=>r.active!==null), cost=money(runs)
  const delivered=rows.filter(r=>Number.isFinite(r.ended) && cardStatus(r.entry.job,r.entry.live)[0]==='done').length
  const reported=runs.filter(s=>s.tokensReported), count=key=>reported.reduce((sum,s)=>sum+Number(s[key]||0),0)
  const read=count('cacheReadTokens'), prompt=count('inputTokens')+read+count('cacheWriteTokens'), tokens=prompt+count('outputTokens')
  const runTokens=s=>s.tokensReported?['inputTokens','cacheReadTokens','cacheWriteTokens','outputTokens'].reduce((sum,key)=>sum+Number(s[key]||0),0):0
  // What a finished card really costs: the cards that were cancelled or rejected on the way are paid for too.
  const finished=rows.filter(r=>Number.isFinite(r.ended) && r.entry.job.stage!=='rejected')
  const waits=entries.flatMap(humanWaits).sort((a,b)=>a-b), clean=finished.filter(r=>r.returns===0)
  const closedCost=money(rows.filter(r=>Number.isFinite(r.ended)).flatMap(r=>r.entry.job.steps||[]))
  const unpriced=agentRuns.filter(s=>usdOf(s)===null).length
  const spend=tile('Reported cost',cost===null?'—':'$'+cost.toFixed(2)+(unpriced?'+':''),(agentRuns.length-unpriced)+' of '+agentRuns.length+' agent runs priced',perDay(runs,days,usdOf))
    +tile('Cost per finished card',closedCost===null||!finished.length?'—':'$'+(closedCost/finished.length).toFixed(2),finished.length+' finished · includes cancelled and rejected cards')
    +tile('Tokens',reported.length?compact(tokens):'—',reported.length?compact(prompt)+' in · '+compact(count('outputTokens'))+' out · '+(prompt?Math.round(100*read/prompt):0)+'% from cache':'No CLI reported tokens for these runs',perDay(reported,days,runTokens))
  if(insightsTab==='spending') return tabs+'<div class="metric-grid">'+spend+'</div>'+spendChart(agentRuns,days)+modelsTable(agentRuns)
  if(insightsTab==='agents') return tabs+(membersTable(runs)||'<p class="lane-empty">No agent has run on these cards yet.</p>')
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
    if(created<dayEnd(days.at(-1)) && ended>=start) open.push({type:TYPES[job.type]?job.type:'job',created,ended})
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

// Every card in view, the longest first: how long it took, how much of that was work, and what it cost.
function cardsTable(rows) {
  let html='<div class="monitor-scroll"><table class="monitor-table"><thead><tr><th>Card</th><th class="num">Elapsed</th><th>Active</th><th class="num">Step visits</th>'
    +'<th class="num">Step returns</th><th class="num">Changes</th><th class="num">Cost</th></tr></thead><tbody>'
  for(const r of rows) {
    const {job,repo}=r.entry, cost=money(job.steps||[]), type=TYPES[job.type]?job.type:null
    const progress='<td class="num">'+esc(job.workflow?.visit||'—')+'</td>'
    html+='<tr><td><div class="who"><span class="agent-icon"'+(type?' style="color:var(--t-'+type+')"':'')+' title="'+esc(TYPES[job.type]||'Job')+'">'+icon(type||'job')+'</span>'+jobLink(r.entry)
      +'<small>'+esc(cardPlace(repo,job)+' · '+(job.decision==='cancelled'?'cancelled':job.stage))+'</small></div></td><td class="num">'+span(r.elapsed)+'</td><td>'
      +(r.active===null?'—':span(r.active)+'<span class="active-meter"><i style="width:'+Math.min(100,r.active/Math.max(1,r.elapsed)*100)+'%"></i></span>')+'</td>'+progress
      +'<td class="num">'+r.returns+'</td><td class="num">'+r.changes+'</td><td class="num">'+usd(cost)+'</td></tr>'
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
    if(ev.text.startsWith('Waiting for a response:')) asked=Date.parse(ev.at)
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
  if(!priced.length) return panel('Spend per day','','<p class="lane-empty">No CLI reported a cost for these runs.</p>')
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
    'By the day each run started. Runs whose CLI reported no cost are left out; Codex reports none.')
}

// One row per CLI and model: who made it, how often it ran, what it read and wrote, what it cost and its
// share of the spend. The place to see whether a cheaper model would do.
function modelsTable(runs) {
  const models=new Map()
  for(const run of runs) {
    const key=(run.tool||'')+'\n'+(run.models?.[0]||'')
    ;(models.get(key)||models.set(key,[]).get(key)).push(run)
  }
  if(!models.size) return ''
  const tokens=(list,key)=>list.length?compact(list.reduce((sum,run)=>sum+Number(run[key]||0),0)):'—', all=money(runs)
  const rows=[...models.values()].map(list=>{
    const times=list.map(r=>r.durationMs).filter(Number.isFinite).sort((a,b)=>a-b), priced=list.filter(r=>usdOf(r)!==null), cost=money(list)
    return {run:list[0],list,reported:list.filter(r=>r.tokensReported),cost,unpriced:list.length-priced.length,perRun:cost===null?null:cost/priced.length,time:times.length?median(times):null}
  }).sort((a,b)=>(b.cost||0)-(a.cost||0) || b.list.length-a.list.length)
  return panel('Models','Spend by CLI and model','<div class="monitor-scroll"><table class="monitor-table"><thead><tr><th>CLI and model</th><th class="num">Runs</th><th class="num">Tokens in</th><th class="num">Tokens out</th><th class="num">Cache reads</th><th class="num">Cost</th><th class="num">Per run</th><th class="num">Median time</th><th class="num">Share of spend</th></tr></thead><tbody>'
    +rows.map(row=>'<tr><td><div class="who">'+ownerMark(ownerOf(row.run))+'<code>'+esc(row.run.models?.[0]||'CLI default')+'</code><small>'+esc(row.run.tool||'CLI not recorded')+'</small></div></td><td class="num">'+row.list.length+'</td><td class="num">'
      +tokens(row.reported,'inputTokens')+'</td><td class="num">'+tokens(row.reported,'outputTokens')+'</td><td class="num">'+tokens(row.reported,'cacheReadTokens')+'</td><td class="num">'
      +(row.cost===null?notReported:usd(row.cost)+(row.unpriced?'+<small>'+row.unpriced+' unreported</small>':''))+'</td><td class="num">'+usd(row.perRun)+'</td><td class="num">'+(row.time===null?'—':span(row.time))+'</td><td class="num">'
      +(row.cost===null||!all?'—':'<span class="share"><i><b style="width:'+100*row.cost/all+'%"></b></i>'+Math.round(100*row.cost/all)+'%</span>')+'</td></tr>').join('')
    +'</tbody></table></div>','A run counts under the first model it started with. Tokens and cost are what each CLI reported.')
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
    if(seen.has(key) && !(answered && key===last)) returns++
    seen.add(key);last=key;answered=false
  }
  return returns
}

// Board memory: standing decisions agents on a board follow.
const LIBRARY = {
  memory: {noun:'decision', count:'decisions', field:'Decision', param:'memory', save:'/api/workspace/memory', remove:true,
    note:'Every agent on this board is told to follow these. Save one from a card by ticking Remember when you answer.',
    empty:'Nothing remembered yet.', hint:'State the decision in a line or two, and when it applies.',
    template:id=>'---\ndate: '+new Date().toISOString().slice(0,10)+'\n---\n## '+(id||'Short title')+'\n\nDecided:\n',
    rows:map=>(map.memory||[]).map(note=>({id:note.id, label:note.title||note.id,
      usage:[note.date, note.card && 'from card '+note.card, note.step && 'asked at '+note.step, note.asked && 'asked: '+note.asked].filter(Boolean).join(' · ')||'Written by hand'}))}
}

const FOLDER_NOTES = {
  experts: 'Listed in Needs you → Get advice',
  workflow: 'Core step skills (specify, build, test, PR, merge)',
  review: 'Code, security, architecture and PR review',
  docs: 'Documentation and handbooks',
  guidelines: 'Team coding standards and conventions',
}

function skillSummaryMeta(skill, usedBy) {
  const parts = []
  if (skill.description) {
    const desc = skill.description.trim()
    parts.push(desc.length > 140 ? desc.slice(0, 139).trimEnd() + '…' : desc)
  }
  if (skill.access) parts.push(skill.access)
  if (skill.effort) parts.push('effort: ' + skill.effort)
  if (skill.models?.length) parts.push('models: ' + skill.models.join(' → '))
  if (skill.tools?.length) parts.push('tools: ' + skill.tools.join(', '))
  if (skill.skills?.length) parts.push('skills: ' + skill.skills.join(', '))
  if (skill.files?.length) parts.push(skill.files.length + (skill.files.length === 1 ? ' file' : ' files'))
  if (usedBy?.length) parts.push('Used in ' + usedBy.join(', '))
  return parts.join(' · ') || 'Available to assign'
}

function renderSkillRows(items, scope, workspaceId, boardId, usage) {
  if (!items.length) return '<p class="metric-note">No skills here yet.</p>'
  const groups = new Map()
  for (const item of items) {
    const key = item.folder || ''
    if (!groups.has(key)) groups.set(key, [])
    groups.get(key).push(item)
  }
  const ordered = [...groups.keys()].sort((a, b) => !a ? 1 : !b ? -1 : a.localeCompare(b))
  return ordered.map(folder => {
    const list = groups.get(folder)
    const note = FOLDER_NOTES[folder] || ''
    const heading = '<div class="skill-folder">' + actionIcon('folder')
      + '<code>' + esc(folder ? folder + '/' : '(top-level)') + '</code>'
      + '<small>' + list.length + (list.length === 1 ? ' skill' : ' skills') + (note ? ' · ' + esc(note) : '') + '</small></div>'
    const rows = list.map(item => {
      const used = usage.get(item.id)
      const label = item.title && item.title !== item.name ? item.name + ' · ' + item.title : item.name
      return '<details data-skill-scope="' + esc(scope) + '" data-skill-ws="' + esc(workspaceId || '')
        + '" data-skill-board="' + esc(boardId || '') + '" data-skill-id="' + esc(item.id)
        + '" data-skill-files="' + esc(JSON.stringify(item.files || [])) + '">'
        + '<summary>' + esc(label) + '<small>' + esc(skillSummaryMeta(item, used)) + '</small></summary>'
        + '<div class="skill-detail-bar"></div><div class="skill-files"></div><pre></pre></details>'
    }).join('')
    return heading + rows
  }).join('')
}

// Two-tier skill library: Global (~/.kugg/skills/) and Workspace (~/.kugg/workspaces/<ws>/skills/),
// grouped by folder, with create, edit, multi-file upload and delete.
async function renderSkills(sources) {
  if (monitorView !== 'skills') return
  const key = 'skills:' + JSON.stringify(sources.map(r => r.id))
  if (key === skillScope) return
  skillScope = key
  const request = ++skillRequest, host = $('monitor-body')
  if (DEMO_MODE) { setHtml(host, '<p class="lane-empty">The demo has no skill files to edit.</p>'); return }
  setHtml(host, '<p class="metric-note">Reading skills…</p>')
  try {
    const workspaces = new Map()
    for (const source of sources) {
      const wsId = source.teamId || ''
      if (wsId && !workspaces.has(wsId)) workspaces.set(wsId, {id: wsId, name: ownerName(source), board: source.id})
    }
    const [globalData, wsList, maps] = await Promise.all([
      fetch('/api/skills').then(r => { if (!r.ok) throw Error('Skills unavailable'); return r.json() }),
      Promise.all([...workspaces.values()].map(async ws => ({
        ws,
        data: await fetch('/api/skills?' + new URLSearchParams({workspace: ws.id, board: ws.board})).then(r => r.ok ? r.json() : null)
      }))),
      Promise.all(sources.map(s => fetch('/guide/map?' + new URLSearchParams({id: s.id, view: 'structure'})).then(r => r.ok ? r.json() : null).catch(() => null)))
    ])
    if (request !== skillRequest || monitorView !== 'skills') return
    const usage = new Map()
    const addUse = (id, where) => {
      if (!id) return
      if (!usage.has(id)) usage.set(id, [])
      if (!usage.get(id).includes(where)) usage.get(id).push(where)
    }
    for (const map of maps.filter(Boolean)) {
      for (const step of map.steps || []) {
        for (const agent of step.agents || []) {
          const where = map.board.name + ' / ' + step.name
          if (agent.skill) addUse(agent.skill, where)
          for (const s of agent.skills || []) addUse(s, where)
        }
      }
    }
    const allFolders = [...new Set([
      ...(globalData.folders || []),
      ...wsList.flatMap(x => x.data?.folders || [])
    ])].sort()
    const sections = []
    const globalSkills = globalData.global || []
    sections.push('<section class="skill-group">'
      + '<h2>Global skills <small>' + globalSkills.length + (globalSkills.length === 1 ? ' skill' : ' skills') + '</small></h2>'
      + '<p class="metric-note">Shared across every workspace and board. Put expert skills in <code>experts/</code> to list them under Needs you → Get advice.</p>'
      + '<p class="ws-actions">'
      + '<button type="button" class="btn" data-skill-new="global">' + buttonLabel('plus', 'New skill') + '</button>'
      + '<button type="button" class="btn" data-skill-upload="global">' + buttonLabel('upload', 'Upload files') + '</button>'
      + '</p>'
      + renderSkillRows(globalSkills, 'global', '', '', usage) + '</section>')
    for (const {ws, data: wsData} of wsList) {
      if (!wsData) continue
      const wsSkills = wsData.workspace || []
      sections.push('<section class="skill-group">'
        + '<h2>' + esc(ws.name) + ' <small>Workspace skills · ' + wsSkills.length + (wsSkills.length === 1 ? ' skill' : ' skills') + '</small></h2>'
        + '<p class="metric-note">Available to every board in this workspace. A skill with the same ID as a global skill overrides it for this workspace.</p>'
        + '<p class="ws-actions">'
        + '<button type="button" class="btn" data-skill-new="workspace" data-ws="' + esc(ws.id) + '" data-ws-name="' + esc(ws.name) + '">' + buttonLabel('plus', 'New skill') + '</button>'
        + '<button type="button" class="btn" data-skill-upload="workspace" data-ws="' + esc(ws.id) + '" data-ws-name="' + esc(ws.name) + '">' + buttonLabel('upload', 'Upload files') + '</button>'
        + '</p>'
        + renderSkillRows(wsSkills, 'workspace', ws.id, '', usage) + '</section>')
    }
    setHtml(host, sections.join(''))
    playEntrance()
    for (const btn of host.querySelectorAll('[data-skill-new]'))
      btn.onclick = () => openSkillEditor({
        scope: btn.dataset.skillNew, workspace: btn.dataset.ws || '', workspaceName: btn.dataset.wsName || '',
        folders: allFolders, trigger: btn
      })
    for (const btn of host.querySelectorAll('[data-skill-upload]'))
      btn.onclick = () => openSkillUpload({
        scope: btn.dataset.skillUpload, workspace: btn.dataset.ws || '', workspaceName: btn.dataset.wsName || '',
        folders: allFolders, trigger: btn
      })
    for (const item of host.querySelectorAll('details[data-skill-id]')) {
      item.ontoggle = () => {
        if (item.open && !item.dataset.loaded) loadSkillDetail(item, allFolders)
      }
    }
  } catch (error) {
    if (request !== skillRequest || monitorView !== 'skills') return
    setHtml(host, '<p>Skills could not be loaded: ' + esc(error.message) + ' <button type="button" class="btn" data-skills-retry>' + buttonLabel('retry', 'Retry') + '</button></p>')
  }
}

async function loadSkillDetail(item, folders, activeFile = 'SKILL.md') {
  const scope = item.dataset.skillScope, ws = item.dataset.skillWs, board = item.dataset.skillBoard, id = item.dataset.skillId
  const files = JSON.parse(item.dataset.skillFiles || '[]')
  const bar = item.querySelector('.skill-detail-bar'), filesBar = item.querySelector('.skill-files'), body = item.querySelector('pre')
  item.dataset.loaded = '1'
  body.textContent = 'Loading…'
  try {
    const params = new URLSearchParams({scope, id, file: activeFile})
    if (ws) params.set('workspace', ws)
    if (board) params.set('board', board)
    const res = await fetch('/api/skills/file?' + params, {cache: 'no-store'})
    if (!res.ok) throw Error(await res.text() || 'Unavailable')
    const source = await res.text()
    body.textContent = source
    bar.replaceChildren()
    const edit = document.createElement('button')
    edit.type = 'button'; edit.className = 'btn'; edit.innerHTML = buttonLabel('edit', activeFile === 'SKILL.md' ? 'Edit skill' : 'Edit ' + activeFile)
    edit.onclick = () => openSkillEditor({scope, workspace: ws, board, folders, id, file: activeFile, original: source, trigger: edit})
    const upload = document.createElement('button')
    upload.type = 'button'; upload.className = 'btn'; upload.innerHTML = buttonLabel('upload', 'Upload file')
    upload.onclick = () => openSkillUpload({scope, workspace: ws, board, folders, skill: id, trigger: upload})
    const del = document.createElement('button')
    del.type = 'button'; del.className = 'btn danger'; del.innerHTML = buttonLabel('trash', activeFile === 'SKILL.md' ? 'Delete skill' : 'Delete file')
    del.onclick = () => once(del, async () => {
      const isWhole = activeFile === 'SKILL.md'
      const sure = await confirmAction({
        title: isWhole ? 'Delete this skill?' : 'Delete this file?',
        icon: 'trash', yes: 'Yes, delete it', no: 'No, keep it',
        html: '<p><b>' + esc(isWhole ? id : id + '/' + activeFile) + '</b> is removed from ' + esc(scope) + ' skills. This cannot be undone here.</p>'
      })
      if (!sure) return
      const r = await fetch('/api/skills/delete', {
        method: 'POST',
        headers: {'Content-Type': 'application/json', 'X-Kugg-Dashboard': 'workspace'},
        body: JSON.stringify({scope, workspace: ws || null, board: board || null, id, file: isWhole ? null : activeFile})
      })
      if (!r.ok) { body.textContent = await r.text(); return }
      skillScope = ''
      await renderSkills(visibleSources().filter(s => s.workspaceId))
    })
    bar.append(edit, upload, del)
    filesBar.replaceChildren()
    if (files.length) {
      for (const f of ['SKILL.md', ...files]) {
        const chip = document.createElement('button')
        chip.type = 'button'; chip.className = 'btn quiet'
        chip.setAttribute('aria-pressed', String(f === activeFile))
        chip.textContent = f
        chip.onclick = () => loadSkillDetail(item, folders, f)
        filesBar.append(chip)
      }
    }
  } catch {
    delete item.dataset.loaded
    body.textContent = 'Could not load the file. Close and reopen to retry.'
  }
}

function openSkillEditor({scope, workspace = '', workspaceName = '', board = '', folders = [], id = '', file = 'SKILL.md', original = null, trigger}) {
  const isNew = !id
  const slash = id.indexOf('/')
  const currentFolder = slash > 0 ? id.slice(0, slash) : ''
  const currentName = slash > 0 ? id.slice(slash + 1) : id
  const dialog = document.createElement('dialog')
  dialog.className = 'skill-editor'
  dialog.setAttribute('aria-labelledby', 'skill-editor-title')
  const folderOptions = [['', '(top-level)'], ...folders.map(f => [f, f + '/']), ['+custom', 'New folder…']]
  const scopeLabel = scope === 'global' ? 'Global' : (workspaceName || workspace || 'Workspace')
  dialog.innerHTML = '<form><h2 id="skill-editor-title"></h2>'
    + (isNew ? '<div class="skill-row"><label><span>Folder</span><select name="folder">'
      + folderOptions.map(([v, t]) => '<option value="' + esc(v) + '">' + esc(t) + '</option>').join('') + '</select></label>'
      + '<label><span>Skill ID</span><input name="name" required pattern="[A-Za-z][A-Za-z0-9_\\-]*" maxlength="80" placeholder="my-skill"></label></div>'
      + '<label hidden><span>New folder name</span><input name="customFolder" pattern="[A-Za-z][A-Za-z0-9_\\-]*" maxlength="60" placeholder="team-rules"></label>' : '')
    + '<label><span>' + esc(file) + ' <small>Supports standard SKILL.md or subagent frontmatter (model, tools, skills)</small></span><textarea name="body" required rows="16" spellcheck="false"></textarea></label>'
    + '<p role="status"></p><footer><button type="submit" class="btn primary"></button><button type="button" class="btn">Cancel</button></footer></form>'
  const form = dialog.querySelector('form'), body = form.elements.body, status = form.querySelector('[role=status]'), save = form.querySelector('[type=submit]')
  dialog.querySelector('h2').textContent = (isNew ? 'New skill' : 'Edit ' + id + (file === 'SKILL.md' ? '' : ' / ' + file)) + ' · ' + scopeLabel
  save.innerHTML = buttonLabel('save', 'Save ' + (file === 'SKILL.md' ? 'skill' : 'file'))
  const template = n => '---\nname: ' + (n || 'my-skill') + '\ndescription: Describe when and how to use this skill.\n---\n\n'
  if (isNew) {
    form.elements.folder.value = currentFolder
    const customLabel = form.elements.customFolder.closest('label')
    form.elements.folder.onchange = () => {
      const custom = form.elements.folder.value === '+custom'
      customLabel.hidden = !custom
      form.elements.customFolder.required = custom
      if (custom) form.elements.customFolder.focus()
    }
    body.value = template('')
    let suggested = body.value
    form.elements.name.oninput = () => {
      if (body.value === suggested) { suggested = template(form.elements.name.value); body.value = suggested }
    }
  } else {
    body.value = original ?? ''
  }
  form.querySelector('footer [type=button]').onclick = () => dialog.close()
  dialog.onclose = () => { dialog.remove(); if (trigger?.isConnected) trigger.focus() }
  form.onsubmit = async event => {
    event.preventDefault()
    await once(save, async () => {
      status.textContent = 'Saving…'
      try {
        let targetId = id
        if (isNew) {
          const folder = form.elements.folder.value === '+custom' ? form.elements.customFolder.value.trim() : form.elements.folder.value
          targetId = folder ? folder + '/' + form.elements.name.value.trim() : form.elements.name.value.trim()
        }
        const res = await fetch('/api/skills/save', {
          method: 'POST',
          headers: {'Content-Type': 'application/json', 'X-Kugg-Dashboard': 'workspace'},
          body: JSON.stringify({scope, workspace: workspace || null, board: board || null, id: targetId, file, content: body.value, original})
        })
        if (!res.ok) throw Error(await res.text())
        dialog.close()
        skillScope = ''
        await renderSkills(visibleSources().filter(s => s.workspaceId))
        const row = [...$('monitor-body').querySelectorAll('details[data-skill-id]')].find(d => d.dataset.skillScope === scope && d.dataset.skillId === targetId)
        if (row) { row.open = true; row.querySelector('summary').focus() }
      } catch (error) { status.textContent = error.message }
    })
  }
  document.body.append(dialog); dialog.showModal(); (isNew ? form.elements.name : body).focus()
}

function openSkillUpload({scope, workspace = '', workspaceName = '', board = '', folders = [], skill = '', trigger}) {
  const dialog = document.createElement('dialog')
  dialog.className = 'skill-editor'
  dialog.setAttribute('aria-labelledby', 'skill-upload-title')
  const scopeLabel = scope === 'global' ? 'Global' : (workspaceName || workspace || 'Workspace')
  const folderOptions = [['', '(top-level)'], ...folders.map(f => [f, f + '/']), ['+custom', 'New folder…']]
  dialog.innerHTML = '<form><h2 id="skill-upload-title"></h2>'
    + (skill
      ? '<p class="metric-note">Files are uploaded into skill <code>' + esc(skill) + '</code>. Upload <code>SKILL.md</code> to replace its instructions or add companion reference files.</p>'
      : '<p class="metric-note">Upload one or more <code>.md</code> skill or subagent files. Each file becomes a skill in the chosen folder.</p>'
        + '<label><span>Folder</span><select name="folder">' + folderOptions.map(([v, t]) => '<option value="' + esc(v) + '">' + esc(t) + '</option>').join('') + '</select></label>'
        + '<label hidden><span>New folder name</span><input name="customFolder" pattern="[A-Za-z][A-Za-z0-9_\\-]*" maxlength="60" placeholder="team-rules"></label>')
    + '<label><span>Files</span><input type="file" name="files" multiple required accept="' + (skill ? '.md,.txt,.json,.yaml,.yml,.sh,.ps1,.cs,.ts,.js,.py' : '.md') + '"></label>'
    + '<p role="status"></p><footer><button type="submit" class="btn primary"></button><button type="button" class="btn">Cancel</button></footer></form>'
  const form = dialog.querySelector('form'), status = form.querySelector('[role=status]'), submit = form.querySelector('[type=submit]')
  dialog.querySelector('h2').textContent = (skill ? 'Upload files to ' + skill : 'Upload skills') + ' · ' + scopeLabel
  submit.innerHTML = buttonLabel('upload', 'Upload')
  if (!skill) {
    const customLabel = form.elements.customFolder.closest('label')
    form.elements.folder.onchange = () => {
      const custom = form.elements.folder.value === '+custom'
      customLabel.hidden = !custom
      form.elements.customFolder.required = custom
      if (custom) form.elements.customFolder.focus()
    }
  }
  form.querySelector('footer [type=button]').onclick = () => dialog.close()
  dialog.onclose = () => { dialog.remove(); if (trigger?.isConnected) trigger.focus() }
  form.onsubmit = async event => {
    event.preventDefault()
    const picked = [...form.elements.files.files]
    if (!picked.length) return
    await once(submit, async () => {
      status.textContent = 'Uploading…'
      try {
        const files = await Promise.all(picked.map(async f => ({name: f.name, content: await f.text()})))
        const folder = skill ? null : (form.elements.folder.value === '+custom' ? form.elements.customFolder.value.trim() : form.elements.folder.value || null)
        const res = await fetch('/api/skills/upload', {
          method: 'POST',
          headers: {'Content-Type': 'application/json', 'X-Kugg-Dashboard': 'workspace'},
          body: JSON.stringify({scope, workspace: workspace || null, board: board || null, folder, skill: skill || null, files})
        })
        if (!res.ok) throw Error(await res.text())
        dialog.close()
        skillScope = ''
        await renderSkills(visibleSources().filter(s => s.workspaceId))
        if (skill) {
          const row = [...$('monitor-body').querySelectorAll('details[data-skill-id]')].find(d => d.dataset.skillScope === scope && d.dataset.skillId === skill)
          if (row) row.open = true
        }
      } catch (error) { status.textContent = error.message }
    })
  }
  document.body.append(dialog); dialog.showModal(); (skill ? form.elements.files : form.elements.folder).focus()
}

async function renderLibrary(sources) {
  const view=monitorView, kind=LIBRARY[view], key=view+JSON.stringify(sources.map(r=>r.id))
  if(key===skillScope) return
  skillScope=key
  const request=++skillRequest, host=$('monitor-body')
  setHtml(host,'<p class="metric-note">Reading workspace '+kind.count+'…</p>')
  const sections=await Promise.all(sources.map(async source=>{
    try {
      const params=new URLSearchParams({id:source.id,view})
      const response=await fetch('/guide/map?'+params)
      if(!response.ok) throw Error(await response.text()||'Workspace unavailable')
      const items=kind.rows(await response.json())
      const rows=items.map(item=>'<details data-board="'+esc(source.id)+'" data-item="'+esc(item.id)+'"><summary>'+esc(item.label)+'<small>'+esc(item.usage)+'</small></summary><pre></pre></details>').join('')
      return '<section class="skill-group"><h2>'+esc(source.workspaceName)+' <small>'+esc(ownerName(source))+' · '+items.length+' '+kind.count+'</small></h2>'+(kind.note?'<p class="metric-note">'+kind.note+'</p>':'')+'<button type="button" class="btn" data-create="'+esc(source.id)+'">'+buttonLabel('plus','New '+kind.noun)+'</button>'+(rows||'<p>'+kind.empty+'</p>')+'</section>'
    } catch(error) {return '<p>'+esc(boardTitle(source))+' could not be loaded: '+esc(error.message)+' <button type="button" class="btn" data-skills-retry>'+buttonLabel('retry','Retry')+'</button></p>'}
  }))
  if(request!==skillRequest || monitorView!==view)return
  setHtml(host,sections.join('')||'<p class="lane-empty">Select a configured workspace to browse its '+kind.count+'.</p>')
  playEntrance()
  for(const add of host.querySelectorAll('[data-create]')) add.onclick=()=>openLibraryEditor(view,add,add.dataset.create)
  for(const item of host.querySelectorAll('details')) item.ontoggle=async()=>{
    if(!item.open || item.dataset.loaded) return
    const body=item.querySelector('pre');item.dataset.loaded='1';body.textContent='Loading…'
    try {
      const res=await fetch('/guide/map?'+new URLSearchParams({id:item.dataset.board,[kind.param]:item.dataset.item}))
      if(!res.ok) throw Error()
      const source=await res.text()
      body.textContent=source
      const edit=document.createElement('button')
      edit.type='button'; edit.className='btn'; edit.innerHTML=buttonLabel('edit','Edit '+kind.noun)
      edit.onclick=()=>openLibraryEditor(view,edit,item.dataset.board,item.dataset.item,source)
      item.insertBefore(edit,body)
    } catch {delete item.dataset.loaded;body.textContent='Could not load the source. Close and reopen to retry.'}
  }
}

function openLibraryEditor(view,trigger,board,name='',original=null) {
  const kind=LIBRARY[view], dialog=document.createElement('dialog')
  dialog.className='skill-editor'
  dialog.setAttribute('aria-labelledby','skill-editor-title')
  dialog.innerHTML='<form><h2 id="skill-editor-title"></h2><label><span></span><input required pattern="[A-Za-z][A-Za-z0-9_\\-]*" maxlength="100"></label><label><span></span><textarea required rows="15" spellcheck="false"></textarea></label><p role="status"></p><footer><button type="submit" class="btn primary"></button><button type="button" class="btn">Cancel</button></footer></form>'
  const form=dialog.querySelector('form'), id=form.querySelector('input'), body=form.querySelector('textarea'), status=form.querySelector('[role=status]')
  const post=payload=>fetch(kind.save,{method:'POST',headers:{'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'},body:JSON.stringify({workspace:board,name:id.value,original,...payload})})
  if(kind.remove && name) {
    const remove=document.createElement('button')
    remove.type='button'; remove.className='btn danger apart'; remove.innerHTML=buttonLabel('trash','Delete '+kind.noun)
  remove.onclick=()=>once(remove,async()=>{
      const sure=await confirmAction({title:'Delete this '+kind.noun+'?',icon:'trash',yes:'Yes, delete it',no:'No, keep it',
        html:'<p><b>'+esc(name)+'</b> is removed from '+esc(board)+'. Agents stop following it from their next run. This cannot be undone here.</p>'})
      if(!sure) return
      const result=await post({content:'',delete:true})
      if(!result.ok){status.textContent=await result.text();return}
      dialog.close(); skillScope=''
      renderLibrary(visibleSources().filter(r=>r.workspaceId))
    })
    form.querySelector('footer').append(remove)
  }
  const labels=form.querySelectorAll('label span')
  labels[0].textContent=kind.noun[0].toUpperCase()+kind.noun.slice(1)+' ID'; labels[1].textContent=kind.field
  dialog.querySelector('h2').textContent=(name?'Edit ':'New ')+kind.noun+' · '+board
  id.value=name; id.readOnly=!!name
  body.value=original ?? kind.template('')
  let suggested=body.value
  id.oninput=()=>{if(body.value===suggested){suggested=kind.template(id.value);body.value=suggested}}
  body.placeholder=kind.hint
  const cancel=form.querySelector('footer [type=button]'), save=form.querySelector('[type=submit]')
  save.innerHTML=buttonLabel('save','Save '+kind.noun)
  cancel.onclick=()=>dialog.close()
  dialog.onclose=()=>{dialog.remove();if(trigger.isConnected)trigger.focus()}
  form.onsubmit=async event=>{
    event.preventDefault()
    await once(save,async()=>{
      status.textContent='Saving…'
      try {
        const result=await post({content:body.value})
        if(!result.ok)throw Error(await result.text())
        dialog.close()
        skillScope=''
        await renderLibrary(visibleSources().filter(r=>r.workspaceId))
        const item=[...$('monitor-body').querySelectorAll('details')].find(item=>item.dataset.board===board && item.dataset.item===id.value)
        if(item){item.open=true;item.querySelector('summary').focus()}
      } catch(error){status.textContent=error.message}
    })
  }
  document.body.append(dialog);dialog.showModal();(name?body:id).focus()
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
  return `<button type="button" class="btn ws-remove" data-ws-delete aria-label="${action} workspace ${esc(ws.name)}">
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

function workspaceRow(ws,view) {
  const kinds=data.repos.filter(r=>r.teamId===ws.id).flatMap(repo=>repo.jobs.map(e=>jobKind(cardStatus(e.job,e.live))))
  const waiting=kinds.filter(kind=>kind==='needs').length
  const running=kinds.filter(kind=>kind==='running').length
  return `<section class="skill-group ws-summary" data-workspace="${esc(ws.id)}">
    <h2><a class="ws-open" draggable="false" href="${workspaceLink(ws.id,view)}">${actionIcon('folder')} ${esc(ws.name)}</a> ${workspaceOrigin(ws)}
    <small>${ws.repositoryRoot?esc(ws.repositories[0].name)+' · ':''}${ws.boards.length} ${ws.boards.length===1?'board':'boards'} · ${ws.repositories.length} ${ws.repositories.length===1?'repository':'repositories'} · ${esc(workspaceUpdateLabel(ws))}</small></h2>
    <div class="ws-counts">${waiting?`<span>${waiting} need${waiting===1?'s':''} you</span>`:''}<small>${running} running</small></div>
    <div class="ws-shortcuts">
      <a class="btn" href="${workspaceLink(ws.id)}">${icon('job')} Jobs</a>
      <a class="btn" href="${workspaceLink(ws.id,'boards')}">${icon('board')} Boards</a>
      ${workspaceRemoveButton(ws,true)}
    </div></section>`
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

function workspaceOverview(ws) {
  const boards=data.repos.filter(r=>r.teamId===ws.id)
  return `<section class="skill-group" data-workspace="${esc(ws.id)}">
    <h2>${actionIcon('folder')} ${esc(ws.name)} ${workspaceOrigin(ws)}</h2>
    ${ws.workspaceFolder?'<p class="metric-note ws-path">'+esc(ws.workspaceFolder)+'</p>':''}
    ${ws.loadError?`<div class="be-alert" role="alert"><b>Workspace could not be loaded</b><p>${esc(ws.loadError)}</p></div>`:''}
    <p class="metric-note">${esc(workspaceUpdateLabel(ws))}. ${ws.inheritedBoards?.length?'Only inherited boards receive future template updates.':'Your boards stay as you edit them.'}</p>
    <p class="ws-actions"><button type="button" class="btn" data-ws-rename="${esc(ws.id)}" data-name="${esc(ws.name)}">${buttonLabel('edit','Edit workspace')}</button>
      ${workspaceRemoveButton(ws)}</p>
    <p role="status" class="metric-note"></p></section>
    <section class="skill-group"><h2>Boards <small>${boards.length}</small></h2>
      <p class="ws-actions"><button type="button" class="btn" data-ws-board>${buttonLabel('plus','New board')}</button></p>
      ${boards.map(b=>`<div class="ws-row">${icon('board')}<span class="ws-name">${esc(b.workspaceName)}</span><small>${esc(b.workspaceId)}</small><span class="ws-link-state">${ws.inheritedBoards?.includes(b.workspaceId)?"Inherited":"Independent"}</span>
        <div class="ws-board-actions">
          <a class="btn" data-edit-board="${esc(b.id)}" href="#view-editor?board=${encodeURIComponent(b.workspaceId)}">${buttonLabel('edit','Edit board')}</a>
          <button type="button" class="btn ws-remove" data-delete-board="${esc(b.id)}" aria-label="Delete board ${esc(b.workspaceName)}">${buttonLabel('trash','Delete board')}</button>
        </div></div>`).join('')}
    </section>
    <section class="skill-group"><h2>Repositories <small>${ws.repositories.length}</small></h2>
      <p class="ws-actions" ${ws.repositoryRoot?'hidden':''}><button type="button" class="btn" data-repo-add="${esc(ws.id)}" data-name="${esc(ws.name)}">${buttonLabel('plus','Add repository')}</button></p>
      ${ws.repositories.map(r=>`<div class="ws-row">${actionIcon('repo')}<span class="ws-name" title="${esc(r.identity)}">${esc(r.name)}</span><small>${esc(r.path)}${r.present?'':' · not on this machine'}</small>
        <button type="button" class="btn ws-remove" ${ws.repositoryRoot?'hidden':''} data-repo-remove="${esc(ws.id)}" data-path="${esc(r.path)}" data-name="${esc(r.name)}" title="Remove repository" aria-label="Remove ${esc(r.name)}">${buttonLabel('trash','Remove')}</button></div>`).join('') || '<p>No repository yet. A card that needs one waits until one is chosen.</p>'}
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
    const requested=location.hash.slice(6).split('?')[0]
    const view=[...document.querySelectorAll('[data-monitor]')].some(a=>a.dataset.monitor===requested)?requested:'jobs'
    const missing=new URLSearchParams(location.search).has('missing')
    const html=(missing?'<p role="alert">Workspace unavailable. Choose another workspace.</p>':'')
      +list.map(ws=>workspaceRow(ws,view)).join('')+(list.length?'':'<p class="lane-empty">No workspace yet.</p>')
    if(html===workspacesShown && !force) return
    workspacesShown=html
    setHtml($('monitor-controls'),'<button type="button" class="btn" data-ws-new>'+buttonLabel('plus','New workspace')+'</button>')
    $('monitor-controls').querySelector('[data-ws-new]').onclick=event=>openNewWorkspaceDialog(event.currentTarget,list)
    setHtml(host,html)
    for(const row of host.querySelectorAll('[data-workspace]')) {
      row.draggable=list.length>1
      row.onclick=event=>{if(!event.target.closest('a,button')) row.querySelector('.ws-open').click()}
      row.querySelector('[data-ws-delete]').onclick=()=>removeWorkspace(list.find(ws=>ws.id===row.dataset.workspace))
    }
    bindWorkspaceOrder(host)
    playEntrance()
    return
  }
  const ws=list.find(item=>item.id===activeWorkspace)
  if(!ws) {location.replace('/?missing='+encodeURIComponent(activeWorkspace));return}
  setWorkspaceName(ws.name)
  const html=workspaceOverview(ws)
  if(html===workspacesShown && !force) return
  workspacesShown=html
  setHtml(host,html)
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
      html:'<p><b>'+esc(remove.dataset.name)+'</b> leaves the workspace. Its cards stay on the boards, and the folder on this machine is not touched.</p>'})
    if(!sure) return
    const result=await saveWorkspaceRepository({workspace:remove.dataset.repoRemove,path:remove.dataset.path,remove:true})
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
    try {
      await save(row,target,after)
      if(focused) focusTarget(row)?.focus()
    } catch(error) {
      const next=rows[rows.indexOf(row)+1]
      if(next) next.before(row)
      else rows.at(-2).after(row)
      row.querySelector('[role=status]').textContent=error.message
    } finally {saving=false}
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
  return id.split('-').map(word=>word.charAt(0).toUpperCase()+word.slice(1)).join(' ')
}

function workspaceUpdateLabel(ws) {
  if(ws.mode==='invalid') return 'Workspace settings unavailable'
  return ws.inheritedBoards?.length ? 'Inherits from '+ws.templates.map(workspaceTemplateName).join(', ') : 'Independent'
}

function workspaceTemplateOptions(ws,creation=false) {
  const sets=ws?.templateSets??{enterprise:['orchestrator','bug-factory','dark-factory']}
  return [...Object.keys(sets),...(ws?.availableTemplates??['dark-factory'])].map(id=>{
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
  dialog.innerHTML='<form><h2 id="ws-new-title">New workspace</h2>'
    +'<label><span>Name</span><input name="name" required maxlength="100" class="prose" placeholder="Workspace name"></label>'
    +'<label><span>Storage</span><select name="storage"><option value="global">Global · on this machine</option><option value="repo">Repo · create in a Git repository</option><option value="open">Repo · open existing workspace</option></select></label>'
    +'<label hidden><span data-folder-label>Repository folder</span><input name="repositoryFolder" class="mono" spellcheck="false"><small data-folder-hint></small></label>'
    +'<label><span>Start with</span><select name="from"><optgroup label="Templates">'+workspaceTemplateOptions(list[0],true)+'</optgroup><optgroup label="Without a template"><option value="#empty">Empty workspace</option>'
    +(copies.length?'<option value="#copy">Copy an existing workspace</option>':'')+'</optgroup></select></label>'
    +'<label hidden><span>Workspace to copy</span><select name="copyFrom">'+copies.map(ws=>'<option value="'+esc(ws.id)+'">'+esc(ws.name)+'</option>').join('')+'</select><small>Your copy is independent. Repositories stay with the original workspace.</small></label>'
    +'<div class="ws-template"><small data-preset></small>'+inheritanceControl()+'</div>'
    +'<p role="status"></p><footer><button type="submit" class="btn primary"></button><button type="button" class="btn">Cancel</button></footer></form>'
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
    form.querySelector('[data-preset]').textContent=from.value==='enterprise'
      ? 'Orchestrator routes requests to Bug Factory or Dark Factory. Both share one review process.'
      : 'One board handles intake, implementation, review and delivery.'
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
  dialog.innerHTML='<form><h2 id="rename-dialog-title">Edit workspace</h2>'
    +'<label><span>Name</span><input name="name" required maxlength="100" class="prose"></label>'
    +'<div class="ws-template">'+inheritanceControl()
    +'<div data-links><label><span>Template</span><select name="template">'+workspaceTemplateOptions(ws)+'</select></label>'
    +'<fieldset><legend>Boards that receive updates</legend><div data-boards></div></fieldset>'
    +'<label class="check" hidden><input type="checkbox" name="replace"><span data-warning></span></label></div></div>'
    +'<label><span>Import board</span><select name="importBoard"><option value="">Keep current boards</option>'+imports.map(id=>'<option value="'+esc(id)+'">'+esc(workspaceTemplateName(id))+'</option>').join('')+'</select></label>'
    +'<p role="status"></p><footer><button type="submit" class="btn primary"></button><button type="button" class="btn">Cancel</button></footer></form>'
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
  dialog.innerHTML='<form><h2 id="repo-dialog-title"></h2><label><span>Folder on the Kugg server <small>a folder inside a Git checkout visible to the server; if another workspace has it, it moves here</small></span><input name="path" required class="mono" placeholder="~/src/orders-api" spellcheck="false"></label><p role="status"></p><footer><button type="submit" class="btn primary"></button><button type="button" class="btn">Cancel</button></footer></form>'
  const form=dialog.querySelector('form'), status=form.querySelector('[role=status]'), save=form.querySelector('[type=submit]')
  dialog.querySelector('h2').textContent='Add a repository to '+trigger.dataset.name
  save.innerHTML=buttonLabel('plus','Add repository')
  form.querySelector('footer [type=button]').onclick=()=>dialog.close()
  dialog.onclose=()=>{dialog.remove();if(trigger.isConnected)trigger.focus()}
  form.onsubmit=async event=>{
    event.preventDefault()
    await once(save,async()=>{
      status.textContent='Adding…'
      try {
        const result=await saveWorkspaceRepository({workspace:trigger.dataset.repoAdd,path:form.elements.path.value})
        if(!result.ok) throw Error(await result.text())
        dialog.close()
        await onAdded()
      } catch(error){status.textContent=error.message}
    })
  }
  document.body.append(dialog);dialog.showModal();form.elements.path.focus()
}

// New jobs are described at the top of the jobs list. A card created from the dashboard enters the
// board's trigger column without guessing a CLI; the owner copies the command and takes it over from
// their own CLI (or, once cloud runners exist, picks an online runner).
function initComposer() {
  const form=$('composer'), {request,board,reference,auto,repository}=form.elements, status=form.querySelector('[role=status]'), start=form.querySelector('[type=submit]')
  board.addEventListener('change',offerRepositories)
  start.innerHTML=buttonLabel('plus','Create')
  request.oninput=()=>{request.setCustomValidity('');status.textContent=''}
  request.onkeydown=e=>{ if(e.key==='Enter' && (e.ctrlKey||e.metaKey)) {e.preventDefault();form.requestSubmit()} }
  form.onsubmit=async event=>{
    event.preventDefault()
    if(!request.value.trim()){request.setCustomValidity('Write what should be done.');request.reportValidity();return}
    await once(start,async()=>{
      status.textContent='Creating…'
      try {
        const boardId=board.value
        const result=await fetch('/api/workspace/run',{method:'POST',headers:{'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'},
          body:JSON.stringify({workspace:boardId,request:request.value,auto:auto.checked,reference:reference.value.trim()||null,repository:repository.hidden?null:(repository.value||null)})})
        if(!result.ok)throw Error(await result.text())
        const cardId=(await result.text()).trim()
        request.value='';reference.value=''
        status.innerHTML='<span>Created.</span> '+copyCliButton(boardId,cardId,true)
        for(const key of ['needs','running','failed']) jobsShown.add(key)
        pollLoop()
      } catch(error){status.textContent=error.message}
    })
  }
}

// The boards a job can start on: the workspace boards the filters show that take cards from the dashboard.
function offerBoards() {
  const form=$('composer'), {board}=form.elements, start=form.querySelector('[type=submit]')
  const shown=visibleSources().filter(r=>r.workspaceId && !r.configurationError), boards=shown.filter(r=>DEMO_MODE || takesDashboardCards(r))
  const key=JSON.stringify([shown.length,...boards.map(r=>[r.id,r.teamName,r.workspaceName,r.usesRepository,r.repositories,r.columns?.find(c=>c.triggers?.some(t=>t.source==='dashboard'))?.name])])
  if(form.dataset.boards===key) return
  form.dataset.boards=key
  const kept=board.value
  board.replaceChildren(...boards.map(source=>new Option(activeWorkspace?source.workspaceName:boardTitle(source),source.id)))
  if(activeWorkspace && boards.length>1) board.prepend(new Option('Choose board','',true,true))
  if(boards.some(r=>r.id===kept)) board.value=kept
  offerRepositories()
  start.disabled=DEMO_MODE || !boards.length
  form.querySelector('[role=status]').textContent=DEMO_MODE?'The demo starts no jobs.':boards.length?'':shown.length?'No board here takes cards from the dashboard. Add the trigger “The dashboard” to a column in Settings › Boards.':'No board is selected. Make one in Settings › Boards.'
}

// A card on a workspace's board works in one of the workspace's repositories: chosen here when there are several,
// the one the repository filter shows first. Hidden for boards configured with repository: none.
function offerRepositories() {
  const {board,repository}=$('composer').elements
  const selected=data.repos.find(r=>r.id===board.value)
  const destination=$('job-destination')
  const column=selected?.columns?.find(c=>c.triggers?.some(t=>t.source==='dashboard'))
  destination.hidden=!column || !activeWorkspace
  if(!destination.hidden) setHtml(destination,
    `<span>${actionIcon('folder')}${esc(ownerName(selected))}</span><span>→ ${icon('board')}${esc(selected.workspaceName)}</span><span>→ ${icon('trigger')}${esc(column.name)}</span>`)
  const usesRepo=selected?.usesRepository!==false
  repository.hidden=!usesRepo || !selected
  if(repository.hidden){repository.replaceChildren();repository.disabled=true;return}
  const repos=selected?.repositories||[]
  // Always shown: with one repository it says which, and with none it says the CLI brings its own.
  const kept=repository.value||selectedCardRepo
  repository.replaceChildren(...(repos.length?repos.map(r=>new Option(r.name,r.identity)):[new Option('From your CLI on takeover','')]))
  repository.disabled=repos.length<2
  if(repos.some(r=>r.identity===kept)) repository.value=kept
}

// A card added from a board is written where every job starts, with that board chosen.
function newCardFrom(board) {
  addEventListener('hashchange',()=>{
    const form=$('composer')
    if([...form.elements.board.options].some(o=>o.value===board)) form.elements.board.value=board
    offerRepositories()
    form.elements.request.focus()
  },{once:true})
  location.hash='#view-jobs'
}

// The readable log of one agent run: what it did, and why a failed run stopped.
async function openRunLog(trigger,repo,job,log,title) {
  const dialog=document.createElement('dialog')
  dialog.className='skill-editor run-log'
  dialog.setAttribute('aria-labelledby','run-log-title')
  dialog.innerHTML='<form method="dialog"><h2 id="run-log-title"></h2><pre tabindex="0">Loading…</pre><footer><button type="submit" class="btn">Close</button></footer></form>'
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
