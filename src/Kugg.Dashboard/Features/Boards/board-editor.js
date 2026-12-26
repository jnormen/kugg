'use strict'

// The board editor: the board itself in edit mode. Its columns and steps look as they do on the
// board, and a panel beside them edits the part selected. The YAML in workspaces/<board>/ stays the
// source of truth: every change is kept as a draft on the server, checked by the engine's own loader,
// and reaches the folder only when it is published whole. A test card runs through the draft's
// routes on the same columns, and the draft can be read as its routes or as the YAML it writes.

// Dashboard colours offered for icons and highlights.
// Extra tokens remain recognised cleanly when already present in YAML.
const THEME_COLORS = [
  ['var(--accent)', 'Blue'],
  ['var(--t-story)', 'Sky blue'],
  ['var(--t-task)', 'Teal'],
  ['var(--good)', 'Green'],
  ['var(--warn)', 'Yellow'],
  ['var(--t-issue)', 'Orange'],
  ['var(--stop)', 'Red'],
  ['var(--muted)', 'Grey'],
]
const EXTRA_THEME_COLORS = {
  'var(--done)': 'Done blue',
  'var(--t-bug)': 'Bug red',
  'var(--attn)': 'Needs you amber',
}
const SAVE_DELAY_MS = 700
const CODE_DELAY_MS = 600
const PANEL_WIDTH = 400
// A link from the guide's flow map names the board to open.
const editor = {board: new URLSearchParams(location.search).get('board') || '', state: null, choices: null, model: null, selection: {kind: 'board'}, view: 'board', test: null, file: '',
  cardType: '', cardField: null, timer: null, codeTimer: null, saving: null, applying: null, edits: 0, error: ''}
// Setters and actions of the form on screen, by number: an input or button names its own in data-f or data-a.
let formFields = [], formActions = []

const editorPost = (path, body) => fetch('/api/board-editor/' + path, {method: 'POST',
  headers: {'Content-Type': 'application/json', 'X-Kugg-Dashboard': 'workspace'}, body: JSON.stringify(body)})
const editableBoards = () => {
  if (monitorView === 'cards' && !location.hash.includes('?workspace=')) return visibleSources().filter(source => source.workspaceId)
  const boards = data.repos.filter(source => source.workspaceId)
  if (!editor.workspace) editor.workspace = boards.find(b => b.id === editor.board)?.teamId || visibleSources().find(b => b.workspaceId)?.teamId
  return boards.filter(b => b.teamId === editor.workspace)
}
const stepsOf = model => model.steps.map(entry => entry.step)
const findStep = id => editor.model.steps.find(entry => entry.step.id === id)
const stepName = id => findStep(id)?.step.name || id
const NEXT_STEP = '@next'
function routeTarget(step, route) {
  if (route.to !== NEXT_STEP) return route.to
  const order = editor.model.columns.flatMap(column => column.steps)
  return order[order.indexOf(step.id) + 1] || 'done'
}
function routeLabel(step, route) {
  const target = routeTarget(step, route)
  return route.to === NEXT_STEP && target === 'done' ? 'Done' : destinationName(target, true)
}
const declaredStates = () => editor.model.columns.flatMap(column => column.states)
const csv = value => value.split(/[\s,]+/).filter(Boolean)
const orNull = value => value.trim() ? value : null
const memberId = member => member.id || (member.skill ? member.skill.split('/').pop() : '') || 'member'
const ready = () => editor.model && !editor.state?.problem

function renderBoardEditor() {
  // Before the first snapshot an empty list would discard the board named by a guide link.
  if (!loaded) return
  const host = $('monitor-body')
  if (host.querySelector('#be-root')) return refreshBoardChoice()
  setHtml(host, `<div id="be-root" class="be${monitorView === 'cards' ? ' be-types' : ''}">
    ${monitorView === 'cards' ? '' : `<nav class="be-board-list" aria-label="Workspace boards">
      <strong>Boards</strong>
      <select aria-label="Board to edit" id="be-mobile-board"></select>
      <button type="button" class="btn" data-be="new">${buttonLabel('plus','New board')}</button>
      <div id="be-board-list"></div></nav>`}
    <div class="be-bar">
      ${monitorView === 'cards' ? `<label class="repo-select"><span class="sr">Board</span>${icon('intake')}<select id="be-board"></select></label>` : ''}
      <div class="seg" role="group" aria-label="Show the draft as">
        <button type="button" data-view="board" aria-pressed="true">Board</button><button type="button" data-view="routes" aria-pressed="false">Routes</button><button type="button" data-view="yaml" aria-pressed="false">YAML</button></div>
      <button type="button" class="btn" data-be="test" aria-pressed="false">${buttonLabel('resume', 'Test a job')}</button>
      <span class="be-status" id="be-status" role="status"></span>
      <button type="button" class="btn" data-be="discard" hidden>${buttonLabel('cancel', 'Discard draft')}</button>
      <button type="button" class="btn primary" data-be="publish" disabled>${buttonLabel('save', 'Publish')}</button>
    </div>
    <div id="be-test" class="be-test" hidden></div>
    <div class="be-main">
      <div class="be-stage">
        <section class="board be-board" id="be-canvas" aria-label="Columns and steps of the draft"></section>
        <section class="be-card-types" id="be-cards" aria-label="Card types of the draft" hidden></section>
        <iframe class="be-flow" id="be-routes" title="Routes of the draft" hidden></iframe>
        <p class="lane-empty" id="be-routes-note" hidden>The routes are drawn when the draft breaks no rule. The panel on the right says what to fix.</p>
        <div class="be-yaml" id="be-yaml" hidden>
          <nav class="files" aria-label="Files of the board"></nav>
          <div class="be-code"><p class="metric-note" id="be-code-note"></p>
            <div class="be-source"><pre aria-hidden="true"><code></code></pre><textarea id="be-code-text" spellcheck="false" autocapitalize="off" autocomplete="off" wrap="off"></textarea></div></div>
        </div>
      </div>
      <div class="be-split" id="be-split" role="separator" aria-orientation="vertical" aria-label="Width of the panel" tabindex="0" title="Drag to change the width of the panel. Double-click resets it."></div>
      <aside class="be-inspector" id="be-inspector" aria-label="Edit the selected part"><div id="be-check"></div><div id="be-form"></div></aside>
    </div></div>`)
  const root = host.querySelector('#be-root')
  root.inert = !!editor.applying
  root.addEventListener('click', onEditorClick)
  dragAndDrop($('be-canvas'))
  root.addEventListener('input', onEditorInput)
  root.addEventListener('change', onEditorInput)
  root.addEventListener('focusout', event => {
    if (event.target.id === 'be-code-text' && editor.codeTimer) flushCode()
  })
  $('be-code-text').addEventListener('scroll', syncCodeScroll)
  if ($('be-board')) $('be-board').onchange = event => switchEditorBoard(event.target.value)
  resizablePanel(root)
  refreshBoardChoice({rebuilt: true})
}

// The panel is as wide as the owner drags it, between a readable form and a board that still shows.
function resizablePanel(root) {
  const split = $('be-split'), main = root.querySelector('.be-main')
  let width = Number(localStorage.getItem('factory.editorPanel')) || PANEL_WIDTH
  const set = wanted => {
    const max = Math.max(320, Math.min(900, main.clientWidth - 360))
    width = Math.round(Math.min(max, Math.max(300, wanted)))
    root.style.setProperty('--be-panel', width + 'px')
    split.setAttribute('aria-valuemin', '300')
    split.setAttribute('aria-valuemax', String(max))
    split.setAttribute('aria-valuenow', String(width))
  }
  const keep = () => localStorage.setItem('factory.editorPanel', String(width))
  set(width)
  split.onpointerdown = event => {
    event.preventDefault()
    split.setPointerCapture(event.pointerId)
    document.body.classList.add('be-resizing')
    split.onpointermove = move => set(main.getBoundingClientRect().right - move.clientX)
    split.onpointerup = () => { split.onpointermove = null; document.body.classList.remove('be-resizing'); keep() }
  }
  split.onkeydown = event => {
    const by = {ArrowLeft: 24, ArrowRight: -24}[event.key]
    if (by) { event.preventDefault(); set(width + by); keep() }
  }
  split.ondblclick = () => { set(PANEL_WIDTH); keep() }
}

// The board menu follows the boards in view; the board being edited stays chosen while it exists.
// Another view replaces the editor's markup, so a return draws the board, draft and view kept in memory.
function refreshBoardChoice({rebuilt = false} = {}) {
  const boards = editableBoards(), select = $('be-board')
  if (editor.requested && monitorView === 'editor') {
    const requested = editor.requested
    editor.requested = ''
    if (!boards.some(b => b.id === requested)) {
      location.replace('#view-workspaces')
      return
    }
    if (editor.board !== requested) { switchEditorBoard(requested); return }
  }
  const selected = boards.some(b => b.id === editor.board) ? editor.board : boards[0]?.id || ''
  if (select) {
    setHtml(select, boards.map(b => `<option value="${esc(b.id)}" ${b.id === selected ? 'selected' : ''}>${esc(b.workspaceName)} · ${esc(ownerName(b))}</option>`).join(''))
    select.disabled = !boards.length
  } else drawBoardList(boards,selected)
  if (!boards.length) {
    if (editor.state?.boardId !== '' || rebuilt) switchEditorBoard('')
    return
  }
  if (editor.state?.boardId !== selected || rebuilt && !editor.model) switchEditorBoard(selected)
  else if (rebuilt) {
    drawEditor()
    if (editor.skillsChanged) refreshEditorSkills(selected)
  }
}

// Refresh the choices after a library edit without replacing unsaved draft fields.
async function refreshEditorSkills(id) {
  try {
    const response = await fetch('/api/board-editor?' + new URLSearchParams({id}), {cache:'no-store'})
    if (!response.ok) return
    const {choices} = await response.json()
    if (editor.board !== id || !editor.model || !$('be-form')) return
    editor.choices = choices
    editor.skillsChanged = false
    drawCanvas()
    drawInspector()
  } catch { /* Retain the current choices and retry on the next visit. */ }
}

function drawBoardList(boards,selected) {
  const list=$('be-board-list')
  const nav=list.parentElement, add=$('be-root').querySelector('[data-be=new]')
  nav.hidden=boards.length<=1
  const picker = $('be-mobile-board')
  setHtml(picker, boards.map(b => `<option value="${esc(b.id)}">${esc(b.workspaceName)}</option>`).join(''))
  picker.value = selected
  picker.onchange = async () => {
    await switchEditorBoard(picker.value)
    picker.value = editor.board
  }
  const destination=nav.hidden?$('be-root').querySelector('.be-bar'):nav
  if(add.parentElement!==destination) destination.insertBefore(add,nav.hidden?destination.firstChild:list)
  // A drop moves the actual rows before the server echoes their new order. Selecting a board
  // must not rebuild them from the previous order or replace the button under the pointer.
  const key=JSON.stringify(boards.map(b=>[b.id,b.workspaceName]))
  if(shown.get(list)!==key) {
    shown.set(list,key)
    bindBoardList(list,boards)
  }
  for(const button of list.querySelectorAll('[data-open-board]')) {
    const current=String(button.dataset.openBoard===selected)
    if(button.getAttribute('aria-current')!==current) button.setAttribute('aria-current',current)
  }
}

function bindBoardList(list,boards) {
  const buttons=list.querySelectorAll('[data-open-board]')
  const matches=buttons.length===boards.length && boards.every((b,i)=>
    buttons[i].dataset.openBoard===b.id && buttons[i].querySelector('span').textContent===b.workspaceName)
  if(!matches) {
    list.innerHTML='<section>'+boards.map(board=>`<div class="be-board-row" data-board="${esc(board.id)}">
      <button type="button" class="btn tab" data-open-board="${esc(board.id)}" draggable="${boards.length>1}"
        title="${esc(board.workspaceName)}${boards.length>1?' · Drag to change dashboard order':''}">${icon('board')}<span>${esc(board.workspaceName)}</span></button>
      <small role="status"></small></div>`).join('')+'</section>'
  }
  for(const section of list.querySelectorAll('section')) {
    const rows=[...section.querySelectorAll('[data-board]')]
    bindOrderedRows(rows,'[draggable=true]',async (row,target,after)=>{
      const board=boards.find(b=>b.id===row.dataset.board)
      const other=boards.find(b=>b.id===target.dataset.board)
      await moveInWorkspace({workspace:board.teamId,board:board.workspaceId,target:other.workspaceId,after})
      await pollLoop()
    },row=>list.querySelector('[data-open-board="'+CSS.escape(row.dataset.board)+'"]'))
  }
}

async function switchEditorBoard(id) {
  if (editor.model && id !== editor.board) {
    if (editor.codeTimer) await flushCode()
    await editor.saving
    clearTimeout(editor.timer)
    if (editor.edits !== (editor.state?.savedEdits ?? 0)) await saveDraft()
    if (editor.error) { if ($('be-board')) $('be-board').value = editor.board; return }
  }
  if ($('be-root')) await openEditorBoard(id)
}

async function openEditorBoard(id) {
  StepAgents.reset()
  Object.assign(editor, {board: id, state: {boardId: id}, model: null, selection: {kind: 'board'}, cardField: null, test: null, file: './board.yaml', edits: 0, timer: null, actionError: ''})
  if ($('be-board-list')) {
    drawBoardList(editableBoards(),id)
    if (id && activeWorkspace && location.hash.includes('?board=')) {
      history.replaceState(null,'','#view-editor?board='+encodeURIComponent(id.split('/')[1]))
    }
  }
  const surface = () => $(monitorView === 'cards' ? 'be-cards' : 'be-canvas')
  $('be-cards').hidden = monitorView !== 'cards'
  $('be-canvas').hidden = monitorView === 'cards'
  setHtml(surface(), id ? '<p class="lane-empty">Reading the board…</p>' : '<p class="lane-empty">This workspace has no boards yet. Choose New board to create its first board.</p>')
  $('be-form').innerHTML = ''
  showEditorStatus()
  if (!id) return
  try {
    const [response, harnesses] = await Promise.all([fetch('/api/board-editor?' + new URLSearchParams({id}), {cache: 'no-store'}), FactoryHarnesses.list()])
    if (!response.ok) throw Error(await response.text())
    const opened = await response.json()
    if (editor.board !== id) return
    editor.harnesses = harnesses || []
    editor.choices = opened.choices
    editor.skillsChanged = false
    editor.model = opened.state.model
    editor.state = {...opened.state, model: undefined, boardId: id}
    editor.error = ''
    drawEditor()
  } catch (error) {
    if (editor.board !== id || !surface()) return
    setHtml(surface(), `<div class="be-problem">This board cannot be edited here: ${esc(error.message)}
      <p class="metric-note">Fix the YAML file named above by hand, then choose the board again.</p></div>`)
    showEditorStatus()
  }
}

function drawEditor() {
  const target = editor.requestedColumn
  editor.requestedColumn = ''
  const index = target ? editor.model.columns.findIndex(c => c.name === target) : -1
  if (index >= 0) {
    editor.selection = {kind:'column', id:index}
    editor.view = 'board'
  }
  const step = editor.requestedStep
  editor.requestedStep = ''
  if (step && findStep(step)) {
    editor.selection = {kind:'step', id:step}
    editor.view = 'board'
  }
  drawView()
  drawInspector()
  showEditorStatus()
  if (index >= 0) {
    $('be-canvas')?.querySelector('.lane.be-sel')?.scrollIntoView({block:'nearest',inline:'nearest'})
    if (innerWidth <= 1100) $('be-inspector').scrollIntoView({block:'start'})
  }
  if (step) $('be-canvas')?.querySelector('.be-step.be-sel')?.scrollIntoView({block:'nearest',inline:'nearest'})
}

// ---- Saving --------------------------------------------------------------------------------
function changed({inspector = false} = {}) {
  editor.edits++
  keepTestOnBoard()
  if (monitorView === 'cards') drawCardTypes()
  else drawCanvas()
  if (inspector) drawInspector()
  clearTimeout(editor.timer)
  editor.timer = setTimeout(saveDraft, SAVE_DELAY_MS)
  showEditorStatus()
}

async function saveDraft() {
  if (editor.saving) { editor.timer = setTimeout(saveDraft, SAVE_DELAY_MS); return }
  editor.actionError = ''
  const id = editor.board, edits = editor.edits
  editor.saving = (async () => {
    try {
      const response = await editorPost('save', {id, base: editor.state.base, model: editor.model})
      if (!response.ok) throw Error(await response.text())
      const saved = await response.json()
      if (editor.board !== id) return
      editor.state = {...saved, model: undefined, boardId: id, savedEdits: edits}
      editor.error = ''
    } catch (error) { editor.error = error.message }
  })()
  showEditorStatus()
  await editor.saving
  editor.saving = null
  if (editor.board !== id) return
  if (!ready()) editor.test = null
  drawView()
  showEditorStatus()
}

const pendingEdits = () => editor.timer && editor.edits !== (editor.state?.savedEdits ?? 0) || !!editor.saving

const savingDraft = () => !!(pendingEdits() || editor.codeTimer || editor.codeSaving)

function showEditorStatus() {
  const root = $('be-root')
  if (!root) return
  $('be-form').inert = !!editor.codeSaving || !!editor.codeTimer
  const status = $('be-status'), state = editor.state || {}, files = state.changes?.length || 0
  const publish = root.querySelector('[data-be=publish]'), discard = root.querySelector('[data-be=discard]'), test = root.querySelector('[data-be=test]')
  status.className = 'be-status' + (editor.error || editor.actionError || state.problem || state.stale ? ' bad' : '')
  status.textContent = !editor.model ? '' : editor.error ? 'Could not save the draft: ' + editor.error
    : pendingEdits() || editor.codeTimer ? 'Saving the draft…'
    : editor.actionError ? editor.actionError
    : (state.drafted ? `Draft saved ${state.savedAt ? clock(state.savedAt) : ''} · ${files ? files + (files === 1 ? ' file changes' : ' files change') : 'no file changes'}` : 'No changes')
      + ' · ' + (state.problem ? 'not ready: ' + state.problem : state.stale ? 'the files changed meanwhile' : state.drafted && files ? 'ready to publish' : 'no problems')
  status.title = status.textContent
  discard.hidden = !state.drafted
  discard.disabled = savingDraft() || StepAgents.active()
  publish.disabled = StepAgents.active() || !editor.model || !state.drafted || !!state.problem || !!state.stale || !files || savingDraft() || !!editor.error
  publish.title = state.stale ? 'The files changed after this draft was started.' : state.problem ? 'Fix the problem first.' : !files ? 'Nothing to publish.' : 'Write the draft into the board\'s files.'
  test.disabled = !ready()
  test.title = ready() ? 'Run a demo job through the draft\'s routes. Nothing runs and nothing is saved.' : 'Fix the problem first.'
  test.setAttribute('aria-pressed', String(!!editor.test))
  for (const button of root.querySelectorAll('[data-view]')) button.setAttribute('aria-pressed', String(button.dataset.view === editor.view))
  drawCheck()
  drawTestBar()
}

// What stops the draft from being published, at the top of the panel, with the way to the step it names.
function drawCheck() {
  const host = $('be-check'), state = editor.state || {}
  if (!host) return
  if (editor.error || editor.actionError)
    return setHtml(host, `<div class="be-alert" role="alert">${esc(editor.error || editor.actionError)}</div>`)
  const at = state.problem && problemStep(state.problem), here = editor.selection.kind === 'step' && editor.selection.id === at
  setHtml(host, state.stale
    ? '<div class="be-alert" role="alert"><b>The board\'s files changed after this draft was started.</b><p>Publishing is off so nothing is overwritten. Discard the draft to continue from the files as they are.</p></div>'
    : state.problem ? `<div class="be-alert" role="alert"><b>Not ready to publish</b><p>${esc(state.problem)}</p>${
      at && !here ? `<button type="button" class="btn" data-sel="step:${esc(at)}">Show ${esc(stepName(at))}</button>` : ''}</div>` : '')
}

// The step a loader message is about: it names the step's file or ID.
function problemStep(problem) {
  return editor.model?.steps.find(entry => (entry.file && problem.includes(entry.file)) || problem.includes(`'${entry.step.id}'`)
    || problem.includes(`./steps/${entry.step.id}.yaml`))?.step.id
}

// ---- Views: the board, its routes, its YAML ------------------------------------------------------
function drawView() {
  const canvas = $('be-canvas'), routes = $('be-routes'), yaml = $('be-yaml')
  if (!canvas) return
  const cards = monitorView === 'cards'
  canvas.hidden = cards || editor.view !== 'board'
  routes.hidden = cards || editor.view !== 'routes' || !ready()
  $('be-routes-note').hidden = cards || editor.view !== 'routes' || ready()
  yaml.hidden = cards || editor.view !== 'yaml'
  $('be-cards').hidden = !cards
  if (cards) return drawCardTypes()
  if (editor.view === 'board') drawCanvas()
  if (editor.view === 'routes' && ready()) drawRoutes()
  if (editor.view === 'yaml') drawCode()
}

// The Cards tab shares the selected board and its draft with the board editor.
function drawCardTypes() {
  const host = $('be-cards')
  if (!host) return
  const types = Object.values(editor.model?.cardTypes || {})
  if (!types.some(t => t.id === editor.cardType)) {
    editor.cardType = (types.find(t => t.id === 'story') || types[0])?.id || ''
    editor.cardField = null
  }
  const cards = types.map(type => `<button type="button" class="card be-step t-${esc(type.id)}" data-card-type="${esc(type.id)}"
    aria-pressed="${editor.cardType === type.id}"><span class="c-head"><span class="c-type">${configuredIcon(type.id)}${esc(type.id)}</span></span>
    <span class="c-title">${esc(type.name)}</span><span class="be-field-names">${type.fields.map(f => esc(f.label)).join(' · ')}</span></button>`)
  setHtml(host, cards.join('') || '<p class="lane-empty">This board has no card type definitions.</p>')
}

function cardTypeForm() {
  const type = editor.model.cardTypes?.[editor.cardType]
  if (!type) return ''
  const selected = type.fields.find(f => f.id === editor.cardField)
  if (selected) return cardFieldForm(type, selected)
  const rows = type.fields.map(f => `<button class="be-row-link" type="button" data-card-field="${esc(f.id)}">
    ${configuredIcon(f.icon || 'spec')}<span><b>${esc(f.label)}</b><small>${esc(f.id)} · ${esc(f.type)}</small></span></button>`).join('')
  return `<h2 tabindex="-1">${esc(type.name)} <small>card type</small></h2>
    ${field('Name', type.name, v => { type.name = v })}
    ${field('Aliases', (type.aliases || []).join(', '), v => { type.aliases = v.split(',').map(s => s.trim()).filter(Boolean) },
      {hint: 'Comma-separated shortcuts for this card type. Leave empty to accept only its ID.'})}
    ${field('Starter', type.starter || '', v => { type.starter = v.trim() || null },
      {hint: 'One line New job offers for this type. Put what to fill in inside [brackets]. Leave empty to offer none.'})}
    <h3 class="be-h">Fields</h3><div class="be-list">${rows}</div>
    <div class="be-actions">${act('Add field', () => {
      const id = uniqueId('field', type.fields.map(f => f.id))
      type.fields.push({id, label:'New field', type:'markdown', description:'', icon:null, instructions:null})
      editor.cardField = id
      changed({inspector:true})
    }, {symbol:'plus'})}</div>`
}

function cardFieldForm(type, f) {
  const shell = f.id === 'title', index = type.fields.indexOf(f)
  const selected = f.fillAt || '', writer = f.writer || ''
  const agentsOf = step => step?.agents.filter(m => !m.action) || []
  const agents = agentsOf(findStep(selected)?.step)
  const assign = (step, agent) => {
    f.fillAt = step || null
    f.writer = agent || null
  }
  const eligible = stepsOf(editor.model).filter(s => agentsOf(s).length)
  const choices = [['', 'Unassigned'], ...eligible.map(s => [s.id, s.name || s.id])]
  if (selected && !eligible.some(s => s.id === selected)) choices.push([selected, selected + ' (unavailable)'])
  const assignment = field('Fill this field at step', selected, id => {
    const candidates = agentsOf(findStep(id)?.step)
    assign(id, candidates.length === 1 ? memberId(candidates[0]) : '')
  }, {options: choices, hint: 'The selected agent receives this field’s description and instruction file.'})
    + (selected && agents.length > 1 ? field('Agent to fill this field', writer, id => assign(selected, id),
      {options: [['', 'Choose an agent'], ...agents.map(m => [memberId(m), m.name || memberId(m)])]}) : '')
  const move = by => () => {
    type.fields.splice(index + by, 0, ...type.fields.splice(index, 1))
    changed({inspector:true})
  }
  const remove = async () => {
    if (!await confirmAction({title:'Remove field from this card type?', icon:'trash', action:'Remove field',
      html:`<p>${esc(f.label)} will be removed from the draft of ${esc(type.name)}.</p>`})) return
    type.fields.splice(index, 1)
    editor.cardField = null
    changed({inspector:true})
  }
  const rename = (id, input) => {
    if (f.id === id || idRefused(input, id, id === 'title' || type.fields.some(other => other.id === id))) return
    f.id = editor.cardField = id
  }
  return `<nav class="be-crumbs"><button type="button" data-card-type="${esc(type.id)}">${esc(type.name)}</button></nav>
    <div class="be-title"><h2 tabindex="-1">${esc(f.label || 'Field')} <small>field</small></h2><span class="be-order">
      ${index > 0 ? act('', move(-1), {symbol:'up', title:'Move field up'}) : ''}${index < type.fields.length - 1 ? act('', move(1), {symbol:'down', title:'Move field down'}) : ''}
      ${shell ? '' : act('', remove, {symbol:'trash', title:'Remove field'})}</span></div>
    ${shell ? '<p class="metric-note">The title is shared by the card and the board.</p>' : field('ID', f.id, rename, {commit:true, mono:true})}
    ${shell ? '' : field('Label', f.label, v => { f.label = v })}
    ${shell ? '' : field('Format', f.type, v => { f.type = v }, {options:[['text','Text'],['markdown','Markdown'],['scenarios','Acceptance scenarios']]})}
    ${field('Description for the agent', f.description, v => { f.description = v }, {rows:3})}
    ${field('Instruction file', f.instructions, v => { f.instructions = orNull(v) }, {mono:true, placeholder:'./card-types/scenarios.md'})}
    ${shell ? '' : iconField(f.icon, v => { f.icon = orNull(v) })}
    ${assignment}`
}

// The routes are the guide's flow map of the draft, without the guide around it.
function drawRoutes() {
  const frame = $('be-routes'), version = editor.state?.savedAt || 'files'
  const src = '/guide?' + new URLSearchParams({board: editor.board, draft: '1', embed: '1', v: version}) + '#flow-map'
  if (frame.getAttribute('src') !== src) frame.setAttribute('src', src)
}

// The YAML the draft writes, coloured and editable. What is typed goes to the server, which reads it
// with the engine's parser into the draft; text it cannot read changes nothing, and the panel names the
// line. The file being typed in keeps its text: the server's rendering would move the caret.
function drawCode() {
  const stepFiles = new Set(Object.values(editor.state?.stepFiles || {}))
  const files = (editor.state?.files || []).filter(f => f.path.endsWith('.yaml') || stepFiles.has(f.path))
  if (!files.some(f => f.path === editor.file)) editor.file = (files.find(f => f.kind !== 'unchanged') || files[0])?.path || ''
  const shown = files.find(f => f.path === editor.file), tone = {added: 'good', changed: 'warn', removed: 'stop'}
  setHtml($('be-yaml').querySelector('.files'), files.map(f => `<button type="button" class="file" data-file-view="${esc(f.path)}" aria-current="${f.path === editor.file}">
    <span class="v ${tone[f.kind] || ''}" title="${esc(f.kind)}"></span>${esc(f.path.replace('./', ''))}</button>`).join(''))
  const text = $('be-code-text'), removed = shown?.kind === 'removed'
  $('be-code-note').textContent = !shown ? '' : removed ? `${shown.path.replace('./', '')} is removed when you publish.`
    : `${shown.path.replace('./', '')} · ${shown.kind}. What you type here changes the board as it would in the Board view. Comments are not kept.`
  text.setAttribute('aria-label', 'YAML of ' + (shown?.path.replace('./', '') || 'the board'))
  text.readOnly = removed || !shown
  if (document.activeElement !== text || text.dataset.path !== editor.file) {
    const unsaved = editor.error && editor.pendingCode?.id === editor.board && editor.pendingCode.path === editor.file
    text.value = unsaved ? editor.pendingCode.value : removed ? '' : shown?.text || ''
    text.dataset.path = editor.file
  }
  paintCode()
}

function paintCode() {
  const text = $('be-code-text'), code = $('be-yaml').querySelector('pre code')
  code.parentElement.style.removeProperty('--column-line')
  code.innerHTML = window.Prism?.languages.yaml ? Prism.highlight(text.value + '\n', Prism.languages.yaml, 'yaml') : esc(text.value + '\n')
  syncCodeScroll()
}

function syncCodeScroll() {
  const text = $('be-code-text'), pre = $('be-yaml').querySelector('pre')
  pre.scrollTop = text.scrollTop
  pre.scrollLeft = text.scrollLeft
}

function flushCode() {
  clearTimeout(editor.codeTimer)
  editor.codeTimer = null
  return saveCode(editor.pendingCode)
}

async function saveCode({id, path, value}) {
  editor.actionError = ''
  editor.codeSaving = true
  await editor.saving
  // The model goes along whole, so a form change that waited to be saved is in it too.
  clearTimeout(editor.timer)
  editor.timer = null
  editor.saving = (async () => {
    try {
      const response = await editorPost('text', {id, base: editor.state.base, model: editor.model, path, text: value})
      if (!response.ok) throw Error(await response.text())
      const saved = await response.json()
      if (editor.board !== id) return
      editor.model = saved.model
      editor.state = {...saved, model: undefined, boardId: id, savedEdits: editor.edits}
      if (editor.pendingCode?.value === value && editor.pendingCode.path === path) editor.pendingCode = null
      editor.error = ''
    } catch (error) { editor.error = error.message }
  })()
  showEditorStatus()
  await editor.saving
  editor.saving = null
  editor.codeSaving = false
  if (editor.board !== id) return
  keepTestOnBoard()
  drawInspector()
  drawView()
  showEditorStatus()
}

function drawCanvas() {
  const model = editor.model, canvas = $('be-canvas')
  if (!model || !canvas || editor.view !== 'board') return
  const focus = focusKey(canvas), bad = editor.state?.problem && problemStep(editor.state.problem)
  const testLane = editor.test && testColumn()
  const lanes = model.columns.map((column, index) => {
    const steps = column.steps.map(id => stepCard(id, column, id === bad)).join('')
    const body = (testLane === index ? `<div class="be-test-card">${card({job: testJob(), repo: testRepo(), live: testLive()}, column)}</div>` : '')
      + (column.states.length ? `<div class="lane-empty">Holds the cards that are ${column.states.map(statusName).map(esc).join(', ')}</div>`
        : steps + `<button type="button" class="be-add" data-add-step="${index}">${actionIcon('plus')}<span>Add step</span></button>`)
    const graphic = column.icon && (Object.hasOwn(ICON, column.icon) ? icon(column.icon) : esc(column.icon))
    return `<section class="lane${column.highlight ? ' emphasis' : ''}${column.background || model.color ? ' tinted' : ''}" style="--lc:${esc(column.color || 'currentColor')}${column.background || model.color ? ';--tint:' + esc(column.background || model.color) : ''}" aria-label="${esc(column.name)}">
      <button type="button" class="lane-head" data-sel="column:${index}" draggable="true" title="Edit this column, or drag it to move it">
        ${graphic ? `<span class="ico">${graphic}</span>` : ''}<span class="lane-title">${esc(column.name || 'Unnamed column')}</span>${triggerMark(column.triggers)}<span class="count">${column.states.length ? column.states.length : column.steps.length}</span></button>
      ${column.description ? `<div class="lane-sub">${esc(column.description)}</div>` : ''}
      <div class="lane-body">${body}</div></section>`
  }).join('')
  setHtml(canvas, lanes + `<button type="button" class="lane be-ghost" data-be="add-column">${actionIcon('plus')}<span>Add column</span></button>`)
  markSelection()
  restoreFocus(canvas, focus)
}

// Preview the move in the canvas. Only a drop changes the draft.
function dragAndDrop(canvas) {
  let dragged=null, target=null, lifted=null, lanes=[]
  function finish() {
    lifted?.finish()
    dragged=target=lifted=null
  }
  canvas.addEventListener('dragstart',event=>{
    const part=event.target.closest?.('[data-sel][draggable=true]')
    if(!part || !editor.model) return
    const [kind,id]=part.dataset.sel.split(/:(.*)/s)
    lanes=[...canvas.querySelectorAll('.lane:not(.be-ghost)')]
    dragged={kind,id}
    event.dataTransfer.effectAllowed='move'
    event.dataTransfer.setData('text/plain',part.dataset.sel)
    const column=kind==='column'
    lifted=liftPanel(column ? lanes[Number(id)] : part,event,column ? lanes : [...canvas.querySelectorAll('.be-step,.be-add')])
  })
  canvas.addEventListener('dragover',event=>{
    if(!lifted) return
    if(event.target===lifted.space){event.preventDefault();return}
    const lane=event.target.closest?.('.lane'), at=lanes.indexOf(lane)
    if(dragged.kind==='column' && lane?.classList.contains('be-ghost')) {
      target={index:lanes.length}
      lifted.place(canvas,lane)
    } else if(at<0) {target=null;return}
    else if(dragged.kind==='column') {
      const box=lane.getBoundingClientRect(), after=event.clientX>box.left+box.width/2
      target={index:at+(after?1:0)}
      lifted.place(canvas,after?lane.nextSibling:lane)
    } else {
      if(editor.model.columns[at].states.length){target=null;return}
      const cards=[...lane.querySelectorAll('.be-step:not(.sort-lifted)')]
      const before=cards.find(card=>event.clientY<card.getBoundingClientRect().top+card.offsetHeight/2)
      const steps=editor.model.columns[at].steps
      target={column:at,index:before ? steps.indexOf(before.dataset.sel.slice(5)) : steps.length}
      const add=lane.querySelector('.be-add')
      lifted.place(add.parentNode,before || add)
    }
    event.preventDefault()
  })
  canvas.addEventListener('drop',event=>{
    if(!dragged || !target) return
    event.preventDefault()
    const {kind,id}=dragged, to=target
    finish()
    if(kind==='column') moveColumn(Number(id),to.index)
    else placeStep(id,to.column,to.index)
  })
  canvas.addEventListener('dragend',finish)
}

function placeStep(id, columnIndex, index) {
  const columns = editor.model.columns, from = columns.find(c => c.steps.includes(id)), to = columns[columnIndex]
  if (!from || !to) return
  const old = from.steps.indexOf(id)
  from.steps.splice(old, 1)
  to.steps.splice(from === to && old < index ? index - 1 : index, 0, id)
  editor.selection = {kind: 'step', id}
  changed({inspector: true})
}

function moveColumn(from, to) {
  const columns = editor.model.columns
  if (to === from || to === from + 1) return
  const [column] = columns.splice(from, 1)
  const at = to > from ? to - 1 : to
  columns.splice(at, 0, column)
  editor.selection = {kind: 'column', id: at}
  changed({inspector: true})
}

function markSelection() {
  const canvas = $('be-canvas'), {kind, id} = editor.selection
  const key = kind + ':' + id
  canvas.classList.toggle('be-sel', kind === 'board')
  for (const part of canvas.querySelectorAll('[data-sel]')) {
    const on = part.dataset.sel === key
    part.setAttribute('aria-current', String(on))
    ;(part.classList.contains('lane-head') ? part.closest('.lane') : part).classList.toggle('be-sel', on)
  }
}

// A step drawn as a card: its icon and ID, its name, who works in it and where each outcome leads.
function stepCard(id, column, bad) {
  const step = findStep(id)?.step
  if (!step) return `<div class="card tone-stop">Missing step ${esc(id)}</div>`
  const now = editor.test && !editor.test.pending && editor.test.stage === id
  const members = step.agents.map(member => `<span class="member" title="${esc(memberLabel(member))}">${configuredIcon(memberIcon(member))}</span>`).join('')
  const outputs = step.agents.map(m => m.output).filter(Boolean)
  const inputs = (step.inputs || []).map(k => k.startsWith('result:') ? k.slice(7) : findStep(k)?.step.name || k)
  const summary = (label, names) => names.length
    ? `<span class="be-handoff"><small>${label}</small><span>${esc(names.join(', '))}</span></span>` : ''
  // The badge is neutral: on the board its colour says what kind of card it is.
  const membersRun = step.agents.length > 1 ? (step.execution === 'sequential' ? 'in turn' : 'together') : ''
  const routeLine = route => `<li><b>${esc(route.outcome || '?')}</b> → ${esc(routeLabel(step, route))}${route.delaySeconds ? ' · wait ' + esc(route.delaySeconds) + 's' : ''}${route.approval?.mode === 'trial' ? ' · Trial' : route.approval ? ' · asks you' : ''}${step.disabled && route === skipRoute(step) ? ' · followed while off' : ''}</li>`
  return `<button type="button" class="card be-step${bad ? ' tone-stop' : ''}${now ? ' be-now' : ''}${step.disabled ? ' be-off' : ''}" style="--tc:var(--muted)" data-sel="step:${esc(id)}" draggable="true">
    <span class="c-head"><span class="c-type">${configuredIcon(stepIconOf(step, column))}Step</span><span class="c-id">${esc(id)}</span>
      <span class="c-state">${step.disabled ? 'off' : membersRun}</span></span>
    <span class="c-title">${esc(step.name || id)}</span>
    <span class="c-crew"><small>${!step.agents.length ? '' : actionFor(step) ? esc(actionFor(step).name) : step.agents.length === 1 ? '1 agent' : step.agents.length + ' agents'}</small>${actionFor(step) ? '' : members || '<i>choose work</i>'}</span>
    ${summary('Uses', inputs)}${summary('Returns', outputs)}
    <ul class="be-routes">${step.routes.map(routeLine).join('') || '<li><i>no routes yet</i></li>'}</ul></button>`
}

// The route a card follows through a step that is off: the one the step names, or its only one.
const skipRoute = RouteSimulation.skipRoute

// The step's own icon when it names one, else the icon its members share, else its column's.
const stepIconOf = (step, column) => step.marker?.icon || inheritedStepIcon(step, column).fallback
const inheritedStepIcon = (step, column) => {
  const icons = step.agents.map(memberIcon)
  if (new Set(icons).size === 1) return {fallback: icons[0], source: 'from agents'}
  return column.icon ? {fallback: column.icon, source: 'from column'} : {fallback: 'reviewer', source: 'default'}
}
// A member by its ID and primary skill.
function memberLabel(member) {
  const id = memberId(member)
  return member.skill && member.skill !== id ? `${id} · ${member.skill}` : id
}
const skillDetail = member => (editor.choices?.skillDetails || []).find(s => member.skill ? s.id === member.skill || s.alias === member.skill : member.instructions?.replaceAll('\\', '/') === `./skills/${s.id}/SKILL.md`)
const memberIcon = member => member.icon || (member.action ? 'trigger' : skillDetail(member)?.icon) || 'reviewer'
function destinationName(to, compact = false) {
  if (!to) return 'nowhere yet'
  if (findStep(to)) return compact ? stepName(to) : editor.model.name + ' / ' + stepName(to)
  if (!to.startsWith('workspace/')) return to
  const [, board, step] = to.split('/')
  const target = routeBoard(board)
  const name = target?.workspaceName || board
  if (step) return name + ' / ' + (target?.stepDefinitions?.[step]?.name || step)
  const start = target?.stepDefinitions?.[target.start]?.name || target?.start
  return name + ' / ' + (start ? start + ' (board default)' : 'Board default')
}

function routeBoard(board) {
  const workspace = editor.board.split('/')[0]
  return data.repos.find(source => source.id === workspace + '/' + board)
}

// ---- Test a job: a demo job moved through the draft's routes, drawn as a real card -------------
function startTest() {
  editor.test = {stage: null, pending: null, visits: [], started: Date.now(), automatic: false, routes: RouteSimulation.create()}
  enterStep(RouteSimulation.entry(editor.model))
}

// A test on a step that a change removed starts again.
function keepTestOnBoard() {
  const test = editor.test
  if (test && !findStep(test.pending?.from || test.stage) && !declaredStates().includes(test.stage) && !test.stage.startsWith('workspace/')) startTest()
}

function chooseOutcome(route) {
  const test = editor.test, step = findStep(test.stage).step
  test.visits.at(-1).outcome = route.outcome
  if (route.to === NEXT_STEP) route = {...route, to: routeTarget(step, route)}
  const next = findStep(route.to)?.step
  test.pending = test.routes.decide(editor.board, step, route, next, test.automatic, false, editor.model.maxVisits)
  if (!test.pending) enterStep(route.to)
}

function enterStep(id) {
  const test = editor.test
  test.stage = id
  test.pending = null
  const step = findStep(id)?.step
  const {skip, problem} = test.routes.enter(editor.board, step)
  test.problem = problem
  if (!step || problem) return
  test.visits.push({stepId: id, outcome: null, skipped: !!skip})
  if (skip) chooseOutcome(skip)
}

const testFinished = () => !editor.test.pending && !findStep(editor.test.stage)
const testLive = () => !testFinished() && !editor.test.pending && !editor.test.problem
function testColumn() {
  const test = editor.test, columns = editor.model.columns
  if (!test.pending) return columns.findIndex(c => c.steps.includes(test.stage) || c.states.includes(test.stage))
  const index = columns.findIndex(c => c.name === questionColumnName())
  return index >= 0 ? index : columns.findIndex(c => c.steps.includes(test.pending.from))
}

function testRepo() {
  const model = editor.model
  return {id: 'board-editor-test', name: model.name, columns: model.columns,
    stepDefinitions: Object.fromEntries(stepsOf(model).map(s => [s.id, {name: s.name, disabled: s.disabled, agents: s.agents.map(memberId),
      icons: Object.fromEntries(s.agents.map(m => [memberId(m), memberIcon(m)]))}]))}
}

// The card the engine would record: one run per member and visit, and the outcome each visit ended with.
function testJob() {
  const test = editor.test, at = i => new Date(test.started + i * 60000).toISOString()
  const finished = testFinished(), running = testLive()
  const steps = [], events = []
  test.visits.forEach((visit, i) => {
    const step = findStep(visit.stepId)?.step
    if (!step) return
    const now = running && i === test.visits.length - 1
    if (visit.skipped) events.push({at: at(i), text: `Skipped ${step.name}: the step is off`, stepId: visit.stepId})
    else for (const member of step.agents) steps.push({step: memberId(member), status: now ? 'running' : 'done', started: at(i), ended: now ? null : at(i),
      lastEventAt: at(i), outcome: visit.outcome, recent: ['simulated: nothing runs'], tool: 'test',
      workspaceRun: {visit: i + 1, stepId: visit.stepId, stepName: step.name, icon: memberIcon(member)}})
    if (visit.outcome) events.push({at: at(i), text: `${step.name}: ${visit.outcome}`, stepId: visit.stepId, outcome: visit.outcome})
  })
  const here = findStep(test.pending?.from || test.stage)?.step
  return {id: '000-test-card', title: 'Test job', type: 'task', stage: test.pending ? 'needs-human' : test.stage, created: at(0), updated: at(test.visits.length),
    ended: finished ? at(test.visits.length) : null, decision: null, steps, events, reviews: {}, history: [], running: {}, note: test.pending?.question || null, actions: [],
    workflow: {workspace: 'test', visit: test.visits.length, stepName: here?.name, pausedAt: test.pending?.from,
      activities: Object.fromEntries((here?.agents || []).map(m => [memberId(m), 'pending'])), icons: {}}}
}

function drawTestBar() {
  const bar = $('be-test')
  if (!bar) return
  bar.hidden = !editor.test || !editor.model
  if (bar.hidden) return setHtml(bar, '')
  const test = editor.test, step = findStep(test.stage)?.step
  const choice = (label, title = '', tone = '') => `<button type="button" class="btn ${tone}" data-test-act="${esc(label)}"${title ? ` title="${esc(title)}"` : ''}>${esc(label)}</button>`
  let html = '<b>Test job</b> '
  if (test.pending) html += `<span>waits for you in <b>${esc(editor.model.columns[testColumn()]?.name || stepName(test.pending.from))}</b>: ${esc(test.pending.question)}</span><label class="sr" for="be-answer">Demo answer</label><input id="be-answer" placeholder="A demo answer">
    ${choice('Send answer', 'Continue to ' + destinationName(test.pending.to), 'primary')}${test.pending.rework ? choice('Request changes', 'Back to ' + destinationName(test.pending.rework)) : ''}`
  else if (test.problem) html += `<span>${esc(test.problem)}</span>`
  else if (step) html += `<span>in <b>${esc(step.name)}</b>: choose the outcome its agents return</span>
    ${step.routes.map(route => choice(route.outcome, route.when || '', 'primary')).join('')}
    ${step.agents.some(a => !a.action) ? choice(questionChoice(step), 'Pause for an answer, then resume this step.') : ''}`
  else html += `<span>${test.stage.startsWith('workspace/') ? 'Handed over to ' + esc(destinationName(test.stage)) : 'Finished in <b>' + esc(test.stage) + '</b>'}.</span>`
  const auto = stepsOf(editor.model).some(s => s.routes.some(r => r.approval?.mode === 'unless-auto'))
  html += `<span class="be-test-end">${auto ? `<label class="be-check"><input type="checkbox" data-test-auto ${test.automatic ? 'checked' : ''}> Run as with --auto</label>` : ''}
    ${choice('Restart', '', '')}${choice('End test', '', '')}</span>`
  setHtml(bar, html)
}

function onTestAction(label) {
  const test = editor.test, step = findStep(test.stage)?.step
  if (label === 'End test') editor.test = null
  else if (label === 'Restart') startTest()
  else if (label === 'Send answer' || label === 'Request changes') {
    const answer = $('be-answer')
    if (!answer.value.trim()) { answer.setCustomValidity('Write a demo answer first.'); answer.reportValidity(); return }
    enterStep(label === 'Send answer' ? test.pending.to : test.pending.rework)
  } else if (step && label === questionChoice(step)) {
    chooseOutcome({outcome: label === 'ASK' ? 'ASK' : '@ask', to: test.stage, approval: {mode:'always'}})
  }
  else if (step) chooseOutcome(step.routes.find(r => r.outcome === label))
  if (editor.view !== 'board') editor.view = 'board'
  drawView()
  showEditorStatus()
  showTestCard()
  $('be-test').querySelector('#be-answer, .btn.primary')?.focus()
}

const showTestCard = () => $('be-canvas').querySelector('.be-test-card')?.scrollIntoView({block: 'nearest', inline: 'nearest'})

// ---- The panel: a form for what is selected ------------------------------------------------------
// field() and act() return markup and remember what the input or button does.
// A colour as the browser's colour picker takes it: six hex digits. A theme colour is read from the page.
function hexOf(value) {
  const text = /^var\(/.test(value || '') ? getComputedStyle(document.documentElement).getPropertyValue(value.slice(4, -1)).trim() : value || ''
  return /^#[0-9a-f]{6}$/i.test(text) ? text : /^#[0-9a-f]{3}$/i.test(text) ? '#' + [...text.slice(1)].map(c => c + c).join('') : '#808080'
}
function optionMarkup(options, value) {
  return options.map(item => Array.isArray(item)
    ? `<option value="${esc(item[0])}"${item[2] ? ' data-custom' : ''} ${item[0] === value ? 'selected' : ''}>${esc(item[1])}</option>`
    : `<optgroup label="${esc(item.group)}">${optionMarkup(item.options, value)}</optgroup>`).join('')
}
function colorOptions(current) {
  const theme = [...THEME_COLORS]
  const options = [['', 'Inherit'], {group: 'Dashboard colours', options: theme}]
  if (current && !theme.some(([key]) => key === current)) {
    if (Object.hasOwn(EXTRA_THEME_COLORS, current)) theme.push([current, EXTRA_THEME_COLORS[current]])
    else options.push([current, /^#[0-9a-f]{3,6}$/i.test(current) ? `Custom (${current})` : current, true])
  }
  return options
}
function field(label, value, set, {type = 'text', hint = '', options = null, list = '', mono = false, rows = 0, placeholder = '', commit = false, color = false, inherited} = {}) {
  const n = formFields.push(set) - 1, id = 'be-f' + n
  const attrs = `id="${id}" data-f="${n}"${commit ? ' data-commit' : ''}${placeholder ? ` placeholder="${esc(placeholder)}"` : ''}${hint ? ` aria-describedby="${id}-hint"` : ''}`
  const control = type === 'checkbox' ? `<input type="checkbox" ${attrs} ${value ? 'checked' : ''}>`
    : options ? `<select ${attrs}>${optionMarkup(options, value)}</select>`
    : rows ? `<textarea ${attrs} rows="${rows}" class="${mono ? 'mono' : ''}" spellcheck="${!mono}">${esc(value ?? '')}</textarea>`
    : `<input type="${type}" ${attrs} value="${esc(value ?? '')}"${list ? ` list="${list}"` : ''} class="${mono ? 'mono' : ''}">`
  if (color) {
    const reset = inherited === undefined ? '' : act('Inherit', () => { set(''); changed({inspector: true}) }, {title: 'Inherit the board’s colour'})
    const picker = `<input type="color" data-f="${n}"${reset ? ` data-inherited="${esc(inherited)}"` : ''} class="${value ? '' : 'unset'}" value="${hexOf(value || inherited)}" aria-label="Pick ${esc(label.toLowerCase())}" title="Pick a custom colour">`
    return `<div class="be-field"><span><label for="${id}">${esc(label)}</label></span><span class="be-swatch">${picker}${control}${reset}</span><small id="${id}-hint">${esc(hint)}</small></div>`
  }
  return type === 'checkbox'
    ? `<label class="be-check">${control} ${esc(label)}${hint ? `<small id="${id}-hint">${esc(hint)}</small>` : ''}</label>`
    : `<label class="be-field" for="${id}"><span>${esc(label)}</span>${control}${hint ? `<small id="${id}-hint">${esc(hint)}</small>` : ''}</label>`
}
function act(label, run, {symbol = '', tone = '', title = ''} = {}) {
  const n = formActions.push(run) - 1
  return `<button type="button" class="btn ${tone}" data-a="${n}"${title ? ` title="${esc(title)}" aria-label="${esc(title)}"` : ''}>${symbol ? actionIcon(symbol) : ''}${label ? `<span>${esc(label)}</span>` : ''}</button>`
}
function iconField(value, set, {fallback = '', source = '', hint = ''} = {}) {
  const current = value || ''
  const caption = name => name || (fallback ? `${fallback} (${source})` : 'None')
  const preview = name => `<span aria-hidden="true">${configuredIcon(name || fallback) || '—'}</span><span>${esc(caption(name))}</span>`
  const n = formActions.push(() => {
    const opener = $('be-icon-' + n)
    const names = Object.keys(ICON).sort()
    if (current && !Object.hasOwn(ICON, current)) names.unshift(current)
    const dialog = document.createElement('dialog')
    dialog.className = 'skill-editor be-icons'
    dialog.setAttribute('aria-labelledby', 'be-icon-title')
    dialog.innerHTML = `<div class="help-heading"><h2 id="be-icon-title">Choose an icon</h2>
      <button type="button" class="icon-btn" aria-label="Cancel">${actionIcon('close')}</button></div>
      <input type="search" aria-label="Search icons" placeholder="Search icons" autocomplete="off">
      <div class="be-icon-grid">${['', ...names].map(name =>
        `<button type="button" data-icon-value="${esc(name)}" aria-pressed="${current === name}"${current === name ? ' autofocus' : ''}>${preview(name)}</button>`).join('')}</div>
      <p class="metric-note" role="status" hidden>No matching icons.</p>`
    const search = dialog.querySelector('input')
    const grid = dialog.querySelector('.be-icon-grid')
    const visible = () => [...grid.querySelectorAll('button:not([hidden])')]
    search.oninput = () => {
      const term = search.value.trim().toLowerCase().replaceAll(' ', '_')
      for (const button of grid.children)
        button.hidden = !caption(button.dataset.iconValue).toLowerCase().replaceAll(' ', '_').includes(term)
      dialog.querySelector('[role=status]').hidden = visible().length > 0
      grid.scrollTop = 0
    }
    dialog.onkeydown = event => {
      const buttons = visible()
      if (!buttons.length) return
      const index = buttons.indexOf(event.target)
      if (event.target === search) {
        if (event.key === 'Enter') { event.preventDefault(); buttons[0].click() }
        if (event.key === 'ArrowDown') { event.preventDefault(); buttons[0].focus() }
      } else if (index >= 0) {
        const columns = getComputedStyle(grid).gridTemplateColumns.split(' ').length
        const next = {ArrowLeft:index-1, ArrowRight:index+1, ArrowUp:index-columns, ArrowDown:index+columns, Home:0, End:buttons.length-1}
        if (!Object.hasOwn(next, event.key)) return
        event.preventDefault()
        if (event.key === 'ArrowUp' && index < columns) search.focus()
        else buttons[next[event.key]]?.focus()
      }
    }
    dialog.onclick = event => {
      const button = event.target.closest('button')
      if (!button) return
      const name = button.dataset.iconValue
      dialog.close()
      if (opener.isConnected && name !== undefined && name !== current) {
        opener.focus({preventScroll:true})
        set(name)
        changed({inspector:true})
      }
    }
    dialog.onclose = () => dialog.remove()
    document.body.append(dialog)
    dialog.showModal()
  }) - 1
  return `<div class="be-field"><span id="be-icon-label-${n}">Icon</span>
    <button type="button" id="be-icon-${n}" class="be-icon-choice" data-a="${n}" aria-haspopup="dialog"
      aria-labelledby="be-icon-label-${n} be-icon-${n}">${preview(current)}${actionIcon('down')}</button>
    ${hint ? `<small>${esc(hint)}</small>` : ''}</div>`
}

// What had the focus, so a redraw can give it back: a field or button by its number, else the heading.
function focusKey(host) {
  const active = host.contains(document.activeElement) ? document.activeElement : null
  return !active ? null : active.id ? '#' + active.id : active.dataset.a !== undefined ? `[data-a="${active.dataset.a}"]`
    : active.dataset.sel ? `[data-sel="${CSS.escape(active.dataset.sel)}"]` : active.dataset.be ? `[data-be="${active.dataset.be}"]`
    : active.dataset.addStep !== undefined ? `[data-add-step="${active.dataset.addStep}"]` : 'h2'
}
const restoreFocus = (host, key) => key && (host.querySelector(key) || host.querySelector('h2'))?.focus({preventScroll: true})

function drawInspector() {
  const host = $('be-form'), aside = $('be-inspector')
  if (!host || !editor.model) return
  const focus = focusKey(host), shown = JSON.stringify(editor.selection), top = aside.dataset.shown === shown ? aside.scrollTop : 0
  formFields = []; formActions = []
  if (monitorView === 'cards') {
    host.innerHTML = cardTypeForm()
    const selected = editor.cardType + ':' + editor.cardField
    if (aside.dataset.shown !== selected) aside.scrollTop = 0
    aside.dataset.shown = selected
    restoreFocus(host, focus)
    return
  }
  const {kind, id} = editor.selection
  const step = kind === 'step' && findStep(id)?.step, column = kind === 'column' && editor.model.columns[id]
  const expanded = aside.dataset.shown === shown && host.querySelector('.be-agent-options[open]')
  const editingAgent = StepAgents.editing(step)
  const html = editingAgent ? StepAgents.form(step) : column ? columnForm(id) : step ? stepForm(step) : boardForm()
  const crumbs = [`<button type="button" data-sel="board">${esc(editor.model.name)}</button>`]
  if (step) crumbs.push(`<span>${esc(editor.model.columns.find(c => c.steps.includes(step.id))?.name || '')}</span>`)
  host.innerHTML = (kind === 'board' || editingAgent ? '' : `<nav class="be-crumbs" aria-label="Where you are">${crumbs.join('<i>›</i>')}</nav>`)
    + html.replace('<h2>', '<h2 tabindex="-1">')
  if (expanded) host.querySelector('.be-agent-options')?.setAttribute('open', '')
  const heading = host.querySelector('.be-title')
  if (heading) {
    const sticky = document.createElement('div')
    sticky.className = 'be-selection'
    const crumbs = host.querySelector('.be-crumbs')
    host.prepend(sticky)
    if (crumbs) sticky.append(crumbs)
    sticky.append(heading)
  }
  if (column) FactoryTriggers.mount(host.querySelector('[data-external]'),column,editor.requestedTrigger)
  editor.requestedTrigger = ''
  aside.dataset.shown = shown
  aside.scrollTop = top
  StepAgents.bind(host, step)
  restoreFocus(host, focus)
}

function boardForm() {
  const model = editor.model
  return `<div class="be-title"><h2>${esc(model.name)} <small>board</small></h2>
    <button type="button" class="btn danger" data-be="delete">${buttonLabel('trash','Delete board')}</button></div>
    <p class="metric-note">ID <code>${esc(model.id)}</code></p>
    ${field('Name', model.name, v => { model.name = v })}
    ${field('Colour', model.color, v => { model.color = orNull(v) }, {color: true, placeholder: 'none', hint: 'Tints every column of the board. A column with a background of its own keeps that.'})}
    ${taskField(model, 'Board instructions', 'board-instructions', INTENT_HINT)}
    ${field('Enable cost limit', model.maxCostUsd != null, on => { model.maxCostUsd = on ? 0 : null }, {type: 'checkbox', hint: 'Pause before the next step if spending reaches the limit or a cost is unknown.'})}
    ${model.maxCostUsd == null ? '' : field('Cost limit (USD)', model.maxCostUsd || '', v => { model.maxCostUsd = Number(v) }, {type: 'number', placeholder: 'Enter a positive amount'})}
    ${field('Additional successful states', (model.successfulStates || []).join(', '), v => {
      model.successfulStates = v.split(',').map(s=>s.trim()).filter(Boolean)
    }, {hint:'Comma-separated IDs. Assign each to a state column, then route to it. Remove the ID and its column entry to stop using it.'})}
    ${field('Sync personal checkout', model.syncCheckoutOn || '', v => { model.syncCheckoutOn = orNull(v) },
      {options:[['','Use repository setting'],['none','Never'],...declaredStates().filter(s=>!['needs-human','rejected','stopped','failed','none'].includes(s)).map(s=>[s,'On '+s])]})}
    <h3 class="be-h">How a change reaches jobs</h3>
    <ul class="be-notes"><li>Select a column or a step on the board to edit it. Every change is kept as a draft and checked by the rules the engine uses.</li>
      <li>Click the space between columns for board settings. <b>YAML</b> opens the selected board, column or step.</li>
      <li><b>Test a job</b> runs a demo job through the draft. <b>Routes</b> shows the draft as a flow map.</li>
      <li><b>Publish</b> writes the YAML in your checkout: commit it like any other change. A job that already started keeps the version it started with.</li>
      <li>Every field is described in the <a href="/guide#handbook" target="_blank" rel="noopener">handbook ${actionIcon('external')}</a>.</li></ul>`
}

const INTENT_HINT = 'Every agent reads this file. Describe the board’s purpose, what counts as done and when to ask someone for a decision.'
const INTENT_PLACEHOLDER = 'This board handles … for …\nIn scope: …\nOut of scope: …\nDone means: …'

function questionColumnName() {
  const model = editor.model
  return model.columns.find(c => c.states.includes('needs-human'))?.name || model.questionColumn || 'Needs you'
}

const statusNames = new Map([['needs-human', 'Waiting for you'], ['failed', 'Failed'], ['stopped', 'Stopped'],
  ['rejected', 'Rejected'], ['merged', 'Merged'], ['done', 'Done']])
const statusName = id => statusNames.get(id) || id

const questionChoice = step => step.routes.some(r => r.outcome.toUpperCase() === 'ASK') ? 'Ask owner' : 'ASK'

async function openSelectionYaml() {
  const {board, selection, view} = editor
  if (!editor.model) return
  if (editor.saving) await editor.saving
  if (editor.board !== board) return
  if (editor.edits !== (editor.state?.savedEdits ?? 0)) {
    clearTimeout(editor.timer)
    await saveDraft()
  }
  if (editor.board !== board || editor.selection !== selection || editor.view !== view || editor.error || !$('be-yaml')) return
  const {kind, id} = selection
  const path = kind === 'column' ? editor.model.columns[id]?.file
    : kind === 'step' ? editor.state.stepFiles[id] || findStep(id)?.file : null
  // Inline columns live in the board manifest. Manual file choices survive subsequent redraws.
  editor.file = path || './board.yaml'
  editor.view = 'yaml'
  drawView()
  showEditorStatus()
  const text = $('be-code-text')
  const line = kind === 'column' && !path && editor.state.columnLines[id]
  if (line) $('be-yaml').querySelector('pre').style.setProperty('--column-line', line)
  text.scrollTop = line ? (line - 1) * parseFloat(getComputedStyle(text).lineHeight) : 0
  text.scrollLeft = 0
  syncCodeScroll()
  $('be-yaml').querySelector('[aria-current=true]')?.scrollIntoView({block: 'nearest', inline: 'nearest'})
}

function columnForm(index) {
  const columns = editor.model.columns, column = columns[index]
  const states = stateList([...new Set([...editor.choices.states,...(editor.model.successfulStates||[])])], column.states, list => setStates(column, list))
  const move = by => () => { columns.splice(index + by, 0, ...columns.splice(index, 1)); editor.selection = {kind: 'column', id: index + by}; changed({inspector: true}) }
  return `<div class="be-title"><h2>${esc(column.name || 'Column')} <small>column</small></h2><span class="be-order">${index > 0 ? act('', move(-1), {symbol: 'left', title: 'Move column left'}) : ''}${index < columns.length - 1 ? act('', move(1), {symbol: 'right', title: 'Move column right'}) : ''}${act('', () => deleteColumn(index), {symbol: 'trash', tone: 'danger', title: 'Delete column'})}</span></div>
    ${column.file ? act(column.file.slice(2), openSelectionYaml, {title: 'Edit this column’s YAML'}) : ''}
    ${field('Name', column.name, v => { for (const owner of [editor.model, ...stepsOf(editor.model)]) {
      if (column.name && owner.questionColumn === column.name) owner.questionColumn = v || null
    } column.name = v })}
    ${field('Description', column.description, v => { column.description = orNull(v) }, {hint: 'Under the column name on the board.'})}
    ${!column.states.length ? triggerFields(column) : ''}
    ${!column.states.length ? taskField(column, 'Column instructions', column.name, 'Read by every agent in every step in this column.') : ''}
    ${column.steps.length ? `<p class="metric-note">Holds ${column.steps.length} ${column.steps.length === 1 ? 'step' : 'steps'}: select one on the board to edit it.</p>`
      : `${states}
        <p class="metric-note">${column.states.includes('needs-human') ? 'Waiting for you includes questions and approvals from every step.' : 'Choose which cards appear here. Leave this list empty to add steps.'}</p>`}
    <details class="be-agent-options be-appearance"><summary>Appearance</summary>
      <div class="be-row">${iconField(column.icon, v => { column.icon = orNull(v) })}
        ${field('Icon colour', column.color || '', v => { column.color = orNull(v) }, {options: colorOptions(column.color), color: true, hint: 'Click the swatch for a custom colour.'})}</div>
      ${field('Background', column.background, v => { column.background = orNull(v) }, {color: true, inherited: editor.model.color ?? '', placeholder: 'inherit', hint: 'Inherit uses the board’s colour and follows any changes to it.'})}
      ${field('Text when empty', column.emptyText, v => { column.emptyText = orNull(v) })}
      ${column.states.includes('needs-human') ? field('Frame the cards while one waits for you', column.highlight, v => { column.highlight = v }, {type: 'checkbox', hint: 'Every card here gets a frame in the column’s colour, and the heading stands out, as Needs you does on the board.'}) : ''}
      ${!column.states.length ? field('Leave these steps out of the path', column.compact, v => { column.compact = v }, {type: 'checkbox', hint: 'Cards in this column show no row of step marks, and the rows on other cards skip these steps.'}) : ''}
    </details>`
}

// Older inline rules stay on their column. Built-in and workspace sources share the checklist.
function triggerFields(column) {
  column.triggers ||= []
  const legacy = column.triggers.filter(t => t.source !== 'trigger' && !Object.hasOwn(TRIGGER_SOURCES,t.source))
  const rows = legacy.map(trigger => {
    const remove = async () => {
      if (!await confirmAction({title:'Remove this rule?',icon:'trash',action:'Remove trigger',
        html:'<p>Remove the inline rule from this draft. The connection and external items stay unchanged.</p>'})) return
      column.triggers = column.triggers.filter(t => t !== trigger)
      changed({inspector:true})
    }
    const editable = trigger.settings && ['jira','azure-devops'].includes(trigger.source)
    return `<div class="be-card"><div class="be-card-head"><b>${esc(triggerCaption(trigger))}</b>
      <span class="be-order">${act('',remove,{symbol:'trash',tone:'danger',title:'Remove trigger'})}</span></div>
      <pre class="cx-settings">${esc(trigger.settings || 'Reserved source')}</pre>
      ${editable ? act('Edit rule', () => FactoryConnections.configure(column,trigger)) : '<small>Does not start jobs yet.</small>'}</div>`
  }).join('')
  return `<section data-external>
    <h3 class="be-h">Triggers <small>where new jobs come in</small> ${handbookHelp('triggerOverview')}</h3>
    <div data-sources></div>
    ${rows}
    <p role="alert" class="ag-error"></p>
    <div class="be-actions"><button type="button" class="btn" data-new-trigger disabled>${buttonLabel('plus','Create new trigger')}</button></div>
    <p class="metric-note">Uncheck to remove a link. Publish the draft to apply changes.</p>
  </section>`
}

async function deleteColumn(index) {
  const column = editor.model.columns[index], name = column.name || 'Column'
  if (refuseLostStates(column, column.states, name) || refuseReferenced(name, referencesTo(column.steps, column))) return
  const held = column.steps.map(id => esc(stepName(id))).join(', ')
  if (!await confirmAction({title: 'Delete column?', icon: 'trash', action: 'Delete column',
    html: `<p><b>${esc(name)}</b> is removed from the draft${held ? `, with its steps: ${held}` : ''}. The board changes when you publish.</p>`})) return
  editor.model.steps = editor.model.steps.filter(entry => !column.steps.includes(entry.step.id))
  editor.model.columns.splice(editor.model.columns.indexOf(column), 1)
  keepLegacyStart(editor.model)
  editor.selection = {kind: 'board'}
  changed({inspector: true})
}

// ---- What still points here --------------------------------------------------------------------
// The states the engine puts a job in by itself, and when. The server checks the same list when a board is published.
const ENGINE_STATES = {'needs-human': 'wait for you', failed: 'fail', stopped: 'stop', rejected: 'are cancelled'}
const listed = (items, word) => items.length < 2 ? items.join('') : items.slice(0, -1).join(', ') + ' ' + word + ' ' + items.at(-1)

// Everything that needs these steps, the column's states or the column itself, grouped by where the owner changes it.
function referencesTo(steps, column = null, states = column?.states || []) {
  const model = editor.model, found = new Map()
  const add = (pick, name, detail) => {
    if (!found.has(pick)) found.set(pick, {pick, name, details: []})
    found.get(pick).details.push(detail)
  }
  const lost = states.filter(state => !model.columns.some(other => other !== column && other.states.includes(state)))
  const gone = [...steps, ...lost]
  const questions = column && states === column.states && !model.columns.some(other => other !== column && other.name === column.name) ? column.name : null
  for (const owner of [model, ...stepsOf(model).filter(step => !steps.includes(step.id))]) {
    const place = owner === model ? ['board', 'Board settings'] : ['step:' + owner.id, owner.name || owner.id]
    for (const route of owner.routes || []) {
      if (gone.includes(route.to)) add(...place, route.outcome + ' → ' + stepName(route.to))
      if (gone.includes(route.approval?.onRework)) add(...place, route.outcome + ', request changes → ' + stepName(route.approval.onRework))
    }
    if (steps.includes(owner.resumeAfterQuestion)) add(...place, 'After an answer → ' + stepName(owner.resumeAfterQuestion))
    if (questions && owner.questionColumn === questions) add(...place, 'Questions wait in ' + questions)
    for (const key of owner.inputs || []) {
      const source = stepsOf(model).find(step => step.id === key || step.agents.some(m => m.output && resultKey(m.output) === key))
      if (source && steps.includes(source.id)) add(...place, 'Uses the result from ' + stepName(source.id))
    }
  }
  for (const type of Object.values(model.cardTypes || {})) for (const f of type.fields)
    if (steps.includes(f.fillAt)) add('card:' + type.id, type.name + ' card', f.label + ' is filled in at ' + stepName(f.fillAt))
  for (const from of editor.choices.incoming || [])
    if (steps.includes(from.target)) add('other:' + from.board + '/' + from.step, from.boardName + ' / ' + from.stepName, from.outcome + ' → ' + stepName(from.target))
  return [...found.values()]
}

// True when the deletion is refused. The dialog names what to change and leads there.
function refuseReferenced(name, references) {
  if (!references.length) return false
  const routes = references.every(r => /^(step|other):/.test(r.pick) && r.details.every(d => d.includes(' → ')))
  const kind = {board: 'Open settings', card: 'Open card', step: 'Open step', other: 'Open step'}
  confirmAction({title: name + ' cannot be deleted yet',
    html: `<p>${routes ? 'These steps send jobs to it. Point them somewhere else first.' : 'It is still used here. Change that first.'}</p>
      <ul class="confirm-list">${references.map(r => `<li><div><b>${esc(r.name)}</b>${r.details.map(d => `<small>${esc(d)}</small>`).join('')}</div>
        <button type="button" class="btn" data-pick="${esc(r.pick)}">${buttonLabel('right', kind[r.pick.split(':')[0]])}</button></li>`).join('')}</ul>`})
    .then(pick => { if (pick) openReference(pick) })
  return true
}

function openReference(pick) {
  const [kind, id] = pick.split(/:(.*)/s)
  if (kind === 'card') { editor.cardType = id; editor.cardField = null; location.hash = 'view-cards'; return }
  if (kind !== 'other') return selectPart(pick)
  const [board, step] = id.split('/')
  editor.requestedStep = step
  return switchEditorBoard(editor.board.split('/')[0] + '/' + board)
}

function refuseLostStates(column, states, name) {
  const lost = Object.keys(ENGINE_STATES).filter(state => states.includes(state) && !(state === 'needs-human' && editor.model.questionColumn) &&
    !editor.model.columns.some(other => other !== column && other.states.includes(state)))
  if (!lost.length) return false
  const codes = listed(lost.map(state => esc(statusName(state))), 'and'), whole = states === column.states
  confirmAction({title: name + ' cannot be ' + (whole ? 'deleted' : 'removed'),
    html: `<p>Jobs come here when they ${listed(lost.map(state => ENGINE_STATES[state]), 'or')}. Every board needs a place for them.</p>
      <p>${whole ? `You can rename or move the column. To delete it, first give ${codes} to another column.` : 'Add it to another column first.'}</p>`})
  return true
}

function setStates(column, list) {
  const lost = column.states.filter(state => !list.includes(state)), name = listed(lost.map(statusName), 'and')
  if (refuseLostStates(column, lost, name) || refuseReferenced(name, referencesTo([], column, lost))) return
  column.states = list
}

const actionFor = step => step.agents[0]?.action && editor.choices?.actions?.find(a => a.id === step.agents[0].action)

const canChooseWork = step => !step.agents.length && step.routes.length === 1 &&
  step.routes[0].outcome === 'completed' && !step.skills?.length && !step.harness && !step.instructions && !step.models.length && !step.effort

function workChoice(step) {
  const action = actionFor(step)
  if (action) return `<h3 class="be-h">Runner action</h3><div class="be-card-head be-result"><b>${esc(action.name)}</b>${act('Remove action', async () => {
    if (!await confirmAction({title: 'Remove action?', icon: 'trash', action: 'Remove action',
      html: action.outcomes ? '<p>Remove the action and its outcome routes? Inputs stay linked. The step returns to one route with the success destination. Check it before publishing.</p>' : '<p>The step keeps its inputs and route and returns to the job folder. Choose new work before publishing.</p>'})) return
    if (action.outcomes) {
      const first = step.routes.find(r => r.outcome === action.outcomes[0].id)
      step.routes = [{...first, outcome:'completed', when:null}]
      step.whenDisabled = null
    }
    step.agents = []
    step.exclusiveTarget = false
    step.repository = 'none'
    step.publication = null
    changed({inspector: true})
  }, {symbol: 'trash', tone: 'danger'})}</div><p class="metric-note">${esc(action.description)}</p>`
  if (step.agents.length) return ''
  if (!canChooseWork(step))
    return '<p class="metric-note">Runner actions need one completed route and no agent instructions or models.</p>'
  function choice(name, description, icon, select) {
    const n = formActions.push(select) - 1
    return `<button type="button" class="be-work-pick" data-a="${n}" aria-label="${esc(name)}">
      ${configuredIcon(icon)}<span><b>${esc(name)}</b><small>${esc(description)}</small></span>${actionIcon('right')}</button>`
  }
  const agent = choice('Agent', 'Write a task or choose a skill. The agent can make decisions.', 'bot', () => {
    const path = uniqueTaskFile(step.id)
    editor.model.texts[path] = ''
    step.agents.push({id: 'worker', instructions: path, skills: [], models: []})
    changed({inspector: true})
  })
  const actions = editor.choices.actions.map(a => choice(a.name, a.summary, 'trigger', () => {
    const names = stepsOf(editor.model).flatMap(s => s.agents.map(m => m.output))
    const output = uniqueId(a.defaultOutput, names)
    step.agents = [{id: 'result', action: a.id, output, format: a.format, skills: [], models: [], instructions: ''}]
    if (a.outcomes) {
      const route = step.routes[0]
      step.routes = a.outcomes.map(o => ({...route, outcome:o.id, when:o.description,
        ...(o.repeatSeconds ? {to:step.id, delaySeconds:o.repeatSeconds, approval:null, measurement:null} : {}),
        ...(o.ask ? {approval:{mode:'always', onRework:step.id}, measurement:null} : {})}))
      step.whenDisabled = null
    }
    step.repository = a.repository
    step.publication = a.publication
    step.exclusiveTarget = !!a.exclusiveTarget
    step.retainBranch = true
    changed({inspector: true})
  })).join('')
  return `<h3 class="be-h">What should this step do?</h3><div class="be-work-list">${agent}${actions}</div>
    <p class="metric-note">For a human decision, choose “Require my approval before continuing” on the route that needs approval.</p>`
}

const resultKey = name => 'result:' + name

function resultField(member, action) {
  function rename(value) {
    const old = member.output, next = orNull(value.trim())
    if (old && next && old !== next) {
      for (const step of stepsOf(editor.model))
        step.inputs = (step.inputs || []).map(k => k === resultKey(old) ? resultKey(next) : k)
    }
    member.output = next
    if (!next) member.format = null
    if (next && action) member.format = action.format
  }
  const format = member.output && !action ? field('Result format', member.format || 'text',
    v => { member.format = v }, {options: [['text','Report'], ['object','JSON object']]}) : ''
  return `<div class="be-row">${field('Result name', member.output || '', rename, {commit: true,
    placeholder: 'Optional', hint: 'Use this name in later steps.'})}${format}</div>`
}

function resultInputs(step, action) {
  const inputs = step.inputs || []
  const sources = stepsOf(editor.model).filter(s => s !== step)
  const choices = sources.flatMap(source => {
    const named = source.agents.filter(m => m.output).map(m => ({
      key: resultKey(m.output), name: m.output, source, label: m.output + ' · ' + source.name
    }))
    return [...named, {key: source.id, name: source.name || source.id, source,
      label: 'All reports · ' + source.name + ' (' + source.id + ')'}]
  })
  const free = choices.filter(c => (!action?.inputActions || (!inputs.length && c.key !== c.source.id &&
    action.inputActions.includes(actionFor(c.source)?.id))) && !c.source.disabled && !inputs.includes(c.key) &&
    !inputs.includes(c.source.id) && (c.key !== c.source.id || !c.source.agents.some(m => m.output && inputs.includes(resultKey(m.output)))))
  if (!inputs.length && !free.length && !action?.requiresInputs) return ''
  const selected = inputs.map((key, i) => {
    const item = choices.find(c => c.key === key)
    const name = item?.name || key
    const remove = async () => {
      if (!await confirmAction({title: 'Remove this input?', icon: 'trash', action: 'Remove input',
        html: `<p>This step will no longer require <b>${esc(name)}</b>. Saved reports stay on the card.</p>`})) return
      inputs.splice(i, 1)
      changed({inspector: true})
    }
    return `<div class="be-card-head be-result"><b>${esc(name)}</b><span class="metric-note">${!item || item.source.disabled ? 'Unavailable' : esc(item.source.id === key ? 'All reports' : item.source.name)}</span>
      ${act('Remove', remove, {symbol: 'trash', tone: 'danger', title: 'Remove input ' + name})}</div>`
  }).join('')
  const hint = inputs.length ? 'Uses the latest results. A missing result stops this step.'
    : action?.inputActions ? 'Select one named result from a compatible action. Run that action first.'
    : action?.requiresInputs ? 'Select at least one result. Run its step first.'
    : action ? 'Optional. Require a saved result before running this action.'
    : 'Optional. Selected results replace the usual summary and recent reports.'
  const picker = free.length ? field('Use result from', '', key => { if (key) step.inputs = [...inputs, key] },
    {options: [['', 'Choose a result'], ...free.map(c => [c.key, c.label])], hint})
    : `<p class="metric-note">${esc(hint)}</p>`
  return '<h3 class="be-h">Inputs</h3>' + selected + picker + connection(step, choices)
}

// Binding a result alone never reroutes a card. Offer a shortcut only for a simple end of a path.
function connection(step, choices) {
  const sources = [...new Set(choices.filter(c => step.inputs?.includes(c.key)).map(c => c.source))]
  if (sources.length !== 1 || sources[0].disabled) return ''
  const from = sources[0], route = from.routes[0]
  if (from.routes.some(r => routeTarget(from, r) === step.id)) {
    const canEnd = from.routes.length === 1 && route.outcome === 'completed' && !route.approval &&
      !route.measurement && !route.delaySeconds && declaredStates().includes('done')
    const disconnect = async () => {
      if (!await confirmAction({title: 'Disconnect this route?', icon: 'trash', action: 'Disconnect',
        html: `<p>After <b>${esc(from.name)}</b> the job will end in Done. Both steps and their inputs stay in the draft.</p>`})) return
      route.to = 'done'
      changed({inspector:true})
    }
    return `<div class="be-connected">${configuredIcon('done')}<span>Connected from ${esc(from.name)}</span>
      ${canEnd ? act('Disconnect', disconnect, {title:'Disconnect from ' + from.name, tone:'danger'}) : ''}</div>`
  }
  if (from.routes.length !== 1 || route.outcome !== 'completed' || route.to !== 'done' ||
      route.approval || route.measurement || route.delaySeconds || step.id === editor.model.start ||
      stepsOf(editor.model).some(other => other.routes.some(r => routeTarget(other, r) === step.id))) return ''
  return `<div class="be-connect">
    <p>${esc(from.name)} currently ends the job. Continue here instead?</p>
    ${act('Connect from ' + from.name, () => { route.to = step.id; changed({inspector:true}) }, {symbol:'right'})}
  </div>`
}

function repositoryField(step) {
  return field('Repository', step.repository, v => { step.repository = v; if (v === 'none') step.publication = null }, {
    options: [['none', 'None · job folder'], ['optional', 'Optional · use Git when attached'], ['required', 'Required · ask if missing']],
    hint: step.repository === 'none' ? 'Work in the job folder. Files stay with the job.'
      : step.repository === 'required' ? 'Ask for a repository when none is attached.' : 'Work in the job folder if no repository is attached.'})
}

function taskEditor(step) {
  if (step.agents.length !== 1 || step.instructions) return ''
  const member = step.agents[0], path = member.instructions
  if (member.action || member.skill || !path?.startsWith('./instructions/')) return ''
  const texts = editor.model.texts, content = texts[path] ?? editor.choices.taskTexts[path]
  if (content === undefined) return ''
  return field('Task instructions', content, v => { texts[path] = v }, {
    rows: 4, placeholder: 'What should the agent do and deliver?'})
}

function stepOverview(step, action) {
  if (!step.agents.length) return ''
  const inputs = (step.inputs || []).map(k => k.startsWith('result:') ? k.slice(7) : stepName(k))
  const row = (label, text) => '<dt>'+label+'</dt><dd>'+esc(text)+'</dd>'
  const routes = step.disabled ? step.routes.filter(r => r === skipRoute(step)) : step.routes
  return `<dl data-step-overview aria-label="Step overview">
    ${row('Work',step.disabled ? 'Off' : action ? 'Runner action · no agent' : step.agents.map(memberLabel).join(', '))}
    ${row('Uses',inputs.join(', ') || (action ? (action.requiresInputs ? 'Choose an input' : 'Card') : 'Card and recent work'))}
    ${row('Returns',step.agents.map(m=>m.output || 'Report').join(', '))}
    <dt>Next</dt><dd>${routes.map(r => '<div><b>'+esc(r.outcome || '?')+'</b> → '+
      esc(r.to ? routeLabel(step, r) : 'Choose a destination')+
      (r.approval?.mode === 'trial' ? ' · Trial' : r.approval ? ' · asks you' : r.delaySeconds ? ' · '+esc(r.delaySeconds)+'s' : '')+'</div>').join('')}</dd></dl>`
}

function reworkLimitHint(step) {
  const count = step.maxReworkAttempts
  if (step.askAfterVisits) return `This step pauses after ${step.askAfterVisits} visits. Enter a number to replace that limit with a rework limit.`
  if (count == null) return 'Leave blank for no rework limit. Only marked routes count.'
  if (count < 0 || !Number.isInteger(count)) return 'Use a whole number of zero or more.'
  if (count === 2) return 'The first run doesn’t count. Before a third rework attempt, the card goes to Needs you.'
  return `The first run doesn’t count. The card goes to Needs you before rework attempt ${count + 1}.`
}

function reworkRouteHint(step, route) {
  const target = findStep(routeTarget(step, route))?.step
  const limit = target?.maxReworkAttempts
  if (!target) return 'Record corrective work in Insights.'
  if (limit == null) return 'Select this for corrections. Set the limit on the receiving step.'
  if (limit === 1) return `Uses the single rework attempt allowed for ${target.name}.`
  if (limit === 0) return `The card goes to Needs you before ${target.name} redoes the work.`
  return `Uses one of the ${limit} rework attempts allowed for ${target.name}.`
}

function stepForm(step) {
  const action = actionFor(step), task = taskEditor(step)
  const model = editor.model, column = model.columns.find(c => c.steps.includes(step.id)) || model.columns[0], position = column.steps.indexOf(step.id)
  const agentStep = !action && !canChooseWork(step)
  const stepColumns = model.columns.map((c, i) => [i, c]).filter(([, c]) => !c.states.length)
  const move = by => () => { column.steps.splice(position + by, 0, ...column.steps.splice(position, 1)); changed({inspector: true}) }
  return `<div class="be-title"><h2>${agentStep ? `<span class="agent-step-icon">${configuredIcon(stepIconOf(step,column))}</span>` : ''}${esc(step.name || step.id)} <small>${agentStep ? 'Step' : 'step'}</small></h2><span class="be-order">${position > 0 ? act('', move(-1), {symbol: 'up', title: 'Move up in its column'}) : ''}${position < column.steps.length - 1 ? act('', move(1), {symbol: 'down', title: 'Move down in its column'}) : ''}${act('', () => deleteStep(step), {symbol: 'trash', tone: 'danger', title: 'Delete step'})}</span></div>
    ${agentStep ? StepAgents.overview(step) : ''}
    ${stepOverview(step, action)}
    <div class="be-row">${field('Name', step.name, v => { step.name = v })}
      ${field('ID', step.id, (v, input) => renameStep(step, v, input), {mono: true, commit: true, hint: 'For routes and inputs.'})}</div>
    ${workChoice(step)}
    ${task || (!action && step.agents.length ? taskField(step, 'Shared step instructions', step.id + '-shared', 'What should this step achieve? Every agent reads this.') : '')}
    ${step.agents.length === 1 ? resultField(step.agents[0], action) : ''}
    ${step.agents.length ? resultInputs(step, action) : ''}
    ${field('Run this step', !step.disabled, on => { step.disabled = !on; changed({inspector: true}) }, {type: 'checkbox', hint: 'When off, the card follows a route without running this step.'})}
    ${action || !step.agents.length ? '' : repositoryField(step)}
    ${step.disabled && step.routes.length > 1 ? field('While off, cards follow', step.whenDisabled || '', v => { step.whenDisabled = orNull(v); changed() }, {options: [...(step.routes.some(r => r.outcome === step.whenDisabled) ? [] : [['', 'choose an outcome']]), ...step.routes.filter(r => r.outcome).map(r => [r.outcome, `${r.outcome} → ${destinationName(routeTarget(step, r))}`])], hint: 'The card moves on as if the step had returned this outcome.'}) : ''}
    ${!agentStep ? '' : `<details class="be-agent-options"${!step.agents.length ? ' open' : ''}><summary>Agent settings and instructions</summary>${task ? taskField(step, 'Shared step instructions', step.id + '-shared', 'Read by every agent in this step.') : ''}<p class="note">If an agent needs your answer, the card waits in ${esc(questionColumnName())}. Your reply goes back to this step.</p>
      ${step.agents.map((agent, i) => agentDetails(step, agent, i, !!task)).join('')}</details>`}
    <h3 class="be-h be-routes-title">Routes ${handbookHelp('routes')}</h3>
    ${action || !step.agents.length || step.routes.length === 1 && step.routes[0].outcome === 'completed' ? '' : `<p class="metric-note">The first matching route wins. If only you can decide, the card waits in ${esc(questionColumnName())} without a route.</p>`}
    ${step.routes.map((route, i) => routeForm(step, route, i)).join('')}
    ${action ? '' : `<div class="be-actions">${act('Route', () => { step.routes.push({outcome: step.routes.length ? '' : 'completed', when: null, to: NEXT_STEP, approval: null}); changed({inspector: true}) }, {symbol: 'plus'})}</div>`}
    <h3 class="be-h">Step settings</h3>
    ${field('Maximum automatic rework attempts', step.maxReworkAttempts ?? '', v => {
      step.maxReworkAttempts = v === '' ? null : Number(v)
      if (v !== '') step.askAfterVisits = null
    }, {type: 'number', commit: true, hint: reworkLimitHint(step)})}
    ${iconField(step.marker?.icon, v => { const icon = orNull(v), label = step.marker?.label ?? null
      // A marker needs a label: one made here for its icon is labelled with the step's ID, and goes when it has neither.
      step.marker = icon || label ? {label: label ?? step.id, icon} : null }, {
        ...inheritedStepIcon(step, column),
        hint: 'Drawn on the step’s card and on its outcomes.'})}
    ${field('Column', model.columns.indexOf(column), v => moveStep(step, column, model.columns[Number(v)]), {options: stepColumns.map(([i, c]) => [i, c.name])})}`
}

// Less common settings remain available without duplicating agent and skill selectors.
function agentDetails(step, member, index, simple) {
  const profile = skillDetail(member)
  const accessDefault = profile?.access ? 'default from skill (' + profile.access + ')' : 'default (write)'
  const move = by => () => {
    step.agents.splice(index + by, 0, ...step.agents.splice(index, 1))
    changed({inspector:true})
  }
  return `<div class="be-card">
    <div class="be-card-head"><b>${esc(StepAgents.nameOf(member))}</b><span class="be-order">
      ${index > 0 ? act('', move(-1), {symbol:'up', title:'Earlier'}) : ''}
      ${index < step.agents.length-1 ? act('', move(1), {symbol:'down', title:'Later'}) : ''}</span></div>
    ${member.skill ? skillLink(member.skill, step.id) : ''}
    ${step.agents.length > 1 ? resultField(member, null) : ''}
    ${field('Agent ID', member.id || '', v => {
      const old = memberId(member)
      member.id = v
      StepAgents.updateWriter(step, old, memberId(member))
    }, {mono:true, commit:true, placeholder:member.skill ? member.skill.split('/').pop() : 'needed without a skill'})}
    ${field('Description', member.description || '', v => { member.description = orNull(v) }, {rows:2, placeholder:profile?.description || ''})}
    ${field('Access', member.access || '', v => { member.access = orNull(v) }, {options:[['',accessDefault],['read-only','read-only'],['write','write']]})}
    ${taskField(member,'Extra instructions',step.id + '-' + memberId(member),'Optional local instructions read alongside the skill.',simple)}
  </div>`
}

// Optional task instructions in instructions/, written here, or none when the skill's own text is enough.
function taskField(target, label, base, hint, inline = false) {
  const model = editor.model, texts = model.texts
  const files = [...new Set([...Object.keys(editor.choices.taskTexts), ...Object.keys(texts)])]
    .filter(file => !model.removedInstructions?.includes(file)).sort()
  const current = target.instructions || ''
  const board = target === editor.model
  const options = [...(board && current ? [] : [['', board ? 'Choose a file' : 'none']]), ...files.map(f => [f, f.replace('./instructions/', '')]),
    ...(current && !files.includes(current) ? [[current, current]] : []), ['+new', 'New instruction file…']]
  const select = field(label, current, v => {
    if (v !== '+new') { target.instructions = v || (label === 'Extra instructions' ? '' : null); return }
    const name = uniqueTaskFile(base)
    texts[name] = ''
    target.instructions = name
  }, {options, hint})
  if (!current) return select
  const content = texts[current] ?? editor.choices.taskTexts[current]
  if (content !== undefined) {
    const text = inline ? '' : field('Text of ' + current.replace('./instructions/', ''), content, v => { texts[current] = v }, {rows: 7})
    if (!current.startsWith('./instructions/') && !board) return select + text
    const remove = async () => {
      if (!await confirmAction({title:'Delete instruction file?', icon:'trash', action:'Delete file',
        html:'<p>' + esc(current) + ' will be removed when you publish. Other references must be cleared before publishing.</p>'})) return
      if (editor.model !== model || target.instructions !== current) return
      target.instructions = label === 'Extra instructions' ? '' : null
      delete texts[current]
      if (Object.hasOwn(editor.choices.taskTexts, current) || !current.startsWith('./instructions/'))
        (model.removedInstructions ??= []).push(current)
      changed({inspector:true})
    }
    return select + text + act('Delete instruction file', remove, {symbol:'trash',tone:'danger'})
  }
  return select + '<p class="metric-note">Edit this file in its folder or under Skills.</p>'
}

function uniqueTaskFile(base) {
  const slug = base.replace(/[^A-Za-z0-9_-]+/g, '-').replace(/^[^A-Za-z]+/, '') || 'task'
  const taken = new Set([...Object.keys(editor.choices.taskTexts), ...Object.keys(editor.model.texts), ...(editor.model.removedInstructions || [])])
  for (let n = 1; ; n++) { const name = `./instructions/${slug}${n > 1 ? '-' + n : ''}.md`; if (!taken.has(name)) return name }
}

// Several of a known set (a member's skills and tools, a column's states), edited as a list like a step's
// routes: each chosen one is a row with its choice and a bin, and the button adds the next free one.
function stateList(names, chosen, set) {
  if (!names.length) return ''
  const free = names.filter(name => !chosen.includes(name))
  const rows = chosen.map((name, i) => {
    const options = [name, ...free].map(n => [n, statusName(n)])
    const n = formFields.push(v => { set(chosen.map((c, at) => at === i ? v : c)); changed({inspector: true}) }) - 1
    return `<div class="be-card be-pick"><div class="be-card-head"><select data-f="${n}" id="be-f${n}" aria-label="Status">${options.map(([key, text]) => `<option value="${esc(key)}" ${key === name ? 'selected' : ''}>${esc(text)}</option>`).join('')}</select>
      <span class="be-order">${act('', () => { set(chosen.filter((_, at) => at !== i)); changed({inspector: true}) }, {symbol: 'trash', tone: 'danger', title: 'Remove status'})}</span></div></div>`
  }).join('')
  return `<h3 class="be-h">Cards shown here</h3>${rows || `<p class="metric-note">None added.</p>`}
    ${free.length ? `<div class="be-actions">${act('Add status', () => { set([...chosen, free[0]]); changed({inspector: true}) }, {symbol: 'plus'})}</div>` : ''}`
}

function skillLink(skill, step, compact = false) {
  const query = new URLSearchParams({board:editor.board.split('/')[1], skill, step})
  return `<a class="be-skill-link" href="#view-skills?${esc(query)}" aria-label="Open skill ${esc(skill)}">${compact ? '' : 'Open skill'}${actionIcon('right')}</a>`
}

function routeForm(step, route, index) {
  const model = editor.model
  const targets = [...(route.to ? [] : [['', 'choose where it goes']]), [NEXT_STEP, 'Next step'],
    ...stepsOf(model).map(s => [s.id, destinationName(s.id)]),
    ...declaredStates().filter(s => !['failed', 'stopped'].includes(s)).map(s => [s, 'State · ' + statusName(s)]),
    ...editor.choices.boards.flatMap(to => {
      const board = routeBoard(to.slice(10))
      const steps = (board?.columns || []).flatMap(column => column.steps || [])
      return steps.map(id => to + '/' + id).map(value => [value, destinationName(value)])
    })]
  // Only an existing route may keep its old board-only destination.
  if (editor.choices.boards.includes(route.to)) targets.push([route.to, destinationName(route.to)])
  if (route.to && !targets.some(([key]) => key === route.to)) targets.push([route.to, route.to + ' (unknown)'])
  const remove = () => { if (step.whenDisabled === route.outcome) step.whenDisabled = null; step.routes.splice(index, 1); changed({inspector: true}) }
  const move = by => () => { step.routes.splice(index + by, 0, ...step.routes.splice(index, 1)); changed({inspector: true}) }
  // The outcome a step follows while it is off is named by its ID: a rename takes it along.
  const rename = v => { const named = step.whenDisabled && step.whenDisabled === route.outcome; route.outcome = v.trim(); if (named) step.whenDisabled = orNull(route.outcome) }
  const approval = route.approval
  const measure = key => value => {
    const m = route.measurement ||= {}
    if (value) m[key] = value
    else delete m[key]
    if (!Object.values(m).some(Boolean)) route.measurement = null
  }
  const followsOrder = route.to === NEXT_STEP
  const back = stepIndex(route.to) >= 0 && stepIndex(route.to) < stepIndex(step.id)
  return `<div class="be-card"><div class="be-card-head be-route-head"><b>${esc(route.outcome || 'New outcome')}</b><span class="metric-note">${followsOrder ? '' : '→ ' + esc(destinationName(route.to))}${back ? ' · sends the card back' : ''}</span>
      <span class="be-order">${index > 0 ? act('', move(-1), {symbol: 'up', title: 'Earlier: wins over the routes below'}) : ''}${index < step.routes.length - 1 ? act('', move(1), {symbol: 'down', title: 'Later'}) : ''}${actionFor(step) ? '' : act('', remove, {symbol: 'trash', tone: 'danger', title: 'Remove route'})}</span></div>
    ${actionFor(step) ? '' : field('Outcome', route.outcome, rename, {mono: true, placeholder: 'PASS, CHANGES, …'})}
    ${field('Leads to', route.to, v => { route.to = v }, {options: targets, hint: followsOrder ? 'Next step → ' + routeLabel(step, route) : ''})}
    ${route.outcome === 'completed' ? '' : actionFor(step) ? `<p class="metric-note">${esc(route.when)}</p>` : field('When', route.when, v => { route.when = orNull(v) }, {rows: 2, hint: 'What the agent reads to choose this outcome.'})}
    ${field('Counts as rework', route.measurement?.rework, measure('rework'), {type: 'checkbox', hint: reworkRouteHint(step, route)})}
    ${field('Require my approval before continuing', !!approval, on => { route.approval = on ? {mode: 'always', question: null, onRework: null} : null; changed({inspector: true}) }, {type: 'checkbox'})}
    ${approval ? `<div class="be-row">${field('When to ask', approval.mode, v => { approval.mode = v }, {options: [['always', 'always'], ['unless-auto', 'only on a manual run'], ['trial', 'Trial · show recommendation and wait']]})}
      ${field('On “request changes”, go to', approval.onRework || '', v => { approval.onRework = orNull(v) }, {options: [['', 'no change requests'], ...stepsOf(model).map(s => [s.id, s.name || s.id])]})}</div>
      ${approval.mode === 'trial' ? '<p class="metric-note">The current step runs. You see the proposed move and decide before the next step starts, even on automatic runs.</p>' : ''}
      ${field('Question', approval.question, v => { approval.question = orNull(v) }, {placeholder: 'empty: show the reports behind the outcome'})}` : ''}
    ${field('Delay before next step (seconds)', route.delaySeconds ?? '', v => { route.delaySeconds = v === '' ? null : Number(v) }, {type:'number', hint:'Optional, 1–86400 for a step on this board. No agent runs during the delay.'})}
    <details class="be-measure"><summary>Quality measurements</summary>
      ${field('Quality result',route.measurement?.result || '',measure('result'),{options:[['','Unclassified'],['neutral','Neutral · no check'],['passed','Passed'],['failed','Failed'],['unknown','Unknown · check inconclusive']],hint:'For Insights only. Classify decisions on every route for comparable job rates.'})}
      ${field('Reason if paused',route.measurement?.question || '',measure('question'),{options:[['','Automatic'],['approval','Planned approval'],['clarification','Clarification'],['missing-input','Missing input'],['quality','Quality issue'],['technical','Technical issue'],['unknown','Unknown']]})}
      ${field('Delivery if this ends the job',route.measurement?.delivery || '',measure('delivery'),{options:[['','Unclassified'],['delivered','Delivered'],['declined','Declined']]})}
    </details></div>`
}

const stepIndex = id => editor.model.columns.flatMap(c => c.steps).indexOf(id)

// ---- Changes that touch more than one place -----------------------------------------------
// An ID is taken over only when it is free: two steps with one ID could not be told apart again.
function idRefused(input, id, taken) {
  const reason = !/^[A-Za-z][A-Za-z0-9_-]*$/.test(id) ? 'Start with a letter; use letters, digits, - or _.' : taken ? 'Another one already has this ID.' : ''
  input.setCustomValidity(reason)
  if (reason) input.reportValidity()
  return !!reason
}

function updateStepReferences(old, id) {
  for (const step of stepsOf(editor.model)) step.inputs = (step.inputs || []).map(s => s === old ? id : s)
  for (const type of Object.values(editor.model.cardTypes || {}))
    for (const field of type.fields.filter(f => f.fillAt === old)) field.fillAt = id
  for (const settings of [editor.model, ...stepsOf(editor.model)])
    if (settings.resumeAfterQuestion === old) settings.resumeAfterQuestion = id
}

function renameStep(step, id, input) {
  const old = step.id, model = editor.model
  const from = id !== old && editor.choices.incoming?.find(item => item.target === old)
  if (from) {
    input.setCustomValidity(`${from.stepName} on ${from.boardName} sends jobs to this ID. Point it somewhere else first.`)
    return input.reportValidity()
  }
  if (id === old || idRefused(input, id, stepsOf(model).some(s => s !== step && s.id === id))) return
  step.id = id
  for (const column of model.columns) column.steps = column.steps.map(s => s === old ? id : s)
  updateStepReferences(old, id)
  if (model.start === old) model.start = id
  for (const other of stepsOf(model)) for (const route of other.routes) {
    if (route.to === old) route.to = id
    if (route.approval?.onRework === old) route.approval.onRework = id
  }
  if (editor.test) for (const visit of editor.test.visits) if (visit.stepId === old) visit.stepId = id
  if (editor.test?.stage === old) editor.test.stage = id
  editor.selection = {kind: 'step', id}
}

function moveStep(step, from, to) {
  if (!to || to === from) return
  from.steps = from.steps.filter(s => s !== step.id)
  to.steps.push(step.id)
  changed({inspector: true})
}

// Older YAML still needs a valid start ID. Incoming routes protect their targets from deletion.
function keepLegacyStart(model) {
  if (!findStep(model.start)) model.start = model.columns.find(c => c.steps.length)?.steps[0] || ''
}

async function deleteStep(step) {
  const model = editor.model, name = step.name || step.id
  if (refuseReferenced(name, referencesTo([step.id]))) return
  if (!await confirmAction({title: 'Delete step?', icon: 'trash', action: 'Delete step',
    html: `<p><b>${esc(name)}</b> is removed from the draft. The board changes when you publish.</p>`})) return
  model.steps = model.steps.filter(entry => entry.step !== step)
  for (const column of model.columns) column.steps = column.steps.filter(s => s !== step.id)
  keepLegacyStart(model)
  editor.selection = {kind: 'board'}
  changed({inspector: true})
}

function uniqueId(base, taken) {
  for (let n = 1; ; n++) { const id = n > 1 ? `${base}-${n}` : base; if (!taken.includes(id)) return id }
}

function addStep(columnIndex) {
  const model = editor.model, column = model.columns[columnIndex]
  const id = uniqueId('step', stepsOf(model).map(s => s.id))
  model.steps.push({file: null, step: {id, instructions: null, name: 'New step', inputs: [], repository: 'none', marker: null, execution: 'parallel', disabled: false, whenDisabled: null, agents: [], skills: [], models: [],
    routes: [{outcome: 'completed', when: null, to: NEXT_STEP, approval: null}]}})
  column.steps.push(id)
  if (!model.start) model.start = id
  editor.selection = {kind: 'step', id}
  changed({inspector: true})
  if (innerWidth <= 1100) $('be-inspector').scrollIntoView({block:'start'})
}

function addColumn() {
  const taken = [
    ...editor.model.columns.map(c => c.file), ...Object.keys(editor.model.texts), ...Object.keys(editor.choices.taskTexts),
    ...(editor.state?.files || []).map(f => f.path)
  ].filter(Boolean).map(path => path.split('/').pop().replace(/\.(yaml|md)$/, ''))
  const id = uniqueId('column', taken), instructions = './instructions/' + id + '.md'
  editor.model.texts[instructions] = ''
  editor.model.columns.push({file: './columns/' + id + '.yaml', instructions, name: 'New column', description: null, icon: null, color: 'var(--accent)', emptyText: null, highlight: false, compact: false, steps: [], states: [], triggers: []})
  editor.selection = {kind: 'column', id: editor.model.columns.length - 1}
  changed({inspector: true})
}

// ---- Events --------------------------------------------------------------------------------
function onEditorInput(event) {
  if (event.target.matches('[data-test-auto]')) { editor.test.automatic = event.target.checked; return }
  if (event.target.id === 'be-answer') { event.target.setCustomValidity(''); return }
  if (event.target.id === 'be-code-text') {
    if (event.type !== 'input') return
    paintCode()
    clearTimeout(editor.codeTimer)
    editor.pendingCode = {id:editor.board, path:event.target.dataset.path, value:event.target.value}
    editor.codeTimer = setTimeout(flushCode, CODE_DELAY_MS)
    return showEditorStatus()
  }
  if (event.target.closest('.be-agents')) return
  const n = event.target.dataset?.f
  if (n === undefined || !formFields[n]) return
  // Text is applied as it is typed; a menu or a box when it changes. An ID is applied when the field
  // is left, so a half-typed one never renames anything.
  const commit = event.target.dataset.commit !== undefined
  const typing = event.type === 'input' && !commit && event.target.matches('input:not([type=checkbox]), textarea')
  const picking = event.type === 'change' && (commit || event.target.matches('select, input[type=checkbox]'))
  if (!typing && !picking) return
  // A colour is one value in two controls: the swatch picker and either a theme-colour menu or a hex box.
  const pair = event.target.closest('.be-swatch')?.querySelectorAll('[data-f]')
  if (pair?.length === 2) {
    const [picker, companion] = pair
    if (event.target === picker) {
      if (companion.tagName === 'SELECT') {
        let custom = companion.querySelector('option[data-custom]')
        if (!custom) { custom = document.createElement('option'); custom.dataset.custom = ''; companion.append(custom) }
        custom.value = picker.value
        custom.textContent = `Custom (${picker.value})`
      }
      companion.value = picker.value
    } else {
      if (picker.dataset.inherited !== undefined && companion.value.trim().toLowerCase() === 'inherit') companion.value = ''
      picker.value = hexOf(companion.value || picker.dataset.inherited || '')
    }
    picker.classList.toggle('unset', !companion.value)
  }
  formFields[n](event.target.type === 'checkbox' ? event.target.checked : event.target.value, event.target)
  // Measurement fields are independent. Keep the section open while editing them.
  changed({inspector: picking && !event.target.closest('.be-measure')})
}

function selectPart(select) {
  const [kind, id] = select.split(/:(.*)/s)
  editor.selection = {kind, id: kind === 'column' ? Number(id) : id}
  if (editor.view !== 'board' && kind !== 'board') { editor.view = 'board'; drawView(); showEditorStatus() }
  markSelection()
  drawInspector()
  drawCheck()
  showEditorStatus()
}

async function onEditorClick(event) {
  // A click here is the editor's own: the dashboard would take a step, drawn as a card, for a job's card.
  event.stopPropagation()
  if (event.target.closest('.be-test-card')) return
  if (event.target.id === 'be-canvas' && editor.model) return selectPart('board')
  const target = event.target.closest('button') || event.target.closest('#be-canvas section.lane')?.querySelector('.lane-head')
  if (!target) return
  if (target.dataset.openBoard) return switchEditorBoard(target.dataset.openBoard)
  if (target.dataset.cardType || target.dataset.cardField !== undefined) {
    if (target.dataset.cardType) editor.cardType = target.dataset.cardType
    editor.cardField = target.dataset.cardField ?? null
    drawEditor()
    $('be-form h2')?.focus({preventScroll: true})
    if (matchMedia('(max-width:1100px)').matches) $('be-form').scrollIntoView({block:'nearest'})
    return
  }
  if (target.dataset.a !== undefined) return formActions[target.dataset.a]?.()
  if (target.dataset.testAct) return onTestAction(target.dataset.testAct)
  if (target.dataset.sel) return selectPart(target.dataset.sel)
  if (target.dataset.view === 'yaml') return openSelectionYaml()
  if (target.dataset.view) { editor.view = target.dataset.view; drawView(); return showEditorStatus() }
  if (target.dataset.fileView) { editor.file = target.dataset.fileView; return drawCode() }
  if (target.dataset.addStep !== undefined) return addStep(Number(target.dataset.addStep))
  const command = target.dataset.be
  if (command === 'add-column') return addColumn()
  if (command === 'test') {
    if (editor.test) editor.test = null
    else { startTest(); editor.view = 'board' }
    drawView()
    showEditorStatus()
    showTestCard()
    return $('be-test').querySelector('.btn.primary, #be-answer')?.focus()
  }
  if (command === 'new') return openNewBoard(target)
  if (command === 'delete') return once(target, async () => {
    const board = editableBoards().find(b => b.id === editor.board)
    if (!board) return
    try {
      const ws = (await workspaceList()).find(item => item.id === board.teamId)
      if (!ws || editor.board !== board.id) return
      await removeBoard(board, ws)
    } catch (error) { $('be-status').textContent = error.message }
  })
  if (command === 'publish') return once(target, publishDraft)
  if (command === 'discard') return once(target, discardDraft)
}

async function publishDraft() {
  if (savingDraft() || editor.error) return showEditorStatus()
  const state = editor.state
  if (state.problem || state.stale || !state.changes?.length) return showEditorStatus()
  let jobs
  try {
    const response = await editorPost('displaced', {id: state.boardId, base: state.base, model: null})
    if (!response.ok) throw Error(await response.text())
    jobs = await response.json()
  } catch (error) {
    if (editor.state === state) { editor.actionError = 'Could not publish the draft: ' + error.message; showEditorStatus() }
    return
  }
  if (editor.state !== state) return
  const running = jobs.filter(job => job.running)
  if (running.length) {
    const pick = await confirmAction({title: 'An agent is working right now',
      html: '<p>The column these jobs need is deleted in this draft. Stop them or wait until they are done, then publish.</p>'
        + displacedList(running, job => `<button type="button" class="btn" data-pick="${esc(job.reference)}">${buttonLabel('right', 'Open job')}</button>`)})
    if (pick) openDrawer(state.boardId, pick)
    return
  }
  const count = jobs.length, them = count === 1 ? 'It stops' : 'They stop', archive = jobs.map(job => job.reference)
  const files = state.changes.map(c => `<li><code>${esc(c.path.replace('./', ''))}</code> ${esc(c.kind)}</li>`).join('')
  await confirmAction({title: count ? `Publish and archive ${count} ${count === 1 ? 'job' : 'jobs'}?` : 'Publish this board?',
    icon: count ? 'archive' : 'save', action: count ? 'Publish and archive' : 'Publish board', tone: count ? 'danger' : 'primary',
    html: count ? `<p>The column ${count === 1 ? 'this job needs' : 'these jobs need'} is no longer on the board:</p>${displacedList(jobs)}
        <p>${them} here and ${count === 1 ? 'moves' : 'move'} to the archive. You can still read everything under Jobs, Archived.</p>`
      : `<p>These files of the board change:</p><ul>${files}</ul>
        <p>Jobs that already started keep the version they started with. New jobs use this one.</p>`,
    run: () => applyDraft('publish', state, archive)})
}

const DISPLACED_SHOWN = 6
function displacedList(jobs, end = () => '') {
  const more = jobs.length - DISPLACED_SHOWN
  return `<ul class="confirm-list">${jobs.slice(0, DISPLACED_SHOWN).map(job => `<li><div><b>${esc(job.title)}</b>
    <small>${esc(job.reference)} · In ${esc(job.place)}${job.next ? `, can still go to ${esc(job.next)}` : ''}</small></div>${end(job)}</li>`).join('')}</ul>${
    more > 0 ? `<p class="metric-note">And ${more} more.</p>` : ''}`
}

async function discardDraft() {
  if (savingDraft()) return showEditorStatus()
  const state = editor.state
  await confirmAction({title: 'Discard the draft?', icon: 'trash', action: 'Discard draft',
    html: '<p>Every change since the last publish is dropped. The board\'s files stay as they are.</p>',
    run: () => applyDraft('discard', state)})
}

// Switching boards must wait for unsaved edits. A failed operation on a saved draft
// leaves that draft available for retry, including after switching away and back.
async function applyDraft(action, state, archive = []) {
  const id = state.boardId
  if (!$('be-root') || editor.applying || editor.state !== state || savingDraft())
    throw Error('The draft changed. Close this and try again.')
  // Navigation rebuilds the editor DOM, but the operation still owns this model.
  editor.applying = state
  $('be-root').inert = true
  try {
    const response = await editorPost(action, {id, base: state.base, model: null, archive})
    if (!response.ok) throw Error(await response.text())
    if (editor.state !== state) return
    // Also invalidate a hidden editor. Its next visit must fetch the new revision.
    editor.model = null
    editor.state = null
    if (!$('be-root')) return
    await openEditorBoard(id)
    if (action === 'publish' && editor.board === id && editor.model && $('be-status'))
      $('be-status').textContent = 'Published. New jobs on this board use it.'
  } finally {
    editor.applying = null
    const current = $('be-root')
    if (current) current.inert = false
  }
}

// A new board: empty or copied from a standalone template.
async function openNewBoard(trigger) {
  const workspace = editor.workspace
  if (!workspace) { location.hash = 'view-workspaces'; return }
  const dialog = document.createElement('dialog')
  dialog.className = 'skill-editor'
  dialog.setAttribute('aria-labelledby', 'be-new-title')
  dialog.innerHTML = `<form>${dialogHeading('New board','board','be-new-title')}
    <label><span>Name</span><input name="name" class="prose" required maxlength="100" placeholder="Support triage"></label>
    <label><span>ID <small>the board’s folder in the workspace and how commands name the board</small></span><input name="id" required maxlength="60" pattern="[A-Za-z][A-Za-z0-9_\\-]*" class="mono"></label>
    <fieldset class="be-set"><legend>Start from</legend>
      <label class="check"><input type="radio" name="from" value="empty" checked> One step and its end states, to build up yourself</label>
      <label class="check"><input type="radio" name="from" value="template"> Dark Factory · Advanced flow with separate checks and specialist reviews</label>
      <label class="check"><input type="radio" name="from" value="github-factory"> GitHub Factory · Five steps from plan to merge. Requires a personal runner with GitHub access and strict branch protection.</label>
      <label class="check"><input type="radio" name="from" value="bug-factory"> Bug Factory · Diagnose, fix and verify</label>
      <label class="check"><input type="radio" name="from" value="ux-factory"> UX Factory · Design proposals and agree on a handoff</label></fieldset>
    <label><span>What this board is for <small>optional · ${esc(INTENT_HINT)}</small></span><textarea name="instructions" class="prose" rows="5" maxlength="20000" placeholder="${esc(INTENT_PLACEHOLDER)}"></textarea></label>
    <p role="status"></p><footer>${cancelButton()}<button type="submit" class="btn primary">${buttonLabel('plus', 'Create board')}</button></footer></form>`
  const form = dialog.querySelector('form'), status = form.querySelector('[role=status]'), create = form.querySelector('[type=submit]')
  let typedId = false
  form.elements.name.oninput = () => { if (!typedId) form.elements.id.value = form.elements.name.value.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^[^a-z]+|-+$/g, '') }
  form.elements.id.oninput = () => { typedId = true }
  form.querySelector('[type=button]').onclick = () => dialog.close()
  dialog.onclose = () => { dialog.remove(); if (trigger.isConnected) trigger.focus() }

  form.onsubmit = event => {
    event.preventDefault()
    if (!form.reportValidity()) return
    once(create, async () => {
      status.textContent = 'Creating…'
      const response = await editorPost('create', {repository: '@workspace/' + workspace, id: form.elements.id.value,
        name: form.elements.name.value, template: form.elements.from.value !== 'empty',
        templateId: form.elements.from.value.endsWith('-factory') ? form.elements.from.value : null,
        instructions: orNull(form.elements.instructions.value)})
      if (!response.ok) { status.textContent = await response.text(); return }
      const {id} = await response.json()
      dialog.close()
      await pollLoop()
      if (monitorView === 'workspaces') location.hash = 'view-editor?board=' + encodeURIComponent(id.split('/')[1])
      else if (monitorView === 'editor') await switchEditorBoard(id)
    })
  }
  document.body.append(dialog); dialog.showModal(); form.elements.name.focus()
}
